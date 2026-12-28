using static Ava.Compiler.Tests.Program;

namespace Ava.Compiler.Tests;

/// <summary>Unions, of which Option and Result are two (D179, D192).</summary>
internal static class UnionTests
{
    private const string Shape = "union Shape { Circle(int radius), Box(int width, long height), Name(string text), Point } ";
    private const string Area = "static long Area(Shape s) => s switch { Circle(var r) => 3 * r * r, Box(var w, var h) => w * h, Name(var t) when t == \"abcde\" => 5, Name(_) => 0, Point => 0L };";
    private const string Zero = "static int Main() => 0;";

    public static (string Name, Action Body)[] All =>
    [
        Returns42("every case", Shape, Area + "static int Main() => (int)(Area(Circle(3)) + Area(Box(2, 5)) + Area(Name(\"abcde\")) + Area(Point));"),
        Returns42("cases with the union's name", Shape, Area + "static int Main() => (int)(Area(Shape.Circle(3)) + Area(Shape.Box(2, 5)) + Area(Shape.Name(\"abcde\")) + Area(Shape.Point));"),
        Returns42("patterns with the union's name", Shape, "static int F(Shape s) => s switch { Shape.Circle(var r) => r, Shape.Point => 2, _ => 0 }; static int Main() => F(Circle(40)) + F(Point);"),
        Returns42("nested patterns", Shape, "static int F(Option<Shape> s) => s switch { Some(Box(1, > 5)) => 1, Some(Box(_, 7L)) => 40, Some(Point) => 2, Some(_) => 100, None => 200 }; static int Main() => F(Some(Box(3, 7))) + F(Some(Point));"),
        Returns42("'is' with several values", Shape, "static int Main() { var s = Box(2, 40); if (s is Box(var w, var h)) { return w + (int)h; } return 1; }"),
        Returns42("guards", Shape, "static int F(Shape s) => s switch { Circle(var r) when r > 5 => 40, Circle(_) => 2, _ => 0 }; static int Main() => F(Circle(6)) + F(Circle(5));"),
        Returns42("equality and hashing", Shape, """
            static int Main()
            {
                if (Box(1, 2) != Box(1, 2) || Box(1, 2) == Box(2, 2) || Circle(0) == Point || Name("a") != Name("a") || Name("a") == Name("b")) { return 1; }
                if (Name("ab").GetHashCode() == Name("ab").GetHashCode()) { return 42; }
                return 2;
            }
            """),
        Returns42("zero value is the first case without values", "union A { X(int a), Y, Z } ", "static int F(A a) => a switch { X(_) => 1, Y => 21, Z => 2 }; static int Main() => F(new A()) + F(Second(new A[3])); static A Second(A[] a) => a[1];"),
        Returns42("union in a union, class, array, and tuple", Shape + "union Outer { In(Shape s, Option<int> o), Out } class H(Outer o) { public Outer O = o; } ", """
            static int F(Outer o) => o switch { In(Circle(var r), Some(var x)) => r + x, In(_, None) => 2, _ => 0 };
            static int Main() { var h = new H(In(Circle(30), Some(10))); var a = new Outer[] { In(Point, None), Out }; var t = (h.O, a[0]); return F(t.Item1) + F(t.Item2) + F(a[1]); }
            """),
        Returns42("recursive through an array", "union Tree { Leaf(int value), Node(Tree[] children) } ", """
            static int Sum(Tree t) { if (t is Leaf(var v)) { return v; } if (t is Node(var all)) { var sum = 0; var i = 0; while (i < all.Length) { sum = sum + Sum(all[i]); i = i + 1; } return sum; } return 0; }
            static int Main() => Sum(Node(new Tree[] { Leaf(1), Node(new Tree[] { Leaf(20), Leaf(20) }), Leaf(1) }));
            """),
        Returns42("generic union", "union Either<A, B> { Left(A value), Right(B value), Both(A first, B second) } ", """
            static int F<A, B>(Either<A, B> e, A x, B y) where A : IEquatable where B : IEquatable => e switch { Left(var a) when a == x => 1, Right(var b) when b == y => 2, Both(var a, var b) when a == x && b == y => 39, _ => 100 };
            static int Main() { Either<int, string> l = Left(7); Either<int, string> r = Right("a"); return F(l, 7, "") + F(r, 0, "a") + F(Both("x", 5L), "x", 5L); }
            """),
        Returns42("type arguments", "union Either<A, B> { Left(A value), Right(B value) } ", "static int Main() { var a = Either<long, string>.Left(40); var b = Option<int>.None; var c = Option.Some(2); if (a is Either<long, string>.Left(var x) && b is Option.None && c is Option<int>.Some(var y)) { return (int)x + y; } return 1; }"),
        Returns42("values convert to the parameters", "class A { public virtual int F() => 1; } class B : A { public override int F() => 42; } union U { One(A? a), Two(long x, A b) } ", "static int Main() { U u = One(null); if (Two(1, new B()) is Two(_, var b)) { return b.F(); } return 1; }"),
        Returns42("function values", "union Work { Now(() -> int f), Never } ", "static int Main() { var x = 40; if (Now(() => x + 2) is Now(var f)) { return f(); } return 1; }"),
        Returns42("in shared generic code", "union Pair<T> { Two(T a, T b), Zero } class N(int v) { public int V = v; } ", "static T Second<T>(Pair<T> p, T other) => p switch { Two(_, var b) => b, Zero => other }; static int Main() => Second(Two(new N(1), new N(40)), new N(0)).V + Second(Pair<N>.Zero, new N(2)).V;"),
        Returns42("across an await", Shape, "static async Task<Shape> G(Shape s) { await Task.Delay(1); return s; } static async Task<int> Main() { var s = Box(2, 40); await Task.Delay(1); if (await G(s) is Box(var w, var h)) { return w + (int)h; } return 1; }"),
        Returns42("many cases", $"union Many {{ {string.Join(", ", Enumerable.Range(0, 300).Select(i => $"C{i}"))}, V(int x) }} ", "static int F(Many m) => m switch { C0 => 1, C255 => 2, C256 => 3, C299 => 4, V(var x) => x, _ => 100 }; static int Main() => F(C0) + F(C255) + F(C256) + F(C299) + F(V(32));"),
        Returns42("sendable union", Shape + "class H { public static readonly Shape S = Circle(42); } ", "static int Main() { if (H.S is Circle(var r)) { return r; } return 1; }"),
        Returns42("one case", "union Meters { Meters(int value) } ", "static int Main() { if (Meters(42) is Meters(var m)) { return m; } return 1; }"),
        Returns42("a function wins over a case", Shape, "static int Circle(int x) => x; static int Main() => Circle(42);"),
        Returns42("a variable wins over a case", Shape, "static int Main() { var Point = 42; return Point; }"),
        Returns42("the case of the value's union wins in patterns", "union A { None, X(int v) } ", "static int F(A a) => a switch { None => 40, X(var v) => v }; static int Main() => F(A.None) + F(X(2));"),
        Returns42("own Option", "union Option<T> { Some(T a, T b), Nothing } ", "static int Main() { if (Some(2, 40) is Some(var a, var b)) { return a + b; } return 1; }"),
        Returns42("'union' as an ordinary name", "class union { public int V = 42; } ", "static int Main() { var union = new union(); return union.V; }"),
        ("union: in another namespace", () =>
        {
            const string library = "namespace Lib; public union Shape { Circle(int r), Point } ";
            const string rest = "class P { static int F(Lib.Shape s) => s switch { Circle(var r) => r, Point => 2 }; static int Main() => ";
            Check($"using Lib; {rest}F(Circle(40)) + F(Point); }}");
            Check($"using S = Lib.Shape; {rest}F(S.Circle(40)) + F(Point); }}");
            Check($"{rest}F(Lib.Shape.Circle(40)) + F(Lib.Shape.Point); }}");
            static void Check(string program) => Assert.Equal(42, BuildAndRun([library, program]).ExitCode, program);
        }),

        Rejects("missing case", Shape, "static int F(Shape s) => s switch { Circle(_) => 1, Name(_) => 2, Point => 3 }; " + Zero, "'Box(0, 0)'"),
        Rejects("missing value of a case", Shape, "static int F(Shape s) => s switch { Circle(_) => 1, Name(_) => 2, Point => 3, Box(_, > 0L) => 1 }; " + Zero, "'Box(_, 0)'"),
        Rejects("repeated case in a switch", Shape, "static int F(Shape s) => s switch { Circle(_) => 1, Circle(5) => 2, _ => 3 }; " + Zero, "never"),
        Rejects("ambiguous case", "union A { None, X } ", "static int Main() { Option<int> x = None; return 0; }", "'None' could be 'Option.None' or 'A.None'"),
        Rejects("unknown case", Shape, "static int Main() { var s = Shape.Square(1); return 0; }", "Union 'Shape' has no case 'Square'"),
        Rejects("unknown case in a pattern", Shape, "static int F(Shape s) { if (s is Square(_)) { return 1; } return 0; } " + Zero, "A value of type 'Shape' is never 'Square'"),
        Rejects("case of another union in a pattern", Shape, "static int F(Shape s) { if (s is None) { return 1; } return 0; } " + Zero, "Unknown type 'None'"),
        Rejects("wrong union in a pattern", Shape, "static int F(Shape s) { if (s is Option.None) { return 1; } return 0; } " + Zero, "never"),
        Rejects("case of something else", "", "static int F(int s) { if (s is None) { return 1; } return 0; } " + Zero, "A value of type 'int' is never 'None'"),
        Rejects("too few values", Shape, "static int Main() { var s = Box(1); return 0; }", "'Box' takes 2 values, as in 'Box(int, long)', not 1"),
        Rejects("missing parentheses", Shape, "static int Main() { var s = Circle; return 0; }", "'Circle' takes 1 value, as in 'Circle(int)'"),
        Rejects("needless parentheses", Shape, "static int Main() { var s = Point(); return 0; }", "'Point' has no values"),
        Rejects("pattern without its values", Shape, "static int F(Shape s) => s switch { Circle => 1, _ => 2 }; " + Zero, "'Circle' takes 1 value"),
        Rejects("value of the wrong type", Shape, "static int Main() { var s = Circle(\"a\"); return 0; }", "Expected 'int', found 'string'"),
        Rejects("undecided type argument", "union Either<A, B> { Left(A value), Right(B value) } ", "static int Main() { var x = Left(1); return 0; }", "Cannot infer a type for 'x' from 'Left(int)'"),
        Rejects("type argument that breaks a requirement", "union Key<T> where T : IEquatable { Of(T value) } ", "static int Main() { var y = Of(new int[1][0..]); return 0; }", "has no equality"),
        Rejects("constructor", Shape, "static int Main() { var s = new Shape(1); return 0; }", "has no constructors"),
        Rejects("no zero value", "union A { X(int a) } ", "static int Main() { var s = new A[3]; return 0; }", "all of its cases have values"),
        Rejects("fields are hidden", Shape, "static int Main() { var s = Circle(1); return s.Circle; }", "Circle"),
        Rejects("containing itself", "union Tree { Leaf, Node(Tree left, Tree right) } ", Zero, "Union 'Tree' contains itself"),
        Rejects("not sendable", "class C { public int X; } union A { X(C c), Y } class H { static readonly A a = Y; } ", Zero, "cannot safely share"),
        Rejects("'?' on another union", Shape, "static Shape F(Shape s) { s?; return s; } " + Zero, "'?' needs an Option or a Result, not 'Shape'"),
        Rejects("hidden task", "union Work<T> { Do(() -> T f), Not } class C { public int X; } ", "static async Task<int> G(C c) => c.X; static int Main() { var c = new C(); () -> Task<int> f = () => G(c); var w = Do(f); return 0; }", "shares a 'C'"),
        Rejects("empty", "union A { } ", Zero, "at least one case"),
        Rejects("repeated case", "union A { X, X } ", Zero, "Case 'X' is already declared"),
        Rejects("repeated value name", "union A { X(int a, int a) } ", Zero, "Value 'a' is already declared"),
        Returns42("the expected type decides", "union E<T> { Both(T a, T b), N } ", "static int F(E<long> e) => e switch { Both(var a, var b) => (int)(a + b), N => 0 }; static int Main() { E<long> x = Both(1, 2L); return F(x) + F(Both(30L, 9)); }"),
        Rejects("values of different types", "union E<T> { Both(T a, T b), N } ", "static int Main() { E<int> x = Both(1, true); return 0; }", "Expected"),
        Rejects("unused value", "union A { X(int v), Y } ", "static int Main() { X(1); return 0; }", "Is a 'return' missing before it?"),
        Rejects("unused error", "", "static Result<int, string> F(int x) { if (x == 0) { Err(\"zero\"); } return Ok(x); } static int Main() => 0;", "Is a 'return' missing before it?"),
        Rejects("empty parentheses", "union A { X() } ", Zero, "leave out the parentheses"),
        Rejects("readonly", "readonly union A { X } ", Zero, "A union cannot be 'readonly'"),
    ];

    private static (string, Action) Returns42(string name, string types, string members) => ($"union: {name}", () => AssertProgram(types, members, 42));

    private static (string, Action) Rejects(string name, string types, string members, string message) =>
        ($"union error: {name}", () => AssertProgramError(types, members, message));
}
