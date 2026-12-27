# The Ava language

Ava is a compiled, garbage-collected language with C#-like syntax. This document describes what the compiler accepts today. `DESIGN.md` records the decisions behind it and what is planned; [Not available yet](#not-available-yet) lists the most noticeable gaps.

- [Programs](#programs)
- [Lexical structure](#lexical-structure)
- [Types](#types)
- [Variables and statements](#variables-and-statements)
- [Expressions](#expressions)
- [Functions](#functions)
- [Classes](#classes)
- [Structs](#structs)
- [Properties](#properties)
- [Inheritance](#inheritance)
- [Interfaces](#interfaces)
- [Null safety](#null-safety)
- [Arrays and slices](#arrays-and-slices)
- [Tuples](#tuples)
- [Generics](#generics)
- [Option, Result, and errors](#option-result-and-errors)
- [Patterns and switch](#patterns-and-switch)
- [Function types and lambdas](#function-types-and-lambdas)
- [Unsafe code and calling C](#unsafe-code-and-calling-c)
- [Struct layout](#struct-layout)
- [Panics](#panics)
- [Not available yet](#not-available-yet)

## Programs

A program is one `.ava` file of classes, structs, and interfaces, in any order. Exactly one of them has a static `Main` without parameters.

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
dotnet run --project src/Compiler.Cli -- build Program.ava -o Program
./Program
echo $?   # 42
```

`Main` returns one of these:

| Return type | Exit code |
|---|---|
| `int` | The returned value, of which Linux keeps the low 8 bits |
| `void` | 0 |
| `Result<(), E>` | 0 for `Ok(())`. For `Err(e)`, prints `Error: ` and `e.Message()` to stderr and exits with 1. `E` must implement `IError`. |

There is no input or output yet other than through [C functions](#unsafe-code-and-calling-c).

## Lexical structure

- Comments are `// to the end of the line` or `/* between markers */`. Block comments do not nest.
- Names consist of ASCII letters, digits, and `_`, and do not start with a digit.
- Integer literals are decimal. Without a suffix they are `int`; `U`, `L`, and `UL` (in any case and order) make them `uint`, `long`, and `ulong`.
- String literals are written in double quotes, with the escapes `\n`, `\r`, `\t`, `\0`, `\"`, and `\\`.
- `true`, `false`, and `null` are literals.

## Types

| Type | Kind | Description |
|---|---|---|
| `sbyte`, `short`, `int`, `long` | value | Signed integers of 8, 16, 32, and 64 bits |
| `byte`, `ushort`, `uint`, `ulong` | value | Unsigned integers of 8, 16, 32, and 64 bits |
| `bool` | value | `true` or `false` |
| `()` or `void` | value | The unit type, whose only value is `()` |
| `(A, B)` | value | [Tuple](#tuples) |
| `struct` types | value | [Structs](#structs) |
| `Option<T>`, `Result<T, E>` | value | [Optional values and errors](#option-result-and-errors) |
| `Slice<T>` | value | A [view of part of an array](#arrays-and-slices) |
| `string` | reference | Immutable UTF-8 text |
| `T[]` | reference | [Array](#arrays-and-slices) |
| `class` and `interface` types | reference | [Classes](#classes) and [interfaces](#interfaces) |
| `(A, B) -> R` | reference | [Function](#function-types-and-lambdas) |
| `T?` | reference | A reference that may be [null](#null-safety) |

Assigning a value type copies it. Assigning a reference type copies the reference.

### Zero values

Numbers, `bool`, and nullable references have a zero value: `0`, `false`, and `null`. The zero value of an `Option` is `None`, and that of a `Slice` is empty. `Result` has none. Structs and tuples made only of such types have one too. Other references have none, because they are never null. Whatever has a zero value may be left out in fields, `new S()`, and `new T[n]`.

### Equality and hashing

`==`, `!=`, and `value.GetHashCode()` compare or hash:

- numbers, `bool`, and strings by value;
- structs and tuples field by field;
- classes, interfaces, and arrays by identity.

Slices and functions have neither. Neither does a struct or tuple that contains one.

### Conversions

These happen implicitly:

- An integer widens to a type that can hold all its values, such as `int` to `long` or `byte` to `int`.
- An `int` literal becomes any integer type that can hold it, so `byte b = 200;` compiles and `byte b = 256;` does not.
- A class converts to its base classes and to the interfaces it implements.
- `T` converts to `T?`.
- A tuple converts element by element.

A cast such as `(byte)x` converts between any two integer types and panics if the value does not fit. A struct needs a cast to become an interface, as in `(IShape)rectangle`, because that copies it into a new object.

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

`var` takes the type of the value. A variable must be assigned on every path before it is read. A name cannot be declared again in the same function while an earlier declaration is in scope. `_` discards a value.

Assignment is a statement, not an expression.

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

Braces are always required, and conditions must be `bool`. A call, `new`, `value?`, or `panic()` can be a statement of its own.

## Expressions

From the tightest binding to the loosest:

| Operators | Meaning |
|---|---|
| `x.M`, `f(x)`, `a[i]`, `a[i..j]`, `x?` | Member, call, element, slice, propagation |
| `-x`, `!x`, `(T)x` | Negation, logical not, cast |
| `x switch { ... }` | [Switch](#patterns-and-switch) |
| `*`, `/`, `%` | Multiplication, division, remainder |
| `+`, `-` | Addition, subtraction |
| `<`, `<=`, `>`, `>=`, `is` | Comparison, [type and pattern tests](#patterns-and-switch) |
| `==`, `!=` | Equality |
| `&&` | Logical and, evaluating the right side only if needed |
| <code>&#124;&#124;</code> | Logical or, evaluating the right side only if needed |
| `x => e` | [Lambda](#function-types-and-lambdas) |

Arithmetic on types smaller than `int` gives an `int`. Mixed operands use the type that fits both: `int` with `long` gives `long`, and `int` with `uint` gives `long`. `ulong` does not mix with signed types, except for literals.

Arithmetic never wraps around:

- A result that does not fit its type panics.
- `x / 0` is `0`.
- `x % 0` panics.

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

Members are private unless marked `public`, `internal`, or `protected`. A program is a single file for now, so `internal` means the same as `public`.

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
- **`readonly` fields** can be assigned only during construction. What they refer to can still change.
- **Static fields** must be `readonly`, have an initializer, and have a type that is [`sendable`](#constraints). They are initialized before `Main`, in the order that their dependencies require. A cycle is an error.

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

## Properties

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
    static bool Contains<T>(T[] items, T wanted) where T : equatable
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

`where T : IShape, equatable, sendable` limits the type arguments and allows more in the body:

| Constraint | Allows |
|---|---|
| An interface | Calling its members |
| `equatable` | `==`, `!=`, and `GetHashCode()` |
| `sendable` | Use where a `sendable` type is needed, such as in static fields |

Numbers, `bool`, strings, and `()` are `sendable`, as are tuples, structs, `Option`, and `Result` made of them.

## Option, Result, and errors

`Option<T>` is `Some(value)` or `None`. `Result<T, E>` is `Ok(value)` or `Err(error)`. These names are built in.

```csharp
class NotFound(string what) : IError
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

`IError` is a built-in interface with the method `string Message()`. There are no exceptions.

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
| `5`, `"a"`, `true` | An equal value; only literals are allowed |
| `< 5`, `<= 5`, `> 5`, `>= 5` | Numbers in that range |
| `null`, `not null` | Null, or anything else |
| `Some(p)`, `None`, `Ok(p)`, `Err(p)` | That case, if its content matches |
| `(p, q)` | Tuples whose elements match |
| `{ Side: p }`, `Square { Side: p } s` | Objects whose fields or properties match, optionally of a type |

Variables of a pattern can be used wherever the match is known to have succeeded.

A `switch` must cover every value, and the compiler names one that is missing. It can tell for numbers, `bool`, null, `Option`, `Result`, and tuples of these. Other types, including classes, always need a case that matches anything. A case that can never be reached is an error, and a case with a `when` guard does not count as covering anything.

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

## Unsafe code and calling C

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

A `static extern` function with `[Import("name")]` stands for the C function of that name. The compiler cannot check that its signature is the one C has, so it can only be called in an `unsafe` block.

| Ava type | C type |
|---|---|
| `sbyte`, `short`, `int`, `long`, `byte`, `ushort`, `uint`, `ulong` | `int8_t` to `int64_t`, `uint8_t` to `uint64_t` |
| `bool` | `bool` |
| Structs and tuples made only of these | A struct with the same fields |
| `void`, only as the result | `void` |
| `string`, `string?`, only as a parameter | `const char *` |
| `(A, B) -> R`, `((A, B) -> R)?`, only as a parameter | `R (*)(A, B)` |

- **Objects** cannot be passed, because the garbage collector moves them.
- **Strings** are copied for the call, with a zero at the end. C must not keep the pointer or free it. A string that itself contains a zero character panics. `null` becomes a null pointer.
- **Functions:** the argument must be the name of a static function that is not generic, or `null` if the parameter allows it. C may keep the pointer and call it at any time, except in a signal handler. A panic in it ends the program.
- **`[Blocking]`** is for a C function that may wait or run for long. Other threads can then collect garbage in the meantime. Without it, they wait until the function returns or calls back.
- **Threads** that C code creates must call `ava_thread_register()` from `ava_runtime.h` before they call an Ava function, and `ava_thread_unregister()` before they exit.
- C code must not jump out of or through Ava code, as `longjmp` and C++ exceptions do.

Object files and libraries to link with are listed after the program:

```sh
ava build Program.ava helper.o libother.a -L /opt/lib -l m
```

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
- `[Offset(n)]` sets how many bytes from the start of the struct a field is. Either all fields have it or none. The offset must suit the alignment of the field's type, which `[Pack(n)]` can lower.
- Fields may share bytes, like those of a C union. Such fields can only be used in an `unsafe` block, and a struct with any has no `==`. A variable of such a struct must be assigned as a whole, for example with `new Number()`, before its shared fields.

`[Import]`, `[Blocking]`, `[Pack]`, and `[Offset]` are the only attributes. Programs cannot declare their own.

## Panics

A panic is for bugs. It prints a message to stderr and aborts the program without any cleanup. It cannot be caught. These panic:

- `panic()`, which can stand wherever a value is expected;
- integer overflow and casts that do not fit;
- remainder by zero;
- an index or range out of bounds;
- a negative array length;
- passing C a string that contains a zero character;
- running out of heap memory.

Running out of stack, for example through endless recursion, also ends the program, but as a segmentation fault without a message.

## Not available yet

- Input and output without calling C, and a standard library
- String operations other than `==`, `!=`, and `GetHashCode()`
- `char`, floating-point numbers, enums, and constants
- `for`, `foreach`, `do`, and the `switch` statement
- `?:`, `+=`, `++`, `??`, `?.`, and bitwise operators
- Hexadecimal literals and digit separators
- Default and named arguments, and `ref` and `out` parameters
- Nested types and user-defined operators
- `using`, raw pointers, and `unsafe` functions
- Threads and `async`
- Programs of more than one file, namespaces, and packages
