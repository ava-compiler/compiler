/* A precise, generational, compacting, stop-the-world collector (D75).
 *
 * New objects go in the nursery. A minor collection copies the survivors to the old generation,
 * which leaves the nursery empty. A full collection then also marks the old generation and slides
 * its live objects together. Pinned objects stay put in both, leaving gaps around them, which are
 * filled with new objects.
 *
 * Both generations share one reserved range of addresses, nursery first. References always point to
 * the start of an object: a slice is an array reference plus an offset, never an interior pointer.
 */
#define _GNU_SOURCE
#include "internal.h"

#include <errno.h>
#include <fcntl.h>
#include <pthread.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/mman.h>
#include <time.h>
#include <unistd.h>

/* ---- What the compiler emits; see X86AssemblyEmitter.cs. ---- */

struct ava_type {
    uint32_t size; /* Of a whole class instance, or of one array element. */
    uint32_t is_array;
    uint32_t reference_count;
    uint32_t reference_offsets[]; /* From the start of the object or element. */
};

/* Sorted by return_offset, the distance of a call's return address from ava_code_start. */
struct ava_safepoint_entry {
    uint32_t return_offset;
    uint32_t map; /* Index into ava_stack_maps. */
};

extern const struct ava_type *const ava_types[]; /* The first FILLER_TYPES entries are null. */
extern const uint32_t ava_type_count;
extern const struct ava_safepoint_entry ava_safepoints[];
extern const uint32_t ava_safepoint_count;
extern const uint32_t ava_stack_maps[];
extern struct ava_object **const ava_static_roots[]; /* The references in static fields. */
extern const uint32_t ava_static_root_count;

/* Matches the order of PhysicalRegister in MachineIr.cs. */
enum { REGISTER_COUNT = 14, RAX = 0, R11 = 9 };

/* What the entry stubs below push. Collections read and update references in the registers. */
struct context {
    uint64_t registers[REGISTER_COUNT];
    uint64_t *frame;
    const char *return_address;
};

/* ---- Threads ---- */

enum thread_state {
    THREAD_UNREGISTERED,
    THREAD_OUTSIDE, /* Runs no Ava code, so collections ignore it. */
    THREAD_RUNNING, /* Must reach a safepoint before a collection can start. */
    THREAD_STOPPED,
};

/* Ava code that called a C function, which may in turn have called Ava code. It is in the stack frame
 * of the calling code, which fills it in; see X86AssemblyEmitter.cs. */
struct foreign_call {
    struct foreign_call *previous;
    uint64_t *frame;
    const char *return_address;
};

struct ava_thread {
    /* The compiler relies on the offsets of these three. Memory from next to limit is zeroed. */
    char *next;
    char *limit;
    struct foreign_call *foreign_calls; /* Those under way, latest first. */
    char *dirty; /* Memory that was just allocated and that the thread has yet to clear. */
    size_t dirty_size;
    struct ava_object *task_group; /* The one that code running now adds tasks to, or null. */
    enum thread_state state;
    struct context *context; /* The Ava code that is stopped, if any. */
    struct ava_thread *previous_thread;
    struct ava_thread *next_thread;
};

_Static_assert(offsetof(struct ava_thread, next) == 0, "allocation pointer offset");
_Static_assert(offsetof(struct ava_thread, limit) == 8, "allocation limit offset");
_Static_assert(offsetof(struct ava_thread, foreign_calls) == 16, "foreign calls offset");

/* ava_allocate_array uses these too. */
_Static_assert(offsetof(struct ava_type, size) == 0, "element size offset");
_Static_assert(offsetof(struct ava_object, length) == 12, "array length offset");
_Static_assert(sizeof(struct ava_object) == 16, "array elements offset");

struct ava_handle {
    struct ava_object *object;
    bool pinned;
    struct ava_handle *previous;
    struct ava_handle *next;
};

__thread struct ava_thread ava_thread;

/* Nonzero makes every thread call ava_safepoint at its next poll. */
int32_t ava_safepoint_requested;

/* Biased, so that shifting a heap address right by CARD_SHIFT gives its index. */
unsigned char *ava_cards;

/* Guards everything below. The collecting thread holds it while the others are stopped. */
static pthread_mutex_t lock = PTHREAD_MUTEX_INITIALIZER;
static pthread_cond_t thread_stopped = PTHREAD_COND_INITIALIZER;
static pthread_cond_t world_resumed = PTHREAD_COND_INITIALIZER;
static bool collecting;
static struct ava_thread *threads;
static int32_t thread_count;
static struct ava_handle *handles;

/* ---- Heap ---- */

/* The compiler also uses CARD_SHIFT. */
enum { CARD_SHIFT = 9, CARD_SIZE = 1 << CARD_SHIFT };

#define KIB ((size_t)1024)
#define MIB (1024 * KIB)
#define LOCAL_BUFFER_SIZE (32 * KIB)
enum { NURSERY_THREADS = 8 }; /* With more threads than this, the nursery no longer grows. */
#define MINIMUM_THRESHOLD (32 * MIB)
#define POISON_LIMIT (16 * MIB)

static size_t nursery_size = 8 * MIB; /* Of the part in use, which grows with the number of threads. */
static size_t nursery_capacity;
static size_t nursery_size_per_thread;
static char *nursery;
static char *old_start;
static char *old_end;
static char *old_untouched; /* Memory from here up has never been written, so it is still zero. */
static size_t old_threshold; /* Using more than this triggers a full collection. */

/* The free parts of the old generation, by address: those in front of pinned objects, and always the one at
 * its end. Each is filled from its start. What is left of it holds no objects until a full collection puts
 * a filler there. */
struct gap {
    char *next;
    char *end;
    char *scan; /* During a minor collection: where the survivors that it puts here start. */
    char *visited; /* And how far their references have been visited. */
};

static struct gap *gaps;
static size_t gap_count;
static size_t gap_capacity;
static size_t current_gap; /* Small objects go here. There is hardly any room in those before it. */
enum { SMALLEST_GAP = 4096 }; /* Smaller ones are only filled up. */

/* What is free in the current gap, during a minor collection. The gap itself only knows afterwards. */
static char *survivor_next;
static char *survivor_end;

/* The part of the nursery that allocation is currently filling. */
static char *nursery_next;
static char *nursery_limit;

/* Pinned nursery objects, by address. After a collection the gaps between them are free. */
static struct ava_object **pinned;
static size_t pinned_count;
static size_t pinned_capacity;
static size_t next_gap;

