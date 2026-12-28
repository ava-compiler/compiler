/* What the scheduler in library/tasks needs from the system: threads, time, descriptors, and atomic operations. */
#define _GNU_SOURCE
#include "internal.h"

#include <errno.h>
#include <poll.h>
#include <pthread.h>
#include <sched.h>
#include <stdio.h>
#include <stdlib.h>
#include <sys/epoll.h>
#include <sys/eventfd.h>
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

/* ---- Waiting for a lock ----
 *
 * Each thread that waits has an object with a field that is 0 until it should go on. Objects move, so the
 * thread sleeps in a bed that is chosen by the object's hash instead, which others may use too. */

enum { BED_COUNT = 64 };

static struct {
    pthread_mutex_t mutex;
    pthread_cond_t changed;
} beds[BED_COUNT] = {[0 ... BED_COUNT - 1] = {PTHREAD_MUTEX_INITIALIZER, PTHREAD_COND_INITIALIZER}};

/* Called like a C function that does not block. It leaves the runtime itself, once it no longer needs the object. */
void ava_sleep_until_changed(struct ava_object *object, int32_t offset) {
    uint32_t bed = ava_identity_hash(object) % BED_COUNT;
    pthread_mutex_lock(&beds[bed].mutex);
    if (__atomic_load_n((int32_t *)field_of(object, offset), __ATOMIC_SEQ_CST) != 0) {
        pthread_mutex_unlock(&beds[bed].mutex);
        return;
    }
    ava_thread_leave();
    /* May also return for another object or for no reason. The caller checks the field in any case. */
    pthread_cond_wait(&beds[bed].changed, &beds[bed].mutex);
    pthread_mutex_unlock(&beds[bed].mutex);
    ava_thread_enter();
}

/* Called after changing the field. */
void ava_wake_sleeper(struct ava_object *object) {
    uint32_t bed = ava_identity_hash(object) % BED_COUNT;
    pthread_mutex_lock(&beds[bed].mutex);
    pthread_cond_broadcast(&beds[bed].changed);
    pthread_mutex_unlock(&beds[bed].mutex);
}

/* ---- The pool ----
 *
 * A thread needs a place to run tasks. There are as many places as tasks that may run at the same time, and
 * each has a queue of tasks in library/tasks. A thread gives its place up while it has nothing to do or is in
 * a blocking call, so that another one can go on with the queue.
 *
 * A thread that returns from a blocking call goes on even if there is no place for it, because it may hold a
 * lock that the others wait for. It must get a place before it runs another task.
 *
 * Threads that find nothing to do wait here. A permit lets one of them go to look for work. While there are
 * timers or descriptors to wait for, one of the waiting threads is the watcher, which sleeps in ppoll. */

enum { MAXIMUM_THREADS = 2048, EVENT_CAPACITY = 64, CAN_READ = 1, CAN_WRITE = 2 };

static pthread_mutex_t pool = PTHREAD_MUTEX_INITIALIZER;
static pthread_cond_t idle = PTHREAD_COND_INITIALIZER;
static bool has_permit;
static bool is_main_wanted;
static bool has_watcher;
static bool is_interrupted; /* Whether the watcher has been told to return. */
static bool is_watching; /* Whether tasks wait for descriptors. */
static int64_t timer_due = NEVER;
static int32_t waiting_count;
static int32_t starting_count; /* Threads that were created but have not come to wait yet. */
static int32_t thread_count = 1; /* The thread that runs Main is one of them. */
static int32_t place_count;
static int32_t *free_places; /* The one given up last is taken first. */
static int32_t free_count;
static void (*run_worker)(void); /* Given to every function that may create a thread. */
static int interrupt_descriptor;
static int epoll_descriptor;
static struct epoll_event events[EVENT_CAPACITY]; /* What has happened but was not handled yet. */
static int32_t event_count;

static __thread bool is_pool_thread;
static __thread bool is_main;
static __thread bool has_place;
static __thread int32_t place; /* The current one, or the last one. */
static __thread int32_t blocking_depth; /* C code in a blocking call may call Ava code, which may make another. */

static int32_t choose_size(void) {
    const char *setting = getenv("AVA_THREADS");
    if (setting != NULL) {
        char *end;
        long count = strtol(setting, &end, 10);
        if (end == setting || *end != '\0' || count < 1 || count > 1024) {
            fprintf(stderr, "Ava runtime error: AVA_THREADS must be a number from 1 to 1024\n");
            exit(2);
        }
        return (int32_t)count;
    }
    cpu_set_t available;
    int count = sched_getaffinity(0, sizeof(available), &available) == 0
        ? CPU_COUNT(&available) : (int)sysconf(_SC_NPROCESSORS_ONLN);
    return count < 1 ? 1 : count;
}

