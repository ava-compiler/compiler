using Ava.Compiler;
using static Ava.Compiler.Tests.Program;

namespace Ava.Compiler.Tests;

internal static class SendabilityTests
{
    // Programs prove that a type is sendable by passing it to Share, and that it still works by running.
    private const string Share = "static T Share<T>(T x) where T : ISendable { return x; } ";
    private const string Main = "static int Main() { return 0; }";
    private const string Mutable = "class Mutable { public int Value; } ";

    public static readonly (string Name, Action Body)[] All =
    [
        // Readonly classes.
        Accepts("readonly class", "readonly class P(int x, string s) { public readonly int X = x; public string S { get; } = s; }",
            "static int Main() { var p = Share(new P(42, \"a\")); if (p.S == \"a\") { return p.X; } return 0; }"),
        Accepts("readonly class assigned in constructor", "public readonly class P { public readonly int X; public int Y { get; } public P(int x) { X = 1; X = x; this.Y = X + 1; } }",
            "static int Main() { var p = Share(new P(20)); return p.X + p.Y + 1; }"),
        Accepts("readonly class recursion", "readonly class Node(int value, Node? next) { public readonly int Value = value; public readonly Node? Next = next; public int Sum() { var n = Next; if (n == null) { return Value; } return Value + n.Sum(); } }",
            "static int Main() { Node? list = null; var i = 0; while (i < 7) { list = new Node(i * 2, list); i = i + 1; } if (list == null) { return 0; } return Share(list).Sum(); }"),
        Accepts("mutually recursive readonly classes", "readonly class A(B? b) { public readonly B? B = b; } readonly class B(A a, (A, Option<B>) c) { public readonly A A = a; public readonly (A, Option<B>) C = c; }",
            "static int Main() { var a = new A(null); var b = Share(new B(a, (a, None))); var c = Share(new A(b)); if (c.B != null && c.B.A == a) { return 42; } return 0; }"),
        Accepts("readonly generic class", "readonly class Pair<T, U>(T a, U b) where T : ISendable where U : ISendable { public readonly T A = a; public readonly U B = b; public Pair<U, T> Swap() => new Pair<U, T>(B, A); }",
            "static int Main() { var p = Share(new Pair<int, string>(42, \"x\").Swap()); var q = Share(new Pair<Pair<string, int>, Option<string>>(p, None)); return q.A.B; }"),
        Accepts("readonly class of ever larger types", "readonly class Nest<T>(T x) where T : ISendable { public readonly T X = x; public readonly Option<Nest<(T, T)>> Next; }",
            "static int Main() { return Share(new Nest<int>(42)).X; }"),
        Accepts("readonly inheritance", "abstract readonly class Shape { public abstract int Area(); } sealed readonly class Square(int side) : Shape { readonly int side = side; public override int Area() => side * side; } readonly class Named(string name) : Shape { public readonly string Name = name; public override int Area() => 6; }",
            "static int Main() { Shape s = new Square(6); return Share(s).Area() + Share<Shape>(new Named(\"n\")).Area(); }"),
        Accepts("readonly class implements any interface", "interface I { int F(); } readonly class C : I { public int F() => 42; }",
            "static int Main() { I i = Share(new C()); return i.F(); }"),
        Accepts("readonly interface", "readonly interface I { int F(); } readonly interface J : I { int G(); } readonly class C : J { public int F() => 20; public int G() => 1; } readonly struct S : I { readonly int x; public S(int v) { x = v; } public int F() => x; }",
            "static int Main() { J j = Share<J>(new C()); I i = j; return Share(i).F() + j.G() + Share((I)new S(21)).F(); }"),
        Accepts("readonly struct", "readonly class Name(string s) { public readonly string S = s; } readonly struct P { public readonly int X; public readonly Name N; public P(int x) { X = x; N = new Name(\"n\"); } }",
            "static int Main() { var p = Share(new P(42)); p = new P(p.X); return p.X; }"),
        Accepts("struct of sendable fields", "readonly class C(int v) { public readonly int V = v; } struct S { public readonly C? C; public int X; public S(C c) { C = c; X = 0; } } struct G<T> { public T V; }",
            "static int Main() { var s = new S(new C(40)); G<S> g; g.V = s; var t = Share((g, new int[1].Length)); var c = t.Item1.V.C; if (c != null) { return c.V + 2; } return 0; }"),
        Accepts("readonly class property without storage", "readonly class C(int v) { readonly int v = v; public int Twice => v * 2; public int Odd { get { return v; } set { } } }",
            "static int Main() { var c = Share(new C(21)); c.Odd = 5; return c.Twice; }"),
        Accepts("readonly class constructor chain", "abstract readonly class A { protected readonly int x; protected A(int x) { this.x = x; } } readonly class B : A { readonly int y; public B() : this(40) { y = y + 1; } B(int v) : base(v) { y = 1; } public int Sum() => x + y; }",
            "static int Main() { return Share(new B()).Sum(); }"),

        Rejects("mutable class", "class Account { public readonly string Name = \"\"; long balance; }", "static void G() { Share(new Account()); }",
            "'Account' is not sendable, which 'T' requires: its field 'balance' can change."),
        Rejects("mutable property", "class C { public int X { get; private set; } }", "static void G() { Share(new C()); }", "its property 'X' can change"),
        Rejects("inherited mutable field", "class A { int x; } class B : A { readonly int y = 1; }", "static void G() { Share(new B()); }", "its field 'x' can change"),
        Rejects("unmarked class", "class C { readonly int x = 1; }", "static void G() { Share(new C()); }", "it is not declared as a 'readonly class'"),
        Rejects("path to the problem", Mutable + "struct S { public Mutable? M; }", "static void G((int, S) t) { Share(t); }",
            "its field 'Item2' has type 'S', whose field 'M' has type 'Mutable?', whose field 'Value' can change."),
        Rejects("Result with a mutable error", Mutable, "static void G(Result<int, Mutable> r) { Share(r); }", "it can contain 'Mutable', whose field 'Value' can change"),
        Rejects("array", "", "static void G() { Share(new int[1]); }", "its elements can change"),
        Rejects("slice", "", "static void G(Slice<int> s) { Share(Some(s)); }", "it can contain 'Slice<int>', whose elements can change"),
        Rejects("interface", "interface I { }", "static void G(I i) { Share(i); }", "it could be an object that can change"),
        Rejects("unconstrained type parameter", "", "static void G<U>(U u) { Share(u); }", "it could stand for any type without 'where U : ISendable'"),
        Rejects("mutable type argument", "readonly class Box<T>(T x) where T : ISendable { readonly T x = x; }", "static void G(Box<int[]> b) { }", "'int[]' is not sendable, which 'T' requires"),
        Rejects("mutable type argument through a generic function", "readonly class Box<T>(T x) where T : ISendable { readonly T x = x; }", "static void G<U>(U u) { new Box<U>(u); }", "'U' is not sendable"),
        Rejects("mutable type argument of a base class", "abstract readonly class B<T> where T : ISendable { } readonly class C : B<int[]> { }", "", "'int[]' is not sendable"),

        // Declarations of readonly types.
        Rejects("readonly class with a mutable field", "readonly class C { int x; }", "", "Field 'x' must be 'readonly', because class 'C' is."),
        Rejects("readonly struct with a mutable field", "readonly struct C { public int X; }", "", "Field 'X' must be 'readonly', because struct 'C' is."),
        Rejects("readonly class with a setter", "readonly class C { public int X { get; private set; } }", "", "Property 'X' cannot have a setter, because class 'C' is readonly."),
        Rejects("readonly class with an array", "readonly class C(int[] a) { readonly int[] a = a; }", "", "Readonly class 'C' cannot contain 'a' of type 'int[]', whose elements can change."),
        Rejects("readonly struct with an array", "readonly struct S { readonly Slice<int> a; }", "", "Readonly struct 'S' cannot contain 'a' of type 'Slice<int>'"),
        Rejects("readonly class with a mutable object", Mutable + "readonly class C { public Mutable? M { get; } }", "", "cannot contain 'M' of type 'Mutable?', whose field 'Value' can change"),
        Rejects("readonly class with an interface", "readonly class C(IDisposable e) { readonly IDisposable e = e; }", "", "which could be an object that can change"),
        Rejects("readonly class with a plain function", "readonly class C(() -> int f) { readonly () -> int f = f; }", "", "which could have captured something that can change, unlike 'Sendable<() -> int>'"),
        Rejects("readonly class with an open field", "readonly class C<T>(T x) { readonly T x = x; }", "", "which could stand for any type without 'where T : ISendable'"),
        Rejects("recursion does not hide a mutable field", Mutable + "readonly class A { readonly B? b; } readonly class B { readonly A? a; readonly Mutable? m; }", "", "Readonly class 'B' cannot contain 'm'"),
        Rejects("mutable class derived from readonly one", "readonly class A { } class B : A { int x; }", "", "'B' must be a 'readonly class', because 'A' is readonly."),
        Rejects("mutable class derived from readonly generic one", "readonly class A<T> { } class B<T> : A<T> { T[]? x; }", "", "'B' must be a 'readonly class'"),
        Rejects("readonly class derived from mutable one", "class A { int x; } readonly class B : A { }", "", "Readonly class 'B' cannot derive from 'A', which is not readonly."),
        Rejects("mutable class behind readonly interface", "readonly interface I { } class B : I { int x; }", "", "'B' must be a 'readonly class', because 'I' is readonly."),
        Rejects("mutable interface behind readonly interface", "readonly interface I { } interface J : I { }", "", "'J' must be a 'readonly interface'"),
        Rejects("mutable struct behind readonly interface", "readonly interface I { } struct S : I { public int[]? X; }", "", "'S' must be a 'readonly struct'"),
        Rejects("readonly field changed from outside", "readonly class C { public readonly int X; }", "static void G(C c) { c.X = 1; }", "Field 'X' is readonly"),
        Rejects("struct in readonly field changed", "struct S { public int X; } readonly class C { public readonly S S; }", "static void G(C c) { c.S.X = 1; }", "Field 'S' is readonly"),
        Rejects("constructor changes another object", "readonly class C { readonly C? next; public C(C other) { other.next = this; } }", "", "Field 'next' is readonly"),

        Rejects("readonly class with an infinite struct", "readonly class C { readonly Option<S> s; } struct S { S s; }", "", "Struct 'S' contains itself"),
        Rejects("static infinite struct", "class C { static readonly Option<S> s = None; } struct S { S s; }", "", "Struct 'S' contains itself"),
        Rejects("mutable property overrides an abstract one", "abstract readonly class A { public abstract int X { get; set; } } readonly class B : A { public override int X { get; set; } }", "", "Property 'X' cannot have a setter"),
        Rejects("derived constructor changes the base class", "abstract readonly class A { protected readonly int x; } readonly class B : A { public B() { x = 1; } }", "", "Field 'x' is readonly"),
        Rejects("method changes a readonly object", "readonly class C { readonly int x; void F() { x = 1; } }", "", "Field 'x' is readonly"),
        Rejects("lambda in a method changes a readonly object", "readonly class C { readonly int x; void F() { () -> void f = () => { x = 1; }; } }", "", "Field 'x' is readonly"),

        // An object must not be seen before it stops changing.
        Rejects("constructor passes 'this'", "readonly class C { readonly int x; public C() { P.Keep(this); x = 1; } } class P { public static void Keep(C c) { } }", "",
            "The constructor of readonly class 'C' can use 'this' only to access its own fields"),
        Rejects("constructor stores 'this'", "readonly class C { readonly C? self; public C() { self = this; } }", "", "can use 'this' only"),
        Rejects("constructor calls a method", "readonly class C { readonly int x; public C() { F(); x = 1; } void F() { } }", "", "can use 'this' only"),
        Rejects("constructor calls a virtual method", "abstract readonly class C { protected C() { F(); } protected abstract void F(); }", "", "can use 'this' only"),
        Rejects("constructor captures 'this'", "readonly class C { readonly int x; public C() { var f = Id(() => x); x = 1; } static () -> int Id(() -> int f) => f; }", "", "can use 'this' only"),
        Rejects("nested lambda in constructor captures 'this'", "readonly class C { readonly int x; public C() { () -> () -> int f = () => () => x; x = 1; } }", "", "can use 'this' only"),
        Rejects("constructor uses property with a body", "readonly class C { readonly int x; public C() { var y = Y; x = y; } int Y => x; }", "", "can use 'this' only"),
        Accepts("mutable class constructor uses 'this'", "class C { public C? Self; public int X; public C() { X = 42; Self = Id(this); } static C Id(C c) => c; }",
            "static int Main() { var c = new C(); if (c.Self == c) { return c.X; } return 0; }"),

        // Functions.
        Accepts("sendable function", "", "static int Main() { var a = 40; var s = \"x\"; Sendable<(int) -> int> f = x => { if (s == \"x\") { return a + x; } return 0; }; return Share(f)(2); }"),
        Accepts("sendable function converts to a plain one", "", "static int Run((int) -> int f) => f(2); static int Main() { Sendable<(int) -> int> f = x => x * 10; (int) -> int g = x => x + 20; var h = f; return Run(f) + Run(g); }"),
        Accepts("sendable functions in data", "readonly class Handler(Sendable<(int) -> int> run) { public readonly Sendable<(int) -> int> Run = run; }",
            "static int Main() { var n = 1; var h = Share(new Handler(x => x + n)); Option<Sendable<() -> int>> o = Some(() => h.Run(40)); Sendable<() -> int>? none = null; if (none == null && Share(o) is Some(var f)) { return f() + 1; } return 0; }"),
        Accepts("array of sendable functions", "", "static int Main() { var fs = new Sendable<() -> int>[] { () => 1 }; return fs.Length + 41; }"),
        Accepts("sendable function changes its own variables", "", "static int Main() { Sendable<(int) -> int> f = x => { var s = new int[1]; x = x + 1; while (s[0] < x) { s[0] = s[0] + 1; } return s[0]; }; return Share(f)(41); }"),
        Accepts("sendable functions of a loop", "", "static int Main() { var fs = new Sendable<() -> int>[3](n => () => 0); var i = 0; while (i < 3) { var j = i * 7; fs[i] = () => j; i = i + 1; } return fs[1]() * 4 + fs[2](); }"),
        Accepts("sendable function captures 'this'", "readonly class C(int x) { readonly int x = x; public Sendable<() -> int> Get() => () => x; } struct S { public int X; public Sendable<() -> int> Get() => () => X; }",
            "static int Main() { S s; s.X = 2; var f = s.Get(); s.X = 9; return Share(new C(40).Get())() + Share(f)(); }"),
        Accepts("sendable function in generic code", "", "static Sendable<() -> T> Constant<T>(T x) where T : ISendable => () => x; static int Main() { return Share(Constant(40))() + Share(Constant((\"a\", 2)))().Item2; }"),
        Accepts("sendable function calls sendable function", "", "static Sendable<(int) -> int> Twice(Sendable<(int) -> int> f) => x => f(f(x)); static int Main() { return Share(Twice(Twice(x => x + 10)))(2); }"),
        Accepts("sendable function parameter infers types", "", "static R Run<T, R>(T x, Sendable<(T) -> R> f) where R : ISendable { return f(x); } static int Main() { return Run(21, x => (x * 2, x)).Item1; }"),
        Accepts("explicit type argument of sendable function", "", "static int Main() { return Share<Sendable<() -> int>>(() => 42)(); }"),
        Accepts("cast to sendable function", "", "static int Main() { return Share((Sendable<() -> int>)(() => 42))(); }"),
        Accepts("sendable function from a switch", "", "static int Main() { var a = 2; Sendable<() -> int> f = a switch { 2 => () => 42, _ => () => a }; return Share(f)(); }"),
        Accepts("names may still be 'sendable'", "class sendable { public int X; public sendable(int x) { X = x; } }", "static int sendable(int x) => x; static int Main() { sendable(1); sendable s = new sendable(40); var synchronized = 1; return s.X + sendable(1) + synchronized; }"),

        Rejects("requirement as a type", "", "static void G(ISendable x) { }", "'ISendable' can only be used in a 'where' clause"),
        Rejects("requirement as a base", "class C : IEquatable { }", "", "'IEquatable' can only be used in a 'where' clause"),
        Rejects("'Sendable' without a function", "", "static void G(Sendable<int> x) { }", "'Sendable' is only for function types, not 'int'"),
        Rejects("requirement declared by a program", "interface ISendable { }", "", "'ISendable'"),
        Rejects("plain function", "", "static void G(() -> int f) { Share(f); }", "it could have captured something that can change, unlike 'Sendable<() -> int>'"),
        Rejects("plain function converts to sendable", "", "static void G(() -> int f) { Sendable<() -> int> g = f; }", "Expected 'Sendable<() -> int>', found '() -> int'"),
        Rejects("plain function as sendable type argument", "", "static void G(Option<() -> int> f) { Option<Sendable<() -> int>> g = f; }", "Expected 'Option<Sendable<() -> int>>'"),
        Rejects("array of functions is invariant", "", "static void G(Sendable<() -> int>[] f) { (() -> int)[] g = f; }", "Expected"),
        Rejects("sendable function captures an array", "", "static void G(int[] a) { Sendable<() -> int> f = () => a[0]; }",
            "This lambda is not sendable, because it captures 'a', whose type 'int[]' is not sendable: its elements can change."),
        Rejects("sendable function captures a changing variable", "", "static void G() { var x = 1; Sendable<() -> int> f = () => x; x = 2; }", "it captures 'x', which is assigned after its declaration"),
        Rejects("sendable function changes a variable", "", "static void G() { var x = 1; Sendable<() -> void> f = () => { x = x + 1; }; }", "it captures 'x', which is assigned after its declaration"),
        Rejects("another lambda changes the variable", "", "static void G() { var x = 1; Sendable<() -> int> f = () => x; () -> void g = () => { x = 2; }; }", "it captures 'x', which is assigned"),
        Rejects("field of captured struct changes", "struct S { public int X; }", "static void G() { var s = new S(); Sendable<() -> int> f = () => s.X; s.X = 2; }", "it captures 's', which is assigned"),
        Rejects("captured variable changes in a tuple", "", "static void G() { var x = 1; var y = 1; Sendable<() -> int> f = () => x; (y, (_, x)) = (1, (2, 3)); }", "it captures 'x', which is assigned"),
        Rejects("captured parameter changes", "", "static void G(int x) { Sendable<() -> int> f = () => x; x = 2; }", "it captures 'x', which is assigned"),
        Rejects("nested plain lambda captures for the sendable one", "", "static void G(int[] a) { Sendable<() -> int> f = () => { () -> int g = () => a[0]; return g(); }; }", "it captures 'a'"),
        Rejects("sendable lambda within a plain one", "", "static void G() { () -> void g = () => { var x = 1; Sendable<() -> int> f = () => x; x = 2; }; }", "it captures 'x', which is assigned"),
        Rejects("sendable function captures a plain one", "", "static void G(() -> int f) { Sendable<() -> int> g = () => f(); }", "it captures 'f', whose type '() -> int' is not sendable"),
        Rejects("sendable function captures mutable 'this'", "class C { int x; Sendable<() -> int> F() => () => x; }", "", "it captures 'this', whose type 'C' is not sendable: its field 'x' can change."),
        Rejects("sendable function captures an open type", "", "static Sendable<() -> T> F<T>(T x) => () => x;", "it captures 'x', whose type 'T' is not sendable"),
        Rejects("sendable function captures a constructor's parameter", "readonly class C(int[] a) { readonly Sendable<() -> int> f = () => a[0]; }", "", "it captures 'a'"),
        Rejects("captured variable in an argument", "", "static void Run(Sendable<() -> void> f) { } static void G() { var m = new int[1]; Run(() => { m[0] = 1; }); }", "it captures 'm'"),
        Rejects("captured variable in a payload", "", "static void G(int[] a) { Option<Sendable<() -> int>> f = Some(() => a[0]); }", "it captures 'a'"),

        Rejects("captured pattern variable changes", "", "static void G(Option<int> o) { if (o is Some(var x)) { Sendable<() -> int> f = () => x; x = 2; } }", "it captures 'x', which is assigned"),
        Rejects("captured variable assigned before the lambda", "", "static void G() { int x; x = 1; Sendable<() -> int> f = () => x; }", "it captures 'x', which is assigned"),
        Rejects("captured variable changes in a loop", "", "static void G() { var x = 0; while (x < 3) { Sendable<() -> int> f = () => x; x = x + 1; } }", "it captures 'x', which is assigned"),
        Rejects("lambda returned as sendable", "", "static (Sendable<() -> int>, int) F(int[] a) => (() => a[0], 1);", "it captures 'a'"),
        Rejects("lambda in a switch", "", "static Sendable<() -> int> F(int[] a) => a.Length switch { 0 => () => 0, _ => () => a[0] };", "it captures 'a'"),
        Rejects("lambda inferred as plain", "", "static () -> T Wrap<T>(T x) => () => x; static void G() { Share(Wrap(1)); }", "it could have captured something that can change"),
        Accepts("sendable functions in shared generic code", "readonly class Lazy<T>(Sendable<() -> T> make) { public readonly Sendable<() -> T> Make = make; }",
            "static Lazy<T[]> Many<T>(T x) where T : ISendable => new Lazy<T[]>(() => new T[3](x)); static int Main() { var a = Share(Many(\"a\")); var b = Share(Many(14)); var s = b.Make(); return a.Make().Length + s[0] + s[1] + s[2] - 3; }"),

        // Static fields.
        Accepts("static readonly objects", "readonly class Config(int size, Config? parent) { public readonly int Size = size; public readonly Config? Parent = parent; } class A { public static readonly Config Child = new Config(2, B.Root); public static Config Same { get; } = Child; } class B { public static readonly Config Root = new Config(40, null); }",
            "static int Main() { var p = A.Same.Parent; if (p == null) { return 0; } return p.Size + A.Child.Size; }"),
        Accepts("static function reads another static", "class A { public static readonly int First = F(); public static readonly Sendable<() -> int> F = () => Last; public static readonly int Last = int_(); static int int_() => 42; }",
            "static int Main() { return A.First; }"),
        Accepts("static objects of a generic type", "readonly class Cell<T>(Option<T> x) where T : ISendable { public readonly Option<T> X = x; public static readonly Cell<T> Empty = new Cell<T>(None); }",
            "static int Main() { if (Cell<string>.Empty.X is None && Cell<int>.Empty == Cell<int>.Empty) { return 42; } return 0; }"),
        Accepts("static objects survive collections", "readonly class Node(int v, Node? next) { public readonly int V = v; public readonly Node? Next = next; } class A { public static readonly Node Head = new Node(40, new Node(2, null)); }",
            "static int Main() { var i = 0; while (i < 200) { new Node(i, A.Head); i = i + 1; } var n = A.Head.Next; if (n == null) { return 0; } return A.Head.V + n.V; }"),
        Rejects("static function that needs itself", "class A { public static readonly Sendable<() -> int> F = () => X; public static readonly int X = F(); }", "", "depends on itself"),
        Rejects("static object that needs itself", "readonly class C { public readonly int X; public C() { X = A.Only.X; } } class A { public static readonly C Only = new C(); }", "", "The initial value of static field 'Only' depends on itself."),
        Rejects("static mutable object", "class C { int x; } class A { static readonly C Only = new C(); }", "", "Static field 'Only' has type 'C', which threads cannot safely share: its field 'x' can change."),
        Rejects("static interface", "class A { static readonly IDisposable? E = null; }", "", "it could be an object that can change"),
        Rejects("static of an open type", "class A<T> { static readonly Option<T> X = None; }", "", "it can contain 'T', which could stand for any type"),
        Rejects("static function captures", "class A { static readonly Sendable<() -> int> F = Make(new int[1]); static Sendable<() -> int> Make(int[] a) => () => a[0]; }", "", "it captures 'a'"),

        // Synchronized classes.
        ("synchronized class of the library", SynchronizedClass),
        Rejects("synchronized class of a program", "synchronized sealed class C { int x; }", "", "Only the standard library can declare a 'synchronized' class."),
        ("synchronized class must be sealed", () => RejectsLibrary("synchronized class C { }", "must be a sealed class")),
        ("synchronized struct", () => RejectsLibrary("synchronized struct S { }", "must be a sealed class")),
        ("synchronized readonly class", () => RejectsLibrary("synchronized readonly sealed class C { }", "must be a sealed class")),
    ];

    private static (string, Action) Accepts(string name, string types, string members) =>
        ($"sendable: {name}", () => AssertProgram(types, Share + members, 42));

    private static (string, Action) Rejects(string name, string types, string members, string message) =>
        ($"not sendable: {name}", () => AssertProgramError(types, Share + Main + members, message));

    /// <summary>The library has no such class yet, so this compiles one as if it were part of it.</summary>
    private static void SynchronizedClass() => Binder.Bind([Parser.Parse(Lexer.Tokenize($$"""
        synchronized sealed class Counter { int count; int[] items = new int[1]; public void Add() { count = count + 1; } }
        readonly class Holder(Counter c) { public readonly Counter C = c; }
        class Program {
            static readonly Counter Total = new Counter();
            {{Share}}
            static int Main() { var c = new Counter(); Sendable<() -> void> f = () => { c.Add(); Total.Add(); }; Share(new Holder(c)); return 0; }
        }
        """), isLibrary: true)]);

    private static void RejectsLibrary(string types, string message)
    {
        var exception = Assert.Throws<CompilationException>(() => Parser.Parse(Lexer.Tokenize(types), isLibrary: true));
        Assert.Contains(message, exception.Message);
    }
}
