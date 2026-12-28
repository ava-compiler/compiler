namespace Ava.Compiler.Tests;

internal static partial class Program
{
    private const string BoxType =
        "class Box { public int V; public int Calls; public Box? Next; private int hidden; public int P { get { Calls++; return hidden; } set { hidden = value; } } public int this[int i] { get { Calls++; return hidden + i; } set { hidden = value; } } } ";

    private static (string Name, Action Body)[] LoopTests =>
    [
        ("for: sum", () => AssertNative("var sum = 0; for (var i = 0; i < 10; i++) { sum += i; } return sum - 3;", 42)),
        ("for: continue runs the step", () => AssertNative("var sum = 0; for (var i = 0; i < 10; i++) { if (i % 2 == 0) { continue; } sum += i; } return sum + 17;", 42)),
        ("for: break", () => AssertNative("var n = 0; for (var i = 0; ; i++) { if (i == 42) { n = i; break; } } return n;", 42)),
        ("for: without parts", () => AssertNative("var n = 0; for (;;) { n++; if (n == 42) { return n; } }", 42)),
        ("for: several steps", () => AssertNative("int a; var b = 0; for (a = 0, b = 100; a < b; a += 2, b--) { } return a + b - 92;", 42)),
        ("for: nested with the same name after", () => AssertNative("var n = 0; for (var i = 0; i < 3; i++) { for (int j = i; j < 3; j++) { n += 7; } } for (var i = 0; i < 0; i++) { n = 0; } return n;", 42)),
        ("for: body never ends", () => AssertNative("for (var i = 0; i < 3; i++) { return 42; } return 0;", 42)),
        ("for: only continue", () => AssertNative("var i = 0; for (; i < 42; i++) { continue; } return i;", 42)),
        ("for: step uses what the body assigns", () => AssertNative("int x; var n = 0; for (var i = 0; i < 10; i += x) { x = 2; n++; if (n == 3) { continue; } } return n + 37;", 42)),
        ("for: step uses what continue skips", () => AssertCompileError("int x; for (var i = 0; i < 10; i += x) { if (i == 3) { continue; } x = 2; } return 0;", "might not be assigned")),
        ("for: a variable that may be null again", () => AssertProgramError(BoxType, "static int Main() { Box? b = new Box(); for (var i = 0; i < 3; b = null) { i += b.V; } return 0; }", "might be null")),
        ("for: the variable ends with the loop", () => AssertCompileError("for (var i = 0; i < 3; i++) { } return i;", "Unknown variable 'i'")),
        ("for: lambdas share the variable", () => AssertProgram("", "static int Main() { var f = new (() -> int)[] { () => 0, () => 0, () => 0 }; for (var i = 0; i < 3; i++) { f[i] = () => i; } return f[0]() + f[1]() + f[2]() + 33; }", 42)),
        ("for: with using and await", () => AssertProgram("", "static async Task<int> One() { await Task.Delay(0); return 1; } static async Task<int> Main() { var n = 0; for (var i = 0; i < 42; i++) { if (i == 5) { n += await One(); continue; } n += await One(); } return n; }", 42)),

        ("foreach: array", () => AssertNative("var sum = 0; foreach (var x in new int[] { 1, 2, 39 }) { sum += x; } return sum;", 42)),
        ("foreach: slice and continue", () => AssertNative("var a = new long[] { 9, 1, 2, 3, 41, 9 }; var sum = 0L; foreach (long x in a[1..5]) { if (x == 2 || x == 3) { continue; } sum += x; } return (int)sum;", 42)),
        ("foreach: empty and break", () => AssertNative("var n = 40; foreach (var x in new int[0]) { n = 0; } foreach (var x in new int[] { 1, 2, 3 }) { if (x == 3) { break; } n++; } return n;", 42)),
        ("foreach: tuples", () => AssertNative("var n = 0; foreach (var (a, b) in new (int, int)[] { (1, 20), (2, 19) }) { n += a + b; } foreach ((int a, _) in new (int, int)[] { (0, 5) }) { n += a; } return n;", 42)),
        ("foreach: discard", () => AssertNative("var n = 0; foreach (var _ in new int[42]) { n++; } return n;", 42)),
        ("foreach: collection evaluated once", () => AssertProgram(BoxType, "static int[] Get(Box b) { b.Calls++; return new int[3]; } static int Main() { var b = new Box(); foreach (var x in Get(b)) { } return b.Calls * 42; }", 42)),
        ("foreach: another array assigned in the body", () => AssertNative("var a = new int[] { 20, 22 }; var n = 0; foreach (var x in a) { a = new int[0]; n += x; } return n;", 42)),
        ("foreach: each lambda has its own", () => AssertProgram("", "static int Main() { var f = new (() -> int)[] { () => 0, () => 0, () => 0 }; foreach (var i in new int[] { 0, 1, 2 }) { f[i] = () => i * 14; } return f[0]() + f[1]() + f[2](); }", 42)),
        ("foreach: enumerator", () => AssertProgram(
            "class Count { private int to; public Count(int to) { this.to = to; } public CountEnumerator GetEnumerator() => new CountEnumerator(to); } class CountEnumerator { private int to; private int at = -1; public CountEnumerator(int to) { this.to = to; } public bool MoveNext() { at++; return at < to; } public int Current => at; }",
            "static int Main() { var n = 0; foreach (var x in new Count(9)) { if (x == 4) { continue; } n += x; } return n + 10; }", 42)),
        ("foreach: enumerator is disposed", () => AssertProgram(
            "class Log { public int N; } class C<T> { public Log L = new Log(); public T V; public C(T v) { V = v; } public E<T> GetEnumerator() => new E<T>(this); } class E<T> : IDisposable { private C<T> c; public E(C<T> c) { this.c = c; } public bool MoveNext() => true; public T Current => c.V; public void Dispose() { c.L.N += 20; } }",
            "static int First(C<int> c) { foreach (var x in c) { return x; } return 0; } static int Main() { var c = new C<int>(2); var n = First(c); foreach (var x in c) { break; } return n + c.L.N; }", 42)),
        ("foreach: in is a usual name", () => AssertNative("var in = new int[] { 42 }; foreach (var x in in) { return x; } return 0;", 42)),
        ("foreach: variable cannot be changed", () => AssertCompileError("foreach (var x in new int[3]) { x = 1; } return 0;", "belongs to a 'foreach'")),
        ("foreach: tuple variable cannot be changed", () => AssertCompileError("foreach (var (a, b) in new (int, int)[3]) { b++; } return 0;", "belongs to a 'foreach'")),
        ("foreach: number", () => AssertCompileError("foreach (var x in 3) { } return 0;", "cannot go through a value of type 'int'")),
        ("foreach: null", () => AssertProgramError("", "static int F(int[]? a) { foreach (var x in a) { } return 0; } static int Main() => F(null);", "Variable 'a' of type 'int[]?' might be null")),
        ("foreach: no enumerator", () => AssertProgramError(BoxType, "static int Main() { foreach (var x in new Box()) { } return 0; }", "GetEnumerator")),
        ("foreach: variable cannot be changed in a lambda", () => AssertCompileError("foreach (var x in new int[3]) { () -> void f = () => x++; f(); } return 0;", "belongs to a 'foreach'")),
        ("foreach: tasks can share the variable", () => AssertProgram("", "static async Task<int> Main() { return await TaskGroup.Open(async g => { var n = 39; foreach (var i in new int[] { 0, 1, 2 }) { var t = g.Run(() => i); n += await t; } return n; }); }", 42)),
        ("for: tasks cannot share the variable", () => AssertProgramError("", "static async Task<int> Main() { return await TaskGroup.Open(async g => { var n = 0; for (var i = 0; i < 3; i++) { var t = g.Run(() => i); n += await t; } return n; }); }", "not sendable, because it captures 'i'")),
        ("foreach: missing in", () => AssertCompileError("foreach (var x : new int[3]) { } return 0;", "Expected 'in'")),

        ("compound: operators", () => AssertNative("var x = 5; x += 7; x *= 4; x -= 3; x /= 2; x %= 12; x <<= 4; x |= 3; x ^= 1; x &= 0xFE; x >>= 1; return x - 39;", 42)),
        ("compound: small types", () => AssertNative("byte b = 200; b += 55; b--; b >>= 1; short s = 5; s -= 7; uint u = 5; u -= 3; u <<= 2; return b + s - (int)u - 75;", 42)),
        ("compound: small type overflow", () => AssertPanic("byte b = 255; b++; return b;", "integer overflow")),
        ("compound: unsigned below zero", () => AssertPanic("uint u = 0; u--; return 0;", "integer overflow")),
        ("compound: larger value", () => AssertCompileError("var x = 1; x += 1L; return x;", "Expected 'int', found 'long'")),
        ("compound: long", () => AssertNative("var x = 1L; x += 20; x *= 2; return (int)x;", 42)),
        ("compound: index evaluated once", () => AssertProgram(BoxType, "static int I(Box b) { b.Calls++; return b.Calls; } static int Main() { var b = new Box(); var a = new int[] { 0, 4, 0 }; a[I(b)] += 37; a[I(b) - 1]++; return a[1] + (b.Calls - 2) * 100 + a[2]; }", 42)),
        ("compound: object evaluated once", () => AssertProgram(BoxType, "static Box Get(Box b) { b.Calls++; return b; } static int Main() { var b = new Box(); Get(b).V += 40; Get(b).V++; return b.V + b.Calls - 1; }", 42)),
        ("compound: property and indexer", () => AssertProgram(BoxType, "static int Main() { var b = new Box(); b.P = 5; b.P += 30; b[2] += 1; return b.P + b.Calls + 1; }", 42)),
        ("compound: struct in an array", () => AssertProgram("struct P { public int X; public (int, int) T; }", "static int Main() { var a = new P[2]; var i = 0; a[i + 1].X += 40; a[1].X++; a[i].X--; return a[1].X + a[0].X + 2; }", 42)),
        ("compound: struct from a call", () => AssertProgramError("struct P { public int X; }", "static P Get() => new P(); static int Main() { Get().X += 1; return 0; }", "Only variables, fields, and elements can be assigned")),
        ("compound: struct from a property", () => AssertProgramError("struct P { public int X; } class C { public P Pos { get; set; } }", "static int Main() { var c = new C(); c.Pos.X += 1; return 0; }", "Only variables, fields, and elements can be assigned")),
        ("compound: through properties once", () => AssertProgram("class A { public int N; public int V; public A Me { get { N++; return this; } } }", "static int Main() { var a = new A(); a.Me.V += 20; a.Me.Me.V += 19; return a.V + a.N; }", 42)),
        ("compound: own members", () => AssertProgram("class A { private int f; private int[] a = new int[2]; public A() { f += 1; } public int Run() { f += 20; this.f++; a[1] += f; a[1] -= 2; P += 2; return P; } public int P { get => a[1] + f; set { a[0] = value; f = 0; a[1] = value; } } }", "static int Main() { var a = new A(); return a.Run() - 2 + 0; }", 42)),
        ("compound: value changes the variable", () => AssertProgram("", "static int Main() { var x = 1; () -> int f = () => { x = 100; return 41; }; x += f(); return x; }", 42)),
        ("compound: value changes the index", () => AssertNative("var i = 0; var a = new int[] { 1, 10 }; () -> int f = () => { i = 1; return 5; }; a[i] += f(); return a[0] * 5 + a[1] + i + 1;", 42)),
        ("compound: value changes the object", () => AssertProgram(BoxType, "static int Main() { var b = new Box(); var old = b; () -> int f = () => { b = new Box(); return 42; }; b.V += f(); return old.V + b.V; }", 42)),
        ("compound: unassigned", () => AssertCompileError("int x; x += 1; return x;", "might not be assigned")),
        ("compound: readonly field", () => AssertProgramError("class A { public readonly int F = 1; }", "static int Main() { var a = new A(); a.F++; return 0; }", "is readonly")),
        ("compound: property without set", () => AssertProgramError("class A { public int P => 1; }", "static int Main() { var a = new A(); a.P++; return 0; }", "P")),
        ("compound: bool", () => AssertNative("var b = false; b |= true; b ^= false; b &= true; if (b) { return 42; } return 0;", 42)),
        ("compound: several targets", () => AssertCompileError("var a = 1; var b = 2; (a, b) += (1, 1); return 0;", "Only '=' can assign several targets")),
        ("compound: with null", () => AssertProgram(BoxType, "static int F(Box? b) { if (b != null && b.Next != null) { return 0; } if (b == null) { return 1; } b.V += 40; return b.V; } static int Main() => F(new Box()) + F(null) * 2;", 42)),
        ("compound: in a lambda", () => AssertProgram("", "static void Twice(() -> void f) { f(); f(); } static int Main() { var x = 0; Twice(() => x += 20); Twice(() => x++); return x; }", 42)),
        ("compound: extension property", () => AssertProgram(BoxType + "class Ext { public static int Double(this Box b) { get { b.Calls++; return b.V * 2; } set { b.V = value / 2; } } }", "static int Main() { var b = new Box(); b.V = 5; b.Double += 72; return b.V + b.Calls; }", 42)),
        ("compound: pointers", () => AssertProgram("", "static unsafe int Main() { var a = new int[] { 1, 2, 41 }; fixed (int* p = a) { var q = p; q++; q += 1; *q += 1; q[-1] -= 2; return *q + a[1]; } }", 42)),
        ("compound: after await", () => AssertProgram("", "static async Task<int> F(int x) { await Task.Delay(0); return x; } static async Task<int> Main() { var a = new int[] { 1, 2 }; var i = 0; a[i + 1] += await F(30); i++; a[i] += await F(await F(10)); return a[1]; }", 42)),
        ("step: before the variable", () => AssertCompileError("var x = 1; ++x; return x;", "Write '++' after the variable")),
        ("step: as a value", () => AssertCompileError("var x = 1; var y = x++; return y;", "Expected ';'")),
    ];

