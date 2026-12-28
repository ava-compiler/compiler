# Proposal: projects, packages, and the library (step 11)

Approved on 2026-12-28 as recommended, and recorded in `DESIGN.md` as D191–D204. "Already decided" refers to `DESIGN.md`.

## At a glance

```text
game/
  ava.jsonc            The project file
  ava.lock             Exact versions, written by the tool
  src/Program.ava
  src/Physics/Body.ava
  tests/BodyTests.ava
```

```csharp
// src/Physics/Body.ava
namespace Game.Physics;

using Ava.Threading;

public union Shape
{
    Circle(int radius),
    Box(int width, int height),
}
```

```sh
ava new game
ava add https://github.com/bob/physics
ava run
ava test
```

Already decided:

- Namespaces, project files, and packages from Git repositories, without a central registry (D20, D30, D49).
- Project files are JSON with comments, and lock files are strict JSON (D57). Versions follow SemVer (D53).
- A program has only one version of each package (D78).
- `internal` means the same package (D81).
- The library's namespaces start with `Ava`. `Ava` itself needs no `using` (D189).
- The library is made of ordinary packages that come installed and can be replaced (D190).
- Each test runs in its own process (D84).

## Questions for you

### 1. How is a namespace written?

**Recommended:** one line at the top of the file, for the whole file. Folders do not matter to the compiler.

```csharp
namespace Game.Physics;

using Ava.Threading;
using Steam = Game.External.Steam;    // A short name, for when two names clash.
```

**Alternative:** also allow C#'s older form with braces, `namespace Game.Physics { ... }`. It allows several namespaces in one file, but indents everything.

### 2. How are types like `Option` declared?

Programs cannot declare them today, so `Option` and `Result` cannot leave the compiler without this.

**Recommended:** a new `union` declaration. Each value is exactly one of the cases, and `switch` checks that all are covered.

```csharp
public union Option<T> { Some(T value), None }

var area = shape switch
{
    Circle(var r) => 3 * r * r,
    Box(var w, var h) => w * h,
};
```

A case can be written without the type's name if only one visible union has a case with that name. Otherwise it is `Shape.Circle(3)`. `Some(1)` and `None` therefore stay as they are.

**Alternative:** extend `enum` so that members can hold values, as Rust and Swift do. This needs no new word, but enums in Ava are numbers that can be cast and passed to C, which would then be true of only some of them.

### 3. How does the compiler find the library's types?

**Recommended:** an attribute that any package can use. A program must have exactly one type for each marker that it needs.

```csharp
[Language("Option")]
public union Option<T> { Some(T value), None }
```

| Marker | Needed for |
|---|---|
| `Option`, `Result` | `?` and the results of `Main` |
| `Error` | Printing what `Main` returns |
| `Disposable` | `using` |
| `Task`, `Scheduler` | `async`, `await` |

The compiler checks that a marked type has the members it needs. Replacing `Option` or `IDisposable` is then easy. Replacing `Task` is possible but hard, because the type must do everything that `async` functions rely on. That list may change between compiler versions.

**Alternative:** fixed names, such as always `Ava.Option`. This is simpler, but a replacement must use the library's namespace.

### 4. How can programs write their own locks and other shared types?

Only the built-in library can declare such classes today, with the word `synchronized` (D137). The library can only become an ordinary package if every package can do this.

**Recommended:** implement `ISendable` in an `unsafe` class. The author promises that threads can share its objects, and `unsafe` shows where to look if that is wrong.

```csharp
public unsafe sealed class SpinLock : ISendable { ... }
```

`synchronized` disappears. Atomic operations on fields become available to `unsafe` code.

**Alternative:** keep this for the library. That is safer, but nobody could replace `Lock<T>` or the scheduler.

### 5. What is in the project file?

**Recommended:**

```jsonc
{
  "name": "https://github.com/alice/game",
  "version": "0.1.0",
  "kind": "program",                          // or "library"
  "ava": "^0.1",                              // The compiler versions it works with
  "link": ["m"],                              // C libraries
  "dependencies": {
    "https://github.com/bob/physics": "^1.2",
    "ava/std": "0.1.3"                        // Optional: another version than the installed one
  },
  "replace": {
    "ava/core": { "path": "../my-core" }      // My own core library
  }
}
```

- `ava/core`, `ava/tasks`, and `ava/std` are always available without being listed. These short names belong to the project and stand for a Git address that we choose before the first release.
- Only the program that is being built can `replace` a package, not the packages it uses. The replacement then applies to all of them, so everyone shares the same `Option`.
- `ava build Program.ava` still works for a single file without a project.

**Alternative:** no `replace`, and a setting that leaves the library out completely. You would then list your own package instead, but packages that use `ava/core` would not work with it.

### 6. How are packages compiled?

**Recommended:** they are distributed as source, and the whole program is compiled at once. Generic code needs this anyway, and it gives the later optimization step the most to work with. If builds become slow, results can be saved per package later.

**Alternative:** compile each package once and link the results. Large programs build faster, but this needs a stable format for compiled packages, which would slow down every change to the language now.

### 7. Which missing basics come first?

