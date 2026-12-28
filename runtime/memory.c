/* Memory outside the managed heap, for unsafe code. The collector never looks at it. */
#include "internal.h"

#include <stdlib.h>
#include <string.h>

static size_t check_size(int64_t size) {
    if (size < 0)
        ava_fatal("Ava panic: invalid allocation size\n");
    /* Asking for nothing may give null, which would look like a failure. */
    return size == 0 ? 1 : (size_t)size;
}

static void *check_memory(void *memory) {
    if (memory == NULL)
        ava_fatal("Ava panic: out of memory\n");
    return memory;
}

void *ava_memory_allocate(int64_t size) {
    return check_memory(calloc(1, check_size(size)));
}

void ava_memory_free(void *memory) {
    free(memory);
}

void ava_memory_clear(void *memory, int64_t size) {
    memset(memory, 0, (size_t)size);
}
