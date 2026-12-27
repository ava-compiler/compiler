#include "internal.h"

#include <stdlib.h>
#include <string.h>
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