/* For the object covering the first byte of each old card: how many words before the card it
 * starts, if below BACK_BASE; otherwise look again 2^(entry - BACK_BASE) cards back. */
static unsigned char *starts;
enum { BACK_BASE = CARD_SIZE / 8 };

static struct ava_object **mark_stack;
static size_t mark_count;
static size_t mark_capacity;

static size_t allocated_before; /* The value of statistics.allocated at the last collection. */

static bool stress;
static unsigned stress_count;

static struct {
    bool enabled;
    size_t minor_count, full_count;
    size_t allocated, promoted, largest_heap;
    double *pauses; /* In milliseconds. */
    size_t pause_count, pause_capacity;
} statistics;

/* Header: 20 bits of type index, 4 of flags, and 40 for a forwarding address in words. */
#define FLAG_FORWARDED ((uint64_t)1 << 20)
#define FLAG_MARKED ((uint64_t)1 << 21)
#define FLAG_PINNED ((uint64_t)1 << 22)
#define FORWARD_SHIFT 24

/* Fillers keep the old generation walkable across gaps. A gap can be too small for a length. */
enum { WORD_FILLER = 1, FILLER = 2, FILLER_TYPES = 3 };

struct filler {
    uint64_t header;
    uint64_t size; /* Absent from a WORD_FILLER. */
};

__attribute__((noreturn)) static void out_of_memory(void) {
    ava_fatal("Ava panic: out of memory\n");
}

static bool is_young(const void *address) {
    return (uintptr_t)address - (uintptr_t)nursery < nursery_capacity;
}

/* Null and constant strings, which are read-only parts of the program, are neither young nor old. */
static bool is_old(const void *address) {
    return (uintptr_t)address - (uintptr_t)old_start < (uintptr_t)old_end - (uintptr_t)old_start;
}

static bool is_managed(const void *address) {
    return is_young(address) || is_old(address);
}

static size_t align_word(size_t size) {
    return (size + 7) & ~(size_t)7;
}

static const struct ava_type *type_of(const struct ava_object *object) {
    uint64_t index = object->header & TYPE_MASK;
    if (__builtin_expect(index < FILLER_TYPES || index >= ava_type_count, 0))
        ava_fatal("Ava runtime error: the heap is corrupt\n");
    return ava_types[index];
}

static size_t array_size(const struct ava_type *type, size_t length) {
    return align_word(sizeof(struct ava_object) + length * type->size);
}

static size_t size_of(const struct ava_object *object) {
    uint64_t index = object->header & TYPE_MASK;
    if (index == WORD_FILLER)
        return 8;
    if (index == FILLER)
        return ((const struct filler *)object)->size;
    const struct ava_type *type = type_of(object);
    return type->is_array ? array_size(type, (size_t)object->length) : type->size;
}

static void write_filler(char *start, size_t size) {
    struct filler *filler = (struct filler *)start;
    filler->header = size == 8 ? WORD_FILLER : FILLER;
    if (size != 8)
        filler->size = size;
}

static struct ava_object *forwarding_address(const struct ava_object *object) {
    return (struct ava_object *)(nursery + (object->header >> FORWARD_SHIFT) * 8);
}

static uint64_t forwarding_bits(const char *destination) {
    return (uint64_t)(destination - nursery) / 8 << FORWARD_SHIFT;
}

/* Grows an array of pointers that lives outside the managed heap. */
static void ensure_capacity(struct ava_object ***items, size_t *capacity, size_t count) {
    if (count < *capacity)
        return;
    size_t larger = *capacity == 0 ? 1024 : *capacity * 2;
    struct ava_object **grown = realloc(*items, larger * sizeof(**items));
    if (grown == NULL)
        out_of_memory();
    *items = grown;
    *capacity = larger;
}

/* ---- Gaps in the old generation ---- */

static char *old_top(void) {
    return gaps[gap_count - 1].next;
}

static size_t space_in(const struct gap *gap) {
    return (size_t)(gap->end - gap->next);
}

static void add_gap(char *start, char *end) {
    if (gap_count == gap_capacity) {
        size_t larger = gap_capacity == 0 ? 64 : gap_capacity * 2;
        struct gap *grown = realloc(gaps, larger * sizeof(*gaps));
        if (grown == NULL)
            out_of_memory();
        gaps = grown;
        gap_capacity = larger;
    }
    gaps[gap_count++] = (struct gap){.next = start, .end = end};
}

/* The size of the old generation without its gaps. */
static size_t old_used(void) {
    size_t used = (size_t)(old_top() - old_start);
    for (size_t index = 0; index + 1 < gap_count; index++)
        used -= space_in(&gaps[index]);
    return used;
}

/* Every survivor of the nursery must fit, which each collection relies on. One gap for all of them is enough,
 * however they are spread. Returns a gap that has room for the size and leaves such a gap, or null. */
static struct gap *find_gap(size_t size) {
    size_t large_count = 0;
    for (size_t index = current_gap; index < gap_count; index++)
        large_count += space_in(&gaps[index]) >= nursery_capacity;
    for (size_t index = size <= LOCAL_BUFFER_SIZE ? current_gap : 0; index < gap_count; index++) {
        size_t space = space_in(&gaps[index]);
        if (space < size)
            continue;
        size_t others = large_count - (index >= current_gap && space >= nursery_capacity);
        if (others != 0 || space - size >= nursery_capacity)
            return &gaps[index];
    }
    return NULL;
}

static bool has_headroom(void) {
    return find_gap(0) != NULL;
}

static void open_current_gap(void) {
    survivor_next = gaps[current_gap].next;
    survivor_end = gaps[current_gap].end;
}

/* Takes the memory for a survivor that does not fit in the current gap. */
__attribute__((noinline)) static char *take_from_other_gap(size_t size) {
    gaps[current_gap].next = survivor_next;
    if (size > LOCAL_BUFFER_SIZE) {
        for (size_t index = 0; index < gap_count; index++) {
            if (space_in(&gaps[index]) >= size) {
                char *start = gaps[index].next;
                gaps[index].next += size;
                return start;
            }
        }
    } else {
        while (++current_gap < gap_count) {
            if (space_in(&gaps[current_gap]) >= size) {
                open_current_gap();
                char *start = survivor_next;
                survivor_next += size;
                return start;
            }
        }
    }
    ava_fatal("Ava runtime error: the survivors do not fit\n");
}

