# Ava compiler

This repository contains the first native vertical slice described in `DESIGN.md`.

## Build and test

```sh
dotnet build Ava.sln
dotnet run --project tests/Compiler.Tests
```

## Compile a program

```sh
dotnet run --project src/Compiler.Cli -- build examples/Return42.ava -o Return42
./Return42
echo $?
```

The CLI emits Intel-syntax x86-64 assembly, assembles it with GNU `as`, and links it with `cc` and the C runtime, which is compiled when the solution is built.

## Garbage collection

Objects and arrays are managed by a precise, generational, compacting, stop-the-world collector (`runtime/gc.c`). New objects go in a nursery. Minor collections copy its survivors to the old generation, and full collections also slide the live old objects together.

Environment variables of the compiled program control it:

| Variable | Meaning |
|---|---|
| `AVA_GC_HEAP_LIMIT` | Largest old generation, in MiB. The default is the machine's memory. |
| `AVA_GC_NURSERY` | Nursery size, in MiB. The default is 8. |
| `AVA_GC_STATS=1` | Prints collection counts and pause times at exit. |
| `AVA_GC_STRESS=1` | Collects at every opportunity, to find bugs in the compiler or in C code. |

C code that hosts Ava code uses `runtime/ava_runtime.h` to register threads and to hold objects through handles, which can also pin them. To run the benchmarks:

```sh
dotnet build -c Release Ava.sln
benchmarks/run.sh
```

## Current slice

- Any number of top-level classes and structs, in any order. Members are private unless marked `public` or `internal`.
- Classes with fields, field initializers, instance methods, and static functions, called across types as `Type.F()`.
- Constructors: overloads, primary constructors, and `: this(...)` chaining, on classes and structs.
- `readonly` fields, assignable only during construction.
- Constructors must assign every field that has no zero value, and cannot use `this` before then.
- Non-nullable references by default. `T?` allows null for class and array types, and must be checked before use. Checks narrow locals and `readonly` fields through `if`, `while`, `&&`, `||`, `!`, and early exits.
- A unique `static int Main()` or `static void Main()` entry point.
- `sbyte`, `byte`, `short`, `ushort`, `int`, `uint`, `long`, `ulong`, and `bool` parameters and locals, including `var`, assignment, and definite-assignment checks.
- Case-insensitive `U`, `L`, `UL`, and `LU` literal suffixes, implicit widening, representable `int` literal conversion, and checked casts between every numeric type.
- Numeric promotion, signed/unsigned comparisons and division, and signed/unsigned overflow trapping.
- Value and bare returns, including implicit return at the end of void functions.
- Blocks, `if`/`else`, `while`, `break`, `continue`, and multiple returns.
- Integer arithmetic, boolean negation, and short-circuit `&&`/`||`.
- Direct static calls using System V register and stack argument passing, with aligned outgoing stack areas.
- Integer division by zero returns `0`; remainder by zero panics.
- Checked arithmetic overflow and `MIN / -1` traps.
- Built-in `panic()` expressions with bottom-typed `Never`, immediate abort, and unreachable-code lowering.
- Divergence-aware flow analysis that preserves short-circuit evaluation.
- Typed HIR and basic-block SSA MIR with φ-nodes before x86-64 assembly emission.
- Structs with C layout, private-by-default fields, field-by-field initialization, and `new S()` zero values.
- Tuples with `.Item1` access, implicit element widening, and destructuring declarations and assignments, including `_` discards.
- Arrays: `new T[n]`, `new T[n](value)` to copy one value into every element, and `new T[] { ... }`. A length alone requires an element type with a zero value.
- `Slice<T>` views made with `a[start..end]`, where either bound may be omitted.
- Bounds checks on every element access and slice.
- Field-wise `==`, `!=`, and `GetHashCode()` for structs and tuples; arrays compare and hash by identity; slices have neither.
- System V passing and returning of structs, tuples, and slices.
- Explicit x86-64 machine IR between MIR and assembly, with φ-nodes lowered to parallel moves.
- Linear-scan register allocation over 11 registers, with callee-saved registers for values live across calls.
- Stack maps of the live references at every call, allocation, and loop safepoint, and a card-marking write barrier.
- Statement-level DWARF line tables that map native code back to the `.ava` source.

Handles and pinning are available only to C code until `unsafe` exists. Struct instance methods, static fields, inheritance, DWARF variable and type information, generics, and concurrency are intentionally left for subsequent slices.
