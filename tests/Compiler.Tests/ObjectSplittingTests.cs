namespace Ava.Compiler.Tests;

/// <summary>Tests which objects are created, and that programs do the same without them.</summary>
internal static class ObjectSplittingTests
{
    private const string Point = "class P(int x, int y) { public int X = x; public int Y = y; public P? Next; public int Sum() => X + Y; } ";

    public static readonly (string Name, Action Body)[] All =
    [
        Gone("an object with methods", Point, "static int F(int n) { var p = new P(n, 1); p.X = p.X + 1; return p.Sum(); } static int Main() => F(40);"),
        Gone("an object that changes in a loop", Point,
            "static int F(int n) { var p = new P(0, 0); for (var i = 0; i < n; i++) { if (i % 2 == 0) { p.X = p.X + i; } else { p.Y = p.Y + 2; } } return p.Sum(); } static int Main() => F(9) + 14;"),
        Gone("a new object in each round starts empty", Point,
            "static int F(int n) { var sum = 0; for (var i = 0; i < n; i++) { var p = new P(i, 0); if (p.Next == null) { sum = sum + p.X; } p.Next = null; } return sum; } static int Main() => F(9) + 6;"),
        Gone("a lambda and the variable that it shares", "",
            "static int F(int n) { var sum = 0; (int) -> int add = x => x + sum; for (var i = 0; i < n; i++) { sum = add(i); } return sum; } static int Main() => F(9) + 6;"),
        Gone("an object that another one holds", Point,
            "static int F(int n) { var a = new P(n, 1); var b = new P(1, 0); b.Next = a; var c = b.Next; if (c != null && c == a && b != a) { a.X = a.X + 1; return c.X + b.X; } return 0; } static int Main() => F(40);"),
        Gone("a virtual call", "abstract class A { public abstract int F(); } class B(int n) : A { int n = n; public override int F() => n; } class C : A { public override int F() => 1; } ",
            "static int G(int n) { A a = new B(n); return a.F(); } static int Main() => G(41) + new C().F();"),
        Gone("fields of all sizes", "struct S { public byte A; public short B; } class M { public byte A = 200; public sbyte B = -3; public double D = 1.5; public S S; public long L = 4294967296L; public bool Z; } ",
            "static int F(int n) { var m = new M(); if (n > 1) { m.A = 100; m.S.B = -5; m.Z = true; } return m.A + m.B + (int)(m.D * 2.0) + m.S.A + m.S.B + (int)(m.L / 4294967296L) + (m.Z switch { true => 1, false => 2 }); } static int Main() => F(2) - 55;"),
        Stays("an object that is returned", Point, "static P F(int n) { if (n > 50) { return F(n - 1); } return new P(n, 1); } static int Main() => F(41).Sum();"),
        Stays("one of two objects", Point, "static int F(int n) { var a = new P(n, 1); var b = new P(1, 1); var c = a; if (n > 50) { c = b; } c.X = c.X + 1; return a.Sum(); } static int Main() { var n = new int[] { 40 }; return F(n[0]); }"),
        Runs("async functions", Point,
            "static async Task<int> F(int n) { var p = new P(n, 0); for (var i = 0; i < 3; i++) { await Task.Delay(0); p.Y = p.Y + i; } return p.Sum(); } static async Task<int> Main() => await F(39);"),
        Runs("references in fields across collections", Point,
            "static P Make(int n) => new P(n, 0); static int F(int n) { var p = new P(0, 0); p.Next = Make(n); for (var i = 0; i < 50; i++) { var x = new P?[] { p.Next }; p.Next = x[0]; } if (p.Next is P q) { return q.X; } return 0; } static int Main() => F(42);"),
    ];

    private static (string, Action) Gone(string name, string types, string members) => ($"object splitting: {name}", () =>
    {
        Program.AssertProgram(types, members, 42);
        Assert.True(!Allocates(types, members), "An object is left.");
    });

    private static (string, Action) Stays(string name, string types, string members) => ($"object splitting: {name}", () =>
    {
        Program.AssertProgram(types, members, 42);
        Assert.True(Allocates(types, members), "No object is left.");
    });

    private static (string, Action) Runs(string name, string types, string members) => ($"object splitting: {name}", () => Program.AssertProgram(types, members, 42));

    /// <summary>Whether a function of the program creates an object.</summary>
    private static bool Allocates(string types, string members) =>
        AvaCompiler.CompileToAssembly($"{types} {Program.WrapClass(members)}").Split('\n')
            .SkipWhile(line => !line.StartsWith("Ava_", StringComparison.Ordinal)).Any(line => line.Contains("ava_allocate_object"));
}