/* ---- Cards ---- */

static unsigned char *card_of(const void *address) {
    return ava_cards + ((uintptr_t)address >> CARD_SHIFT);
}

static size_t old_card_index(const char *address) {
    return (size_t)(address - old_start) >> CARD_SHIFT;
}

/* Every card boundary within a new old object must lead back to its start. */
static void record_start(const char *start, size_t size) {
    size_t first = old_card_index(start + CARD_SIZE - 1);
    size_t last = old_card_index(start + size - 1);
    if (first > last)
        return;
    starts[first] = (unsigned char)((old_start + (first << CARD_SHIFT) - start) / 8);
    for (size_t card = first + 1; card <= last; card++)
        starts[card] = (unsigned char)(BACK_BASE + 63 - __builtin_clzll(card - first));
}

static struct ava_object *find_start(size_t card) {
    while (starts[card] >= BACK_BASE)
        card -= (size_t)1 << (starts[card] - BACK_BASE);
    return (struct ava_object *)(old_start + (card << CARD_SHIFT) - (size_t)starts[card] * 8);
}

/* ---- Finding references ---- */

typedef void (*visitor)(struct ava_object **slot);

/* Visits the references of an object that lie from low up to high. */
__attribute__((always_inline)) static inline void visit_references(
    struct ava_object *object, const char *low, const char *high, visitor visit) {
    uint64_t index = object->header & TYPE_MASK;
    if (index == WORD_FILLER || index == FILLER)
        return;
    const struct ava_type *type = type_of(object);
    if (type->reference_count == 0)
        return;

    char *base = (char *)object;
    size_t stride = 0;
    size_t count = 1;
    size_t position = 0;
    if (type->is_array) {
        base = (char *)object->contents;
        stride = type->size;
        count = (size_t)object->length;
        if (low > base)
            position = (size_t)(low - base) / stride;
    }
    for (; position < count; position++) {
        char *item = base + position * stride;
        if (item >= high)
            return;
        for (uint32_t reference = 0; reference < type->reference_count; reference++) {
            char *slot = item + type->reference_offsets[reference];
            if (slot >= low && slot < high)
                visit((struct ava_object **)slot);
        }
    }
}

__attribute__((always_inline)) static inline void visit_object(struct ava_object *object, visitor visit) {
    visit_references(object, (const char *)object, (const char *)UINTPTR_MAX, visit);
}

/* Returns null for a return address outside Ava code, which is where a stack walk ends. */
static const uint32_t *find_stack_map(const char *return_address) {
    if (return_address < ava_code_start || return_address > ava_code_end)
        return NULL;
    uint32_t offset = (uint32_t)(return_address - ava_code_start);
    size_t low = 0;
    size_t high = ava_safepoint_count;
    while (low < high) {
        size_t middle = (low + high) / 2;
        if (ava_safepoints[middle].return_offset < offset)
            low = middle + 1;
        else
            high = middle;
    }
    if (low == ava_safepoint_count || ava_safepoints[low].return_offset != offset)
        ava_fatal("Ava runtime error: a stack frame has no map\n");
    return ava_stack_maps + ava_safepoints[low].map;
}

/* A map is: live registers in the low half and saved registers in the high half of one word, the
 * number of live stack slots, then the distance of each below the frame pointer. */
static void visit_frames(uint64_t *values, uint64_t *frame, const char *return_address, visitor visit) {
    /* Where each register's value at the current frame now lives. */
    uint64_t *registers[REGISTER_COUNT];
    for (int index = 0; index < REGISTER_COUNT; index++)
        registers[index] = &values[index];

    const uint32_t *map;
    while ((map = find_stack_map(return_address)) != NULL) {
        for (uint32_t live = map[0] & 0xFFFF; live != 0; live &= live - 1)
            visit((struct ava_object **)registers[__builtin_ctz(live)]);
        for (uint32_t slot = 0; slot < map[1]; slot++)
            visit((struct ava_object **)((char *)frame - map[2 + slot]));

        uint64_t *saved_slot = frame;
        for (uint32_t saved = map[0] >> 16; saved != 0; saved &= saved - 1)
            registers[__builtin_ctz(saved)] = --saved_slot;
        return_address = (const char *)frame[1];
        frame = (uint64_t *)frame[0];
    }
}

/* C code splits the Ava frames of a stack into parts, each of which ends where C code called it. */
static void visit_stack(const struct ava_thread *thread, visitor visit) {
    struct context *context = thread->context;
    if (context != NULL)
        visit_frames(context->registers, context->frame, context->return_address, visit);
    /* The code that calls C has saved all registers that the frames above it may use, so none are read. */
    uint64_t unused[REGISTER_COUNT] = {0};
    for (struct foreign_call *call = thread->foreign_calls; call != NULL; call = call->previous)
        visit_frames(unused, call->frame, call->return_address, visit);
}

static void visit_roots(visitor visit) {
    for (struct ava_handle *handle = handles; handle != NULL; handle = handle->next)
        visit(&handle->object);
    for (uint32_t index = 0; index < ava_static_root_count; index++)
        visit(ava_static_roots[index]);
    for (struct ava_thread *thread = threads; thread != NULL; thread = thread->next_thread) {
        visit_stack(thread, visit);
        visit(&thread->task_group);
    }
    /* A pin keeps its object alive, and minor collections never move it into the old generation. */
    for (size_t index = 0; index < pinned_count; index++)
        visit_object(pinned[index], visit);
}

/* ---- Minor collection ---- */

/* Most objects are small, and calling memcpy would take longer than copying them. The two halves may overlap. */
static inline void copy_object(char *destination, const struct ava_object *object, size_t size) {
    const char *source = (const char *)object;
    if (size > 64) {
        memcpy(destination, source, size);
    } else if (size >= 32) {
        memcpy(destination, source, 32);
        memcpy(destination + size - 32, source + size - 32, 32);
    } else {
        memcpy(destination, source, 16);
        memcpy(destination + size - 16, source + size - 16, 16);
    }
}

static void evacuate(struct ava_object **slot) {
    struct ava_object *object = *slot;
    if (!is_young(object))
        return;
    if (object->header & FLAG_FORWARDED) {
        *slot = forwarding_address(object);
        return;
    }
    if (object->header & FLAG_PINNED) {
        /* The slot still refers to the nursery, so the next minor collection must find it. */
        *card_of(slot) = 1;
        return;
    }
    size_t size = size_of(object);
    char *destination = survivor_next;
    if (__builtin_expect((size_t)(survivor_end - destination) >= size, 1))
        survivor_next += size;
    else
        destination = take_from_other_gap(size);
    copy_object(destination, object, size);
    record_start(destination, size);
    object->header |= FLAG_FORWARDED | forwarding_bits(destination);
    *slot = (struct ava_object *)destination;
}

