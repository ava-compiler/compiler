namespace Ava.Compiler.Tests;

internal static partial class Program
{
    private const string ColorType = "enum Color { Red, Green = 5, Blue } ";

    // A property, because the order in which fields in different files are initialized is not defined.
    private static (string Name, Action Body)[] EnumTests =>
    [
        ("enum values and casts", () => AssertProgram(
            ColorType,
            "static int Main() { var c = Color.Blue; if ((int)Color.Red != 0 || (Color)5 != Color.Green || (Color)(byte)0 == Color.Green || (Color)6L != c) { return 1; } return (int)c * 7; }",
            42)),
        ("enum cast without a member panics", () => AssertProgramPanic(ColorType, "static int Main() { var n = 4; var c = (Color)n; return 0; }", "the number is not a member of the enum")),
        ("enum cast above every member panics", () => AssertProgramPanic(ColorType, "static int Main() { var c = (Color)7L; return 0; }", "the number is not a member of the enum")),
        ("enum cast below every member panics", () => AssertProgramPanic(ColorType, "static int Main() { var n = 0 - 1; var c = (Color)n; return 0; }", "the number is not a member of the enum")),
        ("enum with many gaps", () => AssertProgram($"enum E {{ {string.Join(", ", Enumerable.Range(0, 5000).Select(index => $"M{index} = {index * 2}"))} }}", "static int Main() { var n = 42; return (int)(E)n; }", 42)),
        ("enum with the smallest numbers", () => AssertProgram("enum E { A = -2147483648, B } enum L : long { A = -9223372036854775808L }",
            "static int F(long x) => x switch { -9223372036854775808L => 20, < -2147483648 => 1, -2147483648 => 22, _ => 0 }; static int Main() { var x = -2147483648; if ((int)E.B - 1 != x || (long)L.A != -9223372036854775807L - 1L) { return 0; } return F((long)L.A) + F((long)x); }", 42)),
        ("enum value without its minus", () => AssertProgramError("enum E : long { A = 2147483648 }", "static int Main() => 0;", "outside the signed 32-bit range")),
        ("subtracting the largest number", () => AssertProgramError("", "static int Main() => 1 - 2147483648;", "outside the signed 32-bit range")),
        ("enum cast outside the underlying type panics", () => AssertProgramPanic("enum E : byte { A }", "static int Main() { var n = 256; var c = (E)n; return 0; }", "integer overflow")),
        ("enum cast to a smaller integer panics", () => AssertProgramPanic("enum E { A = 300 }", "static int Main() { var c = (byte)E.A; return 0; }", "integer overflow")),
        ("enum extreme values", () => AssertProgram(
            "enum S : sbyte { Low = -128, High = 127 } enum U : ulong { Low, High = 18446744073709551615UL } enum L : long { Low = -9223372036854775807L, One = 1, Two } enum W : ushort { Top = 65535, }",
            """
            static int Main() {
                var low = 0 - 128; var top = (ulong)U.High; var n = 0L - 9223372036854775807L;
                if ((S)low != S.Low || (int)S.High != 127 || S.Low > S.High) { return 1; }
                if ((U)top != U.High || U.High < U.Low || top != 18446744073709551615UL) { return 2; }
                if ((L)n != L.Low || (int)L.Two != 2 || L.Low >= L.One) { return 3; }
                if ((int)W.Top != 65535 || (W)65535 != W.Top) { return 4; }
                return 42;
            }
            """,
            42)),
        ("enum ordering", () => AssertProgram(
            "enum Level : sbyte { Low = -1, Middle, High }",
            "static bool Less(Level a, Level b) => a < b; static int Main() { if (Less(Level.Low, Level.Middle) && Level.High >= Level.High && !(Level.High <= Level.Low) && Level.High > Level.Low) { return 42; } return 1; }",
            42)),
        ("enum hash and equality", () => AssertProgram(
            ColorType,
            """
            static bool Same<T>(T a, T b) where T : IEquatable { return a == b && a.GetHashCode() == b.GetHashCode(); }
            static int Main() {
                var a = (Color.Red, "x", Some(Color.Blue)); var b = ((Color)0, "x", Some((Color)6));
                if (Same(a, b) && Same(Color.Green, (Color)5) && !Same(Some(Color.Red), None) && !Same(Color.Red, Color.Blue) && Color.Red != Color.Green) { return 42; }
                return 1;
            }
            """,
            42)),
        ("enum patterns", () => AssertProgram(
            ColorType,
            """
            static int F(Color c) => c switch { Color.Red => 1, Color.Green => 2, Color.Blue => 3 };
            static int G(Option<Color> c) => c switch { Some(Color.Red) => 10, None => 20, Some(Color.Blue) => 30, Some(var x) => (int)x };
            static int H((Color, bool) p) => p switch { (Color.Red, _) => 1, (Color.Green, true) => 2, (_, false) => 3, (Color.Blue, true) => 4 };
            static int Main() {
                var c = Color.Green;
                if (F(Color.Red) != 1 || F(c) != 2 || F(Color.Blue) != 3 || G(Some(c)) != 5 || G(Some(Color.Blue)) != 30 || G(None) != 20) { return 1; }
                if (H((c, true)) != 2 || H((c, false)) != 3 || H((Color.Blue, true)) != 4 || H((Color.Red, true)) != 1) { return 2; }
                if (c is Color.Green && !(c is Color.Red) && c is Color d && d == c) { return 42; }
                return 3;
            }
            """,
            42)),
        ("enum member patterns and guards", () => AssertProgram(
            ColorType + "class Car(Color color, int doors) { public Color Color { get; } = color; public readonly int Doors = doors; } ",
            """
            static int F(Car car) => car switch { { Color: Color.Red, Doors: > 2 } => 40, { Color: Color.Red } => 2, Car c when c.Color == Color.Blue => 1, _ => 0 };
            static int Main() => F(new Car(Color.Red, 4)) + F(new Car(Color.Red, 2)) + F(new Car(Color.Green, 2));
            """,
            42)),
        ("enum named like a member of its type", () => AssertProgram(
            ColorType + "class Car { public Color Color = Color.Blue; public static readonly Color Level = Color.Green; public static int Red() => (int)Color.Red; public int Sum() { Color = Color.Green; return (int)Color + (int)Color.Blue; } } class Bus { public Color Color { get; set; } = Color.Blue; public static Color First => Color.Red; public int Get() { Color = Color.Green; return (int)Color; } } ",
            "static int F(Color Color) => (int)Color + (int)Color.Blue; static int Main() { var Color = F(Color.Green); return Color + new Car().Sum() + (int)Car.Level * 3 + Car.Red() + new Bus().Get() + (int)Bus.First; }",
            42)),
        ("enum zero values", () => AssertProgram(
            ColorType + "struct S { public Color C; public byte B; } class K { public Color C; }",
            "static int Main() { var a = new Color[3]; var s = new S(); var k = new K(); if (a[2] == Color.Red && s.C == Color.Red && k.C == new Color() && new Option<Color>[1][0] is None) { return 42; } return 1; }",
            42)),
        ("small enums in memory and calls", () => AssertProgram(
            "enum B : byte { A, X = 200, Y } enum Big : long { Z, V = 5000000000L } struct S { public B One; public Big Two; public B Three; public string T; public S(B one, Big two, B three) { One = one; Two = two; Three = three; T = \"t\"; } }",
            """
            static B Last(int a, int b, int c, int d, int e, int f, B g, Big h, B i) { if (h == Big.V && g == B.Y) { return i; } return B.A; }
            static S Make(B b) => new S(b, Big.V, B.Y);
            static T Id<T>(T x) => x;
            static int Main() {
                var bs = new B[] { B.X, B.Y, B.A }; var ss = new S[2](Make(B.X)); ss[1] = Make(B.A); var slice = bs[1..];
                if (Last(1, 2, 3, 4, 5, 6, slice[0], ss[0].Two, bs[0]) != B.X || slice.Length != 2) { return 1; }
                if (ss[0] != Id(Make(Id(B.X))) || ss[1].One != B.A || ss[1].Three != B.Y || ss[0] == ss[1]) { return 2; }
                () -> B f = () => bs[0]; (B) -> int g = b => (int)b;
                return g(f()) - 158;
            }
            """,
            42)),
        ("enums in generics, statics, and lambdas", () => AssertProgram(
            ColorType + ListType + "class Cell<T>(T v) where T : ISendable, IEquatable { public T V = v; } class Settings { public static readonly Color Main = Color.Blue; public static readonly (Color, int) Pair = (Main, 1); public static readonly Color Cast = (Color)5; }",
            """
            static T[] Fill<T>(int n, (int) -> T make) => new T[n](i => make(i));
            static Option<Color> Parse(int n) { if (n == 0 || n == 5 || n == 6) { return Some((Color)n); } return None; }
            static Option<int> Twice(int n) { var c = Parse(n)?; return Some((int)c * 2); }
            static int Main() {
                var list = new List<Color>(); var i = 0;
                while (i < 10) { list.Add(Color.Red); list.Add(Settings.Main); i = i + 1; }
                var all = Fill(7, n => n switch { 5 => Color.Green, 6 => (Color)n, _ => Color.Red });
                if (list.Get(19) != Some(Color.Blue) || all[5] != Settings.Cast || all[6] != Settings.Pair.Item1 || all[0] != Color.Red) { return 1; }
                if (Twice(3) is Some(_) || Twice(6) != Some(12) || new Cell<Color>(Color.Green).V != Color.Green) { return 2; }
                var current = Color.Red; () -> void next = () => current = current switch { Color.Red => Color.Green, Color.Green => Color.Blue, Color.Blue => Color.Red };
                next(); next();
                return (int)current * 7;
            }
            """,
            42)),
        ("enum hides a type parameter's name only outside", () => AssertProgram(ColorType + "class Box<Color>(Color v) { public Color V = v; }", "static int Main() => new Box<int>(36).V + (int)new Box<Color>(Color.Blue).V;", 42)),
        ("enum members named like cases", () => AssertProgram("enum E { None, Some, Ok }", "static int Main() => E.Some switch { E.None => 1, E.Some => 42, E.Ok => 3 };", 42)),
        ("enum with many members", () => AssertProgram(
            $"enum Big {{ {string.Join(", ", Enumerable.Range(0, 300).Select(index => $"M{index} = {index * 3}"))} }}",
            "static int Main() { var i = 0; var sum = 0; while (i < 900) { sum = sum + (int)(Big)i / 3; i = i + 3; } if (sum == 44850 && (Big)897 == Big.M299) { return 42; } return 1; }",
            42)),
        ("enum missing case diagnostic", () => AssertProgramError(ColorType, "static int F(Color c) => c switch { Color.Red => 1, Color.Blue => 2 }; static int Main() => 0;", "'Color.Green' is missing")),
        ("enum missing case in an Option diagnostic", () => AssertProgramError(ColorType, "static int F(Option<Color> c) => c switch { None => 0, Some(Color.Red) => 1, Some(Color.Green) => 1 }; static int Main() => 0;", "'Some(Color.Blue)' is missing")),
        ("enum guarded case is missing diagnostic", () => AssertProgramError(ColorType, "static int F(Color c, bool b) => c switch { Color.Red => 1, Color.Blue => 2, Color.Green when b => 3 }; static int Main() => 0;", "'Color.Green' is missing")),
        ("enum repeated case diagnostic", () => AssertProgramError(ColorType, "static int F(Color c) => c switch { Color.Red => 1, Color.Red => 2, _ => 3 }; static int Main() => 0;", "can never be reached")),
        ("enum default after every member diagnostic", () => AssertProgramError(ColorType, "static int F(Color c) => c switch { Color.Red => 1, Color.Green => 2, Color.Blue => 3, _ => 4 }; static int Main() => 0;", "can never be reached")),
        ("enum pattern of another type diagnostic", () => AssertProgramError(ColorType + "enum E { A }", "static bool F(Color c) => c is E.A; static int Main() => 0;", "A value of type 'Color' is never 'E.A'")),
        ("enum number pattern diagnostic", () => AssertProgramError(ColorType, "static bool F(Color c) => c is 5; static int Main() => 0;", "A value of type 'Color' is never a number")),
        ("pattern of a class member diagnostic", () => AssertProgramError("class A { public static readonly int X = 1; }", "static bool F(int c) => c is A.X; static int Main() => 0;", "'A' is not an enum, so 'A.X' is not a pattern")),
        ("unknown enum member diagnostic", () => AssertProgramError(ColorType, "static int Main() => (int)Color.Pink;", "Enum 'Color' has no member 'Pink'")),
        ("unknown enum member pattern diagnostic", () => AssertProgramError(ColorType, "static bool F(Color c) => c is Color.Pink; static int Main() => 0;", "Enum 'Color' has no member 'Pink'")),
        ("enum compared with a number diagnostic", () => AssertProgramError(ColorType, "static bool F(Color c) => c == 5; static int Main() => 0;", "Expected 'Color', found 'int'")),
        ("enum ordered with a number diagnostic", () => AssertProgramError(ColorType, "static bool F(Color c) => c < 5; static int Main() => 0;", "Expected 'Color', found 'int'")),
        ("enum from a number diagnostic", () => AssertProgramError(ColorType, "static int Main() { Color c = 0; return 0; }", "Expected 'Color', found 'int'")),
        ("enum to a number diagnostic", () => AssertProgramError(ColorType, "static int Main() => Color.Red;", "Expected 'int', found 'Color'")),
        ("enum arithmetic diagnostic", () => AssertProgramError(ColorType, "static int Main() { var c = Color.Red + 1; return 0; }", "Expected a numeric type, found 'Color'")),
        ("enum cast to another enum diagnostic", () => AssertProgramError(ColorType + "enum E { A }", "static int Main() { var c = Color.Red; var e = (E)c; return 0; }", "Expected a numeric type, found 'Color'")),
        ("enum from bool diagnostic", () => AssertProgramError(ColorType, "static int Main() { var b = true; var e = (Color)b; return 0; }", "Expected a numeric type, found 'bool'")),
        ("enum without zero in an array diagnostic", () => AssertProgramError("enum E { A = 1, B }", "static int Main() { var a = new E[3]; return 0; }", "Type 'E' has no zero value because none of its members is 0")),
        ("enum without zero in a struct diagnostic", () => AssertProgramError("enum E { A = 1, B } struct S { public int N; public (E, int) P; }", "static int Main() { var a = new S(); return 0; }", "because no member of 'E' is 0")),
        ("enum field without zero diagnostic", () => AssertProgramError("enum E { A = 1, B } class C { E e; public C() { } }", "static int Main() => 0;", "Field 'e' must be assigned")),
        ("enum value out of range diagnostic", () => AssertProgramError("enum E : byte { A = 255, B }", "static int Main() => 0;", "'256' does not fit in 'byte'")),
        ("enum negative value diagnostic", () => AssertProgramError("enum E : uint { A = -1 }", "static int Main() => 0;", "'-1' does not fit in 'uint'")),
        ("enum equal values diagnostic", () => AssertProgramError("enum E { A = 1, B = 0, C }", "static int Main() => 0;", "Enum member 'A' already has the value 1")),
        ("enum repeated member diagnostic", () => AssertProgramError("enum E { A, A }", "static int Main() => 0;", "Enum member 'A' is already declared")),
        ("empty enum diagnostic", () => AssertProgramError("enum E { }", "static int Main() => 0;", "An enum needs at least one member")),
        ("enum of bool diagnostic", () => AssertProgramError("enum E : bool { A }", "static int Main() => 0;", "Expected an integer type")),
        ("enum computed value diagnostic", () => AssertProgramError("enum E { A, B = A }", "static int Main() => 0;", "Expected a number")),
        ("nullable enum diagnostic", () => AssertProgramError(ColorType, "static int F(Color? c) => 0; static int Main() => 0;", "Use 'Option<Color>' instead")),
        ("enum constraint diagnostic", () => AssertProgramError(ColorType, "static int F<T>(T c) where T : Color => 0; static int Main() => 0;", "'Color' is not an interface")),
        ("assigning an enum member diagnostic", () => AssertProgramError(ColorType, "static int Main() { Color.Red = Color.Blue; return 0; }", "Only variables, fields, and elements can be assigned")),
    ];
}
