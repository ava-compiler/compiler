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

enum { ARENA_ALIGNMENT = 16, FIRST_CHUNK_SIZE = 64 * 1024 };

struct chunk {
    struct chunk *previous;
    size_t size; /* Of the contents. */
    _Alignas(ARENA_ALIGNMENT) char contents[];
};

struct ava_arena {
    struct chunk *chunk; /* The newest and largest one, which allocation is filling. */
    size_t used;
};

struct ava_arena *ava_arena_create(void) {
    return check_memory(calloc(1, sizeof(struct ava_arena)));
}

static void check_arena(const struct ava_arena *arena) {
    if (arena == NULL)
        ava_fatal("Ava panic: the arena is disposed\n");
}

static void add_chunk(struct ava_arena *arena, size_t needed) {
    size_t size = arena->chunk == NULL ? FIRST_CHUNK_SIZE : arena->chunk->size * 2;
    if (size < needed)
        size = needed;
    struct chunk *chunk = check_memory(malloc(sizeof(*chunk) + size));
    chunk->previous = arena->chunk;
    chunk->size = size;
    arena->chunk = chunk;
    arena->used = 0;
}

void *ava_arena_allocate(struct ava_arena *arena, int64_t size) {
    check_arena(arena);
    /* The largest size is below 2^63, so rounding it up cannot wrap around. */
    size_t needed = (check_size(size) + ARENA_ALIGNMENT - 1) & ~(size_t)(ARENA_ALIGNMENT - 1);
    if (arena->chunk == NULL || arena->chunk->size - arena->used < needed)
        add_chunk(arena, needed);
    char *memory = arena->chunk->contents + arena->used;
    arena->used += needed;
    return memset(memory, 0, needed);
}

static void free_chunks(struct chunk *chunk) {
    while (chunk != NULL) {
        struct chunk *previous = chunk->previous;
        free(chunk);
        chunk = previous;
    }
}

/* Keeps the largest chunk, so that an arena that is filled again and again soon stops allocating. */
void ava_arena_reset(struct ava_arena *arena) {
    check_arena(arena);
    if (arena->chunk != NULL) {
        free_chunks(arena->chunk->previous);
        arena->chunk->previous = NULL;
    }
    arena->used = 0;
}

void ava_arena_dispose(struct ava_arena *arena) {
    if (arena == NULL)
        return;
    free_chunks(arena->chunk);
    free(arena);
}
