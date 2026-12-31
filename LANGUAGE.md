# The Ava language

Ava is a compiled, garbage-collected language with C#-like syntax. This document describes what the compiler accepts today. `DESIGN.md` records the decisions behind it and what is planned; [Not available yet](#not-available-yet) lists the most noticeable gaps.

- [Programs](#programs)
- [Projects](#projects)
- [Tests](#tests)
- [Packages](#packages)
- [Namespaces](#namespaces)
- [Lexical structure](#lexical-structure)
- [Types](#types)
- [Variables and statements](#variables-and-statements)
- [Expressions](#expressions)
- [Functions](#functions)
- [Classes](#classes)
- [Structs](#structs)
- [Enums](#enums)
- [Unions](#unions)
- [Properties and indexers](#properties-and-indexers)
- [Extensions](#extensions)
- [Inheritance](#inheritance)
- [Interfaces](#interfaces)
- [Null safety](#null-safety)
- [Arrays and slices](#arrays-and-slices)
- [Tuples](#tuples)
- [Generics](#generics)
- [Option, Result, and errors](#option-result-and-errors)
- [Patterns and switch](#patterns-and-switch)
- [Function types and lambdas](#function-types-and-lambdas)
- [Cleanup with using](#cleanup-with-using)
- [Garbage collection](#garbage-collection)
- [Unsafe code](#unsafe-code)
- [Library packages](#library-packages)
- [Calling C](#calling-c)
- [Struct layout](#struct-layout)
- [Sendable and readonly types](#sendable-and-readonly-types)
- [Async functions and tasks](#async-functions-and-tasks)
- [Panics](#panics)
- [Not available yet](#not-available-yet)

## Programs

A program consists of classes, structs, interfaces, enums, and unions in one or more `.ava` files, in any order. Exactly one class has a static `Main`.

```csharp
class Program
{
    static int Main()
    {
        return 42;
    }
}
```

```sh
ava build Program.ava
./Program
echo $?   # 42
```

`README.md` says how to install the `ava` command. A program of several files is built by naming all of them, as in `ava build Program.ava Body.ava`. It gets the first one's name, in the current folder, unless `-o` gives another. `ava run Program.ava` builds a program, runs it, and leaves nothing behind. Larger programs are easier to build as a [project](#projects).

`Main` returns one of these:

| Return type | Exit code |
|---|---|
| `int` | The returned value, of which Linux keeps the low 8 bits |
| `void` | 0 |
| `Result<(), E>` | 0 for `Ok(())`. For `Err(e)`, prints `Error: ` and `e.Message()` to stderr and exits with 1. `E` must implement `IError`. |
| `Task`, `Task<int>`, or `Task<Result<(), E>>` | The same as for the result of the [task](#async-functions-and-tasks) |

`Main` can have a parameter of type `string[]`, which gets the arguments that the program was started with, without its own name:

```csharp
using Ava.IO;

class Program
{
    static int Main(string[] args)
    {
        foreach (var argument in args)
        {
            Console.WriteLine(argument);
        }
        return 42 - args.Length;
    }
}
```

An argument that is not valid UTF-8 ends the program with an error before `Main` runs.

## Projects

A project is a folder with a file `ava.jsonc`. `ava new game` creates one with a program and a test:

```
game/
  ava.jsonc     Describes the project
  .gitignore    Keeps build/ out of Git
  src/          The program or library
  tests/        Code that only 'ava test' compiles
  build/        What the commands create
```

All `.ava` files in `src` and in the folders inside it are compiled together. Their order and folders do not matter. Files and folders whose names start with `.` are ignored, and so are links to folders. The files in `tests` belong to the same program, so they can use everything in `src` that is not private.

```jsonc
{
  "name": "game",
  "version": "0.1.0",
  "kind": "program",
  "ava": "^0.1",
  "link": ["m"]   // The C library for mathematics
}
```

The file is JSON that may also have comments and a comma after the last item.

| Field | Required | Value |
|---|---|---|
| `name` | Yes | Letters, digits, `-`, and `_`, starting with a letter. It can also be an address that ends with such a name, as in `github.com/me/game`. The program gets the last part as its name. |
| `version` | Yes | The project's own version, always as three numbers |
| `kind` | No | `"program"`, which is the default and needs a `Main`, or `"library"`, which needs none |
| `ava` | No | The versions of Ava that can build the project. Others report an error. |
| `link` | No | A list of C libraries to link with, by the names that `-l` takes, but not paths |
| `dependencies` | No | The [packages](#packages) that the project uses, and their versions |
| `replace` | No | Folders to use [in place of packages](#replacing-packages) |

`"ava": "0.1.0"` allows only that version. `"^0.1"` allows 0.1.0 and every later version that is compatible with it. Those are the versions with the same first number that is not zero: `^0.1` allows 0.1.5 but not 0.2.0, and `^1.2` allows 1.3.0 but not 2.0.0. After `^`, the last numbers can be left out.

Any other field is an error.

| Command | What it does | Options |
|---|---|---|
| `ava new <name>` | Creates a project in a new folder | `--library` for a library |
| `ava build` | Builds the program as `build/<name>`. A library is only checked for errors. | `-o <output>`, `--debug` for a [debugger](#debugging), and those for linking |
| `ava run` | Builds the program and runs it. The exit code is the program's. | `--debug`, and those for linking |
| `ava test [<text>]` | Runs the [tests](#tests), or those with this text in their names | `--timeout <seconds>` |
| `ava bench [<text>]` | Measures the [benchmarks](#benchmarks), or those with this text in their names | `--save`, `--timeout <seconds>` |
| `ava add <address> [<version>]` | Adds a [package](#packages), or changes its version | |
| `ava remove <address>` | Removes a package | |
| `ava restore` | Downloads the project's packages if they are missing, and lists them | `--update` to choose the newest versions |
| `ava clean` | Deletes the programs that the other commands created in `build` | |
| `ava version` | Prints the version of Ava | |

- The commands also work in the folders inside a project.
- The options for linking are `-l <library>`, `-L <directory>`, and the names of `.o` and `.a` files. They add to `link`. `ava test` and `ava bench` only use `link`.
- `ava build` and `ava run` take [single files](#programs) instead of a project if any are named. `ava.jsonc` is then not used.
- `ava run` passes on to the program what comes after `--`, as in `ava run -- notes.txt`.
- A command that fails exits with 1, or with 2 if its arguments are wrong.
- `ava build` makes [the same program](#reproducible-builds) from the same sources, wherever they are.

### Reproducible builds

The same sources give exactly the same program, byte for byte, if these are the same too: the version of Ava, the packages in `ava.lock`, the options, the assembler and linker, and the C libraries that are linked into the program. The folder, the time, the user, and the settings of the system do not matter. So anyone can check that a program was made from the sources that it is said to be from:

```sh
sha256sum build/game
```

The program contains the names of its source files for debuggers, but no names of folders outside of the project. Files of the project are named as in `src/Program.ava`, those of the library as in `ava/core/src/Option.ava`, and those of packages start with the address, as in `github.com/bob/physics/src/Body.ava`. Start a debugger in the project's folder, so that it finds the project's files. The programs that `ava test` and `ava bench` run are not meant for others, and have full paths.

### Debugging

`ava build` optimizes programs. Debuggers such as GDB then know functions and lines, but no variables. With `--debug`, they can show every variable at every line. The program does the same, but is slower and larger:

```sh
$ ava build --debug
/home/ann/game/build/game
To debug it: gdb -x /opt/ava/runtime/ava_gdb.py -d /home/ann/game /home/ann/game/build/game
```

The last line is the command that starts GDB. The script `ava_gdb.py` comes with Ava and makes GDB show values as they are written in Ava:

```text
(gdb) break Program.Main
(gdb) break Program.ava:12
(gdb) run
(gdb) info locals
ages = {["ann"] = 30, ["bob"] = 41}
found = Some("ann")
(gdb) print node->Next
$1 = Node = {Name = "a", Next = null}
```

- Functions have the names from the source, with those of their namespace and class: `Geo.Body.Move`. Lambdas and the bodies of async functions are named after the function that they are in, as in `Program.Main.lambda`.
- A variable can be shown from the line after its declaration on. Static fields need quotes: `print 'Program.limit'`.
- In expressions, `->` leads from an object to its fields, and `.` to those of a struct.
- Changing a variable in the debugger does not change what the program does, because the program uses its own copy in a register.
- Objects that are inside of others are shown as `Node {...}`. Print them on their own to see their fields.

## Tests

A test is a static function with `[Test]`. `ava test` finds and runs all tests of a [project](#projects):

```csharp
using Ava.Testing;

class Score
{
    public static int Double(int points) => points + 2;   // A bug
}

class ScoreTests
{
    [Test]
    static void DoublesTwo() => Assert.Equal(4, Score.Double(2));

    [Test]
    static void DoublesThree()
    {
        var doubled = Score.Double(3);
        Assert.Equal(6, doubled);
    }

    [Test]
    static async Task StaysPositive()
    {
        await Task.Delay(1);
        Assert.True(Score.Double(1) > 0);
    }
}
```

If this is `tests/ScoreTests.ava`, the output is:

```
PASS ScoreTests.DoublesTwo (3 ms)
FAIL ScoreTests.DoublesThree (104 ms)
     Assert.Equal failed: the values differ
       at /home/me/game/tests/ScoreTests.ava:17
       at /home/me/game/tests/ScoreTests.ava:14
PASS ScoreTests.StaysPositive (3 ms)
2 of 3 tests passed in 0.1 s
```

The lines with `at` are the calls that led to the panic, the latest first. The last one is the test itself. Calls inside the library are left out.

Tests usually are in `tests`, which `ava build` ignores. They can also be in `src`, for example in the class that they test, where they can use its private members. `ava build` then checks them too.

A test has no parameters or type parameters and is not `extern` or `unsafe`, but it can contain `unsafe` blocks. It returns `void`, `Result<(), E>`, `Task`, or `Task<Result<(), E>>`. `E` must implement `IError`, as for `Main`. A test fails if it

- panics, which a failed check does;
- returns `Err(e)`, whose message is then shown;
- is [canceled](#cancellation);
- still runs after 60 seconds. `--timeout 5` changes that to 5 seconds for each test.

Each test runs in a process of its own, so a panic ends only that test, and tests share no memory. Several run at the same time, so they must not get in each other's way, for example by using the same file. `Main` is not run. They have no input. What a test prints through C is only shown if it fails, and from very long output only the start and the end. A panic loses what C still has in a buffer, as after `puts`, so call `fflush` to see it.

`ava test Double` runs only the tests whose full names contain `Double`, in that case. The full name includes the class and its namespace, so `ava test ScoreTests.` runs all tests of that class. The exit code is 0 if all tests passed or there are none, and otherwise 1.

`Ava.Testing` has these checks. They panic if they fail, and can be used in any function.

| Function | Fails if |
|---|---|
| `Assert.Equal(expected, actual)` | `expected != actual`. Both have the same type, which must have [`==`](#equality-and-hashing). The values are not shown. |
| `Assert.True(value)` | `value` is `false` |

## Benchmarks

A benchmark is a static function with `[Bench]`. `ava bench` measures how long all benchmarks of a [project](#projects) take:

```csharp
class Sums
{
    [Bench]
    static long AddNumbers()
    {
        var sum = 0L;
        for (var i = 0; i < 1000; i++)
        {
            sum += i;
        }
        return sum;
    }

    [Bench]
    static int[] FillArray() => new int[1000](7);
}
```

Benchmarks usually are in the folder `benchmarks`, which only this command uses. They can also be in `src`. The output looks like this:

```
Benchmark          Time  Varies  Memory  Compared to saved
Sums.AddNumbers  703 ns   ±1.2%     0 B  -12.4% time
Sums.FillArray   412 ns   ±0.8%  4.02 KB  about the same
```

- **Time** is for one call. The function is called again and again, in seven processes, and the median counts. Very short functions seem about a nanosecond slower than they are, because of the loop around them.
- **Varies** says how far the processes were apart. The fastest and the slowest one are left out here, because something else may have used the computer.
- **Memory** is what one call allocates on the heap.
- **`--save`** keeps the measured program in `build`. Later runs measure that program again, in turns with the new one, and show the difference. Times from another hour would not do, because processors change their speed all the time. A difference only counts if it is at least 1% and the same program was faster in all seven rounds. `ava clean` deletes the saved program.

If the processor has fast and slow cores, only the fast ones are used. To find small differences in code that uses a single thread, keep it on one core, which makes the times much steadier: `taskset -c 1 ava bench`.

A benchmark has no parameters or type parameters and is not `extern` or `unsafe`. It can return anything. Return what it calculates, so that the compiler can never leave the calculation out as useless. If it returns a `Task`, the time includes waiting for that. If it panics, is canceled, or returns `Err`, that is shown instead of a time. The error type must then implement `IError`.

## Packages

A package is a library [project](#projects) in a Git repository. Its address is that of the repository:

```sh
ava add https://github.com/bob/physics
```

This downloads the newest version, and adds the package to `ava.jsonc`. It works with every Git repository that the program `git` can read, on any server or on this computer:

```jsonc
{
  "name": "game",
  "version": "0.1.0",
  "dependencies": {
    "https://github.com/bob/physics": "^1.2.0"
  }
}
```

The program can then use the public types of the package, usually with `using` for its namespace. It cannot use packages that it does not list, even if one of its packages needs them.

- Addresses start with `https://`, `ssh://`, `http://`, `git://`, or `file://`. `github.com/bob/physics`, `git@github.com:bob/physics`, and folders such as `../physics` work with `ava add` too. A `.git` at the end makes no difference.
- If a package is in a folder of its repository, two slashes separate that: `https://github.com/bob/tools//physics`.
- Versions are written as for [`ava`](#projects): `"1.2.0"` is only that one, and `"^1.2"` is every later one that is compatible with it too. All 40 or 64 digits of a commit stand for that commit.
- `ava add <address> <name>` uses the commit that a branch or tag stands for now. If a repository has no versions, `ava add` uses its newest commit. `ava restore --update` does not change commits.
- Packages are compiled together with the program. Installing one never runs any of its code.
- `ava add` and `ava restore` say which new packages contain unsafe code, because the compiler cannot check that.
- Only downloading packages and choosing their versions needs `git`, which must be installed. Building with packages that are already there does not. Ava uses the settings of `git` for signing in, but does not ask for passwords. A private repository works if `git ls-remote <address>` does without asking. Addresses cannot contain passwords.
- `http://` and `git://` are not encrypted, so someone else could change the first download. `ava.lock` makes sure that later ones are the same.

### Versions

Every package has only one version in a program. It is the newest that fits everything that needs the package. If none does, that is an error which says who needs what.

The file `ava.lock` records which versions were chosen, with a hash of their files. It should be kept in Git, so that everyone builds with the same files. `ava build`, `ava run`, and `ava test` keep to it and download only what is missing. They choose versions only for what `ava.jsonc` needs and `ava.lock` does not have. `ava restore --update` chooses the newest versions of all packages again.

Downloaded packages are kept in `~/.ava/packages` for all projects. Their files must not be edited, and building reports an error if they were.

### Publishing packages

A project becomes a package when its repository gets a tag with a version, such as `v1.2.0` or `1.2.0`:

- Its `kind` must be `"library"`, and all its types must be in a [namespace](#namespaces).
- The tag of a package in a folder starts with that folder, as in `physics/v1.2.0`.
- Only `ava.jsonc` and the `.ava` files in `src` are downloaded. The C libraries in `link` must be installed on the computer that builds the program.
- The tag decides the version, not the field `version`. Tags with anything after the numbers, such as `v1.2.0-beta`, are not versions, but can be used by their name. Where a commit is used, the field `version` counts.
- Files in submodules are not part of the package.
- A tag should never be moved to another commit. Projects that already use the version keep its old files.

### Replacing packages

`replace` uses a folder in place of a package, for example to try a change to it:

```jsonc
{
  "name": "game",
  "version": "0.1.0",
  "dependencies": { "https://github.com/bob/physics": "^1.2.0" },
  "replace": {
    "https://github.com/bob/physics": { "path": "../physics" },
    "ava/core": { "path": "../my-core" }
  }
}
```

The replacement applies to every package of the program, whatever version they need. Only the project that is being built can replace packages: in its packages, `replace` has no effect.

This also works for the packages of the [library](#library-packages), so a program can have its own `Option` or `Task`. A project whose `name` is that of such a package, as in `"ava/core"`, takes its place in its own tests.

### Equal names

Packages do not know each other, so two of them can have types with the same full name. Each package uses its own. A program that uses such a name gets an error, unless it has a type with that name itself.

## Namespaces

A namespace keeps apart types that have the same name. It is declared once, before the file's types, and holds for the whole file. The folder that a file is in does not matter, and several files can have the same namespace.

```csharp
namespace Game.Physics;

public class Body(int mass)
{
    public readonly int Mass = mass;
}
```

`using` makes the types of another namespace available in one file, also before the file's types. A type can always be written in full too:

```csharp
using Ava.Threading;
using Threads = Ava.Threading;

class Program
{
    static int Main()
    {
        var count = new AtomicInt(40);
        var other = new Ava.Threading.AtomicInt(1);
        var last = new Threads.AtomicInt(1);
        return count.Load() + other.Load() + last.Load();
    }
}
```

`using Name = Game.Physics.Body;` gives a type or a namespace a short name in that file. For a generic type, leave out the type arguments: `using Box = Game.Box;` allows `Box<int>`.

If several types have the name that is used, the first of these is meant:

1. A short name that the file declares
2. A type in the file's own namespace, then in those around it: in `Game.Physics`, then `Game`, then without a namespace
3. A type in a namespace that the file imports. If two of them have one, that is an error. Write one in full, or give it a short name.
4. A type of the library that needs no `using`

`using Game;` does not import `Game.Physics`. A variable, field, property, or type before a dot is chosen over a namespace of the same name.

The library's own namespaces are these. A program cannot declare types in them.

| Namespace | Types |
|---|---|
| `Ava`, which needs no `using` | `Option`, `Result`, `IError`, `IDisposable`, `Task`, `TaskGroup` |
| `Ava.Threading` | `Lock`, `LockKind`, `Channel`, `AtomicInt`, `AtomicLong` |
| `Ava.Memory` | `Memory`, `Arena` |
| `Ava.Text` | `TextBuilder`, `Encoding` |
| `Ava.Collections` | `List`, `Dictionary`, `HashSet`, `Queue`, `Stack` |
| `Ava.IO` | `File`, `FileMode`, `FileError`, `FileErrorKind`, `Directory`, `DirectoryEntry`, `EntryKind`, `Path`, `Environment`, `Console` |
| `Ava.Net` | `TcpListener`, `TcpStream`, `UdpSocket`, `Address`, `NetworkError`, `NetworkErrorKind` |
| `Ava.Time` | `DateTime`, `Stopwatch` |
| `Ava.Testing` | `Assert` |

`string`, `Slice`, `Sendable`, `IEquatable`, and `ISendable` belong to no namespace yet, and programs cannot declare types with these names.

## Lexical structure

- Comments are `// to the end of the line` or `/* between markers */`. Block comments do not nest.
- Names consist of ASCII letters, digits, and `_`, and do not start with a digit.
- Integer literals are decimal, hexadecimal as in `0xFF`, or binary as in `0b1010`. Without a suffix they are `int`; `U`, `L`, and `UL` (in any case and order) make them `uint`, `long`, and `ulong`. Those that do not fit are errors, also hexadecimal ones: `0xFFFFFFFF` needs a `U`.
- Numbers with a point, an exponent, or the suffix `d` are `double`, as in `1.5`, `1e9`, and `2d`. With the suffix `f` they are `float`. The point needs digits on both sides.
- `_` can separate digits, as in `1_000_000`.
- Character literals are written in single quotes, as in `'a'`, and string literals in double quotes. Both have the escapes `\n`, `\r`, `\t`, `\0`, `\"`, `\'`, `\\`, and `\u{1F600}` with the number of any character.
- `true`, `false`, and `null` are literals.

## Types

| Type | Kind | Description |
|---|---|---|
| `sbyte`, `short`, `int`, `long` | value | Signed integers of 8, 16, 32, and 64 bits |
| `byte`, `ushort`, `uint`, `ulong` | value | Unsigned integers of 8, 16, 32, and 64 bits |
| `float`, `double` | value | [Floating-point numbers](#floating-point-numbers) of 32 and 64 bits |
| `bool` | value | `true` or `false` |
| `char` | value | One [character](#characters-and-strings), of 32 bits |
| `()` or `void` | value | The unit type, whose only value is `()` |
| `(A, B)` | value | [Tuple](#tuples) |
| `struct` types | value | [Structs](#structs) |
| `enum` types | value | [Enums](#enums) |
| `union` types | value | [Unions](#unions), such as [`Option<T>` and `Result<T, E>`](#option-result-and-errors) |
| `Slice<T>` | value | A [view of part of an array](#arrays-and-slices) |
| `string` | reference | [Text](#characters-and-strings) in UTF-8, which cannot be changed |
| `T[]` | reference | [Array](#arrays-and-slices) |
| `class` and `interface` types | reference | [Classes](#classes) and [interfaces](#interfaces) |
| `(A, B) -> R` | reference | [Function](#function-types-and-lambdas) |
| `T*`, `void*` | value | [Raw pointer](#unsafe-code), only for unsafe code |
| `Sendable<(A, B) -> R>` | reference | [Function that threads can share](#sendable-functions) |
| `T?` | reference | A reference that may be [null](#null-safety) |

Assigning a value type copies it. Assigning a reference type copies the reference.

### Zero values

Numbers, `bool`, `char`, nullable references, and pointers have a zero value: `0`, `false`, and `null`. The zero value of a `Slice` is empty. That of a [union](#unions) is its first case without values, such as `None`. An enum has one if a member has the value 0. A union in which every case has values, such as `Result`, has none. Structs and tuples made only of such types have one too. Other references have none, because they are never null. Whatever has a zero value may be left out in fields, `new S()`, and `new T[n]`.

### Equality and hashing

`==`, `!=`, and `value.GetHashCode()` compare or hash:

- numbers, `bool`, `char`, enums, strings, and pointers by value;
- structs and tuples field by field;
- unions by their case and its values;
- classes, interfaces, and arrays by identity.

Slices and functions have neither. Neither does a struct, tuple, or union that contains one.

### Conversions

These happen implicitly:

- An integer widens to a type that can hold all its values, such as `int` to `long` or `byte` to `int`.
- An `int` literal becomes any integer type that can hold it, so `byte b = 200;` and `sbyte s = -5;` compile, and `byte b = 256;` does not.
- Every integer converts to `float` and `double`, which round it to the nearest number that they have. `float` converts to `double`.
- A `char` converts to the integer types from 32 bits, and to `float` and `double`, as its number.
- A class converts to its base classes and to the interfaces it implements.
- `T` converts to `T?`.
- A tuple converts element by element.

A cast such as `(byte)x` converts between any two number types, and `char`. It panics if the value does not fit, or is not the number of a character. A cast from a floating-point number to an integer drops what comes after the point, and panics for infinity and for what is not a number. Casts also convert between integers and [enums](#enums). A struct needs a cast to become an interface, as in `(IShape)rectangle`, because that copies it into a new object.

## Variables and statements

```csharp
int count = 3;
var total = 0L;
int later;
later = count + 1;
(var a, int b) = (1, 2);
(a, b) = (b, a);
(_, var c) = (a, 5L);
```

`var` takes the type of the value. A variable must be assigned on every path before it is read. A name cannot be declared again in the same function while an earlier declaration is in scope. `_` discards a value, also on its own: `_ = F();`.

Statements, expressions, types, and patterns can be nested up to 500 levels deep. Each operator in `a + b + c` counts as a level.

Assignment is a statement, not an expression. `x += 2` is short for `x = x + 2`, except that everything in `x` is evaluated only once, and that the result is converted back to the type of `x`, which panics if it does not fit. The other operators for this are `-=`, `*=`, `/=`, `%=`, `&=`, `|=`, `^=`, `<<=`, and `>>=`. `x++` and `x--` add and subtract 1. They are statements too, and there is no `++x`.

```csharp
var total = 40;
var items = new byte[] { 1, 2 };
total += items[1];
items[0]++;
items[1] <<= 3;
```

`while` repeats its block as long as the condition is true. `break` leaves the loop, and `continue` goes on with the next round:

```csharp
var i = 0;
while (true)
{
    i = i + 1;
    if (i == 3)
    {
        continue;
    }
    else if (i > 10)
    {
        break;
    }
    else
    {
        Use(i);
    }
}
return;
```

`for` has a start, a condition, and steps that run after each round, also after `continue`. All three can be left out, and there can be several steps:

```csharp
var sum = 0;
for (var i = 0; i < 10; i++)
{
    sum += i;
}
int low;
var high = 9;
for (low = 0; low < high; low++, high--)
{
}
```

`foreach` goes through an array, a slice, or the characters of a string. It evaluates what it goes through once. The variable is a new one in each round, so lambdas that capture it do not share it, and it cannot be assigned. The one variable of a `for` is shared.

```csharp
var sum = 0;
foreach (var number in new int[] { 1, 2, 3 })
{
    sum += number;
}
foreach (var (index, name) in new (int, string)[] { (0, "a"), (1, "b") })
{
    sum += index * name.Length;
}
```

For other types it needs a method `GetEnumerator()`. What that returns needs a method `bool MoveNext()` and a property `Current`. If it implements `IDisposable`, `foreach` disposes of it at the end:

```csharp
class Countdown(int from)
{
    private int from = from;

    public CountdownEnumerator GetEnumerator() => new CountdownEnumerator(from);
}

class CountdownEnumerator(int next)
{
    private int next = next + 1;

    public int Current => next;

    public bool MoveNext()
    {
        next--;
        return next > 0;
    }
}

class Program
{
    static int Main()
    {
        var product = 7;
        foreach (var number in new Countdown(3))
        {
            product *= number;
        }
        return product;
    }
}
```

Braces are always required, and conditions must be `bool`. A call, `new`, `value?`, `await task`, or `panic()` can be a statement of its own.

## Expressions

From the tightest binding to the loosest:

| Operators | Meaning |
|---|---|
| `x.M`, `p->M`, `f(x)`, `a[i]`, `a[i..j]`, `x?` | Member, [member through a pointer](#unsafe-code), call, element, slice, propagation |
| `-x`, `!x`, `~x`, `(T)x`, `*p`, `await x` | Negation, logical not, inverting all bits, cast, [dereference](#unsafe-code), [waiting for a task](#async-functions-and-tasks) |
| `x switch { ... }` | [Switch](#patterns-and-switch) |
| `*`, `/`, `%` | Multiplication, division, remainder |
| `+`, `-` | Addition, subtraction, and joining strings |
| `<<`, `>>` | Shifting bits |
| `<`, `<=`, `>`, `>=`, `is` | Comparison, [type and pattern tests](#patterns-and-switch) |
| `==`, `!=` | Equality |
| `&` | Bits that both have, or logical and |
| `^` | Bits that only one has, or logical exclusive or |
| <code>&#124;</code> | Bits that at least one has, or logical or |
| `&&` | Logical and, evaluating the right side only if needed |
| <code>&#124;&#124;</code> | Logical or, evaluating the right side only if needed |
| `x => e`, `async x => e` | [Lambda](#function-types-and-lambdas) |

Arithmetic on types smaller than `int` gives an `int`. Mixed operands use the type that fits both: `int` with `long` gives `long`, and `int` with `uint` gives `long`. An `int` literal that is not negative does not change `uint`, so `u & 1` is a `uint`. `ulong` does not mix with signed types, except for literals. If one operand is a `double`, both become one, and otherwise the same goes for `float`.

Integer arithmetic never wraps around, except in [`unchecked`](#unsafe-code):

- A result that does not fit its type panics.
- `x / 0` is `0`.
- `x % 0` panics.

`&`, `|`, `^`, and `~` work on the bits of integers. The first three also take two `bool`s, and then always evaluate both sides. As in C#, they bind less tightly than `==`, so `(x & 1) == 0` needs the parentheses.

A shift gives the type of its left side, or `int` if that is smaller. Bits that are shifted out are lost without a panic. `>>` fills up with zeros for unsigned types, and otherwise with copies of the sign. Shifting by a negative number, or by as many bits as the type has or more, panics.

### Floating-point numbers

`float` and `double` follow IEEE 754, so nothing about them panics: `1 / 0.0` is infinite, and `0.0 / 0.0` is not a number. Such a value equals nothing, not even itself, and all other comparisons with it are false. `0.0` and `-0.0` are equal and have the same hash. `%` gives the remainder with the sign of its left side.

Patterns cannot test for floating-point numbers. Use `when` instead, as in `var x when x < 0.5 => 1`.

### Characters and strings

A `char` is a whole Unicode character, not half of one as in C#. More precisely it is a scalar value: a number up to `0x10FFFF` that is not from `0xD800` to `0xDFFF`. Arithmetic on characters gives an `int`, so `'7' - '0'` is `7`, and `(char)('a' + 1)` is `'b'`. `c++` works too.

A string contains its text as bytes in UTF-8. Counting and indexing use these bytes, because that is fast:

```csharp
class Program
{
    static int Main()
    {
        var text = "né" + '!' + 10;   // Joins strings and other values.
        var characters = 0;
        foreach (var c in text)       // 'n', 'é', '!', '1', '0'
        {
            characters++;
        }
        if (text.Length != 6 || text[0] != 'n' || text[1..3] != "é")
        {
            return 1;
        }
        return characters * 8 + 2;
    }
}
```

| Expression | Result |
|---|---|
| `s.Length` | The number of bytes |
| `s[i]` | A `byte`, which cannot be assigned |
| `s[i..j]`, `s[i..]`, `s[..j]` | A new string. It panics if a character would be cut apart |
| `s + x`, `x + s` | A new string of both |
| `foreach (var c in s)` | Each `char` |

If one side of `+` is a string, the other can be a number, a `bool`, a `char`, or a value of any type with a method `string ToString()`, but nothing that may be null. Numbers, `bool`, `char`, and strings have `ToString()` too. For floating-point numbers it gives the shortest text that stands for the same number, with an exponent if they are very large or small: `0.1`, `100`, `1E+16`, `NaN`, `Infinity`.

The library has more functions for strings:

```csharp
class Program
{
    static int Main()
    {
        var sum = 0;
        foreach (var part in "10, 20, x, 12".Split(','))
        {
            sum += part.Trim().ParseInt() switch { Some(var number) => number, None => 0 };
        }
        return sum;
    }
}
```

| Function | Result |
|---|---|
| `Contains(s)`, `StartsWith(s)`, `EndsWith(s)` | A `bool` |
| `IndexOf(s)` | An `Option<int>` with the place where `s` begins for the first time |
| `Split(c)` | A `string[]` with the parts between the characters `c`, some of which can be empty |
| `Trim()` | The text without spaces, line ends, and the like at both ends |
| `Replace(old, new)` | The text with every `old` replaced. It panics if `old` is empty |
| `ToUpper()`, `ToLower()` | The text with other letters. Only `a` to `z` and `A` to `Z` change |
| `ParseInt()`, `ParseLong()` | An `Option`, which is `None` if the text is anything but digits after an optional sign, or if the number is too large |
| `ParseDouble()` | The same for numbers such as `-0.5` and `1.5E+20`, and for `NaN` and `Infinity` |
| `ToBytes()` | A `byte[]` with the text in UTF-8 |

`Ava.Text` has two more types. `Encoding.FromUtf8(bytes)` makes a string of bytes, or `None` if they are not valid UTF-8. A `TextBuilder` joins many pieces faster than `+`, which copies the whole text each time:

```csharp
using Ava.Text;

class Program
{
    static int Main()
    {
        var builder = new TextBuilder();
        for (var i = 0; i < 26; i++)
        {
            builder.Append(i + ";");
        }
        if (builder.ToString().EndsWith("24;25;"))
        {
            return builder.Length - 26;
        }
        return 0;
    }
}
```

## Functions

```csharp
class MathOps
{
    public static int Square(int x) => x * x;

    public static bool IsEven(int x)
    {
        return x % 2 == 0;
    }
}

class Program
{
    static int Main() => MathOps.Square(6) + Twice(3);
    static int Twice(int x) => x * 2;
}
```

Every function belongs to a type. Static functions are called by name within their type and as `Type.Name(...)` elsewhere. A function that returns a value must return or panic on every path. `=> e` is short for a body that returns `e`, or that runs it in a `void` function.

Function and method names cannot be overloaded. Constructors can.

Members are private unless marked `public`, `internal`, or `protected`. `internal` members can be used by all code of the same package: by the whole program, or by the whole [library package](#library-packages). Types are `internal` unless they are marked `public`.

## Classes

```csharp
class Account(string owner)
{
    public readonly string Owner = owner;
    long balance;
    public static readonly long Limit = 1000L;

    public Account(string owner, long balance) : this(owner)
    {
        this.balance = balance;
    }

    public bool Deposit(long amount)
    {
        if (balance + amount > Limit)
        {
            return false;
        }
        balance = balance + amount;
        return true;
    }
}
```

- **Primary constructor:** the parameters after the class name are visible only in field and property initializers. The other constructors must call it, directly or indirectly, with `: this(...)`.
- **Overloads:** an exact match of the argument types wins, then the narrower parameter type. A call that is still ambiguous is an error.
- **Default constructor:** a class without constructors gets a public one without parameters. Declared constructors are private unless marked otherwise.
- **Initialization:** a constructor must assign every field that has no zero value and no initializer. Until then it cannot use `this` other than to access fields.
- **`readonly` fields** can be assigned only during construction. What they refer to can still change, unless its type is [readonly](#readonly-types).
- **Static fields** must be `readonly` and have a [sendable](#sendable-and-readonly-types) type. They need an initializer unless the type has a [zero value](#zero-values). They are initialized before `Main`, in the order that their dependencies require. A cycle is an error.

## Structs

```csharp
struct Point
{
    public int X;
    public int Y;

    public Point(int x, int y)
    {
        X = x;
        Y = y;
    }

    public int Sum() => X + Y;
}

class Program
{
    static int Main()
    {
        var p = new Point(1, 2);
        var q = p;
        q.X = 40;
        return q.Sum() + p.X - 1;
    }
}
```

A struct is copied when assigned, passed, or returned. Its methods work on a copy, so they cannot change its fields; change them from outside, or return a new value. Structs can implement interfaces but have no inheritance and no property setters. `new Point()` gives the zero value if every field has one.

Structs, tuples, and unions can have up to 1,000 fields, counting those inside of others.

## Enums

```csharp
enum Color { Red, Green = 5, Blue }

enum Level : byte { Low = 1, High }

class Program
{
    static int Weight(Color color) => color switch
    {
        Color.Red => 1,
        Color.Green => 2,
        Color.Blue => 3,
    };

    static int Main()
    {
        var color = (Color)5;
        if (color == Color.Green && Level.Low < Level.High)
        {
            return Weight(color) * 18 + (int)Color.Blue;
        }
        return 0;
    }
}
```

An enum is a set of named values. Each has a number, which is one more than that of the member before it unless it is written out. The first is 0. Numbers are stored as an `int`, or as the integer type after the colon. They must be literals, and no two members can have the same one.

- Members are written with the name of the enum, as in `Color.Red`.
- `==` and `!=` compare values of the same enum, and `<`, `<=`, `>`, and `>=` order them by number.
- Only a cast converts to and from numbers. Casting a number that no member has panics, so every value has a name and a `switch` that names every member is complete.
- An enum without a member for 0 has no zero value: `new Level[3]` is an error, and `new Level[3](Level.Low)` is not.

## Unions

A value of a union is one of its cases. Each case can hold values of its own:

```csharp
union Shape
{
    Circle(int radius),
    Box(int width, int height),
    Point,
}

union Tree<T>
{
    Leaf(T value),
    Node(Tree<T>[] children),
}

class Program
{
    static int Area(Shape shape) => shape switch
    {
        Circle(var r) => 3 * r * r,
        Box(var w, var h) when w == h => w * w,
        Box(var w, var h) => w * h,
        Point => 0,
    };

    static int Main()
    {
        var shapes = new Shape[] { Circle(3), Shape.Box(5, 3), Point };
        Tree<int> tree = Leaf(0);
        if (tree is Leaf(var value))
        {
            return Area(shapes[0]) + Area(shapes[1]) + Area(shapes[2]) + value;
        }
        return 1;
    }
}
```

- The values can only be read with a [pattern](#patterns-and-switch), and never change.
- A case can be written alone if only one union that the file can use has a case with that name. Otherwise write the union too, as in `Shape.Point`. A variable, field, property, or function of the same name is chosen over a case.
- In a pattern, a name alone always means the case of the union that is tested.
- Type arguments follow from the values or from the type that is expected. They can also be written, as in `Tree<int>.Leaf(1)`.
- A union can contain itself only through a reference, such as an array or a class.
- A value has room for the values of all cases together.
- Unions have no members of their own, but [extensions](#extensions) can add some.

## Properties and indexers

```csharp
class Thermostat
{
    int target = 20;

    public string Name { get; } = "hall";
    public int Changes { get; private set; }
    public bool IsWarm => target > 21;

    public int Target
    {
        get => target;
        set
        {
            target = value;
            Changes = Changes + 1;
        }
    }
}
```

A property looks like a field and runs accessors. `{ get; }` and `{ get; set; }` store the value themselves; one without a setter can be assigned only during construction. Properties can be static, virtual, abstract, and part of an interface.

An indexer is a property named `this` that takes values in brackets. A type can have one:

```csharp
class Grid(int width, int height)
{
    readonly int width = width;
    readonly int[] cells = new int[width * height];

    public int this[int x, int y]
    {
        get => cells[y * width + x];
        set => cells[y * width + x] = value;
    }
}

class Program
{
    static int Main()
    {
        var grid = new Grid(3, 2);
        grid[2, 1] = 42;
        return grid[2, 1];
    }
}
```

An indexer that is only read can be written `public int this[int i] => ...;`. The values can have any types. Like a struct's properties, its indexer cannot have a setter.

## Extensions

A static function whose first parameter has `this` before it can be used like a method of that parameter's type. Properties and indexers can do the same:

```csharp
class Order(int net)
{
    public int Net { get; set; } = net;
}

class Extensions
{
    // order.Taxed(10)
    public static int Taxed(this Order order, int tax) => order.Net + tax;

    // order.Doubled
    public static int Doubled(this Order order)
    {
        get => order.Net * 2;
        set => order.Net = value / 2;
    }

    // items.IsEmpty
    public static bool IsEmpty<T>(this T[] items) { get => items.Length == 0; }

    // items[row, column]
    public static T this<T>[this T[] items, int row, int column] => items[row * 2 + column];
}

class Program
{
    static int Main()
    {
        var order = new Order(1);
        order.Doubled = 20;
        var table = new int[] { 1, 2, 3, 12 };
        if (table.IsEmpty)
        {
            return 1;
        }
        return order.Taxed(20) + table[1, 1];
    }
}
```

What follows the parameters decides which it is: `{ get ... }` makes a property, and everything else a method.

- Any type without type parameters can contain extensions. Files can use those in their own namespace and the ones around it, and in namespaces that they import with `using`.
- Extensions can only use what the type lets their class use, so not its private members.
- A member of the type itself is chosen over an extension, if it can be used there. Of several extensions, those in the file's own namespaces come first, then imported ones, and then the library's. Among these, the one for the most specific type is chosen. If none is, that is an error.
- An indexer for a type that already has a public one is an error. Arrays and slices have one for a single value, so an extension can only add indexers for several, as above.
- The first parameter can be nullable, as in `this string? text`. The extension can then be used on a value that may be null.
- An `int` cannot be used where `this long` is asked for, and a struct not where an interface is. For structs, write `this T value` with `where T : IShape`.
- Only extensions of classes and interfaces can have setters, because other values would be copied.
- In a property or indexer, the first parameter's type must contain every type parameter.
- A method can also be called as `Extensions.Taxed(order, 10)`. Properties and indexers cannot.

## Inheritance

```csharp
abstract class Animal(string name)
{
    public string Name { get; } = name;
    public abstract int Legs { get; }
    public virtual int Shoes(int spare) => Legs + spare;
}

class Dog : Animal
{
    public Dog() : base("dog") { }
    public override int Legs => 4;
}

sealed class Puppy : Dog
{
    public override int Shoes(int spare) => base.Shoes(spare) + 2;
}
```

- A class has at most one base class, listed before its interfaces.
- Only `virtual` and `abstract` members can be overridden, and `override` is required. An overriding member can be `sealed`.
- An `abstract` class cannot be created. A `sealed` class cannot be derived from.
- `protected` members are accessible in the class and in classes derived from it.
- A derived class cannot reuse the name of an inherited member except to override it.
- Construction runs a class's own field initializers, then the base constructor, then the constructor body. If the base constructor uses `this` as a whole, for example by calling a virtual method, the initializers must already have set every field that needs a value.

There are no downcasts. Use `is` or `switch` instead.

## Interfaces

```csharp
interface IShape
{
    int Area();
    string Name { get; }
}

interface INamedShape : IShape
{
    bool IsNamed(string name);
}

class Square(int side) : INamedShape
{
    readonly int side = side;
    public int Area() => side * side;
    public string Name => "square";
    public bool IsNamed(string name) => Name == name;
}
```

Interfaces contain methods and properties without bodies. An interface can be generic, but its methods cannot have type parameters of their own. A class or struct implements them with `public` members of the same signature.

## Null safety

References are never null unless their type says so with `?`. A `T?` must be checked before use:

```csharp
class Node(int value)
{
    public readonly int Value = value;
    public Node? Next;
}

class Program
{
    static int Second(Node? node)
    {
        if (node == null)
        {
            return 0;
        }
        var next = node.Next;
        if (next != null)
        {
            return next.Value;
        }
        return 0;
    }
}
```

The compiler follows such checks through `if`, `while`, `&&`, `||`, `!`, `is`, and early exits. They apply to locals, parameters, and `readonly` fields. They do not apply to:

- mutable fields and properties, which may change in between, so copy them to a local first, like `next` above;
- variables that a lambda assigns.

Inside a lambda, check fields again, even `readonly` ones: the lambda may run while the constructor of the object is still assigning them.

Only reference types can be nullable. Use `Option<T>` for a value that may be missing.

## Arrays and slices

```csharp
var zeros = new int[3];
var sevens = new int[3](7);
var squares = new int[4](i => i * i);
var listed = new int[] { 1, 2, 3 };
listed[0] = squares[3];
var length = listed.Length;

Slice<int> tail = listed[1..];
var middle = squares[1..3];
var all = zeros[..];
middle[0] = 5;
```

| Form | Elements |
|---|---|
| `new T[n]` | Zero values, which `T` must have |
| `new T[n](value)` | Copies of `value`, which is evaluated once |
| `new T[n](i => e)` | The result of the lambda for each index |
| `new T[] { a, b }` | The listed values |

A slice is a view, not a copy: writing to `middle[0]` changes `squares[1]`. The end of a range is exclusive. Indexes and range bounds are always checked, and a bad one panics.

An array of a derived class is not an array of its base class, because arrays can be written to.

## Tuples

```csharp
(int, string) pair = (1, "one");
var number = pair.Item1;
(var n, var text) = pair;
var nested = ((1, 2), true);
```

Tuples have two or more elements, named `Item1`, `Item2`, and so on.

## Generics

```csharp
class Box<T>(T value)
{
    public T Value { get; } = value;
    public Box<R> With<R>(R other) => new Box<R>(other);
}

class Program
{
    static bool Contains<T>(T[] items, T wanted) where T : IEquatable
    {
        var i = 0;
        while (i < items.Length)
        {
            if (items[i] == wanted)
            {
                return true;
            }
            i = i + 1;
        }
        return false;
    }

    static int Main()
    {
        var box = new Box<int>(41).With("a");
        if (Contains(new string[] { "a", "b" }, box.Value) && Contains<long>(new long[] { 1L }, 1))
        {
            return 42;
        }
        return 0;
    }
}
```

Classes, structs, interfaces, functions, and methods can have type parameters. Type arguments of functions are inferred from the arguments or written out. Those of types are always written out.

Generic types are invariant: `Box<Dog>` is not a `Box<Animal>`.

### Constraints

`where T : IShape, IEquatable, ISendable` limits the type arguments and allows more in the body:

| Constraint | Allows |
|---|---|
| An interface | Calling its members |
| `IEquatable` | `==`, `!=`, and `GetHashCode()` |
| `ISendable` | Use where a sendable type is needed, such as in static fields |

[Sendable and readonly types](#sendable-and-readonly-types) lists the types that are sendable. The compiler finds out by itself which types meet `IEquatable` and `ISendable`, so no type declares that it implements them, and they can only be used in `where` clauses.

## Option, Result, and errors

`Option<T>` is `Some(value)` or `None`. `Result<T, E>` is `Ok(value)` or `Err(error)`. Both are ordinary [unions](#unions) of the library. Only `?` and `Main` treat them specially.

```csharp
readonly class NotFound(string what) : IError
{
    readonly string what = what;
    public string Message() => what;
}

class Program
{
    static Option<int> Half(int x)
    {
        if (x % 2 == 0)
        {
            return Some(x / 2);
        }
        return None;
    }

    static Option<int> Quarter(int x) => Half(Half(x)?);

    static Result<int, NotFound> Find(int x) => Quarter(x) switch
    {
        Some(var quarter) => Ok(quarter),
        None => Err(new NotFound("no quarter")),
    };

    static Result<(), NotFound> Main()
    {
        var quarter = Find(6)?;
        return Ok(());
    }
}
```

`value?` gives the value inside `Some` or `Ok`. For `None` or `Err`, it returns that from the enclosing function, which must return the same kind of type, with the same error type.

`IError` is a built-in `readonly interface` with the method `string Message()`, so error types must be [readonly](#readonly-types). There are no exceptions.

## Patterns and switch

`x is pattern` tests a value and is `true` or `false`. A `switch` expression picks the first case that matches:

```csharp
abstract class Shape { }
class Circle(int radius) : Shape { public readonly int Radius = radius; }
class Square(int side) : Shape { public readonly int Side = side; }

class Program
{
    static int Size(Shape shape) => shape switch
    {
        Circle { Radius: > 100 } => 1000,
        Circle c => c.Radius * 2,
        Square s when s.Side < 0 => 0,
        Square s => s.Side,
        _ => panic(),
    };

    static string Describe(Option<int> value) => value switch
    {
        None => "nothing",
        Some(0) => "zero",
        Some(< 0) => "negative",
        Some(var x) => "positive",
    };

    static int Main()
    {
        Shape shape = new Circle(20);
        if (shape is Circle c && c.Radius > 5)
        {
            return Size(shape) + 2;
        }
        return 0;
    }
}
```

| Pattern | Matches |
|---|---|
| `_` | Anything |
| `var x` | Anything, and names it |
| `Circle`, `Circle c` | Objects of that type, optionally naming them |
| `5`, `"a"`, `true` | An equal value; only literals and enum members are allowed |
| `Color.Red` | That member of an [enum](#enums) |
| `< 5`, `<= 5`, `> 5`, `>= 5` | Numbers in that range |
| `null`, `not null` | Null, or anything else |
| `Some(p)`, `None`, `Box(p, q)`, `Shape.Box(p, q)` | That case of a [union](#unions), if its values match |
| `(p, q)` | Tuples whose elements match |
| `{ Side: p }`, `Square { Side: p } s` | Objects whose fields or properties match, optionally of a type |

Variables of a pattern can be used wherever the match is known to have succeeded.

A `switch` must cover every value, and the compiler names one that is missing. It can tell for numbers, `bool`, enums, null, unions, and tuples of these. Other types, including classes, always need a case that matches anything. A case that can never be reached is an error, and a case with a `when` guard does not count as covering anything.

## Function types and lambdas

```csharp
class Program
{
    static R[] Map<T, R>(T[] items, (T) -> R change) => new R[items.Length](i => change(items[i]));

    static () -> int Counter()
    {
        var count = 0;
        return () =>
        {
            count = count + 1;
            return count;
        };
    }

    static int Main()
    {
        (int, int) -> int add = (x, y) => x + y;
        var doubled = Map(new int[] { 1, 2, 3 }, x => x * 2);
        var next = Counter();
        next();
        return add(doubled[2], next()) + 34;
    }
}
```

`(int, bool) -> string` is the type of a function that takes an `int` and a `bool` and returns a `string`. `() -> void` takes and returns nothing. A nullable function type needs parentheses: `(() -> void)?`.

- A lambda gets its type from its context, so `var f = x => x;` is an error. Parameter types can be written out, as in `(int x) => x`.
- Captured variables are shared: the lambda and the code around it see each other's changes. Each time a declaration runs, it makes a new variable, so lambdas created in a loop do not share the variables declared in its body.
- `return` and `?` in a lambda leave the lambda only.
- A parameter cannot have the name of a variable around the lambda.
- Lambdas in methods can use `this`. In a struct method they capture a copy; in a struct constructor they cannot use it.
- The name of a function is not a value. Write `x => F(x)`.
- Function types are invariant, and functions cannot be compared.

## Cleanup with using

```csharp
class Log
{
    public int Lines { get; private set; }
    public void Write() { Lines = Lines + 1; }
}

class Connection(Log log) : IDisposable
{
    readonly Log log = log;
    public Option<int> Read(int x) => x switch { < 0 => None, _ => Some(x) };
    public void Dispose() { log.Write(); }
}

class Program
{
    static Option<int> Copy(Log log, int x)
    {
        using var source = new Connection(log);
        using (var target = new Connection(log))
        {
            target.Read(x)?;
        }
        return source.Read(x);
    }

    static int Main()
    {
        var log = new Log();
        Copy(log, 0 - 1);
        Copy(log, 1);
        return log.Lines + 38;
    }
}
```

`using` declares a variable and calls `Dispose()` on its value when the program leaves the block after it. `using var x = e;` without a block lasts until the end of the block that it is in. `var` can be a type instead.

- The type must implement `IDisposable`, a built-in interface with the method `void Dispose()`. It can be a class, a struct, an interface, or a type parameter with that constraint, but it cannot be nullable.
- Cleanup runs however the block is left: at its end, or by `return`, `break`, `continue`, or `?`. The last resource is cleaned up first. A returned value is evaluated before that.
- The variable cannot be assigned, and neither can the fields of a struct in it.
- A panic runs no cleanup. There are no destructors either, so nothing else calls `Dispose()`.

## Garbage collection

Nothing has to free objects and arrays. The garbage collector does that once the program can no longer reach them. It may move objects, which only [unsafe code](#unsafe-code) can notice.

The program pauses while it collects. Most pauses are for new objects only. From time to time, the collector goes through all objects, and that pause grows with how many are alive: about 1 ms for each MiB of small objects. Large arrays of numbers take far less. `AVA_GC_STATS=1` prints how long the pauses of a program were.

A program that must not pause for long can keep fewer objects, use structs in arrays instead of classes, or use [arenas](#memory-and-arenas).

## Unsafe code

Unsafe code can use raw pointers and memory that the garbage collector does not manage. The compiler does not check that it uses them correctly: a wrong pointer can crash the program or silently corrupt it.

```csharp
using Ava.Memory;

struct Particle
{
    public int X;
    public Particle* Next;
}

class Program
{
    static unsafe int Sum(int* values, int count)
    {
        var sum = 0;
        var end = values + count;
        while (values < end)
        {
            sum = sum + *values;
            values = values + 1;
        }
        return sum;
    }

    static int Main()
    {
        var numbers = new int[] { 10, 11, 12 };
        unsafe
        {
            var particle = (Particle*)Memory.Allocate(sizeof(Particle));
            particle->X = 9;
            var result = particle->X;
            Memory.Free(particle);

            fixed (int* p = numbers)
            {
                return result + Sum(p, numbers.Length);
            }
        }
    }
}
```

Unsafe code is what is in an `unsafe { ... }` block, in a function, constructor, or property marked `unsafe`, or anywhere in an `unsafe` class or struct. The members of an unsafe class can be used by safe code, unless they are marked `unsafe` themselves. Lambdas in unsafe code are unsafe code too. Everything in this section needs unsafe code, and so does calling something marked `unsafe`. Fields, parameters, and return types can have pointer types anywhere, but safe code cannot use their values. An `unsafe` method cannot implement an interface or override a method that is not `unsafe`.

### Pointers

`T*` points to a value of type `T`, which must not be or contain a reference. A type parameter is not allowed either, because it could stand for one. A `void*` can point to anything and must be cast before use.

| Form | Meaning |
|---|---|
| `*p`, `p->M`, `p[i]` | What `p` points to, a member of it, the element `i` places further. None is checked. |
| `p + i`, `i + p`, `p - i` | A pointer that many elements further or back |
| `p - q` | The distance in elements, as a `long` |
| `==`, `!=`, `<`, `<=`, `>`, `>=` | Comparison of addresses |
| `null` | The pointer to nothing |
| `(U*)p`, `(long)p`, `(ulong)p`, `(T*)n` | Conversion to other pointer types, and to and from integers |
| `sizeof(T)` | The size of `T` in bytes, as an `int` |

Every pointer converts implicitly to `void*`. The collector ignores pointers: they neither keep an object alive nor follow it when it moves.

### Fixed arrays

`fixed (T* p = target) { ... }` points `p` to the first element of an array or slice, and keeps the array from moving until the block is left in any way. After that the pointer must not be used. `p` cannot be assigned or used in a lambda.

### Unchecked arithmetic

```csharp
unsafe
{
    var max = 2147483647;
    var wrapped = unchecked(max + 1);
    var low = unchecked((byte)511);
}
```

In `unchecked(...)`, `+`, `-`, and `*` wrap around, casts between integers keep the low bits, and shifts use only the low 5 bits of their count, or 6 for 64-bit types. A cast to `char` may give a number that is no character, and one from a floating-point number that does not fit gives any number. It does not affect `/` and `%`, or the bodies of called functions and lambdas.

### Memory and arenas

`Memory` and `Arena` need `using Ava.Memory;`.

`Memory.Allocate(size)` returns a `void*` to that many zeroed bytes, and `Memory.Free(pointer)` gives them back.

An `Arena` frees everything allocated from it at once:

```csharp
unsafe
{
    var arena = new Arena();
    var squares = (long*)arena.Allocate(100 * sizeof(long));
    squares[9] = 81L;
    arena.Reset();
    arena.Dispose();
}
```

`Allocate` returns zeroed memory, aligned to 16 bytes. `Reset` frees all of it for reuse, and `Dispose` returns it to the system. It implements `IDisposable`, so `using` can do that. An arena that is never disposed keeps its memory until the program ends. `Dispose` can be called more than once, and also by safe code.
### Atomic operations

Unsafe code can change an `int` or `long` field of an object in one step that no other thread can interrupt:

- `Atomic.Exchange(field, value)` stores the value and returns the one before it.
- `Atomic.CompareExchange(field, expected, value)` stores the value only if the field has the expected one, and returns whether it did.

The field can be written as `count`, `this.count`, or `other.count`. Safe code uses [atomic numbers](#atomic-numbers).

### Unsafe classes that threads share

An `unsafe class` can implement `ISendable`, by which its author promises that threads can use its objects at the same time. The compiler does not check that:

```csharp
unsafe class Counter : ISendable
{
    int count;

    public int Next()
    {
        while (true)
        {
            var current = count;
            if (Atomic.CompareExchange(count, current, current + 1))
            {
                return current + 1;
            }
        }
    }
}

class Program
{
    static readonly Counter Requests = new Counter();

    static int Main()
    {
        Requests.Next();
        return Requests.Next() * 21;
    }
}
```

Classes that derive from such a class must make the same promise. Tasks that an unsafe class starts can share anything. If a function of it returns a task, or something that contains one, callers are still told if what they pass is not sendable. If it does not, nothing shows them that it starts a task, so its author must make sure that this is safe.

## Calling C

```csharp
class Program
{
    [Import("abs")]
    static extern int Abs(int value);

    [Import("sleep"), Blocking]
    static extern uint Sleep(uint seconds);

    [Import("atexit")]
    static extern int AtExit(() -> void function);

    static void Finish() { }

    static int Main()
    {
        unsafe
        {
            AtExit(Finish);
            return Abs(-42) + (int)Sleep(0);
        }
    }
}
```

A `static extern` function with `[Import("name")]` stands for the C function of that name. The compiler cannot check that its signature is the one C has, so it can only be called in unsafe code.

| Ava type | C type |
|---|---|
| `sbyte`, `short`, `int`, `long`, `byte`, `ushort`, `uint`, `ulong` | `int8_t` to `int64_t`, `uint8_t` to `uint64_t` |
| `float`, `double` | `float`, `double` |
| `char` | `char32_t`, which must be a valid character |
| `bool` | `bool` |
| `T*`, `void*` | `T *`, `void *` |
| Enums | Their integer type |
| Structs and tuples made only of these | A struct with the same fields |
| `void`, only as the result | `void` |
| `string`, `string?`, only as a parameter | `const char *` |
| `(A, B) -> R`, `((A, B) -> R)?`, only as a parameter | `R (*)(A, B)` |

- **Objects** cannot be passed, because the garbage collector moves them. Pass a pointer to an array with `fixed` instead.
- **Enums:** a number from C that no member has panics. Inside structs and behind pointers it is not checked, but a `switch` on it panics if no case matches.
- **Strings** are copied for the call, with a zero at the end. C must not keep the pointer or free it. A string that itself contains a zero character panics. `null` becomes a null pointer.
- **Functions:** the argument must be the name of a static function that is not generic, or `null` if the parameter allows it. C may keep the pointer and call it at any time, except in a signal handler. A panic in it ends the program.
- **`[Blocking]`** is for a C function that may wait or run for long. Other threads can then collect garbage in the meantime. Without it, they wait until the function returns or calls back. In a program with [tasks](#threads), another thread also takes over the caller's place, so that the other tasks go on.
- **Threads** that C code creates must call `ava_thread_register()` from `ava_runtime.h` before they call an Ava function, and `ava_thread_unregister()` before they exit. They can start tasks and send to channels, but not wait for them.
- C code must not jump out of or through Ava code, as `longjmp` and C++ exceptions do.

Object files and libraries to link with are listed after the program:

```sh
ava build Program.ava helper.o libother.a -L /opt/lib -l m
```

A [project](#projects) can name its libraries in `ava.jsonc` instead.

## Struct layout

A struct is laid out as in C: its fields are in the order they are declared, each aligned to its size. Two attributes change that, for structs that are not generic and contain no references:

```csharp
[Pack(1)]
struct Header
{
    public byte Kind;
    public int Length;
}

struct Number
{
    [Offset(0)] public int Int;
    [Offset(0)] public long Long;
    [Offset(8)] public bool IsLong;
}

class Program
{
    static int Main()
    {
        var number = new Number();
        number.IsLong = true;
        unsafe
        {
            number.Long = 4294967338L;
            return number.Int;
        }
    }
}
```

- `[Pack(n)]` limits the alignment of the fields, and of the struct itself, to 1, 2, 4, or 8 bytes. `Header` takes 5 bytes instead of 8.
- `[Offset(n)]` sets how many bytes from the start of the struct a field is. Either all fields have it or none. The offset must suit the alignment of the field's type, which `[Pack(n)]` can lower. If fields share bytes, those whose type has no zero value need an initializer.
- Fields may share bytes, like those of a C union. Such fields can only be used in an `unsafe` block, and a struct with any has no `==`. A variable of such a struct must be assigned as a whole, for example with `new Number()`, before its shared fields.

`[Import]`, `[Blocking]`, `[Pack]`, `[Offset]`, [`[Test]`](#tests), [`[Bench]`](#benchmarks), and two for [library packages](#library-packages), `[Language]` and `[Direct]`, are the only attributes. Programs cannot declare their own.

## Sendable and readonly types

A type is **sendable** if several threads can hold the same value without a data race. The compiler checks this for `where T : ISendable`, for static fields, and for [tasks](#sharing-values-with-tasks).

| Type | Sendable |
|---|---|
| Numbers, `bool`, `()`, and strings | Yes |
| Tuples, structs, unions, and `T?` | If everything in them is |
| Classes and interfaces | If declared `readonly` |
| `Sendable<(A) -> R>` | Yes |
| `(A) -> R` | No, because it may have captured something that can change |
| `Task<T>`, `TaskGroup`, `Channel<T>`, `AtomicInt`, and `AtomicLong` | Yes |
| `Lock<T>` | Yes, even if `T` is not |
| Arrays and slices | No, because their elements can change |
| Type parameters | With `where T : ISendable` |

An error names what is in the way: `'Account' is not sendable, which 'T' requires: its field 'balance' can change.`

### Readonly types

```csharp
readonly class Node<T>(T value, Node<T>? next) where T : ISendable
{
    public readonly T Value = value;
    public Node<T>? Next { get; } = next;
}

readonly struct Range
{
    public readonly int Start;
    public readonly int End;

    public Range(int start, int end)
    {
        Start = start;
        End = end;
    }
}

class Program
{
    static readonly Node<string> Names = new Node<string>("a", new Node<string>("b", null));

    static T Share<T>(T value) where T : ISendable => value;

    static int Main()
    {
        var range = Share(new Range(2, 44));
        if (Share(Names).Next == null)
        {
            return 0;
        }
        return range.End - range.Start;
    }
}
```

Nothing that can be reached from an object of a `readonly class` ever changes. The compiler checks that:

- Every field is `readonly` and has a sendable type, and no property that stores its value has a setter. A `readonly struct` has the same rule.
- The base class is readonly too, and so is every derived class. Otherwise, an object that can change could pass for one that cannot.
- Constructors use `this` only to access the fields and automatic properties of their own class. Passing it on or calling a method would show the object before it is complete.

A `readonly interface` can only be implemented by readonly classes and structs, and extended by readonly interfaces. A readonly type can implement any interface, but values of an interface that is not readonly are not sendable.

### Sendable functions

```csharp
class Program
{
    static Sendable<(int) -> int> Adder(int amount) => x => x + amount;

    static int Apply((int) -> int change, int value) => change(value);

    static int Main()
    {
        return Apply(Adder(2), 40);
    }
}
```

`Sendable<...>` around a function type stands for functions that threads can share. A lambda can become one if every variable it captures has a sendable type and is never assigned after its declaration. If one is assigned again, copy it to a new variable and capture that. Using a member of the object around the lambda captures `this`, whose type must then be sendable.

A sendable function converts to the plain function type, but not the other way around. Its parameters and result can have any type.

## Async functions and tasks

```csharp
class Program
{
    static async Task<int> Fetch(int id)
    {
        await Task.Delay(100);
        return id * 10;
    }

    static async Task<int> Main()
    {
        var first = Fetch(1);          // Starts at once.
        var second = Fetch(2);         // Runs at the same time.
        return await first + await second + 12;
    }
}
```

An `async` function returns a `Task<T>`, which stands for work that may not be done yet. `Task` is short for `Task<()>`, for work without a result. Inside the function, `return` takes the `T` itself.

Calling the function runs it, on the caller's thread, until it has to wait for the first time. Then the caller goes on. `await task` pauses the function around it until the task ends, and has the value of its result. Other tasks run in the meantime. A finished task can be awaited any number of times.

- `await` binds like `-x`, so `await a + await b` adds two results. To use a member of a result, write `(await f()).X`.
- Lambdas can be async too: `async x => await Fetch(x) + 1`.
- A task that nothing uses is an error, because a forgotten `await` is a common bug. If only its group should wait for it, write `_ = Fetch(1);`.
- `await` is an error outside async functions and lambdas, and in a `fixed` block.
- An abstract or interface method is declared without `async`, as `Task<int> F();`.
- The program ends once every task has ended, even if `Main` returns earlier.

### Threads

Tasks share a pool of threads, one for each processor core. The environment variable `AVA_THREADS` changes the number for a compiled program. After an `await`, a function may go on on another thread. That never matters to the function itself, and the [rules for sharing](#sharing-values-with-tasks) rule out data races.

Calling an async function does not use another thread until it first waits. To calculate in parallel, use [`group.Run`](#groups).

A thread runs a task until its next `await`. Tasks that calculate for long on every thread therefore hold up the others. `await Task.Delay(0)` lets them run. Calls of C functions that may wait should be marked [`[Blocking]`](#calling-c), which lets another thread run tasks in the meantime.

### Functions for tasks

| Function | What it does |
|---|---|
| `Task.Delay(milliseconds)` | Ends after that time |
| `Task.Timeout(milliseconds, f)` | Runs `f`, and [cancels](#cancellation) it if it takes too long |
| `Task.CheckCanceled()` | Has always ended, so awaiting it only checks for [cancellation](#cancellation) |
| `Task.UntilReadable(descriptor)`, `Task.UntilWritable(descriptor)` | Waits for a [file descriptor](#file-descriptors) |
| `task.Outcome()` | Ends with the task, as `Some(result)`, or `None` if it was canceled |

### Sharing values with tasks

A task that is not awaited at once goes on while its caller does. Everything it takes must then be [sendable](#sendable-and-readonly-types): the arguments, the object of a method, what a function value captured, and the result. If the call itself is awaited, the caller is paused, so any value is fine.

```csharp
class Account
{
    long balance;

    public long Balance => balance;

    public async Task Add(long amount)
    {
        await Task.Delay(1);
        balance = balance + amount;
    }
}

class Program
{
    static async Task<int> Main()
    {
        var account = new Account();
        await account.Add(42L);              // Fine: awaited at once.
        // var task = account.Add(1L);       // Error: 'Account' is not sendable.
        return (int)account.Balance;
    }
}
```

This also applies to a call in a lambda that only passes the task on. Write `async () => await account.Add(1L)` instead of `() => account.Add(1L)`.

Generic code cannot see that calling a `() -> R` starts a task if `R` is a task. Such code therefore only accepts functions that share nothing but sendable values. Declare the parameter as `() -> Task<R>` to accept every async function. For the same reason, an async method cannot implement an interface method that is declared to return a type parameter.

### Groups

```csharp
class Program
{
    static int Sum(int from, int to)
    {
        var sum = 0;
        while (from < to)
        {
            sum = sum + from;
            from = from + 1;
        }
        return sum;
    }

    static async Task<int> Main()
    {
        var total = await TaskGroup.Open(async group =>
        {
            var left = group.Run(() => Sum(0, 5));
            var right = group.Run(() => Sum(5, 9));
            return await left + await right;
        });
        return total + 6;
    }
}
```

Every task belongs to a group, and a group waits for all of its tasks. No task can therefore be forgotten or outlive the code that depends on it. `TaskGroup.Open(f)` creates a group, passes it to `f`, and ends when `f` and all tasks of the group have. The result is that of `f`.

- **`group.Run(f)`** adds a task that calls an ordinary function, usually on another thread and at the same time as the code that follows.
- **`group.RunAsync(f)`** does the same for a function that returns a task.
- Calling an async function adds its task to the group of the task that calls it. The function given to `Open` belongs to the group around the new one.
- Both functions must be [sendable](#sendable-functions), and so must their results.
- Using a group that has ended panics.

### Cancellation

```csharp
class Program
{
    static async Task<int> Slow()
    {
        await Task.Delay(60000);
        return 1;
    }

    static async Task<int> Main()
    {
        var late = await Task.Timeout(10, () => Slow());

        var canceled = await TaskGroup.Open(async group =>
        {
            var task = group.RunAsync(() => Slow());
            group.Cancel();
            return await task.Outcome();
        });

        return (late, canceled) switch
        {
            (None, None) => 42,
            _ => 0,
        };
    }
}
```

`group.Cancel()` cancels the tasks of a group and of the groups inside it. A canceled task stops at its next `await`, or at the one where it is paused. It leaves the function there as `return` does, so [`using`](#cleanup-with-using) cleans up. A task that finishes before it reaches an `await` keeps its result.

- If the awaited task has finished with a result that can hold something `IDisposable`, such as an open file, the `await` still gives it to the canceled task. Otherwise nobody could clean it up. That includes a `Result`, tuple, struct, array, or generic type with such a type in it. The task stops at its next other `await`.
- Awaiting a canceled task cancels the task that awaits it. `task.Outcome()` gives `None` instead.
- If the function given to `TaskGroup.Open` is canceled, so is the rest of its group.
- `Task.Timeout` waits until the canceled function has cleaned up. It gives `None`, or `Some(result)` if the function still finished.
- Code that calculates for long can call `await Task.CheckCanceled()` now and then. For `Task.Timeout` to notice the time in such code, there must be more than one thread.
- If `Main` is canceled, the program prints `Error: Main was canceled` to stderr and exits with 1.

`Dispose()` cannot use `await`.

### File descriptors

```csharp
class Program
{
    [Import("pipe2")]
    static extern int Pipe(int* ends, int flags);

    [Import("read")]
    static extern long Read(int descriptor, byte* buffer, ulong size);

    [Import("write")]
    static extern long Write(int descriptor, byte* buffer, ulong size);

    static async Task<int> Receive(int descriptor)
    {
        var buffer = new byte[1];
        while (true)
        {
            await Task.UntilReadable(descriptor);
            unsafe
            {
                fixed (byte* start = buffer)
                {
                    if (Read(descriptor, start, 1UL) == 1L) { return (int)buffer[0]; }
                }
            }
        }
    }

    static async Task<int> Main()
    {
        var ends = new int[2];
        unsafe { fixed (int* start = ends) { Pipe(start, 2048); } }   // 2048 is O_NONBLOCK.
        var received = Receive(ends[0]);
        var message = new byte[1](42);
        unsafe { fixed (byte* start = message) { Write(ends[1], start, 1UL); } }
        return await received;
    }
}
```

For sockets, there is a [library](#network). Tasks can also wait for the descriptors that C functions use, without holding up a thread. `Task.UntilReadable(descriptor)` ends when there is something to read, and `Task.UntilWritable(descriptor)` when there is room to write.

- Open the descriptor in nonblocking mode, and try again if a call finds nothing to do after all. Another task may have been faster.
- Both also end if the other side has closed the connection or something is wrong with the descriptor. The next call that uses it then reports that.
- Ordinary files are always ready, so waiting for them does nothing. Reading them can still take time, so mark such calls `[Blocking]`. The [library](#files-and-the-console) does that.
- Do not close a descriptor while a task waits for it. The task might never go on.

### Locks

```csharp
using Ava.Threading;

class Scores
{
    int best;

    public int Best => best;

    public void Add(int score)
    {
        if (score > best) { best = score; }
    }
}

class Program
{
    static async Task<int> Main()
    {
        var scores = new Lock<Scores>(() => new Scores());
        await TaskGroup.Open(async group =>
        {
            _ = group.Run(() => { scores.With(s => s.Add(30)); return 0; });
            _ = group.Run(() => { scores.With(s => s.Add(42)); return 0; });
        });
        return scores.With(s => s.Best);
    }
}
```

A `Lock<T>` lets tasks share an object that can change. It creates the object itself, and only one thread or task at a time can use it. The result is that of the function.

| Function | For |
|---|---|
| `lock.With(s => ...)` | Ordinary code. The function cannot use `await`. The thread waits until the lock is free, so keep the function short. |
| `await lock.WithAsync(async s => ...)` | Async code. The function can use `await`. Only the task waits, and threads run others in the meantime. |

Both can be used with the same lock. The kind of lock can be given when it is created, as in `new Lock<Scores>(() => new Scores(), LockKind.Fair)`:

| Kind | Best for |
|---|---|
| `LockKind.Standard` | Most uses, and the default. Threads that wait for long go to sleep. |
| `LockKind.Spin` | Functions of a few instructions. Threads that wait keep trying and never sleep. It cannot be used with `WithAsync`, which panics. |
| `LockKind.Fair` | When nobody may wait much longer than the others. Whoever asked first gets it first, which is slower if many want the lock. |

- The functions must be [sendable](#sendable-functions), and so must their results. The object can therefore not get out.
- Using a lock again inside its own `With` or `WithAsync` panics, also from a task that is started inside. If that task belongs to a group from outside, it waits forever instead.
- A canceled task stops waiting for a lock. One that has the lock gives it back once its function has ended.
- `WithAsync` keeps the lock until every task that the function started has ended.
- Two tasks that take the same two locks in opposite orders can wait for each other forever. This is not always detected.

### Channels

```csharp
using Ava.Threading;

class Program
{
    static async Task<int> Main()
    {
        var channel = new Channel<int>(2);
        return await TaskGroup.Open(async group =>
        {
            _ = group.RunAsync(async () =>
            {
                await channel.Send(20);
                await channel.Send(21);
                await channel.Send(1);
                channel.Close();
                return 0;
            });
            var sum = 0;
            while (await channel.Receive() is Some(var value))
            {
                sum = sum + value;
            }
            return sum;
        });
    }
}
```

A `Channel<T>` passes values from task to task, in order. The number is how many values it holds at most, and must be at least 1. `T` must be sendable.

| Function | Result |
|---|---|
| `await channel.Send(value)` | Waits while the channel is full. `true`, or `false` if the channel is closed and did not take the value. |
| `await channel.Receive()` | Waits while the channel is empty. `Some(value)`, or `None` once it is closed and empty. |
| `channel.Close()` | Ends every `Send` that waits, with `false`. Values in the channel can still be received. |

Each value goes to one receiver. If a task is canceled just as it receives a value, that value is lost.

### Atomic numbers

```csharp
using Ava.Threading;

class Program
{
    static async Task<int> Main()
    {
        var count = new AtomicInt(0);
        await TaskGroup.Open(async group =>
        {
            _ = group.Run(() => count.Add(40));
            _ = group.Run(() => count.Add(2));
        });
        return count.Load();
    }
}
```

`AtomicInt` and `AtomicLong` are numbers that threads can change at the same time.

| Function | What it does |
|---|---|
| `Load()` and `Store(value)` | Reads or replaces the number |
| `Add(amount)` | Adds, and returns the new number. Panics on overflow. |
| `CompareExchange(expected, value)` | Replaces the number only if it is the expected one, and returns whether it was |

## Collections

`Ava.Collections` has collections that grow as needed:

```csharp
using Ava.Collections;

class Program
{
    static int Main()
    {
        var numbers = new List<int>(new int[] { 3, 1 });
        numbers.Add(2);
        numbers.Sort((a, b) => a < b);

        var ages = new Dictionary<string, int>();
        ages["Ada"] = 36;
        ages["Bob"] = numbers[2];
        ages["Bob"] += 1;
        var sum = 0;
        foreach (var (name, age) in ages)
        {
            sum += age;
        }
        return ages.Get("Eve") switch { Some(var age) => age, None => sum + 2 };
    }
}
```

| Type | Contents | Members besides `Count`, `Clear()`, and `foreach` |
|---|---|---|
| `List<T>` | Elements in order | `list[i]`, `Get(i)`, `Add`, `AddRange(array)`, `Insert(i, item)`, `RemoveAt(i)`, `Remove(item)`, `Contains`, `IndexOf`, `Sort`, `Reverse`, `ToArray` |
| `Dictionary<K, V>` | Values that are found by their keys | `dictionary[key]`, `Get(key)`, `Contains(key)`, `Remove(key)` |
| `HashSet<T>` | Values without duplicates | `Add`, `Contains`, `Remove` |
| `Queue<T>` | Gives back first what was added first | `Enqueue`, `Dequeue`, `Peek`, `Get(i)` |
| `Stack<T>` | Gives back first what was added last | `Push`, `Pop`, `Peek` |

- Brackets panic if there is no such element or key. `Get`, `Dequeue`, `Pop`, `Peek`, and `IndexOf` return an `Option` instead. Assigning `dictionary[key]` adds the key if it is new.
- Dictionaries and sets keep the order in which their keys were added. A new value for a key does not move it.
- Keys, and what `Contains`, `IndexOf`, and `Remove` look for, must meet [`IEquatable`](#constraints).
- `Sort` takes a function that says whether its first value belongs before the second. Equal elements keep their order.
- `foreach` panics if the body adds, removes, or moves elements. It can assign new values to those that are there.
- Tasks cannot share collections, because these can change. Put them in a [`Lock`](#locks), as in `new Lock<List<int>>(() => new List<int>())`.

## Files and the console

```csharp
using Ava.IO;

class Program
{
    static Result<int, FileError> CountLines(string path)
    {
        File.WriteText(path, "one\ntwo\n")?;
        using (var file = File.Open(path, FileMode.Append)?)
        {
            file.Write("three".ToBytes()[..])?;
        }
        var count = File.ReadText(path)?.Split('\n').Length;
        File.Delete(path)?;
        return Ok(count);
    }

    static int Main()
    {
        return CountLines("/tmp/ava-example.txt") switch
        {
            Ok(var count) => count + 39,
            Err({ Kind: FileErrorKind.NoSpace }) => 1,
            Err(var error) => 2,
        };
    }
}
```

These functions of `File` open and close the file themselves:

| Function | Result |
|---|---|
| `File.ReadText(path)` | A `string`. A file that is not valid UTF-8 is an error |
| `File.ReadBytes(path)` | A `byte[]` |
| `File.WriteText(path, text)`, `File.WriteBytes(path, bytes)` | Nothing. They create the file or replace what is in it |
| `File.Delete(path)` | Nothing. Directories cannot be deleted |
| `File.Exists(path)` | A `bool`, which is also `true` for a directory |
| `File.Move(from, to)` | Nothing. It also moves directories. If there is something with the new name, that is an error |
| `File.Copy(from, to)` | Nothing. The copy has the same permissions. If there is something with its name, that is an error |

`File.Open(path, mode)` gives a `File` to read or write in pieces. It must be closed, for which there is [`using`](#cleanup-with-using). `file.Read(slice)` fills a slice of bytes as far as it can and returns how many there were, or 0 at the end. `file.Write(slice)` writes all of a slice.

| Mode | What it does |
|---|---|
| `FileMode.Read` | Reads a file that exists |
| `FileMode.Write` | Creates the file, or empties the one that exists |
| `FileMode.Append` | Creates the file, or adds to its end |
| `FileMode.CreateNew` | Creates the file, which must not exist |

- **Errors:** all but `Exists` return a `Result` with a `FileError`. It has a `Path`, a `Message()` such as `a.txt: No such file or directory`, and a `Kind`: `NotFound`, `AlreadyExists`, `AccessDenied`, `IsDirectory`, `NotEmpty`, `NoSpace`, `NotText`, or `Other`.
- **Async:** each function has a second form, such as `await File.ReadTextAsync(path)` and `await file.ReadAsync(slice)`. The ordinary form holds up only the task that calls it, while others go on. With the async form, that task can go on too, or wait for several files at once. If the result is not [sendable](#sharing-values-with-tasks), as for `ReadBytesAsync` and `OpenAsync`, it must be awaited at once.
- **Cancellation** does not interrupt an operation that has begun. The canceled task ends after it.

### Directories, paths, and the environment

```csharp
using Ava.IO;

class Program
{
    static Result<int, FileError> CountFiles(string path)
    {
        Directory.Create(Path.Join(path, "inner"))?;
        File.WriteText(Path.Join(path, "a.txt"), "")?;
        var count = 0;
        foreach (var entry in Directory.List(path)?)
        {
            if (entry.Kind == EntryKind.File && Path.Extension(entry.Name) == ".txt")
            {
                count++;
            }
        }
        Directory.DeleteAll(path)?;
        return Ok(count);
    }

    static int Main() => CountFiles("/tmp/ava-example-directory") switch { Ok(var count) => count + 41, Err(_) => 1 };
}
```

| Function | Result |
|---|---|
| `Directory.List(path)` | A `DirectoryEntry[]`, sorted by name. Each has a `Name` and a `Kind`: `File`, `Directory`, `Link`, or `Other` |
| `Directory.Create(path)` | Nothing. It also creates missing directories above it, and does nothing if it exists |
| `Directory.Delete(path)` | Nothing. The directory must be empty |
| `Directory.DeleteAll(path)` | Nothing. It deletes everything in the directory as well, but not what links lead to |
| `Directory.Exists(path)` | A `bool` |
| `Path.Join(a, b)` | Both with one `/` between them |
| `Path.Name(path)`, `Path.Parent(path)` | What comes after the last `/`, and what comes before it |
| `Path.Extension(path)` | The end of the name with its point, such as `.txt`, or an empty text |
| `Environment.Get(name)` | An `Option<string>` with the environment variable |

The functions of `Directory` have async forms too, such as `await Directory.ListAsync(path)`. Those of `Path` only work with the text and look at no files.

### The console

`Console` is for the program's own input and output:

```csharp
using Ava.IO;

class Program
{
    static Result<(), FileError> Main()
    {
        while (Console.ReadLine()? is Some(var line))
        {
            Console.WriteLine("You wrote: " + line);
        }
        return Ok(());
    }
}
```

| Function | What it does |
|---|---|
| `Console.Write(text)`, `Console.WriteLine(text)` | Writes text, or a line. For numbers, use `ToString()` |
| `Console.WriteError(text)` | Writes a line to the error output |
| `Console.ReadLine()` | Returns the next line without its end, or `None` after the last. Input that is not valid UTF-8 is an error |

Each call writes at once. For many small pieces, it is faster to join them with a `TextBuilder` first.

## Time

```csharp
using Ava.Time;

class Program
{
    static async Task<int> Main()
    {
        var watch = new Stopwatch();
        await Task.Delay(5);
        var date = DateTime.FromUnixMilliseconds(1798466400000L);
        if (watch.Milliseconds >= 5 && date.ToString() == "2026-12-28T14:00:00.000Z")
        {
            return date.Day + date.Hour;
        }
        return 0;
    }
}
```

- A **`Stopwatch`** starts when it is created. `Milliseconds` and `Nanoseconds` say how long ago that was, both as a `long`. Changing the computer's clock does not affect it.
- **`DateTime.Now()`** is the current date and time in UTC, with `Year`, `Month`, `Day`, `Hour`, `Minute`, `Second`, and `Millisecond`. There are no other time zones yet.
- `UnixMilliseconds` counts from the start of 1970. Use it to store, compare, and subtract dates.

## Network

```csharp
using Ava.Net;

class Program
{
    static async Task<Result<(), NetworkError>> Echo(TcpStream stream)
    {
        using var own = stream;
        var buffer = new byte[4096];
        while (true)
        {
            var count = (await own.Read(buffer[..]))?;
            if (count == 0)
            {
                return Ok(());
            }
            (await own.Write(buffer[..count]))?;
        }
    }

    static async Task<Result<int, NetworkError>> Run()
    {
        using var listener = TcpListener.Listen("127.0.0.1:0")?;
        using var client = (await TcpStream.Connect(listener.LocalAddress.ToString()))?;
        _ = Echo((await listener.Accept())?);
        (await client.Write(new byte[1](42)[..]))?;
        var answer = new byte[1];
        (await client.Read(answer[..]))?;
        return Ok((int)answer[0]);
    }

    static async Task<int> Main() => await Run() switch { Ok(var number) => number, Err(_) => 1 };
}
```

| Function | Result |
|---|---|
| `TcpListener.Listen(address)` | A `TcpListener`, to which others can connect |
| `await listener.Accept()` | A `TcpStream` for the next connection |
| `await TcpStream.Connect(address)` | A `TcpStream`. It tries every address that a name has |
| `await stream.Read(slice)` | How many bytes it put into the slice, which is at least one. 0 means that the other side has finished |
| `await stream.Write(slice)` | Nothing. It writes everything |
| `UdpSocket.Bind(address)` | A `UdpSocket`, for single messages, which can get lost |
| `await socket.SendTo(slice, address)` | Nothing. The address is an `Address` |
| `await socket.ReceiveFrom(slice)` | The size of the next message, and the `Address` of who sent it. One that does not fit is an error and is lost |
| `await Address.Find(address)` | An `Address`, which can be compared and be the key of a dictionary. It has a `Port` |

- **Addresses** are text such as `"127.0.0.1:80"`, `"[::1]:80"`, or `"example.com:80"`. `"0.0.0.0:80"` stands for all networks of the computer. With port 0, the system chooses a free one for listeners and UDP sockets. `LocalAddress` tells which. A stream has a `RemoteAddress`.
- **Errors:** everything here returns a `Result` with a `NetworkError`. It has the `Address` as text, a `Message()`, and a `Kind`: `InvalidAddress`, `NotFound`, `Refused`, `Unreachable`, `TimedOut`, `Disconnected`, `AddressInUse`, `AccessDenied`, `TooLong`, `Closed`, or `Other`.
- **Closing:** all three types are `IDisposable`. Closing one while other tasks use it is safe, and gives them an error of the kind `Closed`.
- **Sharing:** tasks can share all three, for example to read in one and write in another. If two write to a stream at the same time, their bytes can mix.
- **Servers:** call the function for a new connection directly, as with `_ = Echo(...)`, so that its `using` closes the connection in any case. `group.RunAsync` does not call a function any more once the group is canceled.
- **Time limits:** use `Task.Timeout`. A canceled `Read`, `Write`, or `ReceiveFrom` may already have moved some bytes, so close a stream after that. Looking up a name goes on after its task is canceled, and the program ends only after that.

## Panics

A panic is for bugs. It prints a message to stderr and aborts the program without any cleanup. It cannot be caught. These panic:

- `panic()`, which can stand wherever a value is expected;
- integer overflow and casts that do not fit, or that no enum member matches;
- remainder by zero;
- an index or range out of bounds;
- a negative array length;
- passing C a string that contains a zero character;
- running out of heap memory, or of file descriptors that the system can watch;
- in unsafe code, a negative allocation size or a disposed arena;
- a negative delay, or using a task group that has ended;
- a channel without room for a value;
- reading from a [file](#files-and-the-console) or [stream](#network) into an empty slice;
- using a file that is closed, or console output that cannot be written;
- a missing element or key of a [collection](#collections), or a change to one during `foreach`;
- a failed check of [`Ava.Testing`](#tests);
- using a lock again while having it, or `WithAsync` with a spin lock;
- tasks that all wait for each other, unless a thread that C code created is registered and could still end the wait.

Running out of stack, for example through endless recursion, also ends the program, but as a segmentation fault without a message.

## Library packages

The library is written in Ava. Its packages are folders in `library`, next to the compiler, and are compiled together with every program that uses them:

| Package | Contents |
|---|---|
| `ava/core` | `Option`, `Result`, `IError`, `IDisposable`, `Ava.Memory`, `Ava.Text`, and functions for strings |
| `ava/tasks` | `Task`, `TaskGroup`, and `Ava.Threading` |
| `ava/std` | [`Ava.Collections`](#collections), [`Ava.IO`](#files-and-the-console), [`Ava.Net`](#network), [`Ava.Time`](#time), and `Ava.Testing` |

They are always available, so projects need not list them. Programs can [replace](#replacing-packages) them. Like all packages, they let others use their `public` types and members, but not their `internal` ones.

Some syntax needs a type from the library. An attribute tells the compiler which one that is, whatever its name is:

| Attribute | Type | Needed for |
|---|---|---|
| `[Language("Option")]` | A union of `Some(T value)` and `None` | `value?` |
| `[Language("Result")]` | A union of `Ok(T value)` and `Err(E error)` | `value?` and `Main` |
| `[Language("Error")]` | An interface with `string Message();` | Errors that `Main` returns |
| `[Language("Disposable")]` | An interface with `void Dispose();` | `using` |
| `[Language("Task")]` | A sealed class with one type parameter | `async` and `await` |
| `[Language("Scheduler")]` | A class | Running tasks |
| `[Language("Text")]` | A class | Joining and slicing strings, `foreach` over them, and `ToString()` |
| `[Language("Benchmark")]` | A class with `static long NextBatch()` | `ava bench` |
| `[Language("Arguments")]` | A class with `static string[] Create()` | `Main` with a parameter |

A program can have only one type for each of these, and the compiler checks that it has what is needed. The best examples of what `Task`, `Scheduler`, and `Text` must have are those in `library/tasks` and `library/core`.

C functions whose names start with `ava_` belong to Ava's runtime. Unlike others, they can take and return objects. `[Direct]` calls one without preparing for a garbage collection, so it is only for those that return at once and never call back. They cannot return numbers of less than 32 bits.

## Not available yet

- Starting other programs and encrypted connections without calling C, and more of a standard library
- Formatting numbers, as with a fixed number of digits
- Functions such as square roots, and names for values such as infinity
- Constants
- `do` and the `switch` statement
- `?:`, `??`, `?.`, and `++` within expressions
- Text with values in it, as in `$"{x}"`
- Default and named arguments, and `ref` and `out` parameters
- Nested types and user-defined operators
- Pointers to variables (`&x`)
