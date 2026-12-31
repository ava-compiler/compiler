# Proposal: Debugging (step 13, part 5)

All recommendations were approved on 2026-12-31 and are recorded in `DESIGN.md` as D267–D269.

## What works today

Debuggers know which line each instruction comes from, also in functions that were put in place of calls. Three things are missing:

- **Variables.** Debuggers know neither their names, nor their types, nor where they are.
- **Names of functions.** `Program.Main` is shown as `Ava_Program_Main`.
- **Unwinding.** Nothing says how to get from a function to its caller. Debuggers guess, which fails at the start of functions and in short ones without a stack frame.

## What needs no decision

Names of functions as in the source, and unwinding information (CFI). Both go into every program, and neither changes its code.

## Questions for you

### 1. How do variables stay visible?

The compiler always optimizes. A variable may then be in different registers at different times, share one with others, or be gone.

**Recommended:** An option `--debug` for `ava build` and `ava run`. It turns the optimizer off, inlining included, and gives each variable a place in the stack frame that it keeps while it is in scope. Every variable can be seen at every line. The program is slower, but does the same.

**Alternative:** Describe variables in optimized programs. That needs no option, but each of some 20 optimizations must then keep track of variables, and debuggers would still often show `<optimized out>`. It could follow after v1.

### 2. How do strings and collections look?

DWARF can describe classes, structs, tuples, arrays, enums, and unions, so that a debugger shows their fields. A string would be a length and bytes, and a `Dictionary` its inner arrays.

**Recommended:** A small script for GDB that comes with Ava and shows strings, arrays, slices, `List`, `Dictionary`, and `Option` as one would write them. `ava build --debug` prints how to load it.

**Alternative:** Only what DWARF can say.

### 3. How is this tested?

`readelf` can check the form of the information, but only a debugger shows that the values are right. Neither GDB nor LLDB is installed in the development container.

**Recommended:** Add `gdb` to the container. Tests that stop programs at lines and compare variables use it, and report that they were skipped where it is missing.

**Alternative:** A small reader of DWARF in the tests. It needs no GDB, but could share the compiler's mistakes.
