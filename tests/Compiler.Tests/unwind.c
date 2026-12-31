/* Checks what the program says about its stack, one instruction at a time. While the program runs, this notes for every call
 * where it returns to and which registers the caller expects to get back. After each instruction, the unwinder of the C
 * library must find the same for all calls that have not returned, with nothing but the information in the program.
 *
 * AVA_UNWIND_MOVES says that the collector may move objects, so that saved registers can change. */
#define _GNU_SOURCE
#include <signal.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <ucontext.h>
#include <unistd.h>
#include <unwind.h>

enum { SAVED = 6, MOST_CALLS = 10000, SINGLE_STEP = 0x100 };

/* rbx, rbp, and r12 to r15, by their numbers in DWARF and in the context of a signal. */
static const int dwarf_numbers[SAVED] = {3, 6, 12, 13, 14, 15};
static const int context_numbers[SAVED] = {REG_RBX, REG_RBP, REG_R12, REG_R13, REG_R14, REG_R15};

struct call {
    uint64_t slot; /* Where the return address is. */
    uint64_t return_address;
    uint64_t saved[SAVED];
};

extern const char ava_code_start[], ava_code_end[], ava_allocate_object[], ava_safepoint[];
void ava_panic_overflow(void);

static struct call calls[MOST_CALLS];
static int depth;
static uint64_t last_rsp, last_rip, last_saved[SAVED];
static volatile sig_atomic_t running;
static int moves;
static long compiled_checks, stub_checks, deepest;

struct walk {
    uint64_t rip, rsp;
    int is_found; /* Whether the walk has come to the interrupted function. What is before it handles the signal. */
    int remaining; /* The calls that are still to be compared, innermost first. */
    const char *problem;
};

static _Noreturn void finish(int code) {
    fflush(stdout);
    _exit(code);
}

static _Unwind_Reason_Code visit(struct _Unwind_Context *context, void *argument) {
    struct walk *walk = argument;
    uint64_t rip = _Unwind_GetIP(context);
    uint64_t rsp = _Unwind_GetCFA(context);
    if (!walk->is_found) {
        walk->is_found = rip == walk->rip && rsp == walk->rsp;
        return _URC_NO_REASON;
    }
    const struct call *call = &calls[walk->remaining - 1];
    if (rip != call->return_address)
        walk->problem = "return address";
    else if (rsp != call->slot + 8)
        walk->problem = "stack pointer";
    for (int index = 0; index < SAVED && walk->problem == NULL; index++) {
        if ((!moves || dwarf_numbers[index] == 6) && (uint64_t)_Unwind_GetGR(context, dwarf_numbers[index]) != call->saved[index])
            walk->problem = "saved register";
    }
    return walk->problem != NULL || --walk->remaining == 0 ? _URC_END_OF_STACK : _URC_NO_REASON;
}

static void check(uint64_t rip, uint64_t rsp) {
    if (depth == 0)
        return;
    struct walk walk = {rip, rsp, 0, depth, NULL};
    _Unwind_Backtrace(visit, &walk);
    if (walk.problem == NULL && walk.remaining != 0)
        walk.problem = "end";
    if (walk.problem != NULL) {
        fprintf(stderr, "wrong %s of call %d of %d at %#lx\n", walk.problem, walk.remaining, depth, (unsigned long)rip);
        finish(99);
    }
}

static int is_in(uint64_t rip, const char *start, const char *end) {
    return rip >= (uint64_t)start && rip < (uint64_t)end;
}

static void report(void) {
    printf("%ld %ld %ld\n", compiled_checks, stub_checks, deepest);
}

static void step(int signal, siginfo_t *info, void *argument) {
    (void)signal, (void)info;
    greg_t *registers = ((ucontext_t *)argument)->uc_mcontext.gregs;
    if (!running) {
        registers[REG_EFL] &= ~SINGLE_STEP;
        return;
    }
    registers[REG_EFL] |= SINGLE_STEP;
    uint64_t rip = registers[REG_RIP], rsp = registers[REG_RSP];

    while (depth > 0 && rsp > calls[depth - 1].slot)
        depth--;
    /* A call pushes the address of the instruction after it, which is at most 8 bytes long. */
    uint64_t pushed = rsp == last_rsp - 8 ? *(uint64_t *)rsp : 0;
    if (pushed > last_rip && pushed <= last_rip + 8 && rip != pushed) {
        if (depth == MOST_CALLS)
            finish(98);
        struct call *call = &calls[depth++];
        call->slot = rsp;
        call->return_address = pushed;
        memcpy(call->saved, last_saved, sizeof last_saved);
        if (depth > deepest)
            deepest = depth;
    }
    last_rip = rip;
    last_rsp = rsp;
    for (int index = 0; index < SAVED; index++)
        last_saved[index] = registers[context_numbers[index]];

    if (is_in(rip, ava_code_start, ava_code_end)) {
        compiled_checks++;
        check(rip, rsp);
    } else if (is_in(rip, ava_allocate_object, ava_safepoint)) {
        stub_checks++;
        check(rip, rsp);
    } else if (rip == (uint64_t)ava_panic_overflow) {
        /* The program ends here. This is the frame that only a panic makes. */
        check(rip, rsp);
        report();
        finish(0);
    }
}

void start_checks(void) {
    moves = getenv("AVA_UNWIND_MOVES") != NULL;
    struct sigaction action = {.sa_sigaction = step, .sa_flags = SA_SIGINFO};
    sigaction(SIGTRAP, &action, NULL);
    running = 1;
    raise(SIGTRAP);
}
