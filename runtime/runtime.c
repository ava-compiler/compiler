#define _GNU_SOURCE
#include "internal.h"

#include <errno.h>
#include <math.h>
#include <link.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <unistd.h>

void ava_fatal(const char *message) {
    (void)!write(STDERR_FILENO, message, strlen(message));
    abort();
}

static int add_load_address(struct dl_phdr_info *info, size_t size, void *result) {
    (void)size;
    *(uintptr_t *)result = info->dlpi_addr;
    return 1; /* The program itself comes first. */
}

/* Says where a panic happened if 'ava test' asked for it. It turns the addresses into lines. */
static void print_trace(uint64_t *frame) {
    if (getenv("AVA_TRACE") == NULL)
        return;
    uintptr_t load_address = 0;
    dl_iterate_phdr(add_load_address, &load_address);
    for (int count = 0; count < 100; count++) {
        const char *address = (const char *)frame[1];
        if (address < ava_code_start || address > ava_code_end)
            break;
        char line[48];
        int length = snprintf(line, sizeof line, "  at ava code 0x%lx\n", (unsigned long)((uintptr_t)address - load_address));
        (void)!write(STDERR_FILENO, line, (size_t)length);
        frame = (uint64_t *)frame[0];
    }
}

/* For functions that Ava code calls directly. Asking for their frame's address makes them have one. */
#define PANIC(message) panic_at(message, __builtin_frame_address(0))

__attribute__((noreturn)) static void panic_at(const char *message, uint64_t *frame) {
    (void)!write(STDERR_FILENO, message, strlen(message));
    print_trace(frame);
    abort();
}

__attribute__((noreturn)) void ava_panic(void) {
    PANIC("Ava panic\n");
}

__attribute__((noreturn)) void ava_panic_overflow(void) {
    PANIC("Ava panic: integer overflow\n");
}

__attribute__((noreturn)) void ava_panic_remainder_by_zero(void) {
    PANIC("Ava panic: remainder by zero\n");
}

__attribute__((noreturn)) void ava_panic_index_out_of_range(void) {
    PANIC("Ava panic: index out of range\n");
}

__attribute__((noreturn)) void ava_panic_no_enum_member(void) {
    PANIC("Ava panic: the number is not a member of the enum\n");
}

__attribute__((noreturn)) void ava_panic_shift_count(void) {
    PANIC("Ava panic: shift by a negative count, or by all bits or more\n");
}

/* For the library, which has the messages. */
__attribute__((noreturn)) void ava_panic_with(const struct ava_object *message) {
    dprintf(STDERR_FILENO, "%.*s\n", (int)message->length, (const char *)message->contents);
    print_trace(__builtin_frame_address(0));
    abort();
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

/* Turns an array of bytes into a string, which has the same layout. Nothing else may use the array. */
struct ava_object *ava_string_from_bytes(struct ava_object *bytes) {
    bytes->header = (bytes->header & ~TYPE_MASK) | STRING_TYPE;
    return bytes;
}

void ava_string_copy(const struct ava_object *source, int32_t start, struct ava_object *target, int32_t at, int32_t count) {
    memcpy(target->contents + at, source->contents + start, (size_t)count);
}

/* Returns the text with a zero after it, or null for null. */
char *ava_string_copy_to_c(const struct ava_object *string) {
    if (string == NULL)
        return NULL;
    size_t length = (size_t)string->length;
    if (memchr(string->contents, 0, length) != NULL)
        PANIC("Ava panic: a string passed to C contains a zero character\n");
    char *copy = malloc(length + 1);
    if (copy == NULL)
        PANIC("Ava panic: out of memory\n");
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

void ava_print_test_canceled(void) {
    write_error("Error: the test was canceled\n", 29);
}

/* What the C function main received. The list ends with null, and the program's name comes first. */
static char **arguments;

void ava_set_arguments(int32_t count, char **values) {
    arguments = count > 0 ? values : NULL;
}

const char *ava_argument(int32_t index) {
    return arguments == NULL ? NULL : arguments[index];
}

/* The number of the test to run, or -1. */
int32_t ava_chosen_test(void) {
    const char *text = getenv("AVA_TEST");
    return text == NULL || *text == '\0' ? -1 : atoi(text);
}

/* ---- Floating-point numbers ---- */

double ava_ulong_to_double(uint64_t value) {
    return (double)value;
}

float ava_ulong_to_float(uint64_t value) {
    return (float)value;
}

uint64_t ava_double_to_ulong(double value) {
    return (uint64_t)value;
}

double ava_double_remainder(double left, double right) {
    return fmod(left, right);
}

float ava_float_remainder(float left, float right) {
    return fmodf(left, right);
}

/* The same bits for equal numbers, and for everything that is not a number. */
uint64_t ava_double_bits(double value) {
    if (value == 0)
        return 0;
    if (isnan(value))
        return 0x7FF8000000000000u;
    uint64_t bits;
    memcpy(&bits, &value, sizeof bits);
    return bits;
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
