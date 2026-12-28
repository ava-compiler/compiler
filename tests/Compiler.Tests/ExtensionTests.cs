using static Ava.Compiler.Tests.Program;

namespace Ava.Compiler.Tests;

/// <summary>Indexers, and methods, properties, and indexers that extend other types (D193-D196).</summary>
internal static class ExtensionTests
{
    private const string Grid = """
        class Grid(int width, int height)
        {
            int[] cells = new int[width * height];
            int width = width;
            public int this[int x, int y] { get => cells[y * width + x]; set => cells[y * width + x] = value; }
        }

        """;
    private const string Order = "class Order(int net) { public int Net = net; public int Tax { get; set; } } ";
    private const string Zero = "static int Main() => 0;";

    public static (string Name, Action Body)[] All =>
    [
        // Indexers.
        Returns42("indexer with two values", Grid, "static int Main() { var g = new Grid(3, 2); g[2, 1] = 40; g[0, 0] = 2; return g[2, 1] + g[0, 0] + g[1, 1]; }"),
        Returns42("indexer without setter", "class A { public int this[string s] => s switch { \"a\" => 42, _ => 0 }; } ", "static int Main() => new A()[\"a\"];"),
        Returns42("indexer of a generic class", "class L<T>(T[] items) { T[] items = items; public T this[int i] { get => items[i]; set { items[i] = value; } } } ", "static T F<T>(L<T> l, T x) { l[1] = x; return l[1]; } static int Main() { var l = new L<string>(new string[] { \"a\", \"b\" }); if (F(l, \"c\") == \"c\" && l[0] == \"a\") { return F(new L<int>(new int[2]), 42); } return 1; }"),
        Returns42("indexer of an interface, virtual, and overridden", "interface I { int this[int i] { get; set; } } class A : I { protected int v; public virtual int this[int i] { get => v + i; set => v = value; } } class B : A { public override int this[int i] { get => v * i; set => v = value + 1; } } ", "static int Main() { I a = new A(); I b = new B(); a[0] = 20; b[0] = 9; return a[2] + b[2]; }"),
        Returns42("indexer of the base class", "class A { protected int v; public virtual int this[int i] { get => v + i; set => v = value; } } class B : A { public override int this[int i] { get => base[i] * 2; set => base[i] = value + 1; } } ", "static int Main() { var b = new B(); b[0] = 19; return b[1]; }"),
        Returns42("indexer of a struct, 'this', and destructuring", "struct P { int[] v; public P(int[] v) { this.v = v; } public int this[int i] => v[i]; public int Sum() => this[0] + this[1]; } ", "static int Main() => new P(new int[] { 40, 2 }).Sum();"),
        Returns42("order of evaluation", "class A { public int Log; public int Add(int d) { Log = Log * 10 + d; return d; } public int this[int i, int j] { get => i + j; set => Add(value); } } ", "static int Main() { var a = new A(); a[a.Add(1), a.Add(2)] = a.Add(3); if (a.Log == 1233) { return 42; } return a.Log; }"),
        Returns42("indexer across an await", Grid, "static async Task<int> F(int x) { await Task.Delay(1); return x; } static async Task<int> Main() { var g = new Grid(2, 2); g[await F(1), await F(0)] = await F(42); return g[await F(1), 0]; }"),

        // Methods.
        Returns42("method", "class E { public static int Twice(this int x) => x * 2; public static int Plus(this int x, int y) => x + y; } ", "static int Main() { var x = 20; return x.Twice().Plus(2); }"),
        Returns42("method called in the ordinary way", "class E { public static int Twice(this int x) => x * 2; public static int Four(this int x) => Twice(Twice(x)); } ", "static int Main() { var x = 8; return E.Four(x) + (5).Twice(); }"),
        Returns42("generic methods", "class E { public static T Last<T>(this T[] a) => a[a.Length - 1]; public static R Map<T, R>(this T x, (T) -> R f) => f(x); public static T Or<T>(this Option<T> o, T other) => o switch { Some(var x) => x, None => other }; } ", "static int Main() { Option<int> none = None; var words = new string[] { \"a\", \"b\" }; return new int[] { 1, 30 }.Last() + words.Last().Map(s => s switch { \"b\" => 7, _ => 0 }) + none.Or(5); }"),
        Returns42("explicit type arguments", "class E { public static int Size<T>(this int x) where T : IEquatable => x; } ", "static int Main() => (42).Size<string>();"),
        Returns42("on null", "class E { public static bool Blank(this string? s) { if (s == null) { return true; } return s == \"\"; } } ", "static int Main() { string? a = null; if (a.Blank() && \"\".Blank() && !\"x\".Blank()) { return 42; } return 1; }"),
        Returns42("through base classes and interfaces", "interface I { int V(); } class A : I { public int V() => 20; } class B : A { } class E { public static int F(this I i) => i.V(); public static int G(this A a) => a.V() + 2; } ", "static int Main() => new B().F() + new B().G();"),
        Returns42("a struct through a type parameter", "interface I { int V(); } struct S : I { public int V() => 42; } class E { public static int F<T>(this T x) where T : I => x.V(); } ", "static int Main() => new S().F();"),
        Returns42("the most specific one wins", "interface I { } class A : I { } class E1 { public static int F(this I x) => 1; } class E2 { public static int F(this A x) => 40; } class E3 { public static int G<T>(this T[] x) => 1; } class E4 { public static int G(this int[] x) => 2; } ", "static int Main() => new A().F() + new int[1].G();"),
        Returns42("the one with the right number of arguments", "class E1 { public static int F(this int x) => 40; } class E2 { public static int F(this int x, int y) => y; } ", "static int Main() { var x = 1; return x.F() + x.F(2); }"),
        Returns42("requirements tell them apart", "interface I { } interface J { } struct S : I { } struct U : J { } class E1 { public static int F<T>(this T x) where T : I => 40; } class E2 { public static int F<T>(this T x) where T : J => 2; } ", "static int Main() => new S().F() + new U().F();"),
        Returns42("own members win", "class A { public int F() => 42; } class E { public static int F(this A a) => 1; } ", "static int Main() => new A().F();"),
        Returns42("static members do not win", "class A { public static int F(int x) => 1; public static int P => 1; } class E { public static int F(this A a) => 40; public static int P(this A a) { get => 2; } } ", "static int Main() => new A().F() + new A().P;"),
        Returns42("private members do not win", "class A { int F() => 1; int P => 1; } class E { public static int F(this A a) => 40; public static int P(this A a) { get => 2; } } ", "static int Main() => new A().F() + new A().P;"),
        Returns42("inside the extended class", "class A(int v) { int v = v; public static int F(this A a) => a.v; public static int P(this A a) { get => a.v + 1; } } ", "static int Main() => new A(20).F() + new A(21).P;"),
        Returns42("async", "class E { public static async Task<int> Later(this int x) { await Task.Delay(1); return x; } } ", "static async Task<int> Main() => await (42).Later();"),
        Returns42("on tuples, enums, unions, and functions", "enum C { R, G } union U { X(int v), Y } class E { public static int Sum(this (int, int) t) => t.Item1 + t.Item2; public static int N(this C c) => (int)c; public static int V(this U u) => u switch { X(var v) => v, Y => 0 }; public static int Run(this () -> int f) => f(); } ", "static int Main() { () -> int f = () => 1; return (10, 20).Sum() + C.G.N() + X(10).V() + f.Run(); }"),

        // Properties and indexers.
        Returns42("property", "class E { public static bool IsBlank(this string s) { get => s == \"\"; } public static T First<T>(this T[] a) { get { return a[0]; } } } ", "static int Main() { if (\"\".IsBlank && !\"a\".IsBlank) { return new int[] { 42 }.First; } return 1; }"),
        Returns42("property with a setter", Order + "class E { public static int Total(this Order o) { get => o.Net + o.Tax; set => o.Net = value - o.Tax; } } ", "static int Main() { var o = new Order(1); o.Tax = 2; o.Total = 40; if (o.Net == 38) { return o.Total + 2; } return 1; }"),
        Returns42("property in a pattern", Order + "class E { public static bool IsBig(this Order o) { get => o.Net > 5; } } ", "static int F(Order o) => o switch { { IsBig: true } => 40, _ => 2 }; static int Main() => F(new Order(6)) + F(new Order(5));"),
        Returns42("property that is a function", "class E { public static (int) -> int Adder(this int x) { get => y => x + y; } } ", "static int Main() { var x = 40; return x.Adder(2); }"),
        Returns42("indexer", Order + "class E { public static int this[this Order o, string name] { get => name switch { \"net\" => o.Net, _ => o.Tax }; set { if (name == \"net\") { o.Net = value; } else { o.Tax = value; } } } } ", "static int Main() { var o = new Order(1); o[\"net\"] = 40; o[\"tax\"] = 2; return o[\"net\"] + o[\"tax\"]; }"),
        Returns42("generic indexer", "class Box<T>(T a, T b) { public T A = a; public T B = b; } class E { public static T this<T>[this Box<T> box, bool first] { get { if (first) { return box.A; } return box.B; } set { if (first) { box.A = value; } else { box.B = value; } } } } ", "static int Main() { var b = new Box<int>(1, 2); b[true] = 40; var s = new Box<string>(\"a\", \"b\"); if (s[false] == \"b\") { return b[true] + b[false]; } return 1; }"),
        Returns42("indexer with '=>' on an array", "class E { public static T this<T>[this T[] a, int row, int column] => a[row * 2 + column]; } ", "static int Main() => new int[] { 1, 2, 3, 42 }[1, 1];"),
        Returns42("indexer beside a private one", "class A { int this[int i] => 1; } class E { public static int this[this A a, int i] => i; } ", "static int Main() => new A()[42];"),

        ("extension: namespaces", () =>
        {
            const string library = "namespace Lib; public class E { public static int F(this int x) => x + 1; public static int P(this int x) { get => 1; } }";
            Check("using Lib; class P { static int Main() { var x = 40; return x.F() + x.P; } }");
            Check("namespace Lib.Inner; class P { static int Main() { var x = 40; return x.F() + x.P; } }");
            Check("class P { static int Main() => Lib.E.F(41); }");
            Check("using Lib; class Near { public static int F(this int x) => x; } class P { static int Main() { var x = 42; return x.F(); } }");
            static void Check(string program) => Assert.Equal(42, BuildAndRun([library, program]).ExitCode, program);
        }),
        ("extension error: namespace not imported", () =>
        {
            var sources = new SourceSet([new SourceText("a.ava", "namespace Lib; class E { public static int F(this int x) => x; public static int P(this int x) { get => 1; } }"), new SourceText("b.ava", "class P { static int Main() { var x = 1; return x.F(); } }")]);
            Assert.Contains("To use the extension in 'Lib.E', add 'using Lib;'.", Assert.Throws<CompilationException>(() => AvaCompiler.CompileToAssembly(sources)).Message);
        }),

        Rejects("ambiguous", "class A { public static int F(this int x) => 1; } class B { public static int F(this int x) => 2; } ", "static int Main() => (1).F();", "Function 'F' of 'int' could be the extension in 'A' or in 'B'"),
        Rejects("no widening", "class E { public static int F(this long x) => 1; } ", "static int Main() { var x = 1; return x.F(); }", "Type 'int' has no method 'F'"),
        Rejects("null where it is not allowed", "class E { public static int F(this string s) => 1; } ", "static int F(string? s) => s.F(); " + Zero, "might be null"),
        Rejects("requirement not met", "class E { public static int F<T>(this T x) where T : IEquatable => 1; } ", "static int Main() => new int[1][0..].F();", "has no method 'F'"),
        Rejects("wrong number of arguments", "class E { public static int F(this int x, int y) => 1; } ", "static int Main() => (1).F();", "Function 'F' expects 1 arguments, not 0"),
        Rejects("private", "class E { static int F(this int x) => 1; } ", "static int Main() => (1).F();", "has no method 'F'"),
        Rejects("no setter", Order + "class E { public static int T(this Order o) { get => 1; } } ", "static int Main() { new Order(1).T = 2; return 0; }", "Property 'T' of 'Order' has no setter"),
        Rejects("no getter", Order + "class E { public static int T(this Order o) { set { } } } ", "static int Main() => new Order(1).T;", "Property 'T' of 'Order' has no getter"),
        Rejects("setter for a struct", "struct S { public int V; } class E { public static int T(this S s) { get => 1; set { } } } ", Zero, "Only an extension of a class or an interface can have a setter"),
        Rejects("unknown type parameter", "class E { public static T P<T>(this int x) { get => panic(); } } ", Zero, "must contain 'T'"),
        Rejects("in a generic class", "class E<T> { public static int F(this T x) => 1; } ", Zero, "cannot contain extensions"),
        Rejects("not static", "class E { public int F(this int x) => 1; } ", Zero, "'this' can only be before the first parameter"),
        Rejects("second parameter", "class E { public static int F(int y, this int x) => 1; } ", Zero, "'this' can only be before the first parameter"),
        Rejects("property with parameters", "class E { public static int F(this int x, int y) { get => 1; } } ", Zero, "An extension property has no other parameters"),
        Rejects("property without bodies", "class E { public static int F(this int x) { get; } } ", Zero, "The accessors of an extension property need bodies"),
        Rejects("indexer without bodies", "class A { public int this[int i] { get; } } ", Zero, "The accessors of an indexer need bodies"),
        Rejects("indexer without parameters", "class A { public int this[] => 1; } ", Zero, "needs a parameter for the index"),
        Rejects("static indexer", "class A { public static int this[int i] => 1; } ", Zero, "A static indexer needs 'this'"),
        Rejects("two indexers", "class A { public int this[int i] => 1; public int this[bool i] => 1; } ", Zero, "already declared"),
        Rejects("indexer setter of a struct", "struct A { public int this[int i] { get => 1; set { } } } ", Zero, "cannot have a setter"),
        Rejects("indexer without setter", "class A { public int this[int i] => 1; } ", "static int Main() { new A()[1] = 2; return 0; }", "The indexer of 'A' has no setter"),
        Rejects("wrong index type", Grid, "static int Main() => new Grid(1, 1)[0, \"a\"];", "Expected 'int', found 'string'"),
        Rejects("wrong number of indexes", Grid, "static int Main() => new Grid(1, 1)[0];", "The indexer takes 2 values, not 1"),
        Rejects("wrong number of indexes to assign", Grid, "static int Main() { new Grid(1, 1)[0] = 1; return 0; }", "The indexer takes 2 values, not 1"),
        Rejects("two indexes for an array", "", "static int Main() => new int[1][0, 0];", "'int[]' cannot be indexed with 2 values"),
        Rejects("abstract indexer of the base class", "abstract class A { public abstract int this[int i] { get; } } class B : A { public override int this[int i] => base[i]; } ", Zero, "The indexer of 'A' is abstract"),
        Rejects("no indexer in the base class", "class A { } class B : A { public int this[int i] => base[i]; } ", Zero, "Type 'A' cannot be indexed"),
        Rejects("nothing to index", "class A { } ", "static int Main() => new A()[0];", "Type 'A' cannot be indexed"),
        Rejects("indexer beside an own one", Grid + "class E { public static int this[this Grid g, int i] => g[i, 0]; } ", Zero, "'Grid' already has an indexer"),
        Rejects("indexer beside an inherited one", "class A { public int this[int i] => 1; } class B : A { } class E { public static int this[this B? b, bool i] { set { } } } ", Zero, "'B' already has an indexer"),
        Rejects("indexer beside one of an interface", "interface I { int this[int i] { get; } } class E { public static int this<T>[this T x, bool i] where T : I => 1; } ", Zero, "'T' already has an indexer"),
        Rejects("indexer with one value for an array", "class E { public static T this<T>[this T[] a, string i] => a[0]; } ", Zero, "'T[]' already has an indexer"),
        Rejects("indexer not implemented", "interface I { int this[int i] { get; } } class A : I { } ", Zero, "does not implement"),
        Rejects("indexer implemented differently", "interface I { int this[int i] { get; } } class A : I { public int this[long i] => 1; } ", Zero, "public int this[int i] { get; }"),
        Rejects("task that shares", Order + "class E { public static async Task<int> F(this Order o) => o.Net; } ", "static async Task<int> Main() { var o = new Order(1); var t = o.F(); return await t; }", "not sendable"),
    ];

    private static (string, Action) Returns42(string name, string types, string members) => ($"extension: {name}", () => AssertProgram(types, members, 42));

    private static (string, Action) Rejects(string name, string types, string members, string message) =>
        ($"extension error: {name}", () => AssertProgramError(types, members, message));
}