static void evacuate_root(struct ava_object **slot) {
    /* Roots are outside the heap, where there are no cards. */
    if (is_young(*slot) && !((*slot)->header & FLAG_PINNED))
        evacuate(slot);
}

/* Visits what old objects refer to, but only in the cards that were written to. The survivors that already
 * are in the gaps come later. */
static void visit_dirty_cards(void) {
    const char *end = gaps[gap_count - 1].scan;
    size_t card_count = old_card_index(end + CARD_SIZE - 1);
    unsigned char *cards = card_of(old_start);
    size_t first_gap = 0; /* The first one that does not end before the card. */
    for (size_t card = 0; card < card_count; card++) {
        uint64_t next_eight;
        if (card + 8 <= card_count) {
            memcpy(&next_eight, cards + card, 8);
            if (next_eight == 0) {
                card += 7;
                continue;
            }
        }
        if (cards[card] == 0)
            continue;
        cards[card] = 0;
        const char *low = old_start + (card << CARD_SHIFT);
        const char *high = low + CARD_SIZE < end ? low + CARD_SIZE : end;
        while (gaps[first_gap].end <= low)
            first_gap++;
        const struct gap *gap = &gaps[first_gap];
        char *position = low >= gap->scan ? gap->scan : (char *)find_start(card);
        while (position < high) {
            if (position == gap->scan) {
                position = gap->end;
                gap++;
                continue;
            }
            struct ava_object *object = (struct ava_object *)position;
            position += size_of(object);
            visit_references(object, low, high, evacuate);
        }
    }
}

static int compare_addresses(const void *left, const void *right) {
    uintptr_t first = (uintptr_t)*(struct ava_object *const *)left;
    uintptr_t second = (uintptr_t)*(struct ava_object *const *)right;
    return (first > second) - (first < second);
}

static void find_pinned(void) {
    pinned_count = 0;
    for (struct ava_handle *handle = handles; handle != NULL; handle = handle->next) {
        struct ava_object *object = handle->object;
        if (!handle->pinned || !is_managed(object) || (object->header & FLAG_PINNED))
            continue;
        object->header |= FLAG_PINNED;
        if (is_young(object)) {
            ensure_capacity(&pinned, &pinned_capacity, pinned_count);
            pinned[pinned_count++] = object;
        }
    }
    if (pinned_count > 1)
        qsort(pinned, pinned_count, sizeof(*pinned), compare_addresses);
}

/* Visits the survivors, which may find more of them. */
static void visit_survivors(void) {
    bool is_done;
    do {
        is_done = true;
        for (size_t index = 0; index < gap_count; index++) {
            char *position = gaps[index].visited;
            while (position < (index == current_gap ? survivor_next : gaps[index].next)) {
                struct ava_object *object = (struct ava_object *)position;
                position += size_of(object);
                visit_object(object, evacuate);
                is_done = false;
            }
            gaps[index].visited = position;
        }
    } while (!is_done);
}

static void collect_nursery(void) {
    for (size_t index = 0; index < gap_count; index++)
        gaps[index].scan = gaps[index].visited = gaps[index].next;
    open_current_gap();
    visit_roots(evacuate_root);
    visit_dirty_cards();
    visit_survivors();
    gaps[current_gap].next = survivor_next;
    if (old_top() > old_untouched)
        old_untouched = old_top();
}

/* Moves on to the next gap between pinned nursery objects. */
static bool advance_nursery(void) {
    if (next_gap > pinned_count)
        return false;
    nursery_next = next_gap == 0 ? nursery : (char *)pinned[next_gap - 1] + size_of(pinned[next_gap - 1]);
    nursery_limit = next_gap == pinned_count ? nursery + nursery_size : (char *)pinned[next_gap];
    next_gap++;
    return true;
}

/* ---- Full collection ---- */

static void mark(struct ava_object **slot) {
    struct ava_object *object = *slot;
    /* Only pinned objects are left in the nursery, and they are roots already. */
    if (!is_old(object) || (object->header & FLAG_MARKED))
        return;
    object->header |= FLAG_MARKED;
    ensure_capacity(&mark_stack, &mark_capacity, mark_count);
    mark_stack[mark_count++] = object;
}

static void mark_all(void) {
    visit_roots(mark);
    while (mark_count != 0)
        visit_object(mark_stack[--mark_count], mark);
}

static void fill_gaps(void) {
    for (size_t index = 0; index + 1 < gap_count; index++) {
        if (space_in(&gaps[index]) != 0)
            write_filler(gaps[index].next, space_in(&gaps[index]));
    }
}

/* Assigns new addresses in address order and merges each run of dead objects into one filler. */
static void plan_moves(void) {
    char *top = old_top();
    char *free_space = old_start;
    char *dead = NULL;
    size_t size;
    for (char *current = old_start; current < top; current += size) {
        struct ava_object *object = (struct ava_object *)current;
        size = size_of(object);
        if (!(object->header & FLAG_MARKED)) {
            if (dead == NULL)
                dead = current;
            continue;
        }
        if (dead != NULL) {
            write_filler(dead, (size_t)(current - dead));
            dead = NULL;
        }
        if (object->header & FLAG_PINNED)
            free_space = current;
        object->header |= forwarding_bits(free_space);
        free_space += size;
    }
    if (dead != NULL)
        write_filler(dead, (size_t)(top - dead));
}

static void redirect(struct ava_object **slot) {
    if (is_old(*slot))
        *slot = forwarding_address(*slot);
}

static void redirect_all(void) {
    visit_roots(redirect);
    char *top = old_top();
    size_t size;
    for (char *current = old_start; current < top; current += size) {
        struct ava_object *object = (struct ava_object *)current;
        size = size_of(object);
        if (object->header & FLAG_MARKED)
            visit_object(object, redirect);
    }
}

static void mark_card_if_young(struct ava_object **slot) {
    if (is_young(*slot))
        *card_of(slot) = 1;
}

