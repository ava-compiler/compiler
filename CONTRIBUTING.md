# Working on Ava

## Build and test

This needs the .NET 10 SDK and `gcc`. The tests of debugging need `gdb`, and are skipped without it. The development container has everything.

```sh
dotnet build Ava.sln
dotnet run --project tests/Compiler.Tests
```

Text after the last command chooses tests by their names. `1/3`, `2/3`, and `3/3` run a third of them each, for running them at the same time. Building creates the command `ava`. To call it by its name in this terminal:

```sh
export PATH="$PWD/src/Compiler.Cli/bin/Debug/net10.0:$PATH"
```

`DESIGN.md` records all decisions, and `proposals/` the questions and alternatives behind the later ones. `LANGUAGE.md` describes what works today, and the tests run its examples. `tests/conformance` has a program for each promise in it.

## How it works

The compiler is written in C# and has these stages: parser, types and names (HIR), instances of generic code and the optimizer (MIR, in SSA form), machine instructions, and registers. It writes x86-64 assembly for `as`. `cc` links the result with the C runtime in `runtime/`, which is compiled when the solution is built. The library in `library/` is written in Ava, and is compiled together with each program.

### Generics

Only the instantiations that a program uses are compiled. Each value-type argument gets code of its own. Reference types share one copy, which receives a hidden pointer, in `r10`, to a dictionary with whatever depends on the actual types: type indexes, dispatch tables, static fields, and the dictionaries of the functions it calls. If the program uses a function with only one set of reference types, there is nothing to share, so its code is made for these types and needs no dictionary.

An interface, virtual, or function-value call loads the target from a table indexed by the object's type. When a type parameter turns out to be a struct, the call is direct and nothing is boxed.

### Garbage collection

Objects and arrays are managed by a precise, generational, compacting, stop-the-world collector (`runtime/gc.c`). New objects go in a nursery. Minor collections copy its survivors to the old generation, and full collections also slide the live old objects together.

C code that hosts Ava code uses `runtime/ava_runtime.h` to register threads and to hold objects through handles, which can also pin them.

## Benchmarks

```sh
dotnet build -c Release Ava.sln
benchmarks/run.sh
```

`benchmarks/check.sh` fails if the benchmarks or the compiler need more time, memory, or space than they may, or if collections pause programs for too long. Run it before a release, and after changes to the optimizer or the collector. The limits are in `benchmarks/compiler/Budgets.cs`, and those for times are for an Intel Core Ultra 5 125H.

## Releases

1. Set the version in `src/Compiler.Core/AvaCompiler.cs`, and describe the changes in `CHANGELOG.md`.
2. Run `./release.sh`. It makes the package in the folder `release`, and runs all tests and the budgets with it.
3. Merge to `main`, tag the commit, as in `v0.1.0`, and publish the package and its `.sha256` file.
