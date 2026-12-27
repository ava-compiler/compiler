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

__attribute__((noreturn)) void ava_fatal(const char *message);

#endif