static void move_all(void) {
    char *previous_top = old_top();
    memset(card_of(old_start), 0, old_card_index(previous_top + CARD_SIZE - 1));
    gap_count = current_gap = 0;
    char *top = old_start;
    size_t size;
    for (char *current = old_start; current < previous_top; current += size) {
        struct ava_object *object = (struct ava_object *)current;
        size = size_of(object);
        if (!(object->header & FLAG_MARKED))
            continue;
        char *destination = (char *)forwarding_address(object);
        object->header &= TYPE_MASK;
        /* Those in front of a pinned object. */
        if (destination - top >= SMALLEST_GAP) {
            add_gap(top, destination);
        } else if (destination != top) {
            write_filler(top, (size_t)(destination - top));
            record_start(top, (size_t)(destination - top));
        }
        if (destination != current)
            memmove(destination, current, size);
        record_start(destination, size);
        if (pinned_count != 0)
            visit_object((struct ava_object *)destination, mark_card_if_young);
        top = destination + size;
    }
    add_gap(top, old_end);
}

/* Returns memory that the program is unlikely to need again soon. */
static void release_unused(void) {
    size_t live = (size_t)(old_top() - old_start);
    size_t page = (size_t)sysconf(_SC_PAGESIZE);
    size_t keep = (live + live / 2 + MINIMUM_THRESHOLD) & ~(page - 1);
    if (keep >= (size_t)(old_untouched - old_start))
        return;
    char *start = old_start + keep;
    if (madvise(start, (size_t)(old_untouched - start), MADV_DONTNEED) == 0)
        old_untouched = start;
}

static void set_threshold(size_t needed) {
    size_t live = old_used() + needed;
    size_t threshold = live * 2 > MINIMUM_THRESHOLD ? live * 2 : MINIMUM_THRESHOLD;
    size_t capacity = (size_t)(old_end - old_start);
    old_threshold = threshold < capacity ? threshold : capacity;
}

static void collect_old(void) {
    fill_gaps();
    mark_all();
    plan_moves();
    redirect_all();
    move_all();
}

/* ---- Stopping threads ---- */

static double milliseconds(void) {
    struct timespec now;
    clock_gettime(CLOCK_MONOTONIC, &now);
    return (double)now.tv_sec * 1e3 + (double)now.tv_nsec / 1e6;
}

static void record_pause(double pause) {
    if (statistics.pause_count == statistics.pause_capacity) {
        size_t larger = statistics.pause_capacity == 0 ? 1024 : statistics.pause_capacity * 2;
        double *grown = realloc(statistics.pauses, larger * sizeof(double));
        if (grown == NULL)
            return;
        statistics.pauses = grown;
        statistics.pause_capacity = larger;
    }
    statistics.pauses[statistics.pause_count++] = pause;
}

/* The caller holds the lock and no other collection is under way. */
static void collect(bool full) {
    double start = statistics.enabled ? milliseconds() : 0;
    collecting = true;
    __atomic_store_n(&ava_safepoint_requested, 1, __ATOMIC_RELAXED);
    for (struct ava_thread *thread = threads; thread != NULL; thread = thread->next_thread) {
        while (thread != &ava_thread && thread->state == THREAD_RUNNING)
            pthread_cond_wait(&thread_stopped, &lock);
    }

    size_t used_before = old_used();
    find_pinned();
    collect_nursery();
    statistics.promoted += old_used() - used_before;
    if ((size_t)(old_top() - old_start) > statistics.largest_heap)
        statistics.largest_heap = (size_t)(old_top() - old_start);

    full |= old_used() > old_threshold || !has_headroom();
    if (full) {
        char *previous_top = old_top();
        collect_old();
        set_threshold(0);
        if (stress) {
            for (size_t index = 0; index < gap_count; index++) {
                char *end = gaps[index].end < previous_top ? gaps[index].end : previous_top;
                size_t freed = (size_t)(end - gaps[index].next);
                memset(gaps[index].next, 0xDB, freed < POISON_LIMIT ? freed : POISON_LIMIT);
            }
        }
        release_unused();
    }
    for (struct ava_handle *handle = handles; handle != NULL; handle = handle->next) {
        if (is_managed(handle->object))
            handle->object->header &= ~FLAG_PINNED;
    }
    for (struct ava_thread *thread = threads; thread != NULL; thread = thread->next_thread)
        thread->next = thread->limit = NULL;
    char *used_end = nursery_next;
    next_gap = 0;
    while (stress && advance_nursery() && nursery_next < used_end) {
        /* Anything still pointing into the nursery now fails quickly instead of reading old data. */
        char *end = nursery_limit < used_end ? nursery_limit : used_end;
        memset(nursery_next, 0xDB, (size_t)(end - nursery_next));
    }
    next_gap = 0;
    size_t wanted_size = nursery_size_per_thread * (size_t)thread_count;
    if (wanted_size > nursery_size)
        nursery_size = wanted_size < nursery_capacity ? wanted_size : nursery_capacity;
    advance_nursery();

    allocated_before = statistics.allocated;
    statistics.minor_count++;
    statistics.full_count += full;
    if (statistics.enabled)
        record_pause(milliseconds() - start);
    collecting = false;
    __atomic_store_n(&ava_safepoint_requested, stress, __ATOMIC_RELAXED);
    pthread_cond_broadcast(&world_resumed);
    if (!has_headroom())
        out_of_memory();
}

/* Lets another thread's collection run. The caller holds the lock. */
static void wait_for_collection(void) {
    ava_thread.state = THREAD_STOPPED;
    pthread_cond_signal(&thread_stopped);
    while (collecting)
        pthread_cond_wait(&world_resumed, &lock);
    ava_thread.state = THREAD_RUNNING;
}

static void enter_runtime(struct context *context) {
    if (ava_thread.state != THREAD_RUNNING)
        ava_fatal("Ava runtime error: this thread has not entered the runtime\n");
    pthread_mutex_lock(&lock);
    ava_thread.context = context;
}

static void leave_runtime(void) {
    ava_thread.context = NULL;
    pthread_mutex_unlock(&lock);
}

/* What was allocated since the start, except for what this thread has reserved but not used yet. */
int64_t ava_allocated_bytes(void) {
    pthread_mutex_lock(&lock);
    size_t allocated = statistics.allocated;
    pthread_mutex_unlock(&lock);
    return (int64_t)allocated - (ava_thread.limit - ava_thread.next);
}

/* A collection cannot start before this is done, because the thread is still running. */
static void clear_allocated(void) {
    if (ava_thread.dirty_size != 0)
        memset(ava_thread.dirty, 0, ava_thread.dirty_size);
    ava_thread.dirty_size = 0;
}

