# Proposal: V1 stabilization (step 13)

All recommendations were approved on 2026-12-31 and are recorded in `DESIGN.md` as D263–D266.

## Order of work

1. **Fuzzing the compiler.** Random changes of correct programs must give a program or an error, never a crash or a hang.
2. **Conformance suite.** What `LANGUAGE.md` promises, as programs that must be accepted or rejected.
3. **Stress tests** of the runtime and the garbage collector, for longer than the normal tests.
4. **Reproducible builds** and verification of packages.
5. **Debugging**, with names and types of variables in DWARF.
6. **Budgets** for speed, size, and pauses, checked against measurements.
7. **Documentation, cleanup, and the first release.**

## Questions for you

### 1. How deeply can code be nested?

**Recommended:** 500 levels, which is what part 1 does now. Without a limit, 20,000 parentheses ended the compiler with a stack overflow. Each operator in `a + b + c` is a level, so generated code with very long sums has to be split.

**Alternative:** A higher limit, for which the compiler would need a thread with a larger stack.

### 2. How large can a value be?

Tuples and structs are values, so putting one twice into another doubles its size. After 25 such steps, the compiler runs out of memory.

**Recommended:** An error for tuples and structs with more than 1,000 fields, counting those inside of other values.

**Alternative:** A limit in bytes, which is harder to explain but treats arrays of numbers in structs alike, should they come.

### 3. Where does the conformance suite go?

**Recommended:** The folder `tests/conformance`, with one folder for each chapter of `LANGUAGE.md`. Each test is an `.ava` file whose first line says what must happen, such as `// error: might not be assigned`. Other compilers could use it too, and it needs no C#.

**Alternative:** Tests in C# as now, which are shorter but tied to this compiler.
