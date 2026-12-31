# Ava compiler

This repository contains the first native vertical slice described in `DESIGN.md`. `LANGUAGE.md` documents the language as it works today.

## Build and test

```sh
dotnet build Ava.sln
dotnet run --project tests/Compiler.Tests
```

## The `ava` command

Building the solution creates the command `ava`. To call it by its name in this terminal:

```sh
export PATH="$PWD/src/Compiler.Cli/bin/Debug/net10.0:$PATH"
```

Create a project, run it, and run its tests:

```sh
ava new game
cd game
ava run
ava test
```

| Command | What it does |
|---|---|
| `ava new <name>` | Creates a project in a new folder. `--library` makes it a library. |
| `ava build` | Builds the program in `build`, or checks a library for errors |
| `ava run` | Builds the program and runs it. Arguments for the program come after `--`. |
| `ava test [<text>]` | Runs the functions with `[Test]`, or those with this text in their names |
| `ava bench [<text>]` | Measures the functions with `[Bench]`. `--save` keeps the program to compare later ones with. |
| `ava add <address>` | Installs a package from a Git repository and adds it to the project. `ava remove` removes it. |
| `ava restore` | Downloads the project's packages. `--update` chooses their newest versions. |
| `ava clean` | Deletes what was built |
| `ava version` | Prints the version |