A library for text, files, and the network needs parts of the language that do not exist yet.

**Recommended:** build these between the project system and the library: `for`, `foreach`, `+=` and `++`, `char` and string operations, floating-point numbers, and bitwise operators.

**Alternative:** first the library with what there is, then the basics. Something installable would exist sooner, but much of it would have to be rewritten.

### 8. How are extension properties and indexers written?

Extension methods use C#'s older form, with `this` before the first parameter (D193). C# has no such form for properties.

**Recommended:** the same form, with `get` and `set` in place of the body.

```csharp
public class TextExtensions
{
    public static int CountWords(this string text, char separator) { ... }    // text.CountWords(' ')

    public static bool IsBlank(this string text) { get => ...; }              // text.IsBlank

    public static int Total(this Order order)                                 // order.Total = 5
    {
        get => order.Net + order.Tax;
        set => order.Net = value - order.Tax;
    }
}
```

An indexer is named `this`, as in ordinary classes in C#, and has brackets in place of the parentheses:

```csharp
public class SequenceExtensions
{
    public static T this<T>[this IEnumerable<T> sequence, int index] => sequence.ElementAt(index);   // sequence[3]

    public static bool IsEmpty<T>(this IEnumerable<T> sequence) { get => !sequence.Any(); }          // sequence.IsEmpty
}
```

- Classes, structs, and interfaces can then declare indexers of their own too, as in C#: `public T this[int index] { get => ...; set => ...; }`. D38 left these out of the first version, so this would change it.
- For properties and indexers, every type parameter must appear in the type after `this`, because there is no place to write type arguments.
- Any class can contain them. They are available in files that have a `using` for its namespace.
- A member of the type itself always wins over an extension. If two extensions fit equally well, the call is an error.
- They can only use what the type makes visible to them, not its private members.
- The first parameter can be generic, as in `this T[] items`, or allow null, as in `this string? text`.
- `set` is only allowed for classes and interfaces, because a struct is passed as a copy and the change would be lost.
- They can be called in the ordinary way too, as `TextExtensions.CountWords(text, ' ')`. For properties and indexers, there is no such form.

**Alternative:** no extension properties or indexers, only methods, as in C# before version 14.

## Smaller choices

| Choice | Proposal |
|---|---|
| Commands | `new`, `build`, `run`, `test`, `bench`, `add`, `remove`, `restore`, `clean` |
| Where sources are | Every `.ava` file under `src`. Files under `tests` are only used by `ava test`. |
| Where packages are stored | `~/.ava/packages`, checked against the lock file |
| Which version is chosen | The newest that fits all requirements. `ava.lock` keeps it until `ava restore --update`. |
| Installing a package | Never runs any of its code |
| `unsafe` code in packages | `ava add` says which packages contain it |
| Tests | `[Test] static void Adds()`, also `async Task`. A test fails if it panics or returns `Err`. |
| Checks in tests | `Assert.Equal(expected, actual)` and `Assert.True(value)` in `Ava.Testing` |
| Two packages with the same namespace | Allowed. Using a name that both declare is an error until one gets a short name. |
| Several projects in one repository | Yes, each with its own `ava.jsonc`. A shared workspace file comes later. |

## What is in the library packages

| Package | Contents |
|---|---|
| `ava/core` | `Option`, `Result`, `IError`, `IDisposable`, `IEquatable`, `ISendable`, `Sendable`, `Ava.Memory` |
| `ava/tasks` | `Task`, `TaskGroup`, and `Ava.Threading`. Needs `ava/core`. |
| `ava/std` | `Ava.IO`, `Ava.Net`, `Ava.Testing`, collections, and text. Needs both. |

The garbage collector, startup, and the C code below the scheduler stay with the compiler. `IEquatable`, `ISendable`, and `Sendable` are declared in `ava/core`, but the compiler decides which types meet them.

## Order of work

1. **Several files and namespaces,** with `using`. The library stays inside the compiler.
2. **Unions, indexers, and extension members,** and `Option` and `Result` written as unions.
3. **Markers and unsafe `ISendable`,** and the library moved to `.ava` files in package folders next to the compiler. From here on, it is no longer part of the compiler.
4. **Project files, the commands, and tests.**
5. **Packages from Git,** with versions, the lock file, and `replace`. From here on, packages can be installed.
6. **The missing basics** of question 7.
7. **The new library:** collections, text, files, and TCP and UDP.

Each part ends with something that works and can be reviewed. This is much more than step 10, and parts 6 and 7 could become steps of their own.

## Main risks

- **Speed.** `Option` and `Result` are used everywhere, and the compiler treats them specially today. Written as ordinary unions, they must be just as fast. The benchmarks decide.
- **Error messages.** They should keep naming what the program says, not details of the library.
- **Compiler and library drifting apart.** `ava/tasks` relies on how the compiler builds `async` functions. The `ava` field in its project file prevents wrong combinations, and the compiler checks the marked types.
- **Unsafe `ISendable`** lets a package break the promise that safe code has no data races. This cannot be checked, only made visible.
- **Trust.** Packages come from any Git address. The lock file guarantees that you get the same content again, not that the content is harmless.