/* Returns the number of places. The thread that runs Main calls this once, and gets the first one. */
int32_t ava_pool_initialize(void) {
    place_count = choose_size();
    free_places = malloc((size_t)place_count * sizeof(*free_places));
    interrupt_descriptor = eventfd(0, EFD_CLOEXEC | EFD_NONBLOCK);
    epoll_descriptor = epoll_create1(EPOLL_CLOEXEC);
    if (free_places == NULL || interrupt_descriptor < 0 || epoll_descriptor < 0)
        ava_fatal("Ava runtime error: cannot start the thread pool\n");
    for (int32_t index = place_count - 1; index > 0; index--)
        free_places[free_count++] = index;
    is_pool_thread = is_main = has_place = true;
    return place_count;
}

/* The queue for what this thread makes ready, or -1 if it will not look for something to do soon. */
int32_t ava_pool_index(void) {
    return is_pool_thread && blocking_depth == 0 ? place : -1;
}

static void *start_worker(void *unused) {
    (void)unused;
    is_pool_thread = true;
    ava_thread_register();
    run_worker();
    return NULL;
}

/* The functions from here to the next empty comment need the lock. */

static void take_place(void) {
    if (!has_place && free_count != 0) {
        place = free_places[--free_count];
        has_place = true;
    }
}

static void give_up_place(void) {
    if (has_place)
        free_places[free_count++] = place;
    has_place = false;
}

static void interrupt_watcher(void) {
    if (!has_watcher || is_interrupted)
        return;
    is_interrupted = true;
    uint64_t one = 1;
    (void)!write(interrupt_descriptor, &one, sizeof(one));
}

/* Makes a waiting thread check again what there is to do, or creates one if none waits. */
static void call_thread(void) {
    if (waiting_count > has_watcher) {
        pthread_cond_signal(&idle);
    } else if (has_watcher) {
        interrupt_watcher();
    } else if (starting_count == 0 && thread_count < MAXIMUM_THREADS) {
        pthread_attr_t attributes;
        pthread_attr_init(&attributes);
        pthread_attr_setdetachstate(&attributes, PTHREAD_CREATE_DETACHED);
        pthread_t thread;
        /* Without another thread, those that there are do all the work. */
        if (pthread_create(&thread, &attributes, start_worker, NULL) == 0) {
            thread_count++;
            starting_count++;
        }
        pthread_attr_destroy(&attributes);
    }
}

/* Sees to it that there is a watcher if one is needed, unless all places are taken. The threads that have
 * them then look for timers and events between their tasks. */
static void ensure_watcher(void) {
    if ((timer_due != NEVER || is_watching) && !has_watcher && free_count != 0)
        call_thread();
}

/* Called when there is something else to watch, or nothing any more. */
static void update_watcher(void) {
    interrupt_watcher();
    ensure_watcher();
    /* Without anything to watch, the waiting threads have to find out whether anything can still happen. */
    if (timer_due == NEVER && !is_watching && !has_watcher)
        pthread_cond_signal(&idle);
}

static void collect_events(void) {
    if (event_count == 0 && is_watching) {
        int count = epoll_wait(epoll_descriptor, events, EVENT_CAPACITY, 0);
        event_count = count < 0 ? 0 : count;
    }
}

/* Sleeps until a timer is due, a descriptor is ready, or another thread interrupts. */
static void watch(void) {
    struct pollfd descriptors[] = {
        {.fd = interrupt_descriptor, .events = POLLIN}, {.fd = epoll_descriptor, .events = POLLIN}};
    struct timespec duration;
    bool has_end = timer_due != NEVER;
    if (has_end) {
        int64_t left = timer_due - ava_clock();
        left = left < 0 ? 0 : left;
        duration = (struct timespec){.tv_sec = left / 1000000000, .tv_nsec = left % 1000000000};
    }
    has_watcher = true;
    pthread_mutex_unlock(&pool);
    int ready = ppoll(descriptors, is_watching ? 2 : 1, has_end ? &duration : NULL, NULL);
    pthread_mutex_lock(&pool);
    has_watcher = false;
    uint64_t ignored;
    if (ready > 0 && descriptors[0].revents != 0 && read(interrupt_descriptor, &ignored, sizeof(ignored)) > 0)
        is_interrupted = false;
}

/**/

/* Lets one thread look for work. If all places are taken, that is the next one that gives its place up. */
void ava_pool_wake(void (*worker)(void)) {
    pthread_mutex_lock(&pool);
    run_worker = worker;
    has_permit = true;
    if (free_count != 0)
        call_thread();
    pthread_mutex_unlock(&pool);
}

/* Lets the thread that ran Main see whether everything is done. */
void ava_pool_wake_main(void) {
    pthread_mutex_lock(&pool);
    is_main_wanted = true;
    pthread_cond_broadcast(&idle);
    interrupt_watcher();
    pthread_mutex_unlock(&pool);
}

