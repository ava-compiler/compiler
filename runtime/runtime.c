#include "internal.h"

#include <errno.h>
#include <stdlib.h>
#include <string.h>
#include <time.h>
#include <unistd.h>

void ava_fatal(const char *message) {
    (void)!write(STDERR_FILENO, message, strlen(message));
    abort();
}

__attribute__((noreturn)) void ava_panic(void) {
    ava_fatal("Ava panic\n");
}

__attribute__((noreturn)) void ava_panic_overflow(void) {
    ava_fatal("Ava panic: integer overflow\n");
}

__attribute__((noreturn)) void ava_panic_remainder_by_zero(void) {
    ava_fatal("Ava panic: remainder by zero\n");
}

__attribute__((noreturn)) void ava_panic_index_out_of_range(void) {
    ava_fatal("Ava panic: index out of range\n");
}

__attribute__((noreturn)) void ava_panic_no_enum_member(void) {
    ava_fatal("Ava panic: the number is not a member of the enum\n");
}

/* Stored in the object rather than derived from its address, because objects move. */
uint32_t ava_identity_hash(struct ava_object *object) {
    static uint32_t last;
    if (object == NULL)
        return 0;
    uint32_t hash = __atomic_load_n(&object->identity_hash, __ATOMIC_RELAXED);
    while (hash == 0) {
        /* An odd step visits every other value before returning to zero. */
        uint32_t next = __atomic_add_fetch(&last, 0x9E3779B9u, __ATOMIC_RELAXED);
        /* If another thread was first, this loads its hash instead. */
        if (next != 0 && __atomic_compare_exchange_n(
                &object->identity_hash, &hash, next, false, __ATOMIC_RELAXED, __ATOMIC_RELAXED))
            return next;
    }
    return hash;
}

static bool is_string(const struct ava_object *object) {
    return (object->header & TYPE_MASK) == STRING_TYPE;
}

/* For references that may be strings, which compare by value; everything else is itself. */
uint32_t ava_reference_equal(const struct ava_object *left, const struct ava_object *right) {
    if (left == right)
        return 1;
    return left != NULL && right != NULL && is_string(left) && is_string(right) && left->length == right->length &&
        memcmp(left->contents, right->contents, (size_t)left->length) == 0;
}

uint32_t ava_reference_hash(struct ava_object *object) {
    if (object == NULL || !is_string(object))
        return ava_identity_hash(object);
    uint32_t hash = 0x811C9DC5u;
    for (int32_t index = 0; index < object->length; index++)
        hash = (hash ^ object->contents[index]) * 0x01000193u;
    return hash;
}

/* Returns the text with a zero after it, or null for null. */
char *ava_string_copy_to_c(const struct ava_object *string) {
    if (string == NULL)
        return NULL;
    size_t length = (size_t)string->length;
    if (memchr(string->contents, 0, length) != NULL)
        ava_fatal("Ava panic: a string passed to C contains a zero character\n");
    char *copy = malloc(length + 1);
    if (copy == NULL)
        ava_fatal("Ava panic: out of memory\n");
    memcpy(copy, string->contents, length);
    copy[length] = 0;
    return copy;
}

void ava_string_free_copy(char *copy) {
    free(copy);
}

static void write_error(const void *text, size_t length) {
    for (const char *next = text; length != 0;) {
        ssize_t written = write(STDERR_FILENO, next, length);
        if (written < 0) {
            if (errno == EINTR)
                continue;
            return;
        }
        next += written;
        length -= (size_t)written;
    }
}

/* Reports the error that Main returned. */
void ava_print_error(const struct ava_object *message) {
    write_error("Error: ", 7);
    write_error(message->contents, (size_t)message->length);
    write_error("\n", 1);
}

void ava_print_canceled(void) {
    write_error("Error: Main was canceled\n", 25);
}

/* Nanoseconds that only ever increase. */
int64_t ava_clock(void) {
    struct timespec now;
    clock_gettime(CLOCK_MONOTONIC, &now);
    return (int64_t)now.tv_sec * 1000000000 + now.tv_nsec;
}

void ava_sleep_until(int64_t time) {
    struct timespec until = { .tv_sec = time / 1000000000, .tv_nsec = time % 1000000000 };
    while (clock_nanosleep(CLOCK_MONOTONIC, TIMER_ABSTIME, &until, NULL) == EINTR)
        continue;
}

__attribute__((noreturn)) void ava_panic_deadlock(void) {
    ava_fatal("Ava panic: every task is waiting for another one\n");
}

__attribute__((noreturn)) void ava_panic_closed_group(void) {
    ava_fatal("Ava panic: the task group has already ended\n");
}

uint64_t ava_hash_64(uint64_t state, uint64_t value) {
    state = (state ^ value) + 0x9E3779B97F4A7C15u;
    state = (state ^ (state >> 30)) * 0xBF58476D1CE4E5B9u;
    state = (state ^ (state >> 27)) * 0x94D049BB133111EBu;
    return state ^ (state >> 31);
}

uint64_t ava_hash_32(uint64_t state, uint32_t value) {
    return ava_hash_64(state, value);
}

int32_t ava_hash_finish(uint64_t state) {
    return (int32_t)(uint32_t)(state ^ (state >> 32));
}
