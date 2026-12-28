using System.Globalization;

namespace Ava.Compiler.Tests;

internal static partial class Program
{
    private const string NotANumber = "var zero = 0.0; var nan = zero / zero; ";

    private static (string Name, Action Body)[] FloatTests =>
    [
        ("float: arithmetic", () => AssertNative("var a = 1.5; var b = a * 4 + 3 / 2.0 - 0.5; float f = 2.5f; f += 0.5f; f *= 3; f /= 2; f -= 0.5f + 0f; return (int)(b * 5 + f - 0.0) + 3;", 42)),
        ("float: literals", () => AssertNative("if (1e3 != 1000.0 || 1.5E-2 != 0.015 || 2d != 2.0 || 1_000.5 != 1000.5 || 0.1f == 0.1 || 0.5f != 0.5 || 3f != 3) { return 1; } return 42;", 42)),
        ("float: a slice is not a number", () => AssertNative("var a = new int[] { 1, 42, 3 }; return a[1..2][0];", 42)),
        ("float: comparisons", () => AssertNative("var a = 1.5; var b = 2.5; var n = 0; if (a < b) { n++; } if (a <= b) { n++; } if (b > a) { n++; } if (b >= a) { n++; } if (a != b) { n++; } if (a == 1.5) { n++; } if (a > b || a >= b || b < a || b <= a || a == b || a != 1.5) { n = 0; } return n * 7;", 42)),
        ("float: not a number", () => AssertNative(NotANumber + "var n = 0; if (nan < 1.0 || nan <= 1.0 || nan > 1.0 || nan >= 1.0 || nan == nan || 1.0 < nan || 1.0 >= nan) { return 1; } if (nan != nan && !(nan < 1.0) && !(nan == 1.0)) { n = 40; } var c = nan == nan; var d = nan != nan; if (!c & d) { n += 2; } return n;", 42)),
        ("float: division by zero is infinite", () => AssertNative("var zero = 0.0; var i = 1 / zero; if (i > 1e308 && -i < -1e308 && 1.0f / 0 > 3e38f && i + \"\" == \"Infinity\") { return 42; } return 1;", 42)),
        ("float: negative zero", () => AssertNative("var z = 0.0; var m = -z; if (m == z && 1 / m < 0 && m.GetHashCode() == z.GetHashCode() && (1, m).GetHashCode() == (1, z).GetHashCode() && m.ToString() == \"-0\") { return 42; } return 1;", 42)),
        ("float: remainder", () => AssertNative("var a = 7.5; var f = -7.5f; if (a % 2 != 1.5 || f % 2 != -1.5f) { return 1; } a %= 4; return (int)(a * 12);", 42)),
        ("float: from integers", () => AssertNative("byte b = 200; sbyte s = (sbyte)-5; uint u = 4000000000U; ulong l = 18446744073709551615UL; long n = -9007199254740993L; double x = b; double y = s; float z = u; double w = l; double v = n; var i = 7; double k = i; if (x != 200.0 || y != -5.0 || z != 4e9f || w != 18446744073709551616.0 || v != -9007199254740992.0 || k + 'a' != 104.0 || (float)l != 18446744073709551616f) { return 1; } return 42;", 42)),
        ("float: to integers", () => AssertNative("var a = 2147483647.9; var b = -2147483648.9; var c = 255.9; var d = -0.9; var e = 9223372036854774784.0; var f = -9223372036854775808.0; var g = 18446744073709549568.0; var h = 97.5f; if ((int)a != 2147483647 || (int)b != -2147483648 || (byte)c != 255 || (uint)d != 0U || (long)e != 9223372036854774784L || (long)f != -9223372036854775808L || (ulong)g != 18446744073709549568UL || (char)h != 'a' || (sbyte)-128.5 != -128 || (ulong)d != 0UL) { return 1; } return 42;", 42)),
        .. new (string Value, string Type)[]
        {
            ("2147483648.0", "int"), ("-2147483649.0", "int"), ("256.0", "byte"), ("-1.0", "byte"), ("-1.0", "uint"), ("9223372036854775808.0", "long"),
            ("-9223372036854777856.0", "long"), ("18446744073709551616.0", "ulong"), ("-1.0", "ulong"), ("55296.0", "char"), ("0.0 / (0.0 + zero)", "int"), ("1 / zero", "long"), ("3e9f", "int"),
        }.Select(item => ($"float: {item.Value} is no {item.Type}", (Action)(() => AssertPanic($"var zero = 0.0; var x = {item.Value}; var y = ({item.Type})x; return 0;", "integer overflow")))),
        ("float: unchecked conversion", () => AssertProgram("", "static unsafe int Main() { var x = 4294967338.0; return unchecked((int)x); }", 42)),
        ("float: promotion", () => AssertNative("float f = 0.1f; double d = f; var s = f + 1; float t = s; var m = f * 2.0; double r = m; if (d == 0.1 || (float)d != f) { return 1; } return 42;", 42)),
        ("float: double does not become float", () => AssertCompileError("float f = 1.5; return 0;", "Expected 'float', found 'double'")),
        ("float: does not become an integer", () => AssertCompileError("int i = 1.0; return 0;", "Expected 'int', found 'double'")),
        ("float: compound keeps the type", () => AssertCompileError("var f = 1f; f += 1.0; return 0;", "Expected 'float', found 'double'")),
        ("float: compound with an integer", () => AssertCompileError("var i = 1; i *= 1.5; return i;", "Expected 'int', found 'double'")),
        ("float: narrowing", () => AssertNative("var d = 1e300; var f = (float)d; if (f > 3e38f && (float)1e-300 == 0f && (float)0.1 == 0.1f) { return 42; } return 1;", 42)),
        ("float: no index", () => AssertCompileError("var a = new int[3]; return a[1.0];", "found 'double'")),
        ("float: no bits", () => AssertCompileError("var a = 1.5 & 1; return 0;", "Expected an integer type, found 'double'")),
        ("float: no complement", () => AssertCompileError("var a = ~1.5; return 0;", "Expected an integer type, found 'double'")),
        ("float: no shift", () => AssertCompileError("var a = 1.5 << 1; return 0;", "Expected an integer type, found 'double'")),
        ("float: no enum", () => AssertProgramError(ColorType, "static int Main() { var x = 5.0; var c = (Color)x; return 0; }", "Expected an integer type")),
        ("float: no pattern", () => AssertCompileError("var a = 1.5; return a switch { 1.5 => 1, _ => 2 };", "Patterns cannot test for a floating-point number")),
        ("float: no pattern with an integer", () => AssertCompileError("var a = 1.5; return a switch { 1 => 1, _ => 2 };", "Patterns cannot test for a floating-point number")),
        ("float: switch with when", () => AssertProgram("", "static int F(double d) => d switch { var x when x < 0 => 1, var x when x == 2.5 => 2, _ => 3 }; static int Main() => F(-1) * 10 + F(2.5) * 13 + F(9) * 2;", 42)),
        ("float: no exponent", () => AssertCompileError("var a = 1e; return 0;", "exponent of a number needs digits")),
        ("float: too large", () => AssertCompileError("var a = 1e39f; return 0;", "too large for 'float'")),
        ("float: atomic group of types", () => AssertProgram(ListType + "struct V { public float X; public double Y; public byte B; public float Z; }",
            "static V Make(int i) { var v = new V(); v.X = i; v.Y = i * 0.5; v.B = 3; v.Z = -i; return v; } static int Main() { var l = new List<V>(); for (var i = 0; i < 20; i++) { l.Add(Make(i)); } if (l.Get(12) is Some(var v)) { var (a, b, w) = (v.X, v.Y, v); if (w == Make(12) && Make(1) != Make(2) && Make(3).GetHashCode() == Make(3).GetHashCode()) { return (int)(v.X + v.Y + v.B - v.Z) + 9; } } return 1; }", 42)),
        ("float: many parameters", () => AssertProgram("",
            "static double F(double a, int i, float b, double c, double d, float e, double f, double g, double h, double j, float k, long l) => a + i * 2 + b * 3 + c * 4 + d * 5 + e * 6 + f * 7 + g * 8 + h * 9 + j * 10 + k * 11 + l; static int Main() { var x = F(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12L); return (int)x - 480; }",
            Weights() - 480)),
        ("float: many values across calls", () => AssertProgram("",
            "static double Id(double x) { return x; } static int Main() { var a = 1.0; var b = 2.0; var c = 3.0; var d = 4.0; var e = 5.0; var f = 6.0; var g = 7.0; var h = 8.0; var i = 9.0; var j = 10.0; var k = 11.0; var l = 12.0; var m = 13.0; var n = 14.0; var o = 15.0; var p = 16.0; for (var r = 0; r < 3; r++) { var t = a; a = b; b = c; c = d; d = e; e = f; f = g; g = h; h = i; i = j; j = k; k = l; l = m; m = n; n = o; o = p; p = t; } var q = Id(a) - b + c - d + e - f + g - h + i - j + k - l + m - n * 2 + o * 3 - p; return (int)(q + Id(a * b * 2)); }",
            Rotated())),
        ("float: across allocations", () => AssertProgram("class N { public double V; public N? Next; public N(double v, N? next) { V = v; Next = next; } }",
            "static int Main() { var sum = 0.0; var step = 0.25; N? last = null; for (var i = 0; i < 2000; i++) { last = new N(sum, last); sum += step; step = step * 1.0; } var n = 0.0; while (last != null) { n += last.V; last = last.Next; } return (int)(n / 499750.0 * 42); }", 42)),
        ("float: across await", () => AssertProgram("", "static async Task<float> Half(double x) { await Task.Delay(0); return (float)(x / 2); } static async Task<int> Main() { var a = 1.5; var b = 2.5f; var c = await Half(a * 10); return (int)(a * 10 + b * 2 + c + await Half(29)); }", 42)),
        ("float: captured", () => AssertProgram("", "static int Main() { var x = 1.5; var f = 0.5f; () -> void add = () => x += f; for (var i = 0; i < 81; i++) { add(); } return (int)x; }", 42)),
        ("float: static fields and arrays", () => AssertProgram("class C { public static readonly double Pi = 3.25; public static readonly (float, float, float) A = (1.5f, 2f, 0.25f); }", "static int Main() { var (x, y, z) = C.A; var a = new double[4](1.5); a[1] += C.Pi; a[2]++; a[3] = -a[0]; return (int)((a[1] + a[2] + a[3] + x * z) * 6.62); }", (int)((4.75 + 2.5 - 1.5 + 0.375) * 6.62))),
        ("float: generic", () => AssertProgram("", "static bool Same<T>(T a, T b) where T : IEquatable => a == b && a.GetHashCode() == b.GetHashCode(); static int Main() { if (Same(1.5, 1.5) && Same(1.5f, 1.5f) && !Same(1.5, 1.25) && Same(Some(0.0), Some(-0.0))) { return 42; } return 1; }", 42)),
        ("float: union", () => AssertProgram("union S { Circle(float r), Box(double w, float h), None2 }", "static double Area(S s) => s switch { Circle(var r) => r * r * 3, Box(var w, var h) => w * h, None2 => 0.5 }; static int Main() => (int)(Area(Circle(2f)) + Area(Box(5.9, 5f)) + Area(None2));", 42)),
        ("float: overlapping fields", () => AssertProgram("struct U { [Offset(0)] public float F; [Offset(0)] public uint I; }", "static unsafe int Main() { var u = new U(); u.F = 1f; if (u.I != 0x3F800000U) { return 1; } u.I = 0x42280000U; return (int)u.F; }", 42)),
        ("float: pointers", () => AssertProgram("", "static unsafe int Main() { var a = new double[] { 1.5, 40.5 }; fixed (double* p = a) { p[0] += p[1]; return (int)*p; } }", 42)),
        ("float: to C", () => AssertWithC(
            """
            struct P { public float X; public float Y; }
            struct Q { public double D; public int I; }
            struct R { public float A; public float B; public float C; }
            struct M { public float F; public int I; }
            struct L { public double A; public double B; public double C; }
            unsafe class Program {
                [Import("mix")] static extern double Mix(int a, double b, float c, long d, double e);
                [Import("p")] static extern P MakeP(P p, float f);
                [Import("q")] static extern Q MakeQ(Q q, Q r);
                [Import("r")] static extern R MakeR(R r);
                [Import("m")] static extern M MakeM(M m);
                [Import("l")] static extern L MakeL(L l, double d);
                [Import("many")] static extern float Many(P a, P b, P c, P d, P e, P f, P g, P h, P i, double j);
                [Import("apply")] static extern double Apply((double, P, float) -> double f, double x);
                static double Callback(double a, P p, float f) => a + p.X * p.Y + f;
                static P Point(float x, float y) { var p = new P(); p.X = x; p.Y = y; return p; }
                static int Main() {
                    if (Mix(1, 2.5, 3.5f, 4L, 5.5) != 16.5) { return 1; }
                    var p = MakeP(Point(1.5f, 2.5f), 2f);
                    if (p.X != 5f || p.Y != 3f) { return 2; }
                    var q = new Q(); q.D = 1.25; q.I = 7;
                    q = MakeQ(q, q);
                    if (q.D != 2.5 || q.I != 49) { return 3; }
                    var r = new R(); r.A = 1f; r.B = 2f; r.C = 3f;
                    r = MakeR(r);
                    if (r.A != 3f || r.B != 1f || r.C != 2f) { return 4; }
                    var m = new M(); m.F = 1.5f; m.I = 3;
                    m = MakeM(m);
                    if (m.F != 3f || m.I != 4) { return 5; }
                    var l = new L(); l.A = 1; l.B = 2; l.C = 3;
                    l = MakeL(l, 0.5);
                    if (l.A != 1.5 || l.B != 2.5 || l.C != 3.5) { return 6; }
                    var o = Point(1f, 2f);
                    if (Many(o, o, o, o, o, o, o, o, Point(3f, 4f), 0.5) != 31.5f) { return 7; }
                    return (int)Apply(Callback, 20.0);
                }
            }
            """,
            """
            typedef struct { float x, y; } P; typedef struct { double d; int i; } Q; typedef struct { float a, b, c; } R; typedef struct { float f; int i; } M; typedef struct { double a, b, c; } L;
            double mix(int a, double b, float c, long d, double e) { return a + b + c + d + e; }
            P p(P p, float f) { return (P){ p.y * f, p.x * f }; }
            Q q(Q q, Q r) { return (Q){ q.d + r.d, q.i * r.i }; }
            R r(R r) { return (R){ r.c, r.a, r.b }; }
            M m(M m) { return (M){ m.f * 2, m.i + 1 }; }
            L l(L l, double d) { return (L){ l.a + d, l.b + d, l.c + d }; }
            float many(P a, P b, P c, P d, P e, P f, P g, P h, P i, double j) { return a.x + a.y + b.x + b.y + c.x + c.y + d.x + d.y + e.x + e.y + f.x + f.y + g.x + g.y + h.x + h.y + i.x + i.y + j; }
            double apply(double (*f)(double, P, float), double x) { return f(x, (P){ 3, 7 }, 1.5f); }
            """)),
        ("float: variable arguments", () => AssertProgram("", "[Import(\"snprintf\")] static extern int Print(byte* target, long size, string format, double a, int b, double c); static unsafe int Main() { var a = new byte[20]; fixed (byte* p = a) { if (Print(p, 20, \"%.1f %d %.2f\", 1.5, 7, 2.25) != 10) { return 1; } } return a[0] - 7; }", 42)),
        ("float: C math", () => AssertProgram("", "[Import(\"sqrt\")] static extern double Sqrt(double x); [Import(\"powf\")] static extern float Pow(float x, float y); static int Main() { unsafe { return (int)(Sqrt(100) + Pow(2f, 5f)); } }", 42)),
        ("float: text", () => AssertNative(
            string.Concat(new[] { 0.1, 1.5, 100, 12345678.5, 1e15, 9007199254740992, 1.25e20, 1e-5, 0.00012345, 1.5e-6, 5e-324, 1.7976931348623157e308, 0.30000000000000004, 1.0 / 3, 1.25e17, 12.5, 1e23, 2.2250738585072014e-308 }
                .Select((value, index) => $"if (({value.ToString(CultureInfo.InvariantCulture)}d * 1.0) + \"\" != \"{value.ToString(CultureInfo.InvariantCulture)}\") {{ return {index + 1}; }} if (-{value.ToString(CultureInfo.InvariantCulture)}d + \"\" != \"-{value.ToString(CultureInfo.InvariantCulture)}\") {{ return {index + 101}; }} ")) + "return 42;", 42)),
        ("float: text of a float", () => AssertNative(
            string.Concat(new[] { 0.1f, 1.5f, 16777216f, 3.4028235e38f, 1e-45f, 1f / 3, 1e10f, 123456.79f, 0.001f }
                .Select((value, index) => $"if (({value.ToString("R", CultureInfo.InvariantCulture)}f * 1f).ToString() != \"{TextOf(value)}\") {{ return {index + 1}; }} ")) + "return 42;", 42)),
        ("float: text of other values", () => AssertNative(NotANumber + "if (nan + \"\" == \"NaN\" && (-1 / zero).ToString() == \"-Infinity\" && zero + \"\" == \"0\" && 1e16 + \"\" == \"1E+16\" && 1e-4 + \"\" == \"0.0001\" && \"x\" + 2f == \"x2\") { return 42; } return 1;", 42)),
    ];

    private static int Weights() => 1 + 4 + 9 + 16 + 25 + 36 + 49 + 64 + 81 + 100 + 121 + 12;

    private static int Rotated()
    {
        double At(int index) => (index + 3) % 16 + 1;
        var signs = 0.0;
        for (var index = 0; index < 13; index++)
            signs += index % 2 == 0 ? At(index) : -At(index);
        return (int)(signs - At(13) * 2 + At(14) * 3 - At(15) + At(0) * At(1) * 2) & 0xFF;
    }

    // .NET writes floats with exponents from 1E+08 instead of 1E+16.
    private static string TextOf(float value) => value is >= 1e7f and < 1e16f
        ? ((double)value).ToString("F0", CultureInfo.InvariantCulture)
        : value.ToString("R", CultureInfo.InvariantCulture);
}