    private static (string Name, Action Body)[] BitTests =>
    [
        ("bits: precedence", () => AssertNative("var x = 8 | 2 ^ 3 & 1 << 1; if ((1 & 3) == 1 && (4 | 1) > 4) { return x + 34; } return 0;", 42)),
        ("bits: complement", () => AssertNative("var a = ~5; var b = ~0UL; var c = ~(byte)1; uint u = 1; var d = ~u; if (a != -6 || b != 18446744073709551615UL || c != -2 || d != 4294967294U) { return 1; } return ~-43;", 42)),
        ("bits: signed and unsigned shifts", () => AssertNative("var a = -16; var b = 0x80000000U; var c = -1L; var d = 0x8000000000000000UL; if (a >> 2 != -4 || b >> 31 != 1U || c >> 63 != -1L || d >> 62 != 2UL || 1 << 31 >= 0) { return 1; } return 21 << 1;", 42)),
        ("bits: variable shifts", () => AssertNative("var ok = 0; for (var n = 0; n < 64; n++) { if (1UL << n >> n == 1UL) { ok++; } } for (var n = 0; n < 32; n++) { if (-1 << n >> n == -1 && 0xFFFFFFFFU >> n << n >> n == 0xFFFFFFFFU >> n) { ok++; } } return ok - 54;", 42)),
        ("bits: shifts with many variables", () => AssertProgram("", "static int F(int a, int b, int c, int d, int e, int f, int g, int h) { var s = a << b; s += c << d; s += e >> f; s ^= g << h; s += d << a; s += b << c; s += h << g; var t = s >> a; return t + a + b + c + d + e + f + g + h + (a << (b << a)) - (1 << (a & b)); } static int Main() => F(1, 2, 3, 4, 50, 1, 2, 3);",
            Compute(1, 2, 3, 4, 50, 1, 2, 3))),
        ("bits: shift by the width", () => AssertPanic("var n = 32; return 1 << n;", "shift by a negative count, or by all bits or more")),
        ("bits: shift by a negative count", () => AssertPanic("var n = -1; return (int)(1L >> n);", "shift by a negative count")),
        ("bits: constant shift by the width", () => AssertPanic("return (int)(1L << 64);", "shift by a negative count")),
        ("bits: long shift by 32", () => AssertNative("var n = 32; return (int)(42L << n >> 32);", 42)),
        ("bits: unchecked shift", () => AssertProgram("", "static unsafe int Main() { var n = 33; return unchecked(21 << n) + unchecked(1 << 1024) - 1; }", 42)),
        ("bits: bool evaluates both sides", () => AssertProgram(BoxType, "static bool F(Box b, bool r) { b.V++; return r; } static int Main() { var b = new Box(); if (F(b, false) & F(b, true) | F(b, false) ^ F(b, true)) { return b.V + 38; } return 0; }", 42)),
        ("bits: mixed bool and number", () => AssertCompileError("var x = true | 1; return 0;", "Expected 'bool', found 'int'")),
        ("bits: long count", () => AssertCompileError("return 1 << 1L;", "Expected 'int', found 'long'")),
        ("bits: no strings", () => AssertCompileError("var x = \"a\" & \"b\"; return 0;", "Expected a numeric type")),
        ("bits: generic types end with two marks", () => AssertProgram(ListType, "static int Main() { var a = new List<List<int>>(); List<List<int>> b = a; Option<Option<int>> c = Some(Some(42)); if (c is Some(Some(var x))) { return x >> 0; } return 0; }", 42)),
        ("bits: hash", () => AssertProgram("", "static unsafe int Main() { var h = 2166136261U; foreach (var b in new byte[] { 97, 118, 97 }) { h ^= b; h = unchecked(h * 16777619U); } if (h == HASH) { return 42; } return 1; }".Replace("HASH", $"{Fnv("ava")}U"), 42)),
        ("literals: bases and separators", () => AssertNative("if (0xFF != 255 || 0b1010_0101 != 165 || 1_000_000 != 1000000 || 0xFFFF_FFFFU != 4294967295U || 0x7FFFFFFFFFFFFFFFL - 1L == 0L) { return 1; } return 0X2A;", 42)),
        ("literals: negative", () => AssertNative("sbyte s = -128; short t = -5; long l = -7; return s + t + (int)l + 182;", 42)),
        ("literals: negative below the type", () => AssertCompileError("sbyte s = -129; return 0;", "Expected 'sbyte', found 'int'")),
        ("literals: smallest int as unsigned", () => AssertCompileError("uint u = -2147483648; return 0;", "Expected 'uint', found 'int'")),
        ("literals: negative unsigned", () => AssertCompileError("uint u = -1; return 0;", "Expected 'uint', found 'int'")),
        ("literals: with uint", () => AssertNative("uint u = 41; u = u + 1; u = 1 * u & 0xFF; return (int)u;", 42)),
        ("literals: negative with uint", () => AssertNative("uint u = 5; long l = u + -47; return (int)-l;", 42)),
        ("literals: below zero with uint", () => AssertPanic("uint u = 5; u = u - 6; return 0;", "integer overflow")),
        ("literals: too large", () => AssertCompileError("return 0xFFFFFFFF;", "outside the signed 32-bit range")),
        ("literals: no digits", () => AssertCompileError("return 0x;", "'0x' is not a number")),
        ("literals: separator at the end", () => AssertCompileError("return 1_;", "'1_' is not a number")),
        ("literals: wrong digit", () => AssertCompileError("return 0b12;", "'0b12' is not a number")),
    ];

    private static int Compute(int a, int b, int c, int d, int e, int f, int g, int h)
    {
        var s = a << b;
        s += c << d;
        s += e >> f;
        s ^= g << h;
        s += d << a;
        s += b << c;
        s += h << g;
        var t = s >> a;
        return (t + a + b + c + d + e + f + g + h + (a << (b << a)) - (1 << (a & b))) & 0xFF;
    }

    private static uint Fnv(string text) => text.Aggregate(2166136261U, (hash, letter) => unchecked((hash ^ letter) * 16777619U));
}
