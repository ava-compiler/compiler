/* What the scheduler in Prelude.cs needs from the system: threads, sleeping, time, and atomic operations. */
#define _GNU_SOURCE
#include "internal.h"

#include <errno.h>
#include <pthread.h>
#include <sched.h>
#include <stdio.h>
#include <stdlib.h>
#include <time.h>
#include <unistd.h>

/* ---- Time ---- */

#define NEVER INT64_MAX

/* Nanoseconds that only ever increase. */
int64_t ava_clock(void) {
    struct timespec now;
    clock_gettime(CLOCK_MONOTONIC, &now);
    return (int64_t)now.tv_sec * 1000000000 + now.tv_nsec;
}

/* ---- Atomic operations on fields ---- */

static void *field_of(struct ava_object *object, int32_t offset) {
    return (char *)object + offset;
}

int32_t ava_atomic_exchange(struct ava_object *object, int32_t offset, int32_t value) {
    return __atomic_exchange_n((int32_t *)field_of(object, offset), value, __ATOMIC_SEQ_CST);
}

int64_t ava_atomic_exchange_long(struct ava_object *object, int32_t offset, int64_t value) {
    return __atomic_exchange_n((int64_t *)field_of(object, offset), value, __ATOMIC_SEQ_CST);
}

uint32_t ava_atomic_compare_exchange(struct ava_object *object, int32_t offset, int32_t expected, int32_t value) {
    return __atomic_compare_exchange_n(
        (int32_t *)field_of(object, offset), &expected, value, false, __ATOMIC_SEQ_CST, __ATOMIC_SEQ_CST);
}

uint32_t ava_atomic_compare_exchange_long(struct ava_object *object, int32_t offset, int64_t expected, int64_t value) {
    return __atomic_compare_exchange_n(
        (int64_t *)field_of(object, offset), &expected, value, false, __ATOMIC_SEQ_CST, __ATOMIC_SEQ_CST);
}

/* Waits for a moment while another thread is about to do something. */
void ava_spin(int32_t attempt) {
    if (attempt % 16 == 15) {
        sched_yield();
        return;
    }
    for (int index = 0; index < 32; index++)
        __builtin_ia32_pause();
}

/* ---- Waiting for a mutex ----
 *
 * The lock is a field of an object: 0 if free, 1 if held, and 2 if held and others may be waiting. Objects
 * move, so threads that wait meet at a place that is chosen by the object's hash instead. */

enum { PLACE_COUNT = 64 };

static struct {
    pthread_mutex_t mutex;
    pthread_cond_t released;
} places[PLACE_COUNT] = {[0 ... PLACE_COUNT - 1] = {PTHREAD_MUTEX_INITIALIZER, PTHREAD_COND_INITIALIZER}};

/* Called like a C function that does not block. It leaves the runtime itself, once it no longer needs the object. */
void ava_mutex_wait(struct ava_object *object, int32_t offset) {
    uint32_t place = ava_identity_hash(object) % PLACE_COUNT;
    pthread_mutex_lock(&places[place].mutex);
    if (__atomic_load_n((int32_t *)field_of(object, offset), __ATOMIC_SEQ_CST) != 2) {
        pthread_mutex_unlock(&places[place].mutex);
        return;
    }
    ava_thread_leave();
    /* May also return for another mutex or for no reason. The caller tries again in any case. */
    pthread_cond_wait(&places[place].released, &places[place].mutex);
    pthread_mutex_unlock(&places[place].mutex);
    ava_thread_enter();
}

void ava_mutex_wake(struct ava_object *object) {
    uint32_t place = ava_identity_hash(object) % PLACE_COUNT;
    pthread_mutex_lock(&places[place].mutex);
    pthread_cond_broadcast(&places[place].released);
    pthread_mutex_unlock(&places[place].mutex);
}

/* ---- The pool ----
 *
 * Threads that find nothing to do wait here. A permit lets one of them go to look for work. The first one
 * that waits while there is a timer also watches the time. */

static pthread_mutex_t pool = PTHREAD_MUTEX_INITIALIZER;
static pthread_cond_t idle = PTHREAD_COND_INITIALIZER;
static pthread_cond_t timer_changed;
static bool has_permit;
static bool is_main_wanted;
static bool has_timer_waiter;
static int64_t timer_due = NEVER;
static int32_t waiting_count;
static int32_t thread_count = 1; /* The thread that runs Main is one of them. */
static int32_t thread_limit;
static void (*run_worker)(void);

static __thread int32_t worker_index = -1;

/* Sleeping until a certain time needs the clock that ava_clock uses. */
static void initialize_pool(void) {
    pthread_condattr_t attributes;
    pthread_condattr_init(&attributes);
    pthread_condattr_setclock(&attributes, CLOCK_MONOTONIC);
    pthread_cond_init(&timer_changed, &attributes);
    pthread_condattr_destroy(&attributes);
}