static bool stress_full(void) {
    return ++stress_count % 4 == 0;
}

/* ---- Allocation ---- */

/* Takes the wanted size if it is there, but accepts any gap that holds the needed size. */
static char *take_from_nursery(size_t needed, size_t wanted, char **limit) {
    while ((size_t)(nursery_limit - nursery_next) < needed) {
        if (!advance_nursery())
            return NULL;
    }
    size_t available = (size_t)(nursery_limit - nursery_next);
    size_t size = wanted < available ? wanted : available;
    char *start = nursery_next;
    *limit = start + size;
    nursery_next += size;
    statistics.allocated += size;
    ava_thread.dirty = start;
    ava_thread.dirty_size = size;
    return start;
}

static char *allocate_young(size_t size) {
    /* Stress mode leaves the buffers empty so that every allocation comes here and collects. */
    char *limit;
    if (stress || size > LOCAL_BUFFER_SIZE / 4)
        return take_from_nursery(size, size, &limit);
    char *buffer = take_from_nursery(size, LOCAL_BUFFER_SIZE, &limit);
    if (buffer == NULL)
        return NULL;
    ava_thread.next = buffer + size;
    ava_thread.limit = limit;
    return buffer;
}

static char *allocate_old(struct gap *gap, size_t size) {
    char *start = gap->next;
    gap->next += size;
    record_start(start, size);
    statistics.allocated += size;
    if (start < old_untouched) {
        size_t dirty = (size_t)(old_untouched - start);
        ava_thread.dirty = start;
        ava_thread.dirty_size = dirty < size ? dirty : size;
    }
    if (start + size > old_untouched)
        old_untouched = start + size;
    return start;
}

/* The caller has entered the runtime and clears the memory after leaving it. Objects too large to copy cheaply start out old. */
static struct ava_object *allocate(size_t size) {
    bool collected = false;
    bool collected_fully = false;
    for (;;) {
        if (collecting) {
            wait_for_collection();
            continue;
        }
        if (stress && !collected) {
            collect(stress_full());
            collected = true;
            continue;
        }
        if (size <= nursery_size / 8) {
            char *young = allocate_young(size);
            if (young != NULL)
                return (struct ava_object *)young;
            /* If pinned objects fill much of the nursery, collecting whenever the rest runs out would
             * take all the time. Allocate old objects instead until there is enough to reclaim. */
            if (!collected && statistics.allocated - allocated_before >= nursery_size / 2) {
                collect(false);
                collected = true;
                continue;
            }
        }
        struct gap *gap = find_gap(size);
        if (gap != NULL) {
            if (old_threshold >= old_used() + size)
                return (struct ava_object *)allocate_old(gap, size);
            if (collected_fully) {
                set_threshold(size);
                return (struct ava_object *)allocate_old(gap, size);
            }
        } else if (collected_fully) {
            out_of_memory();
        }
        collect(true);
        collected = collected_fully = true;
    }
}

__attribute__((used)) void ava_runtime_allocate_object(struct context *context) {
    uint64_t type_index = context->registers[R11];
    enter_runtime(context);
    struct ava_object *object = allocate(ava_types[type_index]->size);
    leave_runtime();
    clear_allocated();
    object->header = type_index;
    context->registers[RAX] = (uint64_t)object;
}

__attribute__((used)) void ava_runtime_allocate_array(struct context *context) {
    uint64_t type_index = context->registers[R11];
    int64_t length = (int64_t)context->registers[RAX];
    if (length < 0 || length > INT32_MAX)
        ava_fatal("Ava panic: invalid array length\n");
    /* Neither factor reaches 2^32, so this cannot overflow in a way that looks small. */
    size_t size = array_size(ava_types[type_index], (size_t)length);
    if (size > (size_t)(old_end - old_start))
        size = SIZE_MAX / 2;

    enter_runtime(context);
    struct ava_object *array = allocate(size);
    leave_runtime();
    clear_allocated();
    array->header = type_index;
    array->length = (int32_t)length;
    context->registers[RAX] = (uint64_t)array;
}

__attribute__((used)) void ava_runtime_safepoint(struct context *context) {
    enter_runtime(context);
    if (collecting)
        wait_for_collection();
    else if (stress)
        collect(stress_full());
    leave_runtime();
}

/* These tell debuggers where the caller's registers are. */
#define PUSH(name) "push " name "\n .cfi_adjust_cfa_offset 8\n .cfi_rel_offset " name ", 0\n"
#define POP(name) "pop " name "\n .cfi_adjust_cfa_offset -8\n .cfi_restore " name "\n"

/* Entry points from compiled code. They preserve every register but rax, xmm14, and xmm15, so the
 * compiler can keep values in any register across them. The pushes build a struct context. */
#define ENTRY_STUB(name, target) \
    ".globl " name "\n" \
    ".type " name ", @function\n" \
    name ":\n" \
    ".cfi_startproc\n" \
    PUSH("rbp") PUSH("r15") PUSH("r14") PUSH("r13") PUSH("r12") \
    PUSH("r11") PUSH("r10") PUSH("r9") PUSH("r8") PUSH("rdi") \
    PUSH("rsi") PUSH("rbx") PUSH("rdx") PUSH("rcx") PUSH("rax") \
    "mov rdi, rsp\n" \
    "sub rsp, 224\n .cfi_adjust_cfa_offset 224\n" \
    "movaps [rsp + 0], xmm0\n movaps [rsp + 16], xmm1\n" \
    "movaps [rsp + 32], xmm2\n movaps [rsp + 48], xmm3\n" \
    "movaps [rsp + 64], xmm4\n movaps [rsp + 80], xmm5\n" \
    "movaps [rsp + 96], xmm6\n movaps [rsp + 112], xmm7\n" \
    "movaps [rsp + 128], xmm8\n movaps [rsp + 144], xmm9\n" \
    "movaps [rsp + 160], xmm10\n movaps [rsp + 176], xmm11\n" \
    "movaps [rsp + 192], xmm12\n movaps [rsp + 208], xmm13\n" \
    "call " target "\n" \
    "movaps xmm0, [rsp + 0]\n movaps xmm1, [rsp + 16]\n" \
    "movaps xmm2, [rsp + 32]\n movaps xmm3, [rsp + 48]\n" \
    "movaps xmm4, [rsp + 64]\n movaps xmm5, [rsp + 80]\n" \
    "movaps xmm6, [rsp + 96]\n movaps xmm7, [rsp + 112]\n" \
    "movaps xmm8, [rsp + 128]\n movaps xmm9, [rsp + 144]\n" \
    "movaps xmm10, [rsp + 160]\n movaps xmm11, [rsp + 176]\n" \
    "movaps xmm12, [rsp + 192]\n movaps xmm13, [rsp + 208]\n" \
    "add rsp, 224\n .cfi_adjust_cfa_offset -224\n" \
    POP("rax") POP("rcx") POP("rdx") POP("rbx") POP("rsi") \
    POP("rdi") POP("r8") POP("r9") POP("r10") POP("r11") \
    POP("r12") POP("r13") POP("r14") POP("r15") POP("rbp") \
    "ret\n" \
    ".cfi_endproc\n" \
    ".size " name ", .-" name "\n"

