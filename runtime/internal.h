#ifndef AVA_INTERNAL_H
#define AVA_INTERNAL_H

#include "ava_runtime.h"

#include <stddef.h>
#include <stdint.h>

/* A class instance or an array. The compiler relies on these offsets; see Types.cs. */
struct ava_object {
    uint64_t header; /* Type index, then the collector's flags and forwarding address. */
    uint32_t identity_hash; /* Zero until first requested. */
    int32_t length; /* Zero for class instances. */
    unsigned char contents[]; /* Fields or elements. */
};

_Static_assert(offsetof(struct ava_object, length) == 12, "array length offset");
_Static_assert(offsetof(struct ava_object, contents) == 16, "object contents offset");

/* The part of the header that holds the type index. */
#define TYPE_MASK (((uint64_t)1 << 20) - 1)

/* Smaller indexes stand for gaps in the heap. The compiler gives strings this one. */
enum { STRING_TYPE = 3 };

__attribute__((noreturn)) void ava_fatal(const char *message);

/* Around the code of all Ava functions. */
extern const char ava_code_start[], ava_code_end[];

uint32_t ava_identity_hash(struct ava_object *object);

/* How many threads have registered and not unregistered since. */
int32_t ava_registered_threads(void);

#endif