/* Says when the next timer is due, or the largest number if there is none. */
void ava_pool_set_timer(int64_t due, void (*worker)(void)) {
    pthread_mutex_lock(&pool);
    run_worker = worker;
    bool matters = due < timer_due || (due == NEVER && timer_due != NEVER);
    timer_due = due;
    if (matters)
        update_watcher();
    pthread_mutex_unlock(&pool);
}

/* Says whether tasks wait for descriptors. */
void ava_pool_set_watching(bool value, void (*worker)(void)) {
    pthread_mutex_lock(&pool);
    run_worker = worker;
    is_watching = value;
    update_watcher();
    pthread_mutex_unlock(&pool);
}

/* Reports the next time that the descriptor is ready, once. Returns 0 if it cannot be waited for, as with
 * ordinary files, which are always ready, and with numbers that are no open descriptors. */
uint32_t ava_pool_watch(int32_t descriptor, int32_t wanted) {
    struct epoll_event event = {
        .events = EPOLLONESHOT | (wanted & CAN_READ ? EPOLLIN | EPOLLRDHUP : 0u) | (wanted & CAN_WRITE ? EPOLLOUT : 0u),
        .data.fd = descriptor,
    };
    if (epoll_ctl(epoll_descriptor, EPOLL_CTL_MOD, descriptor, &event) == 0)
        return 1;
    if (errno == ENOENT && epoll_ctl(epoll_descriptor, EPOLL_CTL_ADD, descriptor, &event) == 0)
        return 1;
    /* Going on as if the descriptor were ready would only try again forever. */
    if (errno == ENOMEM || errno == ENOSPC)
        ava_fatal("Ava panic: the system cannot watch more file descriptors\n");
    return 0;
}

/* Returns four times a descriptor that is ready, plus what it is ready for, or -1 if there is none. */
int64_t ava_pool_next_event(uint32_t can_collect) {
    int64_t result = -1;
    pthread_mutex_lock(&pool);
    if (can_collect)
        collect_events();
    if (event_count != 0) {
        struct epoll_event event = events[--event_count];
        /* After an error, whoever uses the descriptor should find out about it. */
        bool has_ended = event.events & (EPOLLERR | EPOLLHUP);
        result = (int64_t)event.data.fd * 4 +
            (has_ended || event.events & (EPOLLIN | EPOLLRDHUP) ? CAN_READ : 0) +
            (has_ended || event.events & EPOLLOUT ? CAN_WRITE : 0);
    }
    pthread_mutex_unlock(&pool);
    return result;
}

/* Called between two tasks. Returns whether the thread has a place, and tries to get one if not. */
uint32_t ava_pool_has_place(void) {
    if (has_place)
        return true;
    pthread_mutex_lock(&pool);
    take_place();
    pthread_mutex_unlock(&pool);
    return has_place;
}

/* Gives up the place for the time of a blocking call. Returns whether the thread had one. */
bool ava_pool_block(void (*worker)(void)) {
    if (!is_pool_thread || blocking_depth++ != 0 || !has_place)
        return false;
    pthread_mutex_lock(&pool);
    run_worker = worker;
    give_up_place();
    /* Someone still has to do what this thread would have done. */
    if (has_permit)
        call_thread();
    ensure_watcher();
    pthread_mutex_unlock(&pool);
    return true;
}

/* The program may want the error code that the C function set. */
void ava_pool_unblock(void) {
    if (!is_pool_thread || --blocking_depth != 0)
        return;
    int error = errno;
    ava_pool_has_place();
    errno = error;
}

/* Returns 1 if the thread got the permit, and then it has a place. Returns 0 if it should look for due timers,
 * for events, or for the end of the program. */
int32_t ava_pool_wait(void) {
    static __thread bool has_started;
    int32_t result = 0;
    pthread_mutex_lock(&pool);
    if (!has_started && !is_main)
        starting_count--;
    has_started = true;
    give_up_place();
    waiting_count++;
    for (;;) {
        if (is_main && is_main_wanted) {
            is_main_wanted = false;
            break;
        }
        if (has_permit && free_count != 0) {
            has_permit = false;
            result = 1;
            break;
        }
        if ((timer_due != NEVER || is_watching) && !has_watcher) {
            watch();
            collect_events();
            bool is_due = timer_due != NEVER && ava_clock() >= timer_due;
            /* Whoever handles the timers sets the next time. */
            if (is_due)
                timer_due = NEVER;
            if (is_due || event_count != 0)
                break;
            continue;
        }
        /* Other threads, which C code created, might still do something. */
        if (waiting_count == thread_count && timer_due == NEVER && !is_watching && !is_main_wanted &&
                ava_registered_threads() == thread_count)
            ava_fatal("Ava panic: every task is waiting for another one\n");
        pthread_cond_wait(&idle, &pool);
    }
    waiting_count--;
    take_place();
    /* A watcher may have been called because of the permit, but found a timer or an event first. */
    if (has_permit && free_count != 0)
        call_thread();
    ensure_watcher();
    pthread_mutex_unlock(&pool);
    return result;
}