/* Takes the array from the thread's buffer if it fits, which only needs two registers. The length is in rax and the type
 * index in r11. Neither factor of the size reaches 2^32, and the buffer ends far below 2^63, so nothing overflows. */
#define ALLOCATE_ARRAY \
    ".globl ava_allocate_array\n" \
    ".type ava_allocate_array, @function\n" \
    "ava_allocate_array:\n" \
    ".cfi_startproc\n" \
    PUSH("rcx") PUSH("rdx") \
    "cmp rax, 0x7FFFFFFF\n" \
    "ja 1f\n" /* Also if it is negative. */ \
    "lea rcx, ava_types[rip]\n" \
    "mov rcx, [rcx + r11*8]\n" \
    "mov ecx, [rcx]\n" \
    "imul rcx, rax\n" \
    "add rcx, 16 + 7\n" \
    "and rcx, -8\n" \
    "mov rdx, fs:ava_thread@tpoff\n" \
    "add rcx, rdx\n" \
    "cmp rcx, fs:ava_thread@tpoff + 8\n" \
    "ja 1f\n" \
    "mov fs:ava_thread@tpoff, rcx\n" \
    "mov [rdx], r11\n" \
    "mov [rdx + 12], eax\n" \
    "mov rax, rdx\n" \
    ".cfi_remember_state\n" \
    POP("rdx") POP("rcx") \
    "ret\n" \
    "1:\n" \
    ".cfi_restore_state\n" \
    POP("rdx") POP("rcx") \
    "jmp ava_allocate_array_slowly\n" \
    ".cfi_endproc\n" \
    ".size ava_allocate_array, .-ava_allocate_array\n"

__asm__(
    ".pushsection .text\n"
    ".intel_syntax noprefix\n"
    ENTRY_STUB("ava_allocate_object", "ava_runtime_allocate_object")
    ENTRY_STUB("ava_allocate_array_slowly", "ava_runtime_allocate_array")
    ALLOCATE_ARRAY
    ENTRY_STUB("ava_safepoint", "ava_runtime_safepoint")
    ".att_syntax prefix\n"
    ".popsection\n");

/* ---- Startup ---- */

static int compare_pauses(const void *left, const void *right) {
    double first = *(const double *)left;
    double second = *(const double *)right;
    return (first > second) - (first < second);
}

/* The most memory that the program ever had, in MiB. getrusage could give that of the program that started it. */
static double read_peak_memory(void) {
    char line[256];
    size_t kibibytes = 0;
    FILE *status = fopen("/proc/self/status", "r");
    if (status == NULL)
        return 0;
    while (fgets(line, sizeof line, status) != NULL && sscanf(line, "VmHWM: %zu", &kibibytes) != 1) {
    }
    fclose(status);
    return (double)kibibytes / 1024;
}

static void print_statistics(void) {
    size_t count = statistics.pause_count;
    double total = 0;
    qsort(statistics.pauses, count, sizeof(double), compare_pauses);
    for (size_t index = 0; index < count; index++)
        total += statistics.pauses[index];
    fprintf(stderr,
        "gc: %zu collections (%zu full), %.1f MiB allocated, %.1f MiB promoted, %.1f MiB largest old generation\n",
        statistics.minor_count, statistics.full_count, (double)statistics.allocated / MIB,
        (double)statistics.promoted / MIB, (double)statistics.largest_heap / MIB);
    if (count != 0) {
        fprintf(stderr, "gc: pauses %.2f ms total, %.3f median, %.3f p99, %.3f longest\n",
            total, statistics.pauses[count / 2], statistics.pauses[count * 99 / 100], statistics.pauses[count - 1]);
    }
    fprintf(stderr, "gc: %.1f MiB most memory of the program\n", read_peak_memory());
}

static size_t size_setting(const char *name, size_t fallback) {
    const char *text = getenv(name);
    if (text == NULL)
        return fallback;
    char *end;
    unsigned long long value = strtoull(text, &end, 10);
    if (end == text || *end != '\0' || value == 0 || value > SIZE_MAX / MIB) {
        fprintf(stderr, "Ava runtime error: %s must be a number of MiB\n", name);
        exit(2);
    }
    return (size_t)value * MIB;
}

static char *reserve(size_t size) {
    char *memory = mmap(NULL, size, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANONYMOUS | MAP_NORESERVE, -1, 0);
    if (memory == MAP_FAILED)
        return NULL;
    /* Writing out a core dump would otherwise walk all of this address space, which takes close to
       a minute. It is only an optimization, so failure does not matter. */
    madvise(memory, size, MADV_DONTDUMP);
    return memory;
}

/* If a program starts without a standard descriptor, the next file it opens would get that number, and what is meant
 * for the console would end up in the file. */
static void open_standard_descriptors(void) {
    for (int descriptor = 0; descriptor <= 2; descriptor++)
        if (fcntl(descriptor, F_GETFD) < 0)
            (void)!open("/dev/null", O_RDWR); /* This takes the lowest free number. */
}