`ava help` lists the options. [Projects](LANGUAGE.md#projects) in `LANGUAGE.md` describes the project file, `ava.jsonc`, [Tests](LANGUAGE.md#tests) describes tests, and [Packages](LANGUAGE.md#packages) describes packages, which need `git`.

Single files need no project. In the folder of this repository:

```sh
ava build examples/Return42.ava -o Return42
./Return42
echo $?
```

The command emits Intel-syntax x86-64 assembly, assembles it with GNU `as`, and links it with `cc` and the C runtime, which is compiled when the solution is built. `ava test` uses `addr2line`, which comes with `as`, to show where a test failed.

`examples/` holds more programs. Each exits with 42, except `ControlFlow.ava`, which exits with 55. `Generics.ava` shows interfaces, generics, `Option`, and `Result`; `Shapes.ava` shows inheritance, properties, `switch`, and lambdas.

## Generics

```csharp
class Program
{
    static Option<T> Find<T>(T[] items, T wanted) where T : IEquatable
    {
        var i = 0;
        while (i < items.Length)
        {
            if (items[i] == wanted) { return Some(items[i]); }
            i = i + 1;
        }
        return None;
    }

    static int Main()
    {
        if (Find(new int[] { 7, 42 }, 42) is Some(var found)) { return found; }
        return 1;
    }
}
```

Only the instantiations that a program uses are compiled. Each value-type argument gets code of its own. Reference types share one copy, which receives a hidden pointer, in `r10`, to a dictionary with whatever depends on the actual types: type indexes, dispatch tables, static fields, and the dictionaries of the functions it calls. If the program uses a function with only one set of reference types, there is nothing to share, so its code is made for these types and needs no dictionary.

An interface, virtual, or function-value call loads the target from a table indexed by the object's type. When a type parameter turns out to be a struct, the call is direct and nothing is boxed.

## Garbage collection

Objects and arrays are managed by a precise, generational, compacting, stop-the-world collector (`runtime/gc.c`). New objects go in a nursery. Minor collections copy its survivors to the old generation, and full collections also slide the live old objects together.

Environment variables of the compiled program control it. `AVA_THREADS` sets the number of threads that run tasks, which is otherwise the number of processor cores.

| Variable | Meaning |
|---|---|
| `AVA_GC_HEAP_LIMIT` | Largest old generation, in MiB. The default is the machine's memory. |
| `AVA_GC_NURSERY` | Nursery size, in MiB. The default is 8 for each thread, up to 64. |
| `AVA_GC_STATS=1` | Prints collection counts, pause times, and the most memory used at exit. |
| `AVA_GC_STRESS=1` | Collects at every opportunity, to find bugs in the compiler or in C code. |

C code that hosts Ava code uses `runtime/ava_runtime.h` to register threads and to hold objects through handles, which can also pin them. To run the benchmarks:

```sh
dotnet build -c Release Ava.sln
benchmarks/run.sh
```

`benchmarks/check.sh` fails if the benchmarks or the compiler need more time, memory, or space than they may, or if collections pause programs for too long. Run it before a release, and after changes to the optimizer or the collector. The limits are in `benchmarks/compiler/Budgets.cs`, and those for times are for an Intel Core Ultra 5 125H.

## Current slice

- Programs of several files, with namespaces and `using`.
- Projects with an `ava.jsonc`, and tests with `[Test]` and `Ava.Testing`.
- Packages from Git repositories, with versions, a lock file, and `replace`. Installing one runs no code.
- Any number of top-level classes and structs, in any order. Members are private unless marked `public` or `internal`. The library in `library/` is written in Ava as ordinary packages.
- Classes and structs with fields, field initializers, instance methods, and static functions, called across types as `Type.F()`. A struct's methods receive a copy of it and cannot change it.
- Constructors: overloads, primary constructors, and `: this(...)` chaining, on classes and structs.
- `readonly` fields, assignable only during construction.
- `readonly class`, `readonly struct`, and `readonly interface`, whose values are verified to be deeply immutable.
- `Sendable<(A) -> R>` function types, whose captured variables are verified to be sendable and never to change.
- Constructors must assign every field that has no zero value, and cannot use `this` before then.
- Non-nullable references by default. `T?` allows null for any reference type, and must be checked before use. Checks narrow locals and `readonly` fields through `if`, `while`, `&&`, `||`, `!`, and early exits.
- A unique static `Main()` that returns `int`, `void`, or `Result<(), E>`, or a task with one of these results. An error is printed to stderr as `Error: ` and its message, with exit code 1. `E` must implement `IError`, a built-in readonly interface with the method `string Message()`.
- `sbyte`, `byte`, `short`, `ushort`, `int`, `uint`, `long`, `ulong`, `float`, `double`, `char`, and `bool` parameters and locals, including `var`, assignment, and definite-assignment checks.
- Hexadecimal and binary literals, `_` between digits, case-insensitive `U`, `L`, `UL`, and `LU` literal suffixes, implicit widening, representable `int` literal conversion, and checked casts between every numeric type.
- Numeric promotion, signed/unsigned comparisons and division, and signed/unsigned overflow trapping.
- Value and bare returns, including implicit return at the end of void functions.
- Blocks, `if`/`else if`/`else`, `while`, `for`, `foreach`, `break`, `continue`, and multiple returns. `foreach` goes through arrays, slices, strings, and types with `GetEnumerator()`.
- Integer arithmetic, boolean negation, and short-circuit `&&`/`||`.
- `&`, `|`, `^`, `~`, `<<`, and `>>`, with a panic for shifts by a negative count, or by all bits or more.
- Compound assignment such as `+=`, and `++` and `--` as statements. Each part of the target is evaluated once.
- IEEE 754 floating-point arithmetic in `float` and `double`, with checked casts to integers.
- `char`, which is a whole Unicode character of 32 bits.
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
- Field-wise `==`, `!=`, and `GetHashCode()` for structs and tuples; strings compare and hash by value; classes, arrays, and interfaces by identity; slices have neither.
- Interfaces, which can be generic and inherit others. Implementing methods must be `public`. Classes convert implicitly; a struct needs a cast, such as `(IShape)rectangle`, which copies it into a new object.
- Class inheritance with `virtual`, `abstract`, `override`, `sealed`, `protected`, `base.F()`, and `: base(...)`. A derived class cannot reuse an inherited name except to override it.
- Properties: automatic (`{ get; private set; } = 1`), with accessor bodies, computed (`int X => e;`), static, virtual, and in interfaces. Structs cannot have setters. Null checks do not narrow properties.
- Expression-bodied methods, constructors, and accessors.
- Function types such as `(int, int) -> bool` and lambdas such as `(x, y) => x < y`. The context must give a lambda its type. Captured variables are shared, and each run of a declaration makes a new variable.
- `new T[n](i => e)` calls the lambda with each index.
- Generic classes, structs, interfaces, and functions. Type arguments of functions are inferred from the arguments or written out, as in `F<int>(x)`.
- Constraints: `where T : IShape, IEquatable, ISendable`. `IEquatable` allows `==` and `GetHashCode()`. `ISendable` accepts numbers, `bool`, strings, `()`, `readonly` classes and interfaces, `Sendable<...>` functions, and tuples, structs, `Option`, and `Result` made of them.
- Collections in `Ava.Collections`: `List`, `Dictionary`, `HashSet`, `Queue`, and `Stack`.
- Unions, as in `union Shape { Circle(int radius), Point }`, whose cases `switch` checks for completeness.
- Indexers, and extension methods, properties, and indexers, as in `static int Twice(this int x) => x * 2;`.
- `Option<T>` with `Some(x)` and `None`, and `Result<T, E>` with `Ok(x)` and `Err(e)`. `value?` unwraps either, or returns the `None` or `Err` from the function, which must return the same kind with the same error type.
- `is` tests: `x is Square`, `x is Square s`, `x is Some(var y)`, and nested forms such as `x is Some((var a, int b))`. Variables are assigned where the test is known to have succeeded.
- Constant, `null`, `not null`, and relational patterns, and member patterns such as `{ Side: > 2 }`, which can follow a type.
- `switch` expressions with `when` guards. They must cover every value, and unreachable cases are errors.
- `static readonly` fields of sendable types, separate for each instantiation of a generic type. They are initialized before `Main`, in dependency order. Cycles are compile errors.
- Immutable UTF-8 strings with equality, hashing, `Length` and indexes in bytes, slices, `+`, and `foreach` over their characters. Numbers, `bool`, and `char` have `ToString()`.
- Searching, splitting, and replacing text, reading numbers from it, `TextBuilder`, and conversion to and from UTF-8 bytes.
- `File` for reading and writing files, at once or in pieces, in ordinary and async forms, with `FileError` for what goes wrong. `Console` for lines of input and output. `Directory`, `Path`, `Environment`, and `Main(string[] args)`, and `DateTime` and `Stopwatch` for time.
- `TcpListener`, `TcpStream`, and `UdpSocket` for IPv4 and IPv6, with `NetworkError`. Tasks can share them, and closing one is safe while others use it.
- `async` functions and lambdas that return `Task` or `Task<T>`, and `await`. A call that is not awaited at once can only share sendable values. Tasks run on a pool of threads and can share `Lock<T>`, `Channel<T>`, `AtomicInt`, and `AtomicLong`.
- `TaskGroup.Open`, `Run`, `RunAsync`, and `Cancel`, with `Task.Delay`, `Task.Timeout`, `Task.CheckCanceled`, and `Outcome`. A group waits for all its tasks, and a canceled task stops at its next `await` and runs its `using` cleanup.
- Calls to C functions with `[Import("name")] static extern`, only in `unsafe` blocks, and functions passed to C. `[Blocking]` lets other threads collect garbage and run tasks during a call.
- `[Pack(n)]` and `[Offset(n)]` for the layout of structs, whose fields may then share bytes.
- The unit type `()`, which is the same type as `void`.
- System V passing and returning of structs, tuples, and slices.
- Explicit x86-64 machine IR between MIR and assembly, with φ-nodes lowered to parallel moves.
- Register allocation over 13 general and 14 floating-point registers by exact live ranges, with callee-saved registers for values live across calls. What does not get one, like every floating-point value that is live across calls, is kept on the stack, but still in a register during loops without calls if one is free.
- Stack maps of the live references at every call, allocation, and loop safepoint, and a card-marking write barrier.
- DWARF line tables that map native code back to the `.ava` source, functions by their names in the source, and how to get from each instruction to its caller. With `--debug`, also all variables with their types, and a script for GDB that shows values as in Ava.

`fixed` pins arrays for unsafe code; handles are available only to C code. The `switch` statement and formatting strings are intentionally left for subsequent slices. Generic interface methods, mutable static fields, and implicit conversion between arrays of different types are not supported.