/* The largest number of threads that the pool will have. The thread that runs Main calls this first. */
int32_t ava_pool_size(void) {
    if (thread_limit != 0)
        return thread_limit;
    initialize_pool();
    worker_index = 0;
    const char *setting = getenv("AVA_THREADS");
    if (setting != NULL) {
        char *end;
        long count = strtol(setting, &end, 10);
        if (end == setting || *end != '\0' || count < 1 || count > 1024) {
            fprintf(stderr, "Ava runtime error: AVA_THREADS must be a number from 1 to 1024\n");
            exit(2);
        }
        return thread_limit = (int32_t)count;
    }
    cpu_set_t available;
    int count = sched_getaffinity(0, sizeof(available), &available) == 0
        ? CPU_COUNT(&available) : (int)sysconf(_SC_NPROCESSORS_ONLN);
    return thread_limit = count < 1 ? 1 : count;
}

/* The number of this thread within the pool, or -1 for a thread that C code created. */
int32_t ava_pool_index(void) {
    return worker_index;
}

static void *start_worker(void *index) {
    worker_index = (int32_t)(intptr_t)index;
    ava_thread_register();
    run_worker();
    return NULL;
}

/* Wakes someone who waits, whether or not that thread also watches the time. */
static void signal_waiter(void) {
    if (waiting_count > has_timer_waiter)
        pthread_cond_signal(&idle);
    else
        pthread_cond_signal(&timer_changed);
}

/* Lets one thread look for work, and creates one if all are busy and there may be more. */
void ava_pool_wake(void (*worker)(void)) {
    pthread_mutex_lock(&pool);
    has_permit = true;
    if (waiting_count != 0) {
        signal_waiter();
    } else if (thread_count < thread_limit) {
        run_worker = worker;
        pthread_attr_t attributes;
        pthread_attr_init(&attributes);
        pthread_attr_setdetachstate(&attributes, PTHREAD_CREATE_DETACHED);
        pthread_t thread;
        /* Without another thread, those that there are do all the work. */
        if (pthread_create(&thread, &attributes, start_worker, (void *)(intptr_t)thread_count) == 0)
            thread_count++;
        pthread_attr_destroy(&attributes);
    }
    pthread_mutex_unlock(&pool);
}

/* Lets the thread that ran Main see whether everything is done. */
void ava_pool_wake_main(void) {
    pthread_mutex_lock(&pool);
    is_main_wanted = true;
    pthread_cond_broadcast(&idle);
    pthread_cond_broadcast(&timer_changed);
    pthread_mutex_unlock(&pool);
}

/* Says when the next timer is due, or the largest number if there is none. */
void ava_pool_set_timer(int64_t due) {
    pthread_mutex_lock(&pool);
    /* Without timers, the waiting threads have to find out whether anything can still happen. */
    bool matters = due < timer_due || (due == NEVER && timer_due != NEVER);
    timer_due = due;
    if (matters && waiting_count != 0)
        pthread_cond_signal(has_timer_waiter ? &timer_changed : &idle);
    pthread_mutex_unlock(&pool);
}

/* Returns 1 if the thread got the permit, and 0 if it should look for due timers or for the end of the program. */
int32_t ava_pool_wait(void) {
    bool is_main = worker_index == 0;
    int32_t result = 0;
    pthread_mutex_lock(&pool);
    waiting_count++;
    for (;;) {
        if (is_main && is_main_wanted) {
            is_main_wanted = false;
            break;
        }
        if (has_permit) {
            has_permit = false;
            result = 1;
            break;
        }
        if (timer_due != NEVER && !has_timer_waiter) {
            struct timespec until = {.tv_sec = timer_due / 1000000000, .tv_nsec = timer_due % 1000000000};
            has_timer_waiter = true;
            pthread_cond_timedwait(&timer_changed, &pool, &until);
            has_timer_waiter = false;
            if (ava_clock() < timer_due)
                continue;
            /* Whoever handles the timers sets the next time. */
            timer_due = NEVER;
            break;
        }
        /* Other threads, which C code created, might still do something. */
        if (waiting_count == thread_count && timer_due == NEVER && !is_main_wanted && ava_registered_threads() == thread_count)
            ava_fatal("Ava panic: every task is waiting for another one\n");
        pthread_cond_wait(&idle, &pool);
    }
    waiting_count--;
    /* Someone else has to watch the time now. */
    if (timer_due != NEVER && !has_timer_waiter && waiting_count != 0)
        pthread_cond_signal(&idle);
    pthread_mutex_unlock(&pool);
    return result;
}