static void initialize(void) {
    open_standard_descriptors();
    size_t physical = (size_t)sysconf(_SC_PHYS_PAGES) * (size_t)sysconf(_SC_PAGESIZE);
    size_t limit = size_setting("AVA_GC_HEAP_LIMIT", physical / MIB * MIB);
    size_t nursery_setting = size_setting("AVA_GC_NURSERY", 0);
    if (nursery_setting != 0)
        nursery_size = nursery_capacity = nursery_setting;
    else
        nursery_capacity = nursery_size * NURSERY_THREADS;
    nursery_size_per_thread = nursery_size;
    const char *stress_setting = getenv("AVA_GC_STRESS");
    stress = stress_setting != NULL && strcmp(stress_setting, "0") != 0;
    const char *statistics_setting = getenv("AVA_GC_STATS");
    statistics.enabled = statistics_setting != NULL && strcmp(statistics_setting, "0") != 0;

    /* Address space may be restricted, in which case a smaller heap is better than none. */
    size_t size = nursery_capacity + limit + nursery_capacity; /* The last part is headroom for survivors. */
    while ((nursery = reserve(size)) == NULL) {
        size = size / 2 / MIB * MIB;
        if (size < nursery_capacity * 3) {
            /* Rather have a small nursery than none. */
            nursery_capacity = nursery_size;
            if (size < nursery_size * 3)
                out_of_memory();
        }
    }
    old_start = old_untouched = nursery + nursery_capacity;
    old_end = nursery + size;
    unsigned char *cards = (unsigned char *)reserve((size >> CARD_SHIFT) + 1);
    starts = (unsigned char *)reserve((size >> CARD_SHIFT) + 1);
    if (cards == NULL || starts == NULL)
        out_of_memory();
    ava_cards = (unsigned char *)((uintptr_t)cards - ((uintptr_t)nursery >> CARD_SHIFT));
    add_gap(old_start, old_end);
    if (!has_headroom())
        out_of_memory();
    set_threshold(0);
    advance_nursery();
    ava_safepoint_requested = stress;
    if (statistics.enabled)
        atexit(print_statistics);
}

/* ---- For C code ---- */

void ava_thread_register(void) {
    static pthread_once_t once = PTHREAD_ONCE_INIT;
    pthread_once(&once, initialize);
    if (ava_thread.state != THREAD_UNREGISTERED)
        ava_fatal("Ava runtime error: this thread is already registered\n");
    pthread_mutex_lock(&lock);
    ava_thread.state = THREAD_OUTSIDE;
    ava_thread.previous_thread = NULL;
    ava_thread.next_thread = threads;
    if (threads != NULL)
        threads->previous_thread = &ava_thread;
    threads = &ava_thread;
    __atomic_fetch_add(&thread_count, 1, __ATOMIC_RELAXED);
    pthread_mutex_unlock(&lock);
}

void ava_thread_unregister(void) {
    if (ava_thread.state != THREAD_OUTSIDE)
        ava_fatal("Ava runtime error: this thread is not registered or has not left the runtime\n");
    if (ava_thread.foreign_calls != NULL)
        ava_fatal("Ava runtime error: this thread cannot unregister while Ava code waits for it to return\n");
    pthread_mutex_lock(&lock);
    /* A collection may be walking the thread list while it waits for threads to stop. */
    while (collecting)
        pthread_cond_wait(&world_resumed, &lock);
    if (ava_thread.previous_thread != NULL)
        ava_thread.previous_thread->next_thread = ava_thread.next_thread;
    else
        threads = ava_thread.next_thread;
    if (ava_thread.next_thread != NULL)
        ava_thread.next_thread->previous_thread = ava_thread.previous_thread;
    __atomic_fetch_sub(&thread_count, 1, __ATOMIC_RELAXED);
    ava_thread.state = THREAD_UNREGISTERED;
    ava_thread.next = ava_thread.limit = NULL;
    pthread_mutex_unlock(&lock);
}

int32_t ava_registered_threads(void) {
    return __atomic_load_n(&thread_count, __ATOMIC_RELAXED);
}

struct ava_object *ava_task_group(void) {
    return ava_thread.task_group;
}

void ava_set_task_group(struct ava_object *group) {
    ava_thread.task_group = group;
}

/* Identifies the thread as long as it runs. */
int64_t ava_thread_id(void) {
    return (int64_t)(intptr_t)&ava_thread;
}

void ava_thread_enter(void) {
    if (ava_thread.state != THREAD_OUTSIDE)
        ava_fatal("Ava runtime error: this thread is not registered or has already entered\n");
    pthread_mutex_lock(&lock);
    while (collecting)
        pthread_cond_wait(&world_resumed, &lock);
    ava_thread.state = THREAD_RUNNING;
    pthread_mutex_unlock(&lock);
}

void ava_thread_leave(void) {
    if (ava_thread.state != THREAD_RUNNING)
        ava_fatal("Ava runtime error: this thread has not entered the runtime\n");
    pthread_mutex_lock(&lock);
    ava_thread.state = THREAD_OUTSIDE;
    pthread_cond_signal(&thread_stopped);
    pthread_mutex_unlock(&lock);
}

/* ---- For compiled code that calls C or is called by it ---- */

/* The thread left before the call. The program may want the error code that the C function set. */
void ava_blocking_call_end(void) {
    int error = errno;
    ava_thread_enter();
    errno = error;
}

/* Returns whether the thread must leave again. It has already entered if C code was itself called by Ava
 * code, unless that call is marked as blocking. */
bool ava_callback_enter(void) {
    if (ava_thread.state == THREAD_UNREGISTERED)
        ava_fatal("Ava runtime error: C code called Ava code on a thread that is not registered\n");
    if (ava_thread.state == THREAD_RUNNING)
        return false;
    ava_thread_enter();
    return true;
}

void ava_callback_leave(bool has_entered) {
    if (has_entered)
        ava_thread_leave();
}

struct ava_handle *ava_handle_create(struct ava_object *object, bool pin) {
    struct ava_handle *handle = malloc(sizeof(*handle));
    if (handle == NULL)
        out_of_memory();
    pthread_mutex_lock(&lock);
    *handle = (struct ava_handle){.object = object, .pinned = pin, .next = handles};
    if (handles != NULL)
        handles->previous = handle;
    handles = handle;
    pthread_mutex_unlock(&lock);
    return handle;
}

struct ava_object *ava_handle_get(const struct ava_handle *handle) {
    return handle->object;
}

void ava_handle_free(struct ava_handle *handle) {
    if (handle == NULL)
        return;
    pthread_mutex_lock(&lock);
    if (handle->previous != NULL)
        handle->previous->next = handle->next;
    else
        handles = handle->next;
    if (handle->next != NULL)
        handle->next->previous = handle->previous;
    pthread_mutex_unlock(&lock);
    free(handle);
}

void *ava_object_contents(struct ava_object *object) {
    return object == NULL ? NULL : object->contents;
}
