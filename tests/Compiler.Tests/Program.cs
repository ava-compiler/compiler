using System.Diagnostics;
using System.Text.RegularExpressions;
using Ava.Compiler;
using CliProgram = Ava.Cli.Program;

namespace Ava.Compiler.Tests;

internal static partial class Program
{
    private static readonly (string Name, Action Body)[] Tests =
    [
        ("assembly pipeline", AssemblyPipeline),
        ("DWARF line table", DwarfLineTable),
        ("return 42", () => AssertNative("return 42;", 42)),
        ("precedence and parentheses", () => AssertNative("return (2 + 3) * 8 + 2;", 42)),
        ("static function call", () => AssertNative(
            "static int Twice(int value) { return value * 2; } static int Main() { return Twice(20) + 2; }", 42, includeClass: false)),
        ("six arguments", () => AssertNative(
            "static int Sum(int a, int b, int c, int d, int e, int f) { return a + b + c + d + e + f; } static int Main() { return Sum(1, 2, 3, 4, 5, 27); }", 42, includeClass: false)),
        ("seven stack-aligned arguments", () => AssertNative(
            "static int Sum(int a, int b, int c, int d, int e, int f, int g) { return a + b + c + d + e + f + g; } static int Main() { return Sum(1, 2, 3, 4, 5, 6, 21); }", 42, includeClass: false)),
        ("eight stack-aligned arguments", () => AssertNative(
            "static int Sum(int a, int b, int c, int d, int e, int f, int g, int h) { return a + b + c + d + e + f + g + h; } static int Main() { return Sum(1, 2, 3, 4, 5, 6, 10, 11); }", 42, includeClass: false)),
        ("implicit void Main return", () => AssertNative("static void Main() { var value = 1; }", 0, includeClass: false)),
        ("explicit void Main return", () => AssertNative("static void Main() { return; }", 0, includeClass: false)),
        ("void function call", () => AssertNative(
            "static void Touch() { } static int Main() { Touch(); return 42; }", 42, includeClass: false)),
        ("void branch returns", () => AssertNative(
            "static void Choose(bool flag) { if (flag) { return; } return; } static int Main() { Choose(true); Choose(false); return 42; }", 42, includeClass: false)),
        ("non-void bare return diagnostic", () => AssertCompileError("return;", "must return a value")),
        ("void value return diagnostic", () => AssertCompileError(
            "static void Main() { return 1; }", "void function cannot return a value", includeClass: false)),
        ("var void diagnostic", () => AssertCompileError(
            "static void Touch() { } static int Main() { var x = Touch(); return 0; }", "Cannot infer a local type from a void call", includeClass: false)),
        ("panic expression statement", () => AssertPanic("panic();", "Ava panic")),
        ("return panic expression", () => AssertPanic("return panic();", "Ava panic")),
        ("panic bottom initialization", () => AssertPanic("int x = panic();", "Ava panic")),
        ("panic arithmetic operand", () => AssertPanic("return 1 + panic();", "Ava panic")),
        ("panic condition", () => AssertPanic("if (panic()) { return 1; } return 2;", "Ava panic")),
        ("void return panic", () => AssertPanic("static void Main() { return panic(); }", "Ava panic", includeClass: false)),
        ("panic argument", () => AssertPanic(
            "static void Take(int value) { } static void Main() { Take(panic()); }", "Ava panic", includeClass: false)),
        ("evaluated and panic", () => AssertPanic("var value = true && panic() == 0; return 1;", "Ava panic")),
        ("unevaluated and panic", () => AssertNative("if (false && panic() == 0) { return 1; } return 42;", 42)),
        ("unevaluated or panic", () => AssertNative("if (true || panic() == 0) { return 42; } return 1;", 42)),
        ("dynamic short circuit avoids panic", () => AssertNative("var value = false; if (value && panic() == 0) { return 1; } return 42;", 42)),
        ("conditional panic not taken", () => AssertNative(
            "static int Choose(bool flag) { if (flag) { return panic(); } return 42; } static int Main() { return Choose(false); }", 42, includeClass: false)),
        ("long literal and function call", () => AssertNative(
            "static long Twice(long value) { return value * 2L; } static int Main() { return (int)Twice(21); }", 42, includeClass: false)),
        ("implicit long widening", () => AssertNative("long x = 40; return (int)(x + 2);", 42)),
        ("long maximum literal", () => AssertNative("long x = 9223372036854775807L; return (int)(x - x);", 0)),
        ("long comparisons", () => AssertNative("long x = 42L; if (x > 40 && x == 42) { return 42; } return 1;", 42)),
        ("long division by zero", () => AssertNative("return (int)(42L / 0L);", 0)),
        ("long remainder", () => AssertNative("return (int)(100L % 7L) + 40;", 42)),
        ("long SSA loop", () => AssertNative("long x = 0; while (x < 10) { x = x + 2; } return (int)(x + 32);", 42)),
        ("long stack arguments", () => AssertNative(
            "static long Sum(long a, long b, long c, long d, long e, long f, long g) { return a + b + c + d + e + f + g; } static int Main() { return (int)Sum(1, 2, 3, 4, 5, 6, 21); }", 42, includeClass: false)),
        ("long narrowing overflow", () => AssertPanic("return (int)2147483648L;", "integer overflow")),
        ("long arithmetic overflow", () => AssertPanic("long x = 9223372036854775807L; return (int)(x + 1L);", "integer overflow")),
        ("long minimum divided by minus one", () => AssertPanic("long x = -9223372036854775807L - 1L; return (int)(x / -1L);", "integer overflow")),
        ("implicit narrowing diagnostic", () => AssertCompileError("long x = 1L; return x;", "Expected 'int', found 'long'")),
        ("invalid numeric cast diagnostic", () => AssertCompileError("return (int)(long)true;", "Expected a numeric type, found 'bool'")),
        ("long literal range diagnostic", () => AssertCompileError("return (int)9223372036854775808L;", "outside the signed 64-bit range")),
        ("small integer literals", () => AssertNative("sbyte a = 40; byte b = 250; short c = 300; ushort d = 60000; return a + 2;", 42)),
        ("small integer promotion", () => AssertNative("byte x = 255; return x + 1 - 214;", 42)),
        ("signed small checked cast", () => AssertNative("int x = -1; sbyte y = (sbyte)x; return y + 2;", 1)),
        ("small cast overflow", () => AssertPanic("return (byte)256;", "integer overflow")),
        ("uint literals and arithmetic", () => AssertNative("uint x = 40U; return (int)(x + 2U);", 42)),
        ("uint int promotion", () => AssertNative("uint x = 40U; return (int)(x + 2);", 42)),
        ("uint comparisons", () => AssertNative("uint x = 4294967295U; if (x > 1U) { return 42; } return 1;", 42)),
        ("uint addition overflow", () => AssertPanic("return (int)(4294967295U + 1U);", "integer overflow")),
        ("uint subtraction underflow", () => AssertPanic("return (int)(0U - 1U);", "integer overflow")),
        ("uint multiplication overflow", () => AssertPanic("return (int)(4294967295U * 2U);", "integer overflow")),
        ("uint division", () => AssertNative("return (int)(4000000000U / 100U);", 0)),
        ("uint division by zero", () => AssertNative("return (int)(42U / 0U);", 0)),
        ("negative to uint cast", () => AssertPanic("return (int)(uint)-1;", "integer overflow")),
        ("uint to int cast overflow", () => AssertPanic("return (int)4294967295U;", "integer overflow")),
        ("ulong maximum and comparison", () => AssertNative("ulong x = 18446744073709551615UL; if (x > 1UL) { return 42; } return 1;", 42)),
        ("ulong addition overflow", () => AssertPanic("return (int)(18446744073709551615UL + 1UL);", "integer overflow")),
        ("ulong division", () => AssertNative("return (int)(4000000000000UL / 10000000000UL);", 144)),
        ("ulong division by zero", () => AssertNative("return (int)(42UL / 0UL);", 0)),
        ("ulong to long cast overflow", () => AssertPanic("return (int)(long)18446744073709551615UL;", "integer overflow")),
        ("negative to ulong cast", () => AssertPanic("return (int)(ulong)-1L;", "integer overflow")),
        ("alternate unsigned suffix", () => AssertNative("return (int)42LU;", 42)),
        ("long ulong diagnostic", () => AssertCompileError("long x = 1; ulong y = 2UL; return (int)(x + y);", "Expected 'ulong', found 'long'")),
        ("ulong negation diagnostic", () => AssertCompileError("ulong x = 1UL; return (int)-x;", "not defined for 'ulong'")),
        ("division and remainder", () => AssertNative("return 100 / 7 * 10 + 100 % 7;", 142)),
        ("nested negation", () => AssertNative("return -(-20) + 22;", 42)),
        ("comments", () => AssertNative("/* before */ return 40 /* middle */ + // line\n 2;", 42)),
        ("locals and assignment", () => AssertNative("var x = 40; int y = 2; x = x + y; return x;", 42)),
        ("if else SSA merge", () => AssertNative("var x = 0; if (1 < 2) { x = 40; } else { x = 1; } return x + 2;", 42)),
        ("if without else keeps value", () => AssertNative("var x = 40; if (false) { x = 1; } return x + 2;", 42)),
        ("Definite assignment across branches", () => AssertNative("int x; bool flag = true; if (flag) { x = 42; } else { x = 42; } return x;", 42)),
        ("boolean operators", () => AssertNative("var ok = !(2 == 3); if (ok && 4 != 5 && 2 <= 2 && 3 > 2) { return 42; } return 1;", 42)),
        ("and short circuit", () => AssertNative(
            "static int Explode() { return 2147483647 + 1; } static int Main() { if (false && Explode() == 0) { return 1; } return 42; }", 42, includeClass: false)),
        ("or short circuit", () => AssertNative(
            "static int Explode() { return 2147483647 + 1; } static int Main() { if (true || Explode() == 0) { return 42; } return 1; }", 42, includeClass: false)),
        ("while loop", () => AssertNative("var i = 0; var total = 0; while (i < 10) { total = total + i; i = i + 1; } return total;", 45)),
        ("short circuit loop condition", () => AssertNative("var i = 0; var total = 0; while (i < 10 && total < 100) { total = total + i; i = i + 1; } return total;", 45)),
        ("nested loops", () => AssertNative("var i = 0; var total = 0; while (i < 3) { var j = 0; while (j < 3) { total = total + 1; if (total == 6) { break; } j = j + 1; } i = i + 1; } return total;", 9)),
        ("break from infinite loop", () => AssertNative("var x = 0; while (true) { x = x + 1; if (x == 42) { break; } } return x;", 42)),
        ("continue backedge", () => AssertNative("var i = 0; var sum = 0; while (i < 10) { i = i + 1; if (i % 2 == 0) { continue; } sum = sum + i; } return sum;", 25)),
        ("parallel phi copies", () => AssertNative("var x = 0; var y = 42; var i = 0; while (i < 9) { var temp = x; x = y; y = temp; i = i + 1; } return x;", 42)),
        ("multiple returns and bool call", () => AssertNative(
            "static int Check(bool flag) { if (flag) { return 42; } return 0; } static int Main() { return Check(true); }", 42, includeClass: false)),
        ("expression statement", () => AssertNative(
            "static int Ignored() { return 1; } static int Main() { Ignored(); return 42; }", 42, includeClass: false)),
        ("return from infinite loop", () => AssertNative(
            "static int Find() { while (true) { return 42; } } static int Main() { return Find(); }", 42, includeClass: false)),
        ("unassigned local diagnostic", () => AssertCompileError("int x; return x;", "might not be assigned")),
        ("unassigned branch diagnostic", () => AssertCompileError("int x; if (true) { x = 1; } return x;", "might not be assigned")),
        ("unassigned loop diagnostic", () => AssertCompileError("int x; while (false) { x = 1; } return x;", "might not be assigned")),
        ("local type diagnostic", () => AssertCompileError("bool x = 1; return 0;", "Expected 'bool', found 'int'")),
        ("condition type diagnostic", () => AssertCompileError("if (1) { return 1; } return 0;", "Expected 'bool', found 'int'")),
        ("break outside loop diagnostic", () => AssertCompileError("break; return 0;", "must be inside a loop")),
        ("missing return diagnostic", () => AssertCompileError(
            "static int Value() { var x = 1; } static int Main() { return 0; }", "does not return on every path", includeClass: false)),
        ("var initializer diagnostic", () => AssertCompileError("var x; return 0;", "requires an initializer")),
        ("addition overflow", () => AssertPanic("return 2147483647 + 1;", "integer overflow")),
        ("subtraction overflow", () => AssertPanic("return -2147483647 - 2;", "integer overflow")),
        ("multiplication overflow", () => AssertPanic("return 100000 * 100000;", "integer overflow")),
        ("negation overflow", () => AssertPanic("return -(-2147483647 - 1);", "integer overflow")),
        ("division by zero returns zero", () => AssertNative("return 1 / 0;", 0)),
        ("division by zero continues evaluation", () => AssertNative("return 40 + 2 / 0 + 2;", 42)),
        ("remainder by zero", () => AssertPanic("return 1 % 0;", "remainder by zero")),
        ("minimum divided by minus one", () => AssertPanic("return (-2147483647 - 1) / -1;", "integer overflow")),
        ("unknown function diagnostic", () => AssertCompileError(
            "static int Main() { return Missing(); }", "Unknown function 'Missing'", includeClass: false)),
        ("arity diagnostic", () => AssertCompileError(
            "static int One(int value) { return value; } static int Main() { return One(); }", "expects 1 arguments", includeClass: false)),
        ("Main parameter diagnostic", () => AssertCompileError(
            "static int Main(int value) { return value; }", "Main must return 'int', 'void', or 'Result<(), E>'", includeClass: false)),
        ("uint product above int range", () => AssertNative("uint a = 65536U; uint b = 32768U; if (a * b == 2147483648U) { return 42; } return 1;", 42)),
        ("uint maximum squared overflow", () => AssertPanic("uint a = 4294967295U; return (int)(a * a);", "integer overflow")),
        ("ulong product above long range", () => AssertNative("ulong a = 4294967296UL; if (a * 2147483648UL == 9223372036854775808UL) { return 42; } return 1;", 42)),
        ("ulong maximum squared overflow", () => AssertPanic("ulong a = 18446744073709551615UL; return (int)(a * a);", "integer overflow")),
        ("ulong maximum to int overflow", () => AssertPanic("ulong a = 18446744073709551615UL; return (int)a + 2;", "integer overflow")),
        ("ulong maximum to sbyte overflow", () => AssertPanic("ulong a = 18446744073709551615UL; return (sbyte)a + 2;", "integer overflow")),
        ("long to uint range", () => AssertNative("long a = 4294967295L; uint b = (uint)a; if (b == 4294967295U) { return 42; } return 1;", 42)),
        ("long to uint overflow", () => AssertPanic("long a = 4294967296L; uint b = (uint)a; return 1;", "integer overflow")),
        ("panic leaves other branch assigned", () => AssertNative(
            "static int F(bool c) { int x; if (c) { x = 42; } else { panic(); } return x; } static int Main() { return F(true); }", 42, includeClass: false)),
        ("panic in loop condition", () => AssertPanic("var i = 0; while (i < panic()) { i = i + 1; } return i;", "Ava panic")),
        ("division by minus one", () => AssertNative("var a = -42; var b = -1; return a / b + a % b;", 42)),
        ("minimum remainder minus one", () => AssertPanic("var a = -2147483647 - 1; var b = -1; return a % b;", "integer overflow")),
        ("wide immediates", () => AssertNative("long a = 1; a = a * 5000000000L + 5000000000L; if (a == 10000000000L && a > 9999999999L) { return 42; } return 1;", 42)),
        ("values live across calls", () => AssertNative(
            "static int Id(int x) { return x; } static int Main() { var a = Id(1); var b = Id(2); var c = Id(3); var d = Id(4); var e = Id(5); var f = Id(6); var g = Id(21); return a + b + c + d + e + f + g; }", 42, includeClass: false)),
        ("value live only around a loop", () => AssertNative(
            "static int F(int limit) { var i = 0; var s = 0; while (i < limit) { var a = i * 2; var b = a + 3; var c = b * a; s = s + c - b; i = i + 1; } return s; } static int Main() { return F(4); }", 68, includeClass: false)),
        ("argument register permutation", () => AssertNative(
            "static int F(int a, int b, int c, int d, int e, int f, int n) { if (n == 0) { return a * 100000 + b * 10000 + c * 1000 + d * 100 + e * 10 + f; } return F(b, a, d, e, c, f, n - 1); } static int Main() { if (F(1, 2, 3, 4, 5, 6, 1) == 214536 && F(1, 2, 3, 4, 5, 6, 6) == 123456) { return 42; } return 1; }", 42, includeClass: false)),
        ("more live values than registers", () => AssertNative(
            "var a = 1; var b = 2; var c = 3; var d = 4; var e = 5; var f = 6; var g = 7; var h = 8; var i = 9; var j = 10; var k = 11; var l = 12; var m = 13; var n = 0; while (n < 3) { var t = a; a = b; b = c; c = d; d = e; e = f; f = g; g = h; h = i; i = j; j = k; k = l; l = m; m = t; n = n + 1; } return a * 10 + m - b + c + d - e + f - g + h - i + j - k + l;", 55)),
        ("struct fields", () => AssertProgram("struct P { public int X; public int Y; }", "static int Main() { P p; p.X = 40; p.Y = 2; return p.X + p.Y; }", 42)),
        ("struct copies are independent", () => AssertProgram("struct P { public int X; public int Y; }", "static int Main() { var p = new P(); p.X = 42; var q = p; q.X = 1; return p.X; }", 42)),
        ("nested struct fields", () => AssertProgram("struct P { public int X; public int Y; } struct L { public P A; public P B; }", "static int Main() { var l = new L(); l.B.X = 40; l.B.Y = 2; var p = l.B; l.B = l.A; return p.X + p.Y + l.B.X; }", 42)),
        ("struct through branches and loops", () => AssertProgram("struct P { public int X; public int Y; }", "static int Main() { var p = new P(); var i = 0; while (i < 6) { if (i % 2 == 0) { p.X = p.X + i; } else { p.Y = p.Y + i; } i = i + 1; } return p.X * 6 + p.Y * 2; }", 54)),
        ("struct arguments and results", () => AssertProgram("struct P { public int X; public int Y; }", "static P Swap(P p) { P q; q.X = p.Y; q.Y = p.X; return q; } static int Main() { P p; p.X = 2; p.Y = 44; p = Swap(p); return p.X - p.Y; }", 42)),
        ("packed negative and unsigned fields", () => AssertProgram("struct M { public sbyte A; public ushort B; public long C; public bool D; public uint E; }", "static M Id(M m) { return m; } static int Main() { M m; m.A = (sbyte)-5; m.B = 65535; m.C = -7L; m.D = true; m.E = 4294967295U; var n = Id(m); if (n == m && n.A == -5 && n.B == 65535 && n.C == -7L && n.D && n.E == 4294967295U) { return 42; } return 1; }", 42)),
        ("struct spills to stack when registers run out", () => AssertProgram("struct P { public int X; public int Y; } struct Q { public long A; public long B; }", "static int F(int a, int b, int c, int d, int e, Q q, int f, P p) { return a + b + c + d + e + (int)q.A * 2 + (int)q.B + f + p.X * p.Y; } static int Main() { Q q; q.A = 5L; q.B = 6L; P p; p.X = 2; p.Y = 1; return F(1, 2, 3, 4, 5, q, 7, p); }", 40)),
        ("large struct returned in memory", () => AssertProgram("struct B { public long A; public byte B1; public int C; public (long, bool) D; }", "static B Make(int n) { B b; b.A = n; b.B1 = 200; b.C = n * 2; b.D = (n * 3L, true); return b; } static long Sum(B x, B y) { return x.A + y.A + x.B1 + y.C + x.D.Item1; } static int Main() { if (Make(1) == Make(1) && Make(1) != Make(2) && Make(3).D.Item2) { return (int)Sum(Make(1), Make(2)) - 168; } return 1; }", 42)),
        ("empty struct", () => AssertProgram("struct E { }", "static E F(int a, E e, int b) { if (a + b == 3) { return e; } return new E(); } static int Main() { E e = new E(); if (F(1, e, 2) == e) { return 42; } return 1; }", 42)),
        ("tuple elements", () => AssertProgram("", "static int Main() { (int, bool) t = (42, true); if (t.Item2) { return t.Item1; } return 1; }", 42)),
        ("tuple literal conversion", () => AssertProgram("", "static (long, byte) F() { return (40, 2); } static int Main() { (long, (byte, long)) t = (1, (2, 3)); return (int)F().Item1 + F().Item2 + (int)(t.Item1 + t.Item2.Item1 - t.Item2.Item2); }", 42)),
        ("tuple value widening", () => AssertProgram("", "static (int, int) F() { return (-40, 2); } static int Main() { (long, long) t = F(); return (int)(t.Item2 - t.Item1); }", 42)),
        ("destructuring declarations", () => AssertProgram("", "static (int, (bool, long)) F() { return (40, (true, 2L)); } static int Main() { var (a, (b, c)) = F(); (int d, (_, long e)) = F(); if (b) { return a + (int)c + d - (int)e - 38; } return 1; }", 42)),
        ("destructuring swap", () => AssertProgram("", "static int Main() { var a = 2; var b = 44; (a, b) = (b, a); return a - b; }", 42)),
        ("destructuring into elements and fields", () => AssertProgram("struct P { public int X; public int Y; }", "static int Main() { var xs = new int[2]; P p = new P(); var i = 0; (xs[i], i, xs[i + 1], p.X) = (30, 1, 5, 6); return xs[0] + xs[1] + i + p.X; }", 42)),
        ("zeroed array", () => AssertProgram("", "static int Main() { var a = new long[5]; a[3] = 42L; return (int)(a[0] + a[3] + a[4]) + a.Length - 5; }", 42)),
        ("array of each element size", () => AssertProgram("struct M { public sbyte A; public ushort B; public long C; public bool D; public uint E; }", "static int Main() { var a = new sbyte[3]; a[1] = (sbyte)-1; a[2] = 7; var b = new ushort[3]; b[1] = 65535; var c = new bool[3]; c[1] = true; var d = new uint[2]; d[1] = 4294967295U; var m = new M[3]; m[1].A = (sbyte)-9; m[1].C = -1L; m[1].E = 4294967295U; if (a[0] == 0 && a[1] == -1 && a[2] == 7 && b[0] == 0 && b[1] == 65535 && b[2] == 0 && c[1] && !c[0] && !c[2] && d[1] == 4294967295U && m[1].A == -9 && m[1].C == -1L && m[1].E == 4294967295U && m[0] == new M() && m[2] == m[0]) { return 42; } return 1; }", 42)),
        ("array elements are places", () => AssertProgram("struct P { public int X; public int Y; }", "static int Main() { var a = new P[2]; a[1].Y = 42; var p = a[1]; p.Y = 1; return a[1].Y + a[0].Y; }", 42)),
        ("nested fields of array elements", () => AssertProgram("struct P { public int X; public int Y; } struct L { public P A; public (long, P) B; }", "static int Main() { var a = new L[2]; a[1].B.Item2.Y = 40; a[1].A.Y = 2; a[1].B.Item2.X = 5; return a[1].B.Item2.Y + a[1].A.Y + a[1].A.X + a[0].B.Item2.Y; }", 42)),
        ("arrays share by reference", () => AssertProgram("", "static void Set(int[] a) { a[0] = 42; } static int Main() { var a = new int[1]; var b = a; Set(b); if (a == b && a != new int[1]) { return a[0]; } return 1; }", 42)),
        ("array literal and trailing comma", () => AssertProgram("", "static int Main() { var a = new long[] { 40, 1, 1, }; return (int)(a[0] + a[1] + a[2]) + new int[] { }.Length; }", 42)),
        ("filled array evaluates value once", () => AssertProgram("", "static int Main() { var rows = new int[3][](new int[2]); rows[0][1] = 42; if (rows[1] == rows[2]) { return rows[2][1]; } return 1; }", 42)),
        ("filled struct array", () => AssertProgram("struct P { public int X; public int Y; }", "static int Main() { P p; p.X = 20; p.Y = 1; var a = new P[2](p); a[0].Y = 2; return a[0].X + a[1].X + a[0].Y + new P[0](p).Length; }", 42)),
        ("recursive type through arrays", () => AssertProgram("struct Node { public int Value; public (int, Node)[] Next; }", "static int Main() { var none = new (int, Node)[] { }; Node leaf; leaf.Value = 40; leaf.Next = none; Node root; root.Value = 1; root.Next = new (int, Node)[] { (2, leaf) }; return root.Next[0].Item1 + root.Next[0].Item2.Value; }", 42)),
        ("slices share the array", () => AssertProgram("", "static int Main() { var a = new int[] { 1, 2, 3, 4, 5 }; var s = a[1..4]; s[0] = 40; var t = s[1..]; return a[1] + t.Length + t[..0].Length + a[..].Length - s[..2].Length - t[0]; }", 42)),
        ("slice as argument", () => AssertProgram("", "static int Sum(Slice<int> s) { var i = 0; var t = 0; while (i < s.Length) { t = t + s[i]; i = i + 1; } return t; } static int Main() { var a = new int[] { 9, 20, 22, 9 }; Slice<int> none = new Slice<int>(); return Sum(a[1..3]) + Sum(none) + Sum(a[4..]); }", 42)),
        ("long indexes", () => AssertProgram("", "static int Main() { var a = new int[3L]; long i = 2L; a[i] = 42; return a[1L..3][i - 1L]; }", 42)),
        ("structural equality", () => AssertProgram("struct P { public int X; public int Y; }", "static int Main() { P p = new P(); var q = p; var a = new int[1]; if (p == q && (1, true) == (1, true) && (1, true) != (1, false) && (1, 2) == (1L, 2L) && (a, 1) == (a, 1) && (a, 1) != (new int[1], 1)) { return 42; } return 1; }", 42)),
        ("hashing follows equality", () => AssertProgram("struct P { public int X; public int Y; }", "static int Main() { P p; p.X = 1; p.Y = 2; var q = p; P r; r.X = 2; r.Y = 1; var a = new int[1]; if (p.GetHashCode() == q.GetHashCode() && p.GetHashCode() != r.GetHashCode() && a.GetHashCode() == a.GetHashCode() && a.GetHashCode() != new int[1].GetHashCode() && (a, 1).GetHashCode() == (a, 1).GetHashCode() && 5.GetHashCode() == (2 + 3).GetHashCode()) { return 42; } return 1; }", 42)),
        ("generated code keeps values across allocation", () => AssertProgram("", "static int Main() { var a = 1; var b = 2; var c = 3; var d = 4; var e = 5; var f = 6; var g = 7; var x = new int[1](a + b); var y = new int[1](c + d); return a + b + c + d + e + f + g + x[0] + y[0] + 4; }", 42)),
        ("bounds: index at length", () => AssertProgramPanic("", "static int Main() { var a = new int[3]; return a[3]; }", "index out of range")),
        ("bounds: negative index", () => AssertProgramPanic("", "static int Main() { var a = new int[3]; return a[0 - 1]; }", "index out of range")),
        ("bounds: slice index", () => AssertProgramPanic("", "static int Main() { var a = new int[3]; return a[1..2][1]; }", "index out of range")),
        ("bounds: slice end", () => AssertProgramPanic("", "static int Main() { var a = new int[3]; return a[..4][0]; }", "index out of range")),
        ("bounds: slice order", () => AssertProgramPanic("", "static int Main() { var a = new int[3]; return a[2..1][0]; }", "index out of range")),
        ("bounds: negative slice start", () => AssertProgramPanic("", "static int Main() { var a = new int[3]; return a[(0 - 1)..][0]; }", "index out of range")),
        ("bounds: empty slice", () => AssertProgramPanic("", "static int Main() { var a = new int[3]; return new Slice<int>()[0]; }", "index out of range")),
        ("bounds: long index above int range", () => AssertProgramPanic("", "static int Main() { var a = new int[3]; return a[4294967296L]; }", "index out of range")),
        ("bounds: long slice bound above int range", () => AssertProgramPanic("", "static int Main() { var a = new int[3]; return a[0..4294967297L][0]; }", "index out of range")),
        ("bounds: store", () => AssertProgramPanic("", "static int Main() { var a = new int[3]; a[3] = 1; return 1; }", "index out of range")),
        ("negative array length", () => AssertProgramPanic("", "static int Main() { var n = -1; return new int[n].Length; }", "invalid array length")),
        ("value is evaluated before a store is checked", () => AssertProgramPanic("", "static int Main() { var a = new int[1]; a[1] = 1 % 0; return 1; }", "remainder by zero")),
        ("tuple containing panic", () => AssertProgramPanic("", "static int Main() { var (a, b) = (1, panic()); return a; }", "Ava panic")),
        ("fill value panics", () => AssertProgramPanic("", "static int Main() { var a = new int[3](panic()); return a[0]; }", "Ava panic")),
        ("unassigned field diagnostic", () => AssertProgramError("struct P { public int X; public int Y; }", "static int Main() { P p; p.X = 1; return p.Y; }", "Field 'p.Y' might not be assigned")),
        ("partly assigned struct diagnostic", () => AssertProgramError("struct P { public int X; public int Y; }", "static int Main() { P p; p.X = 1; var q = p; return 0; }", "Variable 'p' might not be assigned")),
        ("unassigned array diagnostic", () => AssertProgramError("", "static int Main() { int[] a; a[0] = 1; return 0; }", "Variable 'a' might not be assigned")),
        ("private field diagnostic", () => AssertProgramError("struct P { int X; }", "static int Main() { var p = new P(); return p.X; }", "Field 'X' of 'P' is private")),
        ("unknown field diagnostic", () => AssertProgramError("struct P { public int X; public int Y; }", "static int Main() { var p = new P(); return p.Z; }", "Type 'P' has no field or property 'Z'")),
        ("unknown type diagnostic", () => AssertProgramError("", "static int Main() { Missing m; return 0; }", "Unknown type 'Missing'")),
        ("self-containing struct diagnostic", () => AssertProgramError("struct A { B X; } struct B { (int, A) Y; }", "static int Main() { return 0; }", "contains itself")),
        ("duplicate type diagnostic", () => AssertProgramError("struct A { } struct A { }", "static int Main() { return 0; }", "Type 'A' is already declared")),
        ("array without element values diagnostic", () => AssertProgramError("", "static int Main() { var a = new int[3][]; return 0; }", "'int[]' has no zero value")),
        ("struct holding reference has no zero diagnostic", () => AssertProgramError("struct R { public int[] A; }", "static int Main() { var r = new R(); return 0; }", "'R' has no zero value")),
        ("slice equality diagnostic", () => AssertProgramError("", "static int Main() { var a = new int[1]; if (a[..] == a[..]) { return 1; } return 0; }", "Operator '==' is not defined for 'Slice<int>'")),
        ("slice hash diagnostic", () => AssertProgramError("", "static int Main() { var a = new int[1]; return (1, a[..]).GetHashCode(); }", "cannot be hashed")),
        ("struct type mismatch diagnostic", () => AssertProgramError("struct P { public int X; public int Y; } struct Q { public int X; public int Y; }", "static int Main() { P p = new Q(); return 0; }", "Expected 'P', found 'Q'")),
        ("tuple size diagnostic", () => AssertProgramError("", "static int Main() { var (a, b, c) = (1, 2); return 0; }", "Cannot destructure '(int, int)' into 3 parts")),
        ("assignment to temporary diagnostic", () => AssertProgramError("struct P { public int X; public int Y; }", "static P F() { return new P(); } static int Main() { F().X = 1; return 0; }", "Only variables, fields, and elements can be assigned")),
        ("assignment to length diagnostic", () => AssertProgramError("", "static int Main() { var a = new int[1]; a.Length = 2; return 0; }", "Only variables, fields, and elements can be assigned")),
        ("ulong index diagnostic", () => AssertProgramError("", "static int Main() { var a = new int[1]; return a[0UL]; }", "Expected 'long', found 'ulong'")),
        ("class fields and methods", () => AssertProgram("class C { public int X; public int Y = 2; public int Sum() { return X + this.Y; } public void Set(int x) { X = x; } }", "static int Main() { var c = new C(); c.Set(40); var d = c; d.Y = d.Y + 0; return c.Sum(); }", 42)),
        ("objects are references", () => AssertProgram("class C { public int X; public int Y = 2; public int Sum() { return X + this.Y; } public void Set(int x) { X = x; } }", "static void Change(C c) { c.X = 42; } static int Main() { var a = new C(); var b = new C(); Change(a); if (a != b && a == a && a.GetHashCode() == a.GetHashCode() && a.GetHashCode() != b.GetHashCode()) { return a.X + b.X; } return 1; }", 42)),
        ("mixed field sizes in objects", () => AssertProgram("class F { public byte A = 200; public long B = -5L; public (short, bool) C = ((short)-3, true); public uint D = 4294967295U; public Slice<int> E; public int[] G = new int[] { 7 }; }", "static int Main() { var f = new F(); f.C.Item1 = (short)-4; f.G[0] = 9; f.E = f.G[..]; if (f.A == 200 && f.B == -5L && f.C == (-4, true) && f.D == 4294967295U && f.E[0] == 9) { return 42; } return 1; }", 42)),
        ("constructor overloads", () => AssertProgram("class O { public int K; public O() { K = 1; } public O(int a) { K = 2; } public O(long a) { K = 3; } public O(bool a, int b) { K = 4; } }", "static int Main() { short s = 1; return new O().K * 1000 + new O(1).K * 100 + new O(1L).K * 10 + new O(true, 1).K - 1234 + new O(s).K + 40; }", 42)),
        ("constructor chaining runs initializers once", () => AssertProgram("class T { public int A = 5; public int B; public T(int b) { B = b; } public T() : this(30) { A = A + 7; } }", "static int Main() { var t = new T(); return t.A + t.B; }", 42)),
        ("primary constructor", () => AssertProgram("class P(int x, int y) { public int X = x; public int Sum = x + y; public P(int both) : this(both, both) { X = 1; } }", "static int Main() { var p = new P(3, 4); var q = new P(17); return p.X + p.Sum + q.X + q.Sum - 3; }", 42)),
        ("constructor early return", () => AssertProgram("class E { public int[] A; public E(bool c) { if (c) { A = new int[1](42); return; } A = new int[2]; } }", "static int Main() { return new E(true).A[0] + new E(false).A[1]; }", 42)),
        ("struct constructors", () => AssertProgram("struct S(int x) { public int X = x; public int Y = 2; public int Z; public S(int a, int b) : this(a * b) { Z = this.X; } }", "static int Main() { var s = new S(38); var t = new S(2, 3); return s.X + s.Y + s.Z + t.Z + t.Y - 6 + new S().X; }", 42)),
        ("struct constructor returns large value", () => AssertProgram("struct B { public long A; public long[] R; public int C; public B(long a) { A = a; R = new long[] { a, a }; C = R.Length; } }", "static int Main() { var b = new B(20L); return (int)(b.A + b.R[1]) + b.C; }", 42)),
        ("private constructor and static factory", () => AssertProgram("class F { public int V; F(int v) { V = v; } public static F Make() { return new F(42); } }", "static int Main() { return F.Make().V; }", 42)),
        ("private members inside the type", () => AssertProgram("class A { int v; public A(int x) { v = x; } int Get() { return v; } public int Add(A other) { return Get() + other.v + other.Get(); } }", "static int Main() { return new A(2).Add(new A(20)); }", 42)),
        ("static calls across types", () => AssertProgram("class U { public static int Twice(int x) { return Half(x * 4); } static int Half(int x) { return x / 2; } } struct Z { public static int One() { return 1; } }", "static int Main() { return U.Twice(20) + Z.One() + Z.One(); }", 42)),
        ("names with underscores stay distinct", () => AssertProgram("class A_B { public static int C() { return 40; } } class A { public static int B_C() { return 2; } }", "static int Main() { return A_B.C() + A.B_C(); }", 42)),
        ("locals hide fields", () => AssertProgram("class H { public int X = 1; public int F() { var X = 41; return X + this.X; } }", "static int Main() { return new H().F(); }", 42)),
        ("recursive objects", () => AssertProgram("class N { public int V; public N? Next; public N(int v) { V = v; } }", "static int Main() { var a = new N(1); a.Next = new N(41); a.Next = a.Next; var n = a.Next; if (n != null) { return a.V + n.V; } return 1; }", 42)),
        ("statement constructs object", () => AssertProgram("class W { public W(int[] a) { a[0] = 42; } }", "static int Main() { var a = new int[1]; new W(a); return a[0]; }", 42)),
        ("null narrowing with early return", () => AssertProgram("class N { public int V; public N? Next; public N(int v) { V = v; } }", "static int F(N? n) { if (n == null) { return 2; } return n.V; } static int Main() { return F(null) + F(new N(40)); }", 42)),
        ("null narrowing in conditions", () => AssertProgram("class N { public int V; public N? Next; public N(int v) { V = v; } }", "static bool F(N? n, N? m) { return !(n == null) && n.V == 1 || m != null && m.V == 2; } static int Main() { if (F(new N(1), null) && F(null, new N(2)) && !F(null, null) && !F(new N(3), new N(3))) { return 42; } return 1; }", 42)),
        ("null narrowing after assignment", () => AssertProgram("class N { public int V; public N? Next; public N(int v) { V = v; } }", "static int Main() { N? n = null; if (n == null) { n = new N(42); } return n.V; }", 42)),
        ("null narrowing through loop", () => AssertProgram("class N { public int V; public N? Next; public N(int v) { V = v; } }", "static int Main() { N? n = null; var i = 0; while (i < 3) { var m = new N(i); m.Next = n; n = m; i = i + 1; } var s = 0; while (true) { if (n == null) { break; } s = s * 10 + n.V; n = n.Next; } return s - 168; }", 42)),
        ("null narrowing of readonly fields", () => AssertProgram("class R { public readonly R? Next; public int V = 42; public R(R? next) { Next = next; } }", "static int Main() { var r = new R(new R(null)); if (r.Next != null && r.Next.Next == null) { return r.Next.V; } return 1; }", 42)),
        ("nullable arrays and elements", () => AssertProgram("class N { public int V; public N? Next; public N(int v) { V = v; } }", "static int Main() { int[]? a = null; if (a != null) { return a[0]; } a = new int[] { 2 }; var ns = new N?[3]; ns[1] = new N(40); var n = ns[1]; if (n != null && ns[0] == null) { return n.V + a[0]; } return 1; }", 42)),
        ("nullable array of nullable arrays", () => AssertProgram("", "static int Main() { var a = new int[]?[2]; a[0] = new int[] { 42 }; var b = a[0]; if (b != null && a[1] == null) { return b[0]; } return 1; }", 42)),
        ("nullable equality and hashing", () => AssertProgram("class N { public int V; public N? Next; public N(int v) { V = v; } }", "static int Main() { var a = new N(1); N? b = a; N? c = null; if (a == b && b != c && (c, 1) == (null, 1) && c.GetHashCode() == c.GetHashCode() && (b, 1).GetHashCode() == (a, 1).GetHashCode()) { return 42; } return 1; }", 42)),
        ("nullable fields default to null", () => AssertProgram("class N { public int V; public N? Next; public N(int v) { V = v; } }", "static int Main() { (N?, int) t = (null, 42); if (new N(1).Next == null && t.Item1 == null) { return t.Item2; } return 1; }", 42)),
        ("arguments evaluated before constructor", () => AssertProgram("class Q { public int V; public Q(int a, int b) { V = a * 10 + b; } } class K { public int N; public int Next() { N = N + 1; return N; } }", "static int Main() { var k = new K(); return new Q(k.Next() + 3, k.Next()).V; }", 42)),
        ("objects live across calls", () => AssertProgram("class N { public int V; public N? Next; public N(int v) { V = v; } }", "static N Mk(int v) { return new N(v); } static int Main() { var a = Mk(1); var b = Mk(2); var c = Mk(3); var d = Mk(4); var e = Mk(5); var f = Mk(6); var g = Mk(21); return a.V + b.V + c.V + d.V + e.V + f.V + g.V; }", 42)),
        ("constructor argument panics", () => AssertProgramPanic("class N { public int V; public N? Next; public N(int v) { V = v; } }", "static int Main() { return new N(panic()).V; }", "Ava panic")),
        ("field initializer panics", () => AssertProgramPanic("class I { public int V = 1 % 0; }", "static int Main() { return new I().V; }", "remainder by zero")),
        ("array field bounds", () => AssertProgramPanic("class I { public int[] V = new int[2]; }", "static int Main() { var i = new I(); i.V[2] = 1; return 0; }", "index out of range")),
        ("possible null member diagnostic", () => AssertProgramError("class N { public int V; public N? Next; public N(int v) { V = v; } }", "static int Main() { N? n = null; var m = n; return m.V; }", "Variable 'm' of type 'N?' might be null")),
        ("possible null after reassignment diagnostic", () => AssertProgramError("class N { public int V; public N? Next; public N(int v) { V = v; } }", "static int Main() { N? n = new N(1); n = n.Next; return n.V; }", "might be null")),
        ("possible null in loop diagnostic", () => AssertProgramError("class N { public int V; public N? Next; public N(int v) { V = v; } }", "static int Main() { N? n = new N(1); var i = 0; while (i < 2) { i = i + n.V; n = n.Next; } return i; }", "might be null")),
        ("possible null after loop with break diagnostic", () => AssertProgramError("class N { public int V; public N? Next; public N(int v) { V = v; } }", "static int Main() { N? n = new N(1); while (n != null) { if (n.V == 1) { n = null; break; } } return n.V; }", "might be null")),
        ("mutable field is not narrowed diagnostic", () => AssertProgramError("class N { public int V; public N? Next; public N(int v) { V = v; } }", "static int Main() { var n = new N(1); if (n.Next != null) { return n.Next.V; } return 1; }", "Field 'n.Next' of type 'N?' might be null")),
        ("possible null under or diagnostic", () => AssertProgramError("class N { public int V; public N? Next; public N(int v) { V = v; } }", "static int Main() { N? n = null; if (n != null || true) { return n.V; } return 1; }", "might be null")),
        ("possible null index diagnostic", () => AssertProgramError("", "static int Main() { int[]? a = null; if (1 < 2) { a = null; } return a[0]; }", "might be null")),
        ("possible null method diagnostic", () => AssertProgramError("class C { public int X; public int Y = 2; public int Sum() { return X + this.Y; } public void Set(int x) { X = x; } }", "static int Main() { C? c = null; return c.Sum(); }", "might be null")),
        ("null to non-nullable diagnostic", () => AssertProgramError("class N { public int V; public N? Next; public N(int v) { V = v; } }", "static int Main() { N n = null; return 0; }", "Expected 'N', found 'null'")),
        ("nullable to non-nullable diagnostic", () => AssertProgramError("class N { public int V; public N? Next; public N(int v) { V = v; } }", "static int Main() { var n = new N(1); N m = n.Next; return 0; }", "Expected 'N', found 'N?'")),
        ("null inference diagnostic", () => AssertProgramError("", "static int Main() { var n = null; return 0; }", "Cannot infer a type for 'n' from 'null'")),
        ("null check of non-nullable diagnostic", () => AssertProgramError("class N { public int V; public N? Next; public N(int v) { V = v; } }", "static int Main() { var n = new N(1); if (n == null) { return 1; } return 0; }", "is never null")),
        ("nullable value type diagnostic", () => AssertProgramError("", "static int Main() { int? x = 1; return 0; }", "'?' applies only to reference types, not 'int'")),
        ("array of classes needs values diagnostic", () => AssertProgramError("class N { public int V; public N? Next; public N(int v) { V = v; } }", "static int Main() { var a = new N[3]; return 0; }", "'N' has no zero value")),
        ("private function diagnostic", () => AssertProgramError("class A { int F() { return 1; } public A() { } }", "static int Main() { return new A().F(); }", "Function 'F' of 'A' is private")),
        ("private constructor diagnostic", () => AssertProgramError("class A { A() { } }", "static int Main() { new A(); return 0; }", "Every constructor of 'A' is private")),
        ("private class field diagnostic", () => AssertProgramError("class A { int v; public A() { } }", "static int Main() { return new A().v; }", "Field 'v' of 'A' is private")),
        ("no matching constructor diagnostic", () => AssertProgramError("class N { public int V; public N? Next; public N(int v) { V = v; } }", "static int Main() { return new N(true).V; }", "Expected 'int', found 'bool'")),
        ("no matching overload diagnostic", () => AssertProgramError("class A { public A() { } public A(int x) { } }", "static int Main() { new A(true); return 0; }", "No constructor of 'A' accepts (bool)")),
        ("ambiguous constructor diagnostic", () => AssertProgramError("class A { public A(int x, long y) { } public A(long x, int y) { } }", "static int Main() { new A(1, 1); return 0; }", "matches several constructors")),
        ("duplicate constructor diagnostic", () => AssertProgramError("class A { public A(int x) { } public A(int y) { } }", "static int Main() { return 0; }", "same parameter types")),
        ("unassigned non-nullable field diagnostic", () => AssertProgramError("class A { public int[] V; }", "static int Main() { return 0; }", "Field 'V' must be assigned before the constructor returns")),
        ("unassigned field at early return diagnostic", () => AssertProgramError("class A { public int[] V; public A(bool c) { if (c) { return; } V = new int[1]; } }", "static int Main() { return 0; }", "Field 'V' must be assigned")),
        ("unassigned struct constructor field diagnostic", () => AssertProgramError("struct A { public int[] V; public A(int x) { } }", "static int Main() { return 0; }", "Field 'V' must be assigned")),
        ("field read before assignment diagnostic", () => AssertProgramError("class A { public int[] V; public A() { V = new int[V.Length]; } }", "static int Main() { return 0; }", "Field 'V' might not be assigned")),
        ("this leaks before assignment diagnostic", () => AssertProgramError("class A { public int[] V; public A() { B.Use(this); V = new int[1]; } } class B { public static void Use(A a) { } }", "static int Main() { return 0; }", "'this' cannot be used before field 'V' is assigned")),
        ("method call before assignment diagnostic", () => AssertProgramError("class A { public int[] V; public A() { F(); V = new int[1]; } void F() { } }", "static int Main() { return 0; }", "'this' cannot be used before field 'V' is assigned")),
        ("initializer uses instance diagnostic", () => AssertProgramError("class A { public int X = 1; public int Y = X; }", "static int Main() { return 0; }", "cannot be used in a field initializer")),
        ("chained argument uses instance diagnostic", () => AssertProgramError("class A { public int X; public A(int x) { X = x; } public A() : this(X) { } }", "static int Main() { return 0; }", "cannot be used in a field initializer or a constructor's")),
        ("primary parameter outside initializer diagnostic", () => AssertProgramError("class A(int x) { public int X = x; public int F() { return x; } }", "static int Main() { return 0; }", "Unknown variable 'x'")),
        ("unchained constructor beside primary diagnostic", () => AssertProgramError("class A(int x) { public int X = x; public A() { } }", "static int Main() { return 0; }", "must call another one")),
        ("constructor cycle diagnostic", () => AssertProgramError("class A { public A() : this(1) { } public A(int x) : this() { } }", "static int Main() { return 0; }", "cycle")),
        ("readonly field assignment diagnostic", () => AssertProgramError("class R { public readonly R? Next; public int V = 42; public R(R? next) { Next = next; } }", "static int Main() { var r = new R(null); r.Next = null; return 0; }", "Field 'Next' is readonly")),
        ("readonly struct field in class diagnostic", () => AssertProgramError("struct P { public int X; } class A { public readonly P V = new P(); }", "static int Main() { var a = new A(); a.V.X = 1; return 0; }", "Field 'V' is readonly")),
        ("readonly alias in constructor diagnostic", () => AssertProgramError("class A { public readonly int[]? V; public A() { var self = this; if (self.V != null) { V = null; var n = self.V.Length; } } }", "static int Main() { return 0; }", "might be null")),
        ("instance use in static function diagnostic", () => AssertProgramError("class A { int x; static int F() { return x; } }", "static int Main() { return 0; }", "Field 'x' needs an instance")),
        ("instance function without object diagnostic", () => AssertProgramError("class C { public int X; public int Y = 2; public int Sum() { return X + this.Y; } public void Set(int x) { X = x; } }", "static int Main() { return C.Sum(); }", "needs an instance of 'C'")),
        ("static function through object diagnostic", () => AssertProgramError("class A { public static int F() { return 1; } }", "static int Main() { return new A().F(); }", "is static; call it as 'A.F'")),
        ("unassigned object local diagnostic", () => AssertProgramError("class C { public int X; public int Y = 2; public int Sum() { return X + this.Y; } public void Set(int x) { X = x; } }", "static int Main() { C c; c.X = 1; return 0; }", "Variable 'c' might not be assigned")),
        ("assignment to this diagnostic", () => AssertProgramError("class A { void F() { this = new A(); } }", "static int Main() { return 0; }", "'this' cannot be assigned")),
        ("struct method assigns field diagnostic", () => AssertProgramError("struct A { public int V; public void F() { V = 1; } }", "static int Main() { return 0; }", "A struct's methods cannot change it")),
        ("static field diagnostic", () => AssertProgramError("class A { static int X; }", "static int Main() { return 0; }", "Static fields must be 'readonly'")),
        ("return value from constructor diagnostic", () => AssertProgramError("class A { public A() { return 1; } }", "static int Main() { return 0; }", "A constructor cannot return a value")),
        ("two entry points diagnostic", () => AssertProgramError("class A { static int Main() { return 0; } }", "static int Main() { return 0; }", "only one static Main")),
        ("GC reclaims garbage", () => AssertHeapLimited(8, """
            static int Main() {
                var sum = 0; var i = 0;
                while (i < 300000) { var a = new int[1000]; a[i % 1000] = 1; sum = sum + a[i % 1000]; i = i + 1; }
                if (sum == 300000) { return 42; } return 1;
            }
            """)),
        ("GC reclaims old cycles", () => AssertHeapLimited(8, """
            static Node Cycle(int n) {
                var first = new Node(n, null); var last = first; var i = 1;
                while (i < 20000) { last = new Node(n, last); i = i + 1; }
                first.Next = last; return first;
            }
            static int Main() {
                var i = 0; var sum = 0; var kept = Cycle(0);
                while (i < 200) { var next = Cycle(i); sum = sum + kept.Value; kept = next; i = i + 1; }
                if (sum == 198 * 199 / 2) { return 42; } return 1;
            }
            """)),
        ("GC large arrays", () => AssertHeapLimited(24, """
            static int Main() {
                var i = 0; var kept = new long[1](1L);
                while (i < 300) { var a = new long[400000]; a[399999] = kept[0] + 1L; kept = new long[] { a[399999] }; i = i + 1; }
                if (kept[0] == 301L) { return 42; } return 1;
            }
            """)),
        ("GC write barrier into old arrays", () => AssertHeapLimited(48, """
            static int Main() {
                var table = new Node?[300000]; var round = 0; var expected = 0L;
                while (round < 40) {
                    var i = round;
                    while (i < 300000) { table[i] = new Node(i + round, table[(i + 77777) % 300000]); 
                        var old = table[i]; if (old != null) { old.Next = null; } i = i + 97; }
                    round = round + 1;
                }
                var j = 0; var sum = 0L; round = 0;
                while (j < 300000) { var n = table[j]; if (n != null) { sum = sum + n.Value; } j = j + 1; }
                while (round < 40) { var i = round; while (i < 300000) { expected = expected + i + round; i = i + 97; } round = round + 1; }
                if (sum == expected) { return 42; } return 1;
            }
            """)),
        ("GC write barrier into old objects", () => AssertHeapLimited(8, """
            static int Main() {
                var root = new Node(0, null); var roots = new Node[] { root }; var i = 0; var sum = 0L;
                while (i < 2000000) { root.Next = new Node(i, root.Next); 
                    if (i % 1000 == 999) { var n = root.Next; while (n != null) { sum = sum + n.Value; n = n.Next; } root.Next = null; }
                    i = i + 1; }
                if (sum == 1999999000000L) { return 42; } return 1;
            }
            """)),
        ("GC slices keep arrays alive", () => AssertHeapLimited(8, """
            static Slice<int> Make(int n) { var a = new int[100](n); return a[10..20]; }
            static int Main() {
                var s = new Slice<int>[1000]; var i = 0; var sum = 0;
                while (i < 100000) { s[i % 1000] = Make(i % 1000); i = i + 1; }
                i = 0; while (i < 1000) { sum = sum + s[i][9] + s[i].Length; i = i + 1; }
                if (sum == 509500) { return 42; } return 1;
            }
            """)),
        ("GC arrays of all sizes fit beside each other", () => AssertHeapLimited(8, """
            static bool AreRight(byte[] a, short[] b, int[] c, long[] d, (long, long)[] e, int n) {
                if (a.Length != n || b.Length != n + 1 || c.Length != n + 2 || d.Length != n + 3 || e.Length != n + 4) { return false; }
                // If two of them overlap, what is written to one is found in the other.
                for (var i = 0; i < a.Length; i++) { if (a[i] != 0) { return false; } a[i] = 255; }
                for (var i = 0; i < b.Length; i++) { if (b[i] != 0) { return false; } b[i] = -1; }
                for (var i = 0; i < c.Length; i++) { if (c[i] != 0) { return false; } c[i] = -1; }
                for (var i = 0; i < d.Length; i++) { if (d[i] != 0L) { return false; } d[i] = -1L; }
                for (var i = 0; i < e.Length; i++) { var (x, y) = e[i]; if (x != 0L || y != 0L) { return false; } e[i] = (-1L, -1L); }
                return a.Length == n && b.Length == n + 1 && c.Length == n + 2 && d.Length == n + 3 && e.Length == n + 4;
            }
            static int Main() {
                for (var round = 0; round < 200; round++) {
                    for (var n = 0; n < 60; n++) {
                        if (!AreRight(new byte[n], new short[n + 1], new int[n + 2], new long[n + 3], new (long, long)[n + 4], n)) { return 1; }
                    }
                }
                return 42;
            }
            """)),
        ("GC identity hashes survive moves", () => AssertHeapLimited(8, """
            static int Main() {
                var nodes = new Node?[2000]; var hashes = new int[2000]; var i = 0;
                while (i < 2000) { var n = new Node(i, null); nodes[i] = n; hashes[i] = n.GetHashCode(); var waste = new int[3000]; i = i + 1; }
                i = 0; while (i < 2000) { if (nodes[i].GetHashCode() != hashes[i]) { return 1; } i = i + 1; }
                return 42;
            }
            """)),
        ("GC deep stacks", () => AssertHeapLimited(16, """
            static int Down(int n, Node a, Node b) {
                if (n == 0) { var i = 0; while (i < 300000) { var x = new Node?[] { a }; i = i + 1; } return 0; }
                var c = new Node(n, b);
                var rest = Down(n - 1, b, c);
                if (a.Value + b.Value + c.Value - n != a.Value + b.Value) { return 1; }
                return rest;
            }
            static int Main() { return Down(20000, new Node(1, null), new Node(2, null)) + 42; }
            """)),
        ("GC out of memory", () => {
            var result = BuildAndRun(NodeType + WrapClass("""
                static int Main() { Node? n = null; while (true) { n = new Node(1, n); } }
                """), [("AVA_GC_HEAP_LIMIT", "4"), ("AVA_GC_NURSERY", "1")], stress: false);
            Assert.Contains("Ava panic: out of memory", result.Error);
        }),
        ("GC array beyond memory", () => {
            var source = Wrap("var a = new long[1000000]; var b = new (long, long, long, long)[2147483647]; return 0;");
            Assert.Contains("Ava panic: out of memory", BuildAndRun(source, [("AVA_GC_HEAP_LIMIT", "64")]).Error);
        }),
        ("GC handles and pins", GcHandlesAndPins),
        ("GC threads", GcThreads),
        ("GC unregistered thread", GcUnregisteredThread),
        ("C calling convention", CCallingConvention),
        ("literal range diagnostic", () => AssertCompileError("return 2147483648;", "outside the signed 32-bit range")),
        ("interface dispatch", () => AssertProgram(ShapeTypes, "static int Total(IShape a, IShape b) { return a.Area() + b.Scale(3); } static int Main() { return Total(new Square(4), (IShape)new Rect(7, 5)); }", 42)),
        ("interface array", () => AssertProgram(ShapeTypes, "static int Main() { var a = new IShape[] { new Square(2), (IShape)new Rect(3, 4), new Square(5) }; var i = 0; var sum = 0; while (i < a.Length) { sum = sum + a[i].Area(); i = i + 1; } return sum + 1; }", 42)),
        ("struct instance method", () => AssertProgram(ShapeTypes, "static int Main() { var r = new Rect(6, 6); return r.Area() + new Rect(1, 5).Scale(1); }", 42)),
        ("boxing copies the struct", () => AssertProgram(ShapeTypes, "static int Main() { var r = new Rect(6, 7); var s = (IShape)r; r.W = 1; return s.Area(); }", 42)),
        ("interface inheritance", () => AssertProgram("interface A { int F(); } interface B : A { int G(); } class C : B { public int F() { return 40; } public int G() { return 2; } } ", "static int H(A a) { return a.F(); } static int Main() { B b = new C(); return H(b) + b.G() + b.F() - 40; }", 42)),
        ("interface large arguments", () => AssertProgram("struct Big { public long A; public long B; public long C; } interface I { Big F(Big x, int a, int b, int c, int d, int e, int f); } class C(long k) : I { long k = k; public Big F(Big x, int a, int b, int c, int d, int e, int f) { x.A = x.A + a + f; x.B = x.B + k; return x; } } struct S : I { public long K; public Big F(Big x, int a, int b, int c, int d, int e, int f) { x.C = x.C + K + e; return x; } } ", "static int Main() { var x = new Big(); var s = new S(); s.K = 10; I[] all = new I[] { new C(20), (I)s }; x = all[0].F(x, 1, 2, 3, 4, 5, 6); x = all[1].F(x, 1, 2, 3, 4, 5, 6); return (int)(x.A + x.B + x.C); }", 42)),
        ("constrained call on struct", () => AssertProgram(ShapeTypes, "static int Twice<T>(T x) where T : IShape { return x.Area() * 2; } static int Main() { return Twice(new Rect(3, 6)) + Twice(new Square(1)) + Twice<IShape>(new Square(1)) + 2; }", 42)),
        ("generic class over int", () => AssertProgram(ListType, "static int Main() { var l = new List<int>(); var i = 0; while (i < 9) { l.Add(i); i = i + 1; } var sum = 0; i = 0; while (l.Get(i) is Some(var v)) { sum = sum + v; i = i + 1; } if (l.Get(9) is None) { return sum + 6; } return 0; }", 42)),
        ("generic class over references", () => AssertProgram(ListType + NodeType, """static int Main() { var l = new List<Node>(); var s = new List<string>(); var i = 0; while (i < 9) { l.Add(new Node(i, null)); s.Add("x"); i = i + 1; } var sum = 0; i = 0; while (l.Get(i) is Some(var v)) { sum = sum + v.Value; i = i + 1; } if (s.Get(3) == Some("x")) { return sum + 6; } return 0; }""", 42)),
        ("generic class over tuples", () => AssertProgram(ListType + NodeType, "static int Main() { var l = new List<(int, Node?, byte)>(); var i = 0; while (i < 9) { l.Add((i, new Node(i, null), (byte)i)); i = i + 1; } var sum = 0; i = 0; while (l.Get(i) is Some((var a, Node n, var b))) { sum = sum + a + n.Value + b; i = i + 1; } return sum - 66; }", 42)),
        ("generic nested in generic", () => AssertProgram(ListType, "static int Main() { var l = new List<List<int>>(); var i = 0; while (i < 6) { var inner = new List<int>(); inner.Add(i); inner.Add(4); l.Add(inner); i = i + 1; } var sum = 0; i = 0; while (l.Get(i) is Some(var x)) { if (x.Get(0) is Some(var a) && x.Get(1) is Some(var b)) { sum = sum + a + b; } i = i + 1; } return sum + 3; }", 42)),
        ("generic struct layout", () => AssertProgram("struct Pair<A, B> { public A First; public B Second; public Pair(A a, B b) { First = a; Second = b; } public Pair<B, A> Swap() { return new Pair<B, A>(Second, First); } } ", """static int Main() { var p = new Pair<byte, long>((byte)2, 40L).Swap(); var q = new Pair<string, int>("a", 7).Swap(); if (q.Second != "a") { return 1; } return (int)p.First + p.Second; }""", 42)),
        ("generic type inference", () => AssertProgram(NodeType, "static T Pick<T>(bool first, T a, T b) { if (first) { return a; } return b; } static T First<T>(T[] items) { return items[0]; } static (B, A) Swap<A, B>(A a, B b) { return (b, a); } static int Main() { var n = Pick(false, new Node(1, null), new Node(20, null)); var (x, y) = Swap(2, First(new long[] { 20L })); return n.Value + (int)x + y; }", 42)),
        ("shared code calls shared code", () => AssertProgram("class Box<T>(T value) { T value = value; public T Get() { return value; } public Box<Box<T>> Nest() { return new Box<Box<T>>(this); } public static Box<T> Make(T v) { return new Box<T>(v); } } ", """static T Unnest<T>(Box<Box<T>> b) { return b.Get().Get(); } static int Main() { var s = Unnest(Box<string>.Make("hi").Nest()); var i = Unnest(Box<int>.Make(42).Nest()); if (s == "hi") { return i; } return 1; }""", 42)),
        ("generic interface", () => AssertProgram("interface ISource<T> { T Next(); } class Counter(int n) : ISource<int> { int n = n; public int Next() { n = n + 1; return n; } } class Same<T>(T v) : ISource<T> { T v = v; public T Next() { return v; } } struct One<T> : ISource<T> { public T V; public One(T v) { V = v; } public T Next() { return V; } } ", """static T Second<T>(ISource<T> s) { s.Next(); return s.Next(); } static int Main() { var a = Second(new Counter(10)); var b = Second(new Same<string>("b")); var c = Second((ISource<string>)new One<string>("c")); var d = Second((ISource<int>)new One<int>(30)); if (b == "b" && c == "c") { return a + d; } return 0; }""", 42)),
        ("thunks receive the right dictionary", () => AssertProgram("interface IMaker { int Kind(); } class Tag<T> { public Tag() { } } class Maker<T> : IMaker { public int Kind() { return Kinds.Of<T>(); } } class A { } class B { } class Kinds { public static int Of<T>() { return Id<T>.Make(); } } class Id<T> { public static int Make() { IAny x = new Holder<T>(); if (x is Holder<A>) { return 1; } if (x is Holder<B>) { return 2; } return 3; } } interface IAny { } class Holder<T> : IAny { } ", "static int Main() { var a = new IMaker[] { new Maker<A>(), new Maker<B>(), new Maker<string>(), new Maker<int>() }; return a[0].Kind() * 10 + a[1].Kind() * 10 + a[2].Kind() * a[3].Kind() + 3; }", 42)),
        ("equatable requirement", () => AssertProgram("struct P { public int X; public string S; public P(int x, string s) { X = x; S = s; } } class C { } ", """static int Same<T>(T a, T b) where T : IEquatable { if (a == b && a.GetHashCode() == b.GetHashCode()) { return 1; } return 0; } static int Main() { var c = new C(); var n = Same(1, 1) + Same("ab", "ab") + Same(new P(1, "q"), new P(1, "q")) + Same(c, c) + Same((1L, "z"), (1L, "z")); var z = Same(1, 2) + Same("ab", "ac") + Same(new P(1, "q"), new P(1, "r")) + Same(new C(), new C()) + Same<string>("", "a"); return n * 8 + 2 + z; }""", 42)),
        ("equality compiled under both shapes", () => AssertProgram("", """static int Same<T>(T a, T b) where T : IEquatable { if (a == b) { return 1; } return 0; } static int Main() { Option<string> none = None; return Same(Some("a"), Some("a")) * 20 + Same(none, Some("a")) + Same(none, none) * 22; }""", 42)),
        ("string escapes and equality", () => AssertProgram("", "static int Main() { if (\"a\\n\\t\\\\\\\"\" == \"a\\n\\t\\\\\\\"\" && \"é\" != \"e\" && \"\" == \"\") { return 42; } return 1; }", 42)),
        ("nullable strings", () => AssertProgram("", """static string? Find(int i) { if (i == 0) { return null; } return "yes"; } static int Main() { var a = Find(0); var b = Find(1); if (a == null && b != null && b == "yes" && a != b) { return 42; } return 1; }""", 42)),
        ("Option of value and reference", () => AssertProgram(NodeType, "static Option<int> Half(int x) { if (x % 2 == 0) { return Some(x / 2); } return None; } static Option<Node> Get(bool b) { if (b) { return Some(new Node(21, null)); } return None; } static int Main() { var sum = 0; if (Half(42) is Some(var h)) { sum = sum + h; } if (Half(3) is Some(var g)) { sum = sum + 100; } if (Get(true) is Some(Node n)) { sum = sum + n.Value; } if (Get(false) is Some(_)) { sum = 0; } return sum; }", 42)),
        ("Option equality", () => AssertProgram("", "static Option<int> Make(bool some, int v) { var x = Some(v); if (some) { return x; } return None; } static int Main() { if (Make(true, 1) == Some(1) && Make(false, 1) == Make(false, 2) && Make(true, 0) != Make(false, 0)) { return 42; } return 0; }", 42)),
        ("Option zero value", () => AssertProgram("", "static int Main() { var a = new Option<int>[3]; a[1] = Some(42); if (a[0] is None && a[1] is Some(var x)) { return x; } return 0; }", 42)),
        ("Result propagation", () => AssertProgram("", """static Result<int, string> Parse(int x) { if (x < 0) { return Err("negative"); } return Ok(x); } static Result<long, string> Add(int a, int b) { var sum = Parse(a)? + Parse(b)?; return Ok(sum); } static int Main() { var n = 0; if (Add(20, 2) is Ok(var v)) { n = n + (int)v; } if (Add(1, -1) is Err(var e) && e == "negative") { n = n + 20; } if (Add(-1, 1) is Ok(_)) { return 0; } return n; }""", 42)),
        ("Option propagation", () => AssertProgram(NodeType, "static Option<int> First(Option<Node> n) { return Some(n?.Value); } static Option<Node> Bad() { return None; } static int Main() { if (First(Bad()) is None && First(Some(new Node(42, null))) is Some(var x)) { return x; } return 0; }", 42)),
        ("propagation statement and unit", () => AssertProgram("", "static Result<(), int> Check(int x) { if (x > 3) { return Err(x); } return Ok(()); } static Result<(), int> All() { Check(1)?; Check(42)?; Check(5)?; return Ok(()); } static int Main() { if (Check(1) != Ok(())) { return 1; } if (All() is Err(var e)) { return e; } return 0; }", 42)),
        ("propagation in generic code", () => AssertProgram("", """static Result<U, E> Second<T, U, E>(Result<T, E> a, Result<U, E> b) { a?; return Ok(b?); } static Result<T, string> Fail<T>(string e) { return Err(e); } static int Main() { var x = Second(Fail<int>("bad"), Fail<string>("worse")); var y = Second<string, long, string>(Ok("a"), Ok(42L)); if (x != Err("bad")) { return 1; } if (y is Ok(var v)) { return (int)v; } return 0; }""", 42)),
        ("type test on interfaces", () => AssertProgram(ShapeTypes + "interface INamed { int Name(); } class Named : IShape, INamed { public int Area() { return 1; } public int Scale(int by) { return by; } public int Name() { return 30; } } ", "static int Kind(IShape s) { if (s is Square q) { return q.Area(); } if (s is Rect r) { return r.W; } if (s is INamed n) { return n.Name(); } return 100; } static int Main() { return Kind(new Square(3)) + Kind((IShape)new Rect(3, 9)) + Kind(new Named()); }", 42)),
        ("negated type test narrows", () => AssertProgram(ShapeTypes, "static int F(IShape s) { if (!(s is Square q)) { return 2; } return q.Area(); } static int Main() { return F(new Square(6)) + F((IShape)new Rect(1, 1)) + 4; }", 42)),
        ("type test on nullable", () => AssertProgram(ShapeTypes + NodeType, "static int F(IShape? s, Node? n) { var r = 0; if (s is Square q) { r = r + q.Area(); } if (n is Node m) { r = r + m.Value; } return r; } static int Main() { return F(null, null) + F(new Square(5), null) + F((IShape)new Rect(1, 1), new Node(17, null)); }", 42)),
        ("type test for a type parameter", () => AssertProgram(ShapeTypes, "static int Count<T>(IShape[] all) where T : IShape { var i = 0; var n = 0; while (i < all.Length) { if (all[i] is T x) { n = n + x.Area(); } i = i + 1; } return n; } static int Main() { var a = new IShape[] { new Square(2), (IShape)new Rect(2, 3), new Square(3) }; return Count<Square>(a) + Count<Rect>(a) + Count<IShape>(a) + 4; }", 42)),
        ("while with a pattern", () => AssertProgram(ShapeTypes, "static Option<int> Next(int i) { if (i < 9) { return Some(i); } return None; } static int Main() { var i = 0; var sum = 0; while (Next(i) is Some(var x) && x != 100) { sum = sum + x; i = i + 1; } while (Next(i) is Some(var x)) { return 0; } return sum + 6; }", 42)),
        ("generic statics are separate", () => AssertProgram("""class S<T> { public static readonly int Id = Ids.Of<T>(); public static readonly (int, string) Pair = (S<T>.Id * 2, "s"); } class A { } interface I { } class H<T> : I { } class Ids { public static int Of<T>() { I h = new H<T>(); if (h is H<A>) { return 1; } if (h is H<int>) { return 2; } return 3; } } """, "static int Read<T>() { return S<T>.Pair.Item1; } static int Main() { return S<A>.Id + Read<A>() + Read<int>() * 4 + Read<string>() * 3 + S<int>.Id + S<string>.Id; }", 42)),
        ("statics initialize in dependency order", () => AssertProgram("class A { public static readonly int X = B.Y + 1; } class B { public static readonly int Y = F(); static int F() { return C.Z * 2; } } class C { public static readonly int Z = 20; public static readonly Option<string> S; } ", "static readonly int Own = A.X; static int Main() { if (C.S is None) { return Own + 1; } return 0; }", 42)),
        ("statics through interface calls", () => AssertProgram("interface I { int F(); } class P : I { public int F() { return Q.V; } } class Q { public static readonly int V = 42; } class R { public static readonly int W = Call(new P()); static int Call(I i) { return i.F(); } } ", "static int Main() { return R.W; }", 42)),
        ("sendable requirement", () => AssertProgram("", """static int F<T>(T x) where T : ISendable { return 14; } static int Main() { return F(1) + F("a") + F((1, Some(2L))); }""", 42)),
        ("interfaces compare by reference", () => AssertProgram(ShapeTypes, "static int Main() { IShape a = new Square(1); IShape b = a; IShape c = (IShape)new Rect(1, 1); if (a == b && a != c && c != (IShape)new Rect(1, 1) && a.GetHashCode() == b.GetHashCode()) { return 42; } return 0; }", 42)),
        ("comparison is not a type argument", () => AssertProgram("", "static int F(bool a, bool b) { if (a && !b) { return 42; } return 1; } static int Main() { var a = 1; var b = 3; var c = 4; return F(a < b, b > c); }", 42)),
        ("casts beside parentheses", () => AssertProgram("", "static int Main() { var x = 40; var y = (x) + 2; return (int)(long)(y); }", 42)),
        ("recursive generic with growing references", () => AssertProgram("class N<T>(T v) { T v = v; } ", "static int F<T>(T x, int depth) { if (depth == 0) { return 42; } return F(x, depth - 1); } static int Main() { return F(new N<int>(1), 3); }", 42)),
        ("generic object in old heap", () => AssertProgram(ListType + NodeType, "static int Main() { var l = new List<Node>(); var i = 0; while (i < 3000) { l.Add(new Node(i, new Node(1, null))); i = i + 1; } var sum = 0; i = 0; while (l.Get(i) is Some(var n)) { var m = n.Next; if (m != null) { sum = sum + m.Value; } i = i + 1; } return sum - 2958; }", 42)),
        ("deconstruct generic tuple", () => AssertProgram("", """static (T, (U, T)) Mix<T, U>(T a, U b) { var (x, (y, z)) = (a, (b, a)); return (z, (y, x)); } static int Main() { var (a, (b, c)) = Mix((1, "s"), 40L); if (a == c && a.Item2 == "s") { return (int)b + 2; } return 0; }""", 42)),
        ("missing interface method diagnostic", () => AssertProgramError("interface I { int F(); } class C : I { }", "static int Main() { return 0; }", "'C' does not implement 'I.F'")),
        ("private interface method diagnostic", () => AssertProgramError("interface I { int F(); } class C : I { int F() { return 1; } }", "static int Main() { return 0; }", "this must be 'public int F()'")),
        ("wrong interface signature diagnostic", () => AssertProgramError("interface I<T> { T F(T x); } class C : I<int> { public int F(long x) { return 1; } }", "static int Main() { return 0; }", "this must be 'public int F(int x)'")),
        ("implicit boxing diagnostic", () => AssertProgramError(ShapeTypes, "static void F() { IShape s = new Rect(1, 2); } static int Main() { return 0; }", "Rect")),
        ("cast to unimplemented interface diagnostic", () => AssertProgramError("interface I { } class C { }", "static void F() { var i = (I)new C(); } static int Main() { return 0; }", "does not implement 'I'")),
        ("downcast by cast diagnostic", () => AssertProgramError("interface I { } class C : I { }", "static void F(I i) { var c = (C)i; } static int Main() { return 0; }", "Use 'is'")),
        ("unsatisfied interface constraint diagnostic", () => AssertProgramError("interface I { }", "static void F<T>(T x) where T : I { } static void G() { F(1); } static int Main() { return 0; }", "'int' does not implement 'I'")),
        ("unsatisfied constraint in type diagnostic", () => AssertProgramError("interface I { } class C<T> where T : I { }", "static void F(C<string> c) { } static int Main() { return 0; }", "'string' does not implement 'I'")),
        ("nullable does not satisfy constraint diagnostic", () => AssertProgramError("interface I { } class C : I { }", "static void F<T>(T x) where T : I { } static void G(C? c) { F(c); } static int Main() { return 0; }", "does not implement 'I'")),
        ("equality without equatable diagnostic", () => AssertProgramError("", "static bool F<T>(T a, T b) { return a == b; } static int Main() { return 0; }", "T")),
        ("slice is not equatable diagnostic", () => AssertProgramError("", "static void F<T>(T a) where T : IEquatable { } static void G(Slice<int> s) { F(s); } static int Main() { return 0; }", "has no equality")),
        ("class is not sendable diagnostic", () => AssertProgramError("class C { }", "static void F<T>(T a) where T : ISendable { } static void G() { F(new C()); } static int Main() { return 0; }", "is not sendable")),
        ("zero value of type parameter diagnostic", () => AssertProgramError("", "static T F<T>() { return new T(); } static int Main() { return 0; }", "T")),
        ("zero array of type parameter diagnostic", () => AssertProgramError("", "static T[] F<T>() { return new T[3]; } static int Main() { return 0; }", "has no zero value")),
        ("nullable type parameter diagnostic", () => AssertProgramError("", "static void F<T>(T? x) { } static int Main() { return 0; }", "'?' applies only to reference types, not 'T'")),
        ("cannot infer type argument diagnostic", () => AssertProgramError("", "static int F<T>() { return 1; } static void G() { F(); } static int Main() { return 0; }", "Cannot infer 'T'")),
        ("infer from None diagnostic", () => AssertProgramError("", "static void F() { var x = None; } static int Main() { return 0; }", "Cannot infer a type for 'x'")),
        ("infer from Ok diagnostic", () => AssertProgramError("", "static void F() { var x = Ok(1); } static int Main() { return 0; }", "Cannot infer a type for 'x'")),
        ("wrong type argument count diagnostic", () => AssertProgramError("class C<T> { }", "static void F(C<int, int> c) { } static int Main() { return 0; }", "takes 1 type argument, not 2")),
        ("propagation in wrong function diagnostic", () => AssertProgramError("", "static Option<int> F() { return None; } static int G() { return F()?; } static int Main() { return 0; }", "needs a function that returns an Option")),
        ("propagation across kinds diagnostic", () => AssertProgramError("", "static Option<int> F() { return None; } static Result<int, int> G() { return Ok(F()?); } static int Main() { return 0; }", "needs a function that returns an Option")),
        ("propagation of another error type diagnostic", () => AssertProgramError("", "static Result<int, int> F() { return Ok(1); } static Result<int, string> G() { return Ok(F()?); } static int Main() { return 0; }", "cannot return an error of type 'int'")),
        ("propagation of plain value diagnostic", () => AssertProgramError("", "static Option<int> F() { return Some(1?); } static int Main() { return 0; }", "'?' needs an Option or a Result")),
        ("impossible type test diagnostic", () => AssertProgramError("class A { } class B { }", "static bool F(A a) { return a is B; } static int Main() { return 0; }", "is never 'B'")),
        ("impossible case diagnostic", () => AssertProgramError("", "static bool F(Option<int> a) { return a is Ok(_); } static int Main() { return 0; }", "is never 'Ok'")),
        ("pattern variable outside match diagnostic", () => AssertProgramError("", "static int F(Option<int> a) { if (a is Some(var x)) { } return x; } static int Main() { return 0; }", "x")),
        ("pattern variable after or diagnostic", () => AssertProgramError("", "static int F(Option<int> a, bool b) { if (a is Some(var x) || b) { return x; } return 0; } static int Main() { return 0; }", "x")),
        ("static of unsafe type diagnostic", () => AssertProgramError("class C { static readonly int[] A = new int[3]; }", "static int Main() { return 0; }", "threads cannot safely share")),
        ("static cycle diagnostic", () => AssertProgramError("class A { public static readonly int X = B.Y; } class B { public static readonly int Y = A.X; }", "static int Main() { return 0; }", "depends on itself")),
        ("static reads itself diagnostic", () => AssertProgramError("class A { public static readonly int X = F(); static int F() { return X; } }", "static int Main() { return 0; }", "depends on itself")),
        ("endless instantiation diagnostic", () => AssertProgramError("struct P<T> { public T A; public P(T a) { A = a; } }", "static int F<T>(T x, int n) { if (n == 0) { return 0; } return F(new P<T>(x), n - 1); } static int G() { return F(1, 3); } static int Main() { return 0; }", "endlessly many")),
        ("endless shared instantiation diagnostic", () => AssertProgramError("class P<T>(T a) { T a = a; }", "static int F<T>(T x, int n) { if (n == 0) { return 0; } return F(new P<T>(x), n - 1); } static int G() { return F(1, 3); } static int Main() { return 0; }", "endlessly many")),
        ("growing struct diagnostic", () => AssertProgramError("struct P<T> { public Option<P<P<T>>> A; }", "static int Main() { return 0; }", "contains itself")),
        ("struct containing itself in Option diagnostic", () => AssertProgramError("struct P { public Option<P> A; }", "static int Main() { return 0; }", "contains itself")),
        ("interface inherits itself diagnostic", () => AssertProgramError("interface A : B { } interface B : A { }", "static int Main() { return 0; }", "inherits from itself")),
        ("ambiguous interface method diagnostic", () => AssertProgramError("interface A { int F(); } interface B { int F(); }", "static int G<T>(T x) where T : A, B { return x.F(); } static int Main() { return 0; }", "could be from")),
        ("reserved type name diagnostic", () => AssertProgramError("class Slice { }", "static int Main() { return 0; }", "is reserved")),
        ("reserved function name diagnostic", () => AssertProgramError("", "static int GetHashCode() { return 1; } static int Main() { return 0; }", "is built in")),
        ("main error type diagnostic", () => AssertProgramError("", "static Result<(), int> Main() { return Ok(()); }", "must implement 'IError'")),
        ("generic main class diagnostic", () => AssertProgramError("class P<T> { static int Main() { return 0; } }", "", "cannot be generic")),
        ("unterminated string diagnostic", () => AssertProgramError("", """static void F() { var s = "abc; } static int Main() { return 0; }""", "Unterminated string")),
        ("unknown escape diagnostic", () => AssertProgramError("", "static void F() { var s = \"\\q\"; } static int Main() { return 0; }", "Unknown escape")),
        ("constructor of interface diagnostic", () => AssertProgramError("interface I { }", "static void F() { var i = new I(); } static int Main() { return 0; }", "has no constructors")),
        ("interface with a field diagnostic", () => AssertProgramError("interface I { int X; }", "static int Main() { return 0; }", "Expected '('")),
        ("Main returns Ok", () => AssertMainResult("return Ok(());", 0, "")),
        ("Main returns Err", () => AssertMainResult("return Err(new Bad(\"it broke\"));", 1, "Error: it broke\n")),
        ("Main propagates Err", () => AssertMainResult("Fail()?; return Ok(());", 1, "Error: é failed\n")),
        ("Main returns interface error", () => AssertMainResult("return Err(new Bad(\"i\"));", 1, "Error: i\n", "IError")),
        ("Main returns struct error", () => AssertMainResult("return Err(new Code(7));", 1, "Error: seven\n", "Code")),
        ("reference instantiations share code", SharedCode),
        ("overlapping dispatch rows", () => AssertProgram(
            "interface I { int F(); } interface J { int G(); } class X : I { public int F() { return 1; } } class Y : J { public int G() { return 4; } } class Z : I, J { public int F() { return 10; } public int G() { return 20; } }",
            "static int F(I i) { return i.F(); } static int G(J j) { return j.G(); } static int Main() { var x = new X(); var y = new Y(); var z = new Z(); return F(x) + F(z) * 2 + G(y) / 4 + G(z); }",
            42)),
        ("static order through a later interface call", () => AssertProgram(
            "interface I { int F(); } class R { public static readonly int W = Call(new P()); static int Call(I i) { return i.F(); } } class P : I { public int F() { return Q.V; } } class Q { public static readonly int V = 42; }",
            "static int Main() { return R.W; }",
            42)),
        ("boxed large struct", () => AssertProgram(
            NodeType + "interface I { long Sum(); } struct S : I { public byte A; public long B; public Node N; public long C; public long D; public S(Node n) { A = (byte)1; B = 2L; N = n; C = 4L; D = 5L; } public long Sum() { return A + B + N.Value + C + D; } }",
            "static int Main() { var a = (I)new S(new Node(9, null)); var b = (I)new S(new Node(9, null)); if (a is S s && s.B == 2L && s.D == 5L) { return (int)(a.Sum() + b.Sum()); } return 0; }",
            42)),
        ("strings from the host compare by value", HostStrings),
        ("GC old boxes of pinned references", GcOldBoxes),
        ("GC handles to constant strings", GcStringHandles),
        ("inheritance and virtual calls", () => AssertProgram("abstract class Animal(int legs) { protected int legs = legs; public abstract int Sound(); public virtual int Legs() { return legs; } public int Both() { return Sound() + Legs(); } } class Dog(int s) : Animal(4) { int s = s; public override int Sound() { return s; } } class Bird : Animal { public Bird() : base(2) { } public override int Sound() { return 10; } public override int Legs() { return base.Legs() * 3; } } ", "static int Main() { Animal a = new Dog(22); Animal b = new Bird(); return a.Both() + b.Both(); }", 42)),
        ("virtual calls in an array", () => AssertProgram("abstract class Animal(int legs) { protected int legs = legs; public abstract int Sound(); public virtual int Legs() { return legs; } public int Both() { return Sound() + Legs(); } } class Dog(int s) : Animal(4) { int s = s; public override int Sound() { return s; } } class Bird : Animal { public Bird() : base(2) { } public override int Sound() { return 10; } public override int Legs() { return base.Legs() * 3; } } ", "static int Main() { var all = new Animal[] { new Dog(1), new Bird(), new Dog(17) }; var i = 0; var n = 0; while (i < all.Length) { n = n + all[i].Both(); i = i + 1; } return n; }", 42)),
        ("base calls over three levels", () => AssertProgram("class A { public virtual int F() { return 1; } } class B : A { public override int F() { return base.F() + 10; } } class C : B { } class D : C { public override int F() { return base.F() + 31; } }", "static int Main() { A a = new D(); return a.F(); }", 42)),
        ("sealed override", () => AssertProgram("class A { public virtual int F() { return 1; } } class B : A { public sealed override int F() { return 42; } } class C : B { }", "static int Main() { A a = new C(); return a.F(); }", 42)),
        ("inherited fields and mixed layouts", () => AssertProgram("class A { public byte X = 1; public long Y = 2; } class B : A { public byte Z = 3; public A? Next; } class C : B { public short W = 30; }", "static int Main() { var c = new C(); c.Next = c; c.X = 7; var t = c.X + (int)c.Y + c.Z + c.W; if (c.Next is A a) { return t + a.X - 7; } return 0; }", 42)),
        ("private names can repeat in derived classes", () => AssertProgram("class A { int v = 40; int F() { return v; } public int G() { return F(); } } class B : A { int v = 2; int F() { return v; } public int H() { return F() + G(); } }", "static int Main() { return new B().H(); }", 42)),
        ("constructor order", () => AssertProgram("class Log { public int N; public int Add(int d) { N = N * 10 + d; return d; } } class A { protected int a; public A(Log l, int x) { l.Add(3); a = x; } } class B : A { int b; public B(Log l) : base(l, l.Add(2)) { l.Add(4); b = a; } public int Sum() { return a + b; } }", "static int Main() { var l = new Log(); var b = new B(l); if (l.N == 234 && b.Sum() == 4) { return 42; } return l.N % 100; }", 42)),
        ("initializers run before the base constructor", () => AssertProgram("abstract class A { public int Seen; public A() { Seen = F(); } public abstract int F(); } class B : A { string s = \"abc\"; public override int F() { if (s == \"abc\") { return 42; } return 1; } }", "static int Main() { return new B().Seen; }", 42)),
        ("implicit base constructor", () => AssertProgram("class A { public int X; public A() { X = 42; } } class B : A { } class C(int y) : B { public int Y = y; }", "static int Main() { return new C(1).X; }", 42)),
        ("base constructor overloads", () => AssertProgram("class A { public int X; protected A(int x) { X = x; } protected A(bool b) { X = 1; } } class B : A { public B() : this(40) { X = X + 1; } B(int x) : base(x + 1) { } }", "static int Main() { return new B().X; }", 42)),
        ("generic base class", () => AssertProgram("abstract class Box<T> { protected T v; protected Box(T v) { this.v = v; } public abstract T Get(); public virtual int Kind() { return 1; } } class IntBox(int x) : Box<int>(x) { public override int Get() { return v; } public override int Kind() { return 2; } } class Any<U>(U x) : Box<U>(x) { public override U Get() { return v; } }", "static int F<T>(Box<T> b) { return b.Kind(); } static int Main() { Box<int> a = new IntBox(37); Box<string> s = new Any<string>(\"x\"); if (s.Get() != \"x\") { return 1; } return a.Get() + F(a) + F(s) + F(new Any<long>(5L)) + new Any<int>(1).Get(); }", 42)),
        ("generic derived class with dictionaries", () => AssertProgram("abstract class A { public abstract int F(A x); } class X : A { public override int F(A x) { return 0; } } class Y : X { } class M<T> : A { public override int F(A x) { if (x is T) { return 20; } return 1; } }", "static int Main() { A a = new M<X>(); A b = new M<Y>(); return a.F(new X()) + a.F(new Y()) + b.F(new X()) + b.F(a); }", 42)),
        ("interface through a base class", () => AssertProgram("interface I { int F(); } class A : I { public virtual int F() { return 1; } } class B : A { public override int F() { return 42; } } class C { public int F() { return 5; } } class D : C, I { }", "static int Main() { I i = new B(); I j = new D(); return i.F() * j.F() / 5; }", 42)),
        ("abstract class leaves an interface to derived classes", () => AssertProgram("interface I { int F(); } abstract class A : I { public abstract int F(); } class B : A { public override int F() { return 42; } }", "static int Call<T>(T x) where T : I { return x.F(); } static int Main() { A a = new B(); return Call(a); }", 42)),
        ("type tests on class hierarchies", () => AssertProgram("class A { } class B : A { public int X = 40; } class C : B { } class D : A { }", "static int F(A? a) { if (a is C) { return 1; } else if (a is B b) { return b.X; } else if (a is D) { return 1; } else if (a is A) { return 0; } return 0; } static int Main() { return F(new B()) + F(new C()) + F(new D()) + F(new A()) + F(null); }", 42)),
        ("type test for an interface of a derived class", () => AssertProgram("interface I { int F(); } class A { } class B : A, I { public int F() { return 42; } }", "static int F(A a) { if (a is I i) { return i.F(); } return 0; } static int Main() { return F(new B()) + F(new A()); }", 42)),
        ("type test for a type parameter from a class", () => AssertProgram("class A { } class B : A { }", "static int F<T>(A a) { if (a is T) { return 1; } return 0; } static int Main() { return F<B>(new B()) * 40 + F<A>(new B()) + F<B>(new A()) + F<string>(new A()) + F<int>(new B()) + F<A>(new A()); }", 42)),
        ("derived converts to nullable base", () => AssertProgram("class A { public int X = 42; } class B : A { }", "static A? F(B? b) { return b; } static int Main() { var a = F(new B()); if (a == null) { return 1; } return a.X; }", 42)),
        ("base and derived compare by reference", () => AssertProgram("class A { } class B : A { }", "static int Main() { var b = new B(); A a = b; if (a == b && b == a && a != new B()) { return 42; } return 1; }", 42)),
        ("inferring type arguments from a derived class", () => AssertProgram("class A<T>(T x) { public T X = x; } class B(int y) : A<int>(y) { }", "static T F<T>(A<T> a) { return a.X; } static int Main() { return F(new B(42)); }", 42)),
        ("protected members", () => AssertProgram("class A { protected int x = 40; protected static int Two() { return 2; } protected int Get() { return x; } } class B : A { public int F(B other) { return other.Get() + Two() + other.x - x; } }", "static int Main() { return new B().F(new B()); }", 42)),
        ("inherited static members", () => AssertProgram("class A { public static readonly int V = 40; public static int F() { return 2; } } class B : A { public static int G() { return V + F(); } }", "static int Main() { return B.G() + B.V + B.F() - A.V - A.F(); }", 42)),
        ("virtual void and struct results", () => AssertProgram("struct P { public long A; public long B; public long C; } class A { public int N; public virtual void F(int x) { N = x; } public virtual P G() { return new P(); } } class B : A { public override void F(int x) { base.F(x + 1); } public override P G() { P p; p.A = 1L; p.B = 2L; p.C = 3L; return p; } }", "static int Main() { A a = new B(); a.F(35); return a.N + (int)a.G().A + (int)a.G().B + (int)a.G().C; }", 42)),
        ("static initializers see overrides", () => AssertProgram("class A { public virtual int F() { return 1; } } class B : A { public override int F() { return Q.V; } } class Q { public static readonly int V = 42; } class R { public static readonly int W = Make().F(); static A Make() { return new B(); } }", "static int Main() { return R.W; }", 42)),
        ("sealed base class diagnostic", () => AssertProgramError("sealed class A { } class B : A { }", "static int Main() { return 0; }", "Class 'A' is sealed")),
        ("two base classes diagnostic", () => AssertProgramError("class A { } class B { } class C : A, B { }", "static int Main() { return 0; }", "only one base class")),
        ("base class after interface diagnostic", () => AssertProgramError("interface I { } class A { } class C : I, A { }", "static int Main() { return 0; }", "must come before")),
        ("struct with a base class diagnostic", () => AssertProgramError("class A { } struct S : A { }", "static int Main() { return 0; }", "'A' is not an interface")),
        ("class inherits itself diagnostic", () => AssertProgramError("class A : B { } class B : A { }", "static int Main() { return 0; }", "inherits from itself")),
        ("abstract object diagnostic", () => AssertProgramError("abstract class A { }", "static int Main() { new A(); return 0; }", "'A' is abstract")),
        ("missing override diagnostic", () => AssertProgramError("abstract class A { public abstract int F(); } class B : A { }", "static int Main() { return 0; }", "'B' must override 'A.F' or be abstract")),
        ("missing override keyword diagnostic", () => AssertProgramError("class A { public virtual int F() { return 1; } } class B : A { public int F() { return 2; } }", "static int Main() { return 0; }", "must be marked 'override'")),
        ("override of non-virtual diagnostic", () => AssertProgramError("class A { public int F() { return 1; } } class B : A { public override int F() { return 2; } }", "static int Main() { return 0; }", "is not virtual")),
        ("override of nothing diagnostic", () => AssertProgramError("class A { } class B : A { public override int F() { return 2; } }", "static int Main() { return 0; }", "No base class has 'F'")),
        ("override of sealed method diagnostic", () => AssertProgramError("class A { public virtual int F() { return 1; } } class B : A { public sealed override int F() { return 2; } } class C : B { public override int F() { return 3; } }", "static int Main() { return 0; }", "'B.F' is sealed")),
        ("override signature diagnostic", () => AssertProgramError("class A<T> { public virtual T F(T x) { return x; } } class B : A<int> { public override long F(int x) { return 1L; } }", "static int Main() { return 0; }", "must be 'public override int F(int x)'")),
        ("override access diagnostic", () => AssertProgramError("class A { protected virtual int F() { return 1; } } class B : A { public override int F() { return 1; } }", "static int Main() { return 0; }", "must be 'protected override int F()'")),
        ("hidden method diagnostic", () => AssertProgramError("class A { public int F() { return 1; } } class B : A { public int F() { return 2; } }", "static int Main() { return 0; }", "already declared in base class 'A'")),
        ("hidden field diagnostic", () => AssertProgramError("class A { public int X; } class B : A { int X; }", "static int Main() { return 0; }", "already declared in base class 'A'")),
        ("abstract method in concrete class diagnostic", () => AssertProgramError("class A { public abstract int F(); }", "static int Main() { return 0; }", "must be 'abstract'")),
        ("abstract method with a body diagnostic", () => AssertProgramError("abstract class A { public abstract int F() { return 1; } }", "static int Main() { return 0; }", "abstract method has no body")),
        ("private virtual diagnostic", () => AssertProgramError("class A { virtual int F() { return 1; } }", "static int Main() { return 0; }", "cannot be private")),
        ("static virtual diagnostic", () => AssertProgramError("class A { public static virtual int F() { return 1; } }", "static int Main() { return 0; }", "static function cannot be virtual")),
        ("generic virtual diagnostic", () => AssertProgramError("class A { public virtual int F<T>(T x) { return 1; } }", "static int Main() { return 0; }", "cannot have type parameters")),
        ("virtual in sealed class diagnostic", () => AssertProgramError("sealed class A { public virtual int F() { return 1; } }", "static int Main() { return 0; }", "is sealed, so nothing")),
        ("virtual struct method diagnostic", () => AssertProgramError("struct A { public virtual int F() { return 1; } }", "static int Main() { return 0; }", "struct cannot be virtual")),
        ("virtual field diagnostic", () => AssertProgramError("class A { public virtual int X; }", "static int Main() { return 0; }", "Only methods and properties can be")),
        ("abstract base call diagnostic", () => AssertProgramError("abstract class A { public abstract int F(); } class B : A { public override int F() { return base.F(); } }", "static int Main() { return 0; }", "is abstract, so there is nothing to call")),
        ("base without a base class diagnostic", () => AssertProgramError("class A { public int F() { return base.F(); } }", "static int Main() { return 0; }", "'A' has no base class")),
        ("base alone diagnostic", () => AssertProgramError("class A { } class B : A { void F() { var a = base; } }", "static int Main() { return 0; }", "can only be used to call a method")),
        ("protected from outside diagnostic", () => AssertProgramError("class A { protected int F() { return 1; } }", "static int Main() { return new A().F(); }", "'F' of 'A' is protected")),
        ("protected through the base type diagnostic", () => AssertProgramError("class A { protected int x; } class B : A { int F(A a) { return a.x; } }", "static int Main() { return 0; }", "'x' of 'A' is protected")),
        ("private field of base diagnostic", () => AssertProgramError("class A { int x; } class B : A { int F() { return x; } }", "static int Main() { return 0; }", "is private")),
        ("protected constructor diagnostic", () => AssertProgramError("class A { protected A() { } }", "static int Main() { new A(); return 0; }", "is protected or private")),
        ("protected struct member diagnostic", () => AssertProgramError("struct A { protected int X; }", "static int Main() { return 0; }", "cannot be 'protected'")),
        ("base constructor needs arguments diagnostic", () => AssertProgramError("class A(int x) { } class B : A { }", "static int Main() { return 0; }", "has no constructor without parameters")),
        ("base arguments need a primary constructor diagnostic", () => AssertProgramError("class A(int x) { } class B : A(1) { }", "static int Main() { return 0; }", "need a primary constructor")),
        ("base call beside a primary constructor diagnostic", () => AssertProgramError("class A { } class B(int x) : A { public B() : base() { } }", "static int Main() { return 0; }", "must call another one with ': this(...)'")),
        ("readonly field of base diagnostic", () => AssertProgramError("class A { public readonly int X; } class B : A { public B() { X = 1; } }", "static int Main() { return 0; }", "is readonly")),
        ("base constructor exposes this diagnostic", () => AssertProgramError("abstract class A { public A() { F(); } public abstract int F(); } class B : A { string s; public B() { s = \"a\"; } public override int F() { return s.GetHashCode(); } }", "static int Main() { return 0; }", "Field 's' needs an initializer")),
        ("base constructor exposes this indirectly diagnostic", () => AssertProgramError("class L { public A? a; } class A { public A(L l) { l.a = this; } } class M : A { public M(L l, int x) : base(l) { } public M(L l) : this(l, 1) { } } class B : M { string s; public B(L l) : base(l) { s = \"a\"; } }", "static int Main() { return 0; }", "Field 's' needs an initializer")),
        ("downcast diagnostic", () => AssertProgramError("class A { } class B : A { }", "static void F(A a) { var b = (B)a; } static int Main() { return 0; }", "Use 'is'")),
        ("implicit downcast diagnostic", () => AssertProgramError("class A { } class B : A { }", "static B F(A a) { return a; } static int Main() { return 0; }", "Expected 'B', found 'A'")),
        ("sealed class never has the interface diagnostic", () => AssertProgramError("interface I { } sealed class A { }", "static bool F(A a) { return a is I; } static int Main() { return 0; }", "is never 'I'")),
        ("class test that always succeeds diagnostic", () => AssertProgramError("class A { } class B : A { }", "static bool F(B b) { return b is A; } static int Main() { return 0; }", "always derives from 'A'")),
        ("sealed and abstract diagnostic", () => AssertProgramError("sealed abstract class A { }", "static int Main() { return 0; }", "both 'abstract' and 'sealed'")),
        ("automatic properties", () => AssertProgram("class A { public int X { get; set; } public int Y { get; private set; } = 30; public void Grow() { Y = Y + X; } }", "static int Main() { var a = new A(); a.X = 6; a.Grow(); a.X = a.X + 0; return a.Y + a.X; }", 42)),
        ("full accessors", () => AssertProgram("class A { int c; int v; public int V { get { c = c + 1; return v; } set { if (value > 40) { v = 40; } else { v = value; } } } public int C => c; }", "static int Main() { var a = new A(); a.V = 99; return a.V + a.V - a.V + a.C - 1; }", 42)),
        ("accessors with expressions", () => AssertProgram("class A { int v; public int V { get => v * 2; set => v = value + 1; } }", "static int Main() { var a = new A(); a.V = 20; return a.V; }", 42)),
        ("expression-bodied members", () => AssertProgram("class A(int x) { int x = x; public int Twice() => x * 2; public void Set(int y) => x = y; public A(bool b) : this(1) => x = 7; public static int Id(int v) => v; }", "static int Main() { var a = new A(true); var r = a.Twice(); a.Set(14); return r + A.Id(a.Twice()); }", 42)),
        ("expression body that panics", () => AssertProgram("class A { public int F() => panic(); }", "static int Main() { return 42; }", 42)),
        ("struct properties", () => AssertProgram("struct P { public int X { get; } public int Y; public P(int x) { X = x; Y = X + 1; } public int Sum => X + Y; }", "static int Main() { return new P(20).Sum + new P(0).Sum; }", 42)),
        ("getter-only property assigned in the constructor", () => AssertProgram("class A { public string Name { get; } public int N { get; } public A(string s) { this.Name = s; N = 1; N = N + 41; } }", "static int Main() { var a = new A(\"q\"); if (a.Name == \"q\") { return a.N; } return 0; }", 42)),
        ("static properties", () => AssertProgram("class A { public static int V { get; } = 40; public static int W => V + 1; }", "static int Two => A.W - A.V + 1; static int Main() { return A.V + Two; }", 42)),
        ("virtual properties", () => AssertProgram("abstract class A { public abstract int X { get; set; } public virtual int Y => 1; public int Z => X + Y; } class B : A { public override int X { get; set; } = 1; public override int Y => base.Y + 1; } class C : B { int n; public override int X { get => base.X + n; set { n = n + 1; base.X = value; } } }", "static int Main() { A a = new C(); a.X = 10; a.X = 38; return a.Z; }", 42)),
        ("overriding one accessor", () => AssertProgram("class A { protected int v; public virtual int X { get { return v; } set { v = value; } } } class B : A { public override int X { set => v = value * 2; } }", "static int Main() { A a = new B(); a.X = 21; return a.X; }", 42)),
        ("interface properties", () => AssertProgram("interface I { int X { get; set; } int Y { get; } } class A : I { public int X { get; set; } public int Y => 2; } struct S : I2 { public int Y => 4; } interface I2 { int Y { get; } }", "static int F<T>(T x) where T : I { x.X = x.X + 36; return x.X + x.Y; } static int G<T>(T x) where T : I2 { return x.Y; } static int Main() { I i = new A(); return F(i) + G(new S()); }", 42)),
        ("generic properties", () => AssertProgram("class Box<T>(T v) { public T Value { get; set; } = v; public (T, T) Both => (Value, Value); }", "static int Main() { var b = new Box<string>(\"a\"); b.Value = \"b\"; var c = new Box<(int, long)>((1, 2L)); c.Value = (40, 2L); if (b.Both == (\"b\", \"b\")) { return c.Value.Item1 + (int)c.Both.Item2.Item2; } return 0; }", 42)),
        ("properties as destructuring targets", () => AssertProgram("class A { public int N; public int X { get => N; set => N = N * 10 + value; } }", "static A Next(A a) { a.X = 1; return a; } static int Main() { var a = new A(); var b = new A(); (a.X, (Next(b).X, _)) = (4, (2, 9)); if (b.N == 12) { a.X = 2; } return a.N; }", 42)),
        ("property fields and elements", () => AssertProgram("class Q { public int F; } struct P { public int F; } class A { public Q Q { get; } = new Q(); public int[] E { get; } = new int[3]; public P P { get; set; } }", "static int Main() { var a = new A(); a.Q.F = 30; a.E[1] = 10; P p; p.F = 2; a.P = p; return a.Q.F + a.E[1] + a.P.F; }", 42)),
        ("derived constructor uses inherited property", () => AssertProgram("class A { public int X { get; set; } } class B : A { public B() { X = 42; } }", "static int Main() { return new B().X; }", 42)),
        ("property and accessor names do not collide", () => AssertProgram("class A { public int get_X() => 1; public int X => 20; public int get { get; set; } = 21; public int set => 0; public int value => X + get + get_X() + set; }", "static int Main() { return new A().value; }", 42)),
        ("private setter from the type itself", () => AssertProgram("class A { public int X { get; private set; } public static A Make() { var a = new A(); a.X = 42; return a; } }", "static int Main() { return A.Make().X; }", 42)),
        ("property assigned on a new object diagnostic", () => AssertProgramError("class A { public int X { get; } }", "static int Main() { new A().X = 1; return 0; }", "has no setter")),
        ("assigning a property without a setter diagnostic", () => AssertProgramError("class A { public int X { get; } }", "static int Main() { var a = new A(); a.X = 1; return 0; }", "has no setter, so only its constructor can assign it")),
        ("assigning a computed property diagnostic", () => AssertProgramError("class A { public int X => 1; }", "static int Main() { var a = new A(); a.X = 1; return 0; }", "Property 'X' of 'A' has no setter.")),
        ("private setter diagnostic", () => AssertProgramError("class A { public int X { get; private set; } }", "static int Main() { var a = new A(); a.X = 1; return 0; }", "The setter of property 'X' of 'A' is private")),
        ("reading a property without a getter diagnostic", () => AssertProgramError("class A { public int X { set { } } }", "static int Main() { return new A().X; }", "has no getter")),
        ("private property diagnostic", () => AssertProgramError("class A { int X { get; } }", "static int Main() { return new A().X; }", "Property 'X' of 'A' is private")),
        ("struct setter diagnostic", () => AssertProgramError("struct A { public int X { get; set; } }", "static int Main() { return 0; }", "cannot have a setter")),
        ("part of a property value diagnostic", () => AssertProgramError("struct P { public int F; } class A { public P P { get; set; } }", "static int Main() { var a = new A(); a.P.F = 1; return 0; }", "can be assigned")),
        ("unassigned property diagnostic", () => AssertProgramError("class A { public string S { get; } }", "static int Main() { return 0; }", "Field 'S' must be assigned")),
        ("property used before it is assigned diagnostic", () => AssertProgramError("class A { public string S { get; } public A() { var t = S; S = t; } }", "static int Main() { return 0; }", "might not be assigned")),
        ("properties are not narrowed diagnostic", () => AssertProgramError("class A { public A? N { get; } public int V; }", "static int F(A a) { if (a.N != null) { return a.N.V; } return 0; } static int Main() { return 0; }", "might be null")),
        ("half automatic property diagnostic", () => AssertProgramError("class A { int v; public int X { get; set { v = value; } } }", "static int Main() { return 0; }", "Either both accessors")),
        ("setter only diagnostic", () => AssertProgramError("class A { public int X { set; } }", "static int Main() { return 0; }", "needs a getter")),
        ("empty property diagnostic", () => AssertProgramError("class A { public int X { } }", "static int Main() { return 0; }", "needs a getter or a setter")),
        ("repeated accessor diagnostic", () => AssertProgramError("class A { public int X { get; get; } }", "static int Main() { return 0; }", "already has a getter")),
        ("initial value of a computed property diagnostic", () => AssertProgramError("class A { public int X { get { return 1; } } = 2; }", "static int Main() { return 0; }", "can have an initial value")),
        ("accessor more accessible diagnostic", () => AssertProgramError("class A { int X { get; protected set; } }", "static int Main() { return 0; }", "more accessible")),
        ("property named like a field diagnostic", () => AssertProgramError("class A { int X; public int X => 1; }", "static int Main() { return 0; }", "'X' is already declared")),
        ("property named like a method diagnostic", () => AssertProgramError("class A { int X() => 2; public int X => 1; }", "static int Main() { return 0; }", "already declared as a property")),
        ("missing interface setter diagnostic", () => AssertProgramError("interface I { int X { get; set; } } class A : I { public int X { get; } }", "static int Main() { return 0; }", "does not implement 'I.X.set'")),
        ("interface property type diagnostic", () => AssertProgramError("interface I { int X { get; } } class A : I { public long X => 1L; }", "static int Main() { return 0; }", "must be 'public int X { get; }'")),
        ("missing property override diagnostic", () => AssertProgramError("abstract class A { public abstract int X { get; set; } } class B : A { public override int X { get => 1; } }", "static int Main() { return 0; }", "must override 'A.X.set'")),
        ("hidden property diagnostic", () => AssertProgramError("class A { public int X { get; } } class B : A { public int X; }", "static int Main() { return 0; }", "'X' is already declared in base class 'A'")),
        ("property beside an inherited one diagnostic", () => AssertProgramError("class A { public int X { get { return 1; } } } class B : A { public long X { set { } } }", "static int Main() { return 0; }", "'X' is already declared in base class 'A'")),
        ("static automatic property with a setter diagnostic", () => AssertProgramError("class A { public static int X { get; set; } }", "static int Main() { return 0; }", "must be 'readonly'")),
        ("instance property from a type diagnostic", () => AssertProgramError("class A { public int X { get; } }", "static int Main() { return A.X; }", "needs an instance")),
        ("property in a static function diagnostic", () => AssertProgramError("", "int X => 1; static int Main() { return X; }", "needs an instance")),
        ("void property diagnostic", () => AssertProgramError("class A { public void X { get; } }", "static int Main() { return 0; }", "cannot have type 'void'")),
        ("readonly property diagnostic", () => AssertProgramError("class A { public readonly int X { get; } }", "static int Main() { return 0; }", "cannot be marked 'readonly'")),
        ("switch on types with guards", () => AssertProgram("abstract class Shape { } class Circle(int r) : Shape { public int R { get; } = r; } class Rect(int w, int h) : Shape { public int W = w; public int H = h; } ", "static int F(Shape s) => s switch { Circle c when c.R > 10 => c.R, Circle => 1, Rect { W: 2, H: var h } => h, Rect r => r.W * r.H, _ => 0 }; static int Main() { return F(new Circle(20)) + F(new Circle(5)) + F(new Rect(2, 9)) + F(new Rect(3, 4)); }", 42)),
        ("switch on Option and Result", () => AssertProgram("", "static int F(Option<int> o) => o switch { Some(5) => 1, Some(> 100) => 2, Some(var x) => x, None => 9 }; static int G(Result<int, string> r) { return r switch { Ok(var v) => v, Err(\"bad\") => 10, Err(_) => 3 }; } static int Main() { return F(Some(5)) + F(Some(200)) + F(Some(7)) + F(None) + G(Ok(10)) + G(Err(\"bad\")) + G(Err(\"x\")); }", 42)),
        ("switch covering numbers by ranges", () => AssertProgram("", "static int F(int x) => x switch { < -5 => 1, -5 => 2, <= 0 => 3, 1 => 4, > 1 => 5 }; static int G(byte b) => b switch { < 128 => 1, >= 128 => 2 }; static int H(ulong u) => u switch { 18446744073709551615UL => 3, < 18446744073709551615UL => 4 }; static int Main() { return F(-6) * 1 + F(-5) * 2 + F(-4) + F(0) + F(1) + F(2) + G(127) + G(200) + H(0UL) + H(18446744073709551615UL) + 12; }", 42)),
        ("relational patterns on small and wide types", () => AssertProgram("", "static bool F(sbyte x) { return x is < -100; } static bool G(long x) { return x is >= 5000000000L; } static bool H(uint x) { return x is > 4000000000u; } static int Main() { var r = 0; if (F((sbyte)-101) && !F((sbyte)-100) && !F((sbyte)100)) { r = r + 20; } if (G(5000000000L) && !G(4999999999L) && !G(-1L)) { r = r + 20; } if (H(4000000001u) && !H(5u)) { r = r + 2; } return r; }", 42)),
        ("switch on tuples of bools", () => AssertProgram("", "static int F(bool a, bool b) => (a, b) switch { (true, true) => 10, (true, false) => 20, (false, _) => 11 }; static int Main() { return F(true, true) + F(true, false) + F(false, true) + 1; }", 42)),
        ("switch on nullable", () => AssertProgram("class A { public int V = 5; public A? Next; public string? S; } ", "static int F(A? a) => a switch { null => 1, { V: 5, Next: not null } => 20, var x => x.V }; static int Main() { var a = new A(); a.Next = a; var b = new A(); b.V = 21; return F(null) + F(a) + F(b); }", 42)),
        ("switch narrows its operand", () => AssertProgram("class A { public int V = 5; public A? Next; public string? S; } ", "static int F(A? a) => a switch { not null => a.V, null => 2 }; static int G(A? a) => a switch { null => 0, _ => a.V }; static int Main() { var a = new A(); a.V = 20; return F(a) + F(null) + G(a); }", 42)),
        ("null patterns narrow", () => AssertProgram("class A { public int V = 5; public A? Next; public string? S; } ", "static int F(A? a) { if (a is not null) { return a.V; } return 1; } static int G(A? a) { if (a is null) { return 2; } return a.V; } static int H(A? a) { if (a is { V: > 3 }) { return a.V; } return 0; } static int Main() { var a = new A(); a.V = 13; return F(a) + F(null) + G(a) + G(null) + H(a) + H(null); }", 42)),
        ("constant patterns on strings", () => AssertProgram("class A { public int V = 5; public A? Next; public string? S; } ", "static int F(string s) => s switch { \"a\" => 1, \"bc\" => 40, \"\" => 1, _ => 0 }; static bool G(string? s) { return s is \"x\"; } static int Main() { var a = new A(); a.S = \"x\"; var r = F(\"a\") + F(\"bc\") + F(\"\") + F(\"q\"); if (G(\"x\") && !G(null) && !G(\"y\") && a is { S: \"x\" }) { return r; } return 0; }", 42)),
        ("nested property patterns", () => AssertProgram("class A { public int V = 5; public A? Next; public string? S; } ", "static int Main() { var a = new A(); var b = new A(); b.V = 42; a.Next = b; if (a is { V: 5, Next: { V: var v, Next: null } }) { return v; } return 0; }", 42)),
        ("property pattern on structs and arrays", () => AssertProgram("struct P { public int X; public (int, bool) T { get; } public P(int x) { X = x; T = (x, true); } }", "static int Main() { var p = new P(41); var a = new int[3]; if (p is { X: 41, T: (var y, true) } q && a is { Length: 3 }) { return y + q.X - 40; } return 0; }", 42)),
        ("switch arms convert to the target", () => AssertProgram("abstract class Shape { } class Circle(int r) : Shape { public int R { get; } = r; } class Rect(int w, int h) : Shape { public int W = w; public int H = h; } interface I { int F(); } class X : I { public int F() => 40; } class Y : I { public int F() => 1; } ", "static I Make(int n) => n switch { 0 => new X(), _ => new Y() }; static Shape? S(bool b) => b switch { true => null, false => new Circle(1) }; static int Main() { long wide = 3 switch { 3 => 1, _ => 2L }; byte small = true switch { true => 200, false => 1 }; Shape s = 1 switch { 1 => new Circle(1), _ => new Rect(1, 2) }; if (small != 200 || S(true) != null || S(false) == null || s is Rect) { return 0; } return Make(0).F() + Make(1).F() + (int)wide; }", 42)),
        ("switch with common variant type", () => AssertProgram("", "static int Main() { var o = 1 switch { 1 => Some(42), _ => None }; if (o is Some(var x)) { return x; } return 0; }", 42)),
        ("switch result of large struct", () => AssertProgram("struct B { public long X; public string S; public long Y; public B(long x, string s) { X = x; S = s; Y = x + 1L; } }", "static B F(int n) => n switch { 0 => new B(1L, \"a\"), 1 => new B(20L, \"b\"), _ => panic() }; static int Main() { var b = F(1); if (b.S == \"b\") { return (int)(b.X + b.Y) + F(0).S.GetHashCode() * 0 + 1; } return 0; }", 42)),
        ("switch arms that return early", () => AssertProgram("", "static Result<int, string> G(int x) => x switch { 1 => Ok(40), _ => Err(\"no\") }; static Result<int, string> F(int x) { var v = x switch { > 5 => G(1)?, 0 => G(2)?, _ => 2 }; return Ok(v); } static int Main() { var r = 0; if (F(9) is Ok(var a)) { r = a; } if (F(3) is Ok(var b)) { r = r + b; } if (F(0) is Ok(_)) { return 0; } return r; }", 42)),
        ("switch in a loop with allocation", () => AssertProgram("abstract class Shape { } class Circle(int r) : Shape { public int R { get; } = r; } class Rect(int w, int h) : Shape { public int W = w; public int H = h; } ", "static int Main() { var i = 0; var n = 0; while (i < 3000) { Shape s = (i % 3) switch { 0 => new Circle(i), 1 => new Rect(i, 1), _ => new Rect(1, 2) }; n = n + s switch { Circle c => c.R % 2, Rect { H: 1 } r => r.W % 2, Rect r => r.H - 1, _ => panic() }; i = i + 1; } return n / 50 + 2; }", 42)),
        ("switch precedence and nesting", () => AssertProgram("", "static int Main() { var x = 2; var y = 2 * x switch { 2 => 3, _ => 0 } + 1; return y * -x switch { -2 => x switch { 2 => 6, _ => 0 }, _ => 1 }; }", 42)),
        ("switch on interface with a generic type", () => AssertProgram("interface I { } class W<T>(T v) : I { public T V = v; } ", "static int F<T>(I i, T other) => i switch { W<T> w => 40, W<long> => 2, _ => 0 }; static int Main() { return F(new W<string>(\"a\"), \"b\") + F(new W<long>(1L), \"b\"); }", 42)),
        ("guard order and side effects", () => AssertProgram("class C { public int N; public bool T(int d) { N = N * 10 + d; return false; } }", "static int Main() { var c = new C(); var r = 5 switch { 5 when c.T(4) => 0, > 9 when c.T(9) => 0, _ when c.T(2) => 0, _ => 1 }; return c.N * r; }", 42)),
        ("switch on a large tuple", () => AssertProgram(
            "",
            $"static int F({string.Join(", ", Enumerable.Range(0, 40).Select(index => $"bool b{index}"))}) => ({string.Join(", ", Enumerable.Range(0, 40).Select(index => $"b{index}"))}) switch {{ " +
            string.Join(", ", Enumerable.Range(0, 40).Select(index => $"({string.Join(", ", Enumerable.Range(0, 40).Select(other => other == index ? "true" : "_"))}) => {index}")) +
            $", _ => 42 }}; static int Main() {{ return F({string.Join(", ", Enumerable.Repeat("false", 40))}); }}",
            42)),
        ("when remains a name", () => AssertProgram("", "static int Main() { var when = 40; var not = 2; return when + not; }", 42)),
        ("patterns with diverging arms", () => AssertProgram("", "static int F(int x) { var r = x switch { 1 => 42, _ => panic() }; return r; } static int Main() { return F(1); }", 42)),
        ("switch missing a case diagnostic", () => AssertProgramError("", "static int F(Option<int> o) => o switch { Some(var x) => x }; static int Main() { return 0; }", "'None' is missing")),
        ("switch missing a payload diagnostic", () => AssertProgramError("", "static int F(Result<bool, int> o) => o switch { Err(_) => 1, Ok(true) => 2 }; static int Main() { return 0; }", "'Ok(false)' is missing")),
        ("switch missing a number diagnostic", () => AssertProgramError("", "static int F(int o) => o switch { < 0 => 1, > 0 => 2 }; static int Main() { return 0; }", "'0' is missing")),
        ("switch missing a tuple diagnostic", () => AssertProgramError("", "static int F(bool a, Option<int> b) => (a, b) switch { (true, _) => 1, (_, None) => 2 }; static int Main() { return 0; }", "'(false, Some(0))' is missing")),
        ("switch missing null diagnostic", () => AssertProgramError("class A { public int V = 5; public A? Next; public string? S; } ", "static int F(A? a) => a switch { A x => 1 }; static int Main() { return 0; }", "'null' is missing")),
        ("switch missing other classes diagnostic", () => AssertProgramError("abstract class Shape { } class Circle(int r) : Shape { public int R { get; } = r; } class Rect(int w, int h) : Shape { public int W = w; public int H = h; } ", "static int F(Shape s) => s switch { Circle => 1, Rect => 2 }; static int Main() { return 0; }", "Add a case for '_'")),
        ("guards do not cover diagnostic", () => AssertProgramError("", "static int F(bool b) => b switch { true => 1, false when b => 2 }; static int Main() { return 0; }", "'false' is missing")),
        ("property patterns do not cover diagnostic", () => AssertProgramError("class A { public int V = 5; public A? Next; public string? S; } ", "static int F(A a) => a switch { { V: 5 } => 1 }; static int Main() { return 0; }", "Add a case for '_'")),
        ("unreachable case diagnostic", () => AssertProgramError("", "static int F(int x) => x switch { _ => 1, 5 => 2 }; static int Main() { return 0; }", "can never be reached")),
        ("unreachable range diagnostic", () => AssertProgramError("", "static int F(int x) => x switch { < 5 => 1, >= 5 => 3, 7 => 2 }; static int Main() { return 0; }", "can never be reached")),
        ("unreachable class case diagnostic", () => AssertProgramError("class A { } class B : A { } class C : B { }", "static int G(A s) => s switch { B => 1, C => 3, _ => 2 }; static int Main() { return 0; }", "can never be reached")),
        ("switch without a common type diagnostic", () => AssertProgramError("", "static void F(int x) { var y = x switch { 1 => 1, _ => \"a\" }; } static int Main() { return 0; }", "Cannot infer a type")),
        ("switch arm of the wrong type diagnostic", () => AssertProgramError("", "static int F(int x) => x switch { 1 => 1, _ => \"a\" }; static int Main() { return 0; }", "Expected 'int'")),
        ("empty switch diagnostic", () => AssertProgramError("", "static int F(int x) => x switch { }; static int Main() { return 0; }", "at least one case")),
        ("null pattern on a value diagnostic", () => AssertProgramError("", "static bool F(int x) { return x is null; } static int Main() { return 0; }", "never null")),
        ("number pattern on a string diagnostic", () => AssertProgramError("", "static bool F(string x) { return x is 5; } static int Main() { return 0; }", "never a number")),
        ("string pattern on a number diagnostic", () => AssertProgramError("", "static bool F(int x) { return x is \"a\"; } static int Main() { return 0; }", "never a string")),
        ("number pattern out of range diagnostic", () => AssertProgramError("", "static bool F(byte x) { return x is -1; } static int Main() { return 0; }", "does not fit in 'byte'")),
        ("wide number pattern diagnostic", () => AssertProgramError("", "static bool F(int x) { return x is 5L; } static int Main() { return 0; }", "found 'long'")),
        ("relational pattern without a number diagnostic", () => AssertProgramError("", "static bool F(int x) { return x is > true; } static int Main() { return 0; }", "Expected a number")),
        ("unknown member in a pattern diagnostic", () => AssertProgramError("class A { public int V = 5; public A? Next; public string? S; } ", "static bool F(A a) { return a is { Q: 1 }; } static int Main() { return 0; }", "no field or property 'Q'")),
        ("private member in a pattern diagnostic", () => AssertProgramError("class B { int v; }", "static bool F(B a) { return a is { v: 1 }; } static int Main() { return 0; }", "is private")),
        ("pattern variable outside its case diagnostic", () => AssertProgramError("", "static int F(Option<int> o) { var a = o switch { Some(var x) => x, None => 0 }; return x; } static int Main() { return 0; }", "Unknown variable 'x'")),
        ("guard must be bool diagnostic", () => AssertProgramError("", "static int F(int x) => x switch { 1 when x => 1, _ => 2 }; static int Main() { return 0; }", "Expected 'bool'")),
        ("void switch arm diagnostic", () => AssertProgramError("class Q { }", "static void V() { } static void F(int x) { var y = x switch { _ => V() }; } static int Main() { return 0; }", "void call")),
        ("lambdas and function types", () => AssertProgram("", "static int Apply((int, int) -> int f, int a, int b) => f(a, b); static int Main() { (int) -> int twice = x => x * 2; () -> int two = () => { return 2; }; return Apply((x, y) => x - y, 30, 10) + twice(10) + two() * Apply((int x, int y) => y, 0, 1); }", 42)),
        ("captured variables are shared", () => AssertProgram("", "static int Main() { var n = 0; () -> void add = () => n = n + 1; add(); add(); n = n + 10; add(); return n * 3 + 3; }", 42)),
        ("captured parameters are shared", () => AssertProgram("", "static () -> int Counter(int n) { return () => { n = n + 1; return n; }; } static int Main() { var a = Counter(10); var b = Counter(20); a(); a(); b(); return a() + b() + 7; }", 42)),
        ("each iteration has its own variable", () => AssertProgram("", "static int Main() { var fs = new (() -> int)[4](i => () => 0); var i = 0; while (i < 4) { var x = i; x = x * 10; fs[i] = () => { x = x + 1; return x; }; i = i + 1; } fs[1](); return fs[0]() + fs[1]() + fs[2]() + fs[0]() + 6; }", 42)),
        ("captured variable outside the loop is shared", () => AssertProgram("", "static int Main() { var fs = new (() -> int)[3](i => () => 0); int x; x = 0; var i = 0; while (i < 3) { x = i; fs[i] = () => x; i = i + 1; } x = 14; return fs[0]() + fs[1]() + fs[2](); }", 42)),
        ("nested lambdas", () => AssertProgram("", "static int Main() { var a = 1; (int) -> (int) -> int f = x => y => { a = a + 1; return x * y + a; }; var g = f(5); g(1); return g(7) + a + 1; }", 42)),
        ("lambda captures this", () => AssertProgram("class A { int v; public A(int x) { v = x; } public () -> int Get() => () => v; public () -> void Add(int d) => () => v = v + d; public int Self() { () -> int f = () => Twice(); return f(); } int Twice() => v * 2; }", "static int Main() { var a = new A(1); a.Add(20)(); return a.Get()() + a.Self() / 2; }", 42)),
        ("lambda in a struct method captures a copy", () => AssertProgram("struct P { public int X; public P(int x) { X = x; } public () -> int F() => () => X + Y(); int Y() => X; }", "static int Main() { var p = new P(21); var f = p.F(); p.X = 5; return f(); }", 42)),
        ("captured structs and strings", () => AssertProgram("struct P { public int X; public string S; public P(int x) { X = x; S = \"s\"; } }", "static int Main() { var p = new P(1); var t = (\"a\", 2L); () -> void f = () => { p.X = 40; t = (\"b\", 2L); }; f(); if (t.Item1 == \"b\" && p.S == \"s\") { return p.X + (int)t.Item2; } return 0; }", 42)),
        ("generic functions taking lambdas", () => AssertProgram("", "static U[] Map<T, U>(T[] a, (T) -> U f) => new U[a.Length](i => f(a[i])); static R Fold<T, R>(T[] a, R r, (R, T) -> R f) { var i = 0; while (i < a.Length) { r = f(r, a[i]); i = i + 1; } return r; } static int Main() { var a = Map(new int[] { 1, 2, 3 }, x => x * 5L); var s = Map(a, x => { if (x > 5L) { return \"big\"; } return \"small\"; }); return (int)Fold(a, 0L, (r, x) => r + x) + Fold(s, 0, (r, x) => x switch { \"big\" => r + 5, _ => r + 2 }); }", 42)),
        ("lambda uses the enclosing type arguments", () => AssertProgram("interface I { } class X : I { } class Y : I { } class B<T>(T v) { T v = v; public (I) -> bool Test() => x => x is T; public () -> T Get() => () => v; }", "static int Main() { var a = new B<X>(new X()).Test(); var b = new B<Y>(new Y()).Test(); if (a(new X()) && !a(new Y()) && b(new Y()) && !b(new X()) && new B<int>(7).Get()() == 7 && new B<string>(\"q\").Get()() == \"q\") { return 42; } return 0; }", 42)),
        ("fields and properties with functions", () => AssertProgram("class A((int) -> int f) { public readonly (int) -> int F = f; public (int) -> int G => x => F(x) + 1; public static int H((int) -> int f) => f(1); public (() -> void)? OnDone { get; set; } public void Done() { var d = OnDone; if (d != null) { d(); } } }", "static int Main() { var a = new A(x => x + 10); var n = 0; a.Done(); a.OnDone = () => n = 5; a.Done(); return a.F(5) + a.G(5) + n + A.H(x => x) + 5; }", 42)),
        ("functions in tuples and options", () => AssertProgram("", "static int Main() { Option<(int) -> int> o = Some(x => x + 1); ((int) -> int, int) t = (x => x * 2, 10); (int) -> int p = 1 switch { 1 => x => x + 1, _ => x => x }; if (o is Some(var f)) { return f(10) + t.Item1(t.Item2) + p(10); } return 0; }", 42)),
        ("recursion through a field", () => AssertProgram("class R { public (int) -> int F = x => x; }", "static int Main() { var r = new R(); r.F = n => n switch { 0 => 0, _ => n + r.F(n - 1) }; return r.F(8) + 6; }", 42)),
        ("lambda parameters are shared by inner lambdas", () => AssertProgram("", "static int Main() { (int) -> int f = x => { () -> void g = () => x = x * 2; g(); g(); return x; }; return f(10) + 2; }", 42)),
        ("pattern variables in lambdas", () => AssertProgram("", "static int Main() { Option<int> o = Some(40); if (o is Some(var x)) { () -> void f = () => x = x + 1; f(); f(); return x; } return 0; }", 42)),
        ("early return and question mark in a lambda", () => AssertProgram("", "static Option<int> Run((int) -> Option<int> f) => f(1); static Option<int> Half(int x) { if (x % 2 == 0) { return Some(x / 2); } return None; } static int Main() { var a = Run(x => Some(Half(x + 83)? )); var b = Run(x => Some(Half(x)? + 1)); if (a is Some(42) && b is None) { return 42; } return 0; }", 42)),
        ("per-index array initializer", () => AssertProgram("class A { public int V; public A(int v) { V = v; } }", "static int Main() { var a = new A[6](i => new A(i * 2)); var g = new int[3][](i => new int[i + 1]); return a[5].V + a[4].V + a[3].V + g[2].Length + g.Length + a.Length + 6; }", 42)),
        ("lambdas in field initializers and constructors", () => AssertProgram("class A { public () -> int F = () => 40; public () -> int G; int n; public A() { n = 1; G = () => 0; G = () => n; n = 2; } public A(int x) { G = () => x; } }", "static int Main() { var a = new A(); return a.F() + a.G() + new A(1).G() - 1; }", 42)),
        ("lambda in a static initializer", () => AssertProgram("class A { public static readonly int V = Run(x => x + 2); static int Run((int) -> int f) => f(40); }", "static int Main() { return A.V; }", 42)),
        ("explicit parameter types infer", () => AssertProgram("", "static R Call<T, R>((T) -> R f, T x) => f(x); static R Give<T, R>((T) -> R f) where T : IEquatable { return panic(); } static int Main() { return Call((int x) => x + 1, 20) + Call(x => x + 1, 20); }", 42)),
        ("lambdas and moving collections", () => AssertProgram("class G { public long[] D = new long[30]; } class C { public int N; public C(int n) { N = n; } }", "static int Main() { var fs = new (() -> int)[200](i => { var c = new C(i); return () => { c = new C(c.N + 1); new G(); return c.N; }; }); var r = 0; var k = 0; while (k < 5) { var i = 0; while (i < fs.Length) { r = r + fs[i](); i = i + 1; } k = k + 1; } if (r == 199 * 100 * 5 + 200 * 15) { return 42; } return 1; }", 42)),
        ("captured unassigned variable assigned by the lambda", () => AssertProgram("", "static int Main() { int x; () -> void f = () => { x = 42; }; f(); x = 40; f(); return x; }", 42)),
        ("minus greater is still an operator pair", () => AssertProgram("", "static int Main() { var x = 5; if (x - 3 > 1 && 1 - -x > 2) { return 42; } return 0; }", 42)),
        ("lambda without a type diagnostic", () => AssertProgramError("", "static void F() { var f = x => 1; } static int Main() { return 0; }", "Cannot infer a type for 'f' from 'lambda'")),
        ("lambda parameter count diagnostic", () => AssertProgramError("", "static void F() { (int) -> int f = (x, y) => 1; } static int Main() { return 0; }", "Expected '(int) -> int', found 'lambda'")),
        ("lambda return type diagnostic", () => AssertProgramError("", "static void F() { (int) -> int f = x => \"a\"; } static int Main() { return 0; }", "Expected 'int', found 'string'")),
        ("lambda missing return diagnostic", () => AssertProgramError("", "static void F() { (int) -> int f = x => { if (x > 1) { return 1; } }; } static int Main() { return 0; }", "must return 'int' on every path")),
        ("function types are invariant diagnostic", () => AssertProgramError("class A { } class B : A { }", "static void F(() -> B f) { () -> A g = f; } static int Main() { return 0; }", "Expected '() -> A'")),
        ("functions have no equality diagnostic", () => AssertProgramError("", "static bool F(() -> int f, () -> int g) { return f == g; } static int Main() { return 0; }", "not defined for '() -> int'")),
        ("nullable functions have no equality diagnostic", () => AssertProgramError("", "static bool F((() -> int)? f, (() -> int)? g) { return f == g; } static int Main() { return 0; }", "not defined for")),
        ("calling a non-function diagnostic", () => AssertProgramError("", "static int F(int x) { return x(1); } static int Main() { return 0; }", "'int' cannot be called")),
        ("wrong argument count for a function value diagnostic", () => AssertProgramError("", "static int F((int) -> int f) { return f(); } static int Main() { return 0; }", "expects 1 arguments, not 0")),
        ("calling a nullable function diagnostic", () => AssertProgramError("", "static int F((() -> int)? f) { return f(); } static int Main() { return 0; }", "might be null")),
        ("lambda undoes a null check diagnostic", () => AssertProgramError("class A { public int V = 5; public A? Next; } ", "static int F(A? a) { () -> void clear = () => a = null; if (a != null) { clear(); return a.V; } return 0; } static int Main() { return 0; }", "might be null")),
        ("lambda declared later undoes a null check diagnostic", () => AssertProgramError("class A { public int V = 5; public A? Next; } ", "static int F(A? a) { if (a != null) { () -> void clear = () => a = null; clear(); return a.V; } return 0; } static int Main() { return 0; }", "might be null")),
        ("outer null check does not reach a lambda diagnostic", () => AssertProgramError("class A { public int V = 5; public A? Next; } ", "static () -> int F(A? a) { if (a != null) { () -> int f = () => a.V; a = null; return f; } return () => 0; } static int Main() { return 0; }", "might be null")),
        ("capturing an unassigned variable diagnostic", () => AssertProgramError("", "static int F() { int x; () -> int f = () => x; x = 1; return f(); } static int Main() { return 0; }", "'x' might not be assigned")),
        ("assignment in a lambda does not count diagnostic", () => AssertProgramError("", "static int F() { int x; () -> void f = () => x = 1; f(); return x; } static int Main() { return 0; }", "'x' might not be assigned")),
        ("break out of a lambda diagnostic", () => AssertProgramError("", "static void F() { while (true) { () -> void f = () => { break; }; } } static int Main() { return 0; }", "must be inside a loop")),
        ("lambda in a constructor before fields are set diagnostic", () => AssertProgramError("class A { string s; public A() { () -> string f = () => s; s = f(); } }", "static int Main() { return 0; }", "before field 's' is assigned")),
        ("lambda in a base constructor exposes this diagnostic", () => AssertProgramError("abstract class A { public A() { () -> int f = () => F(); f(); } public abstract int F(); } class B : A { string s; public B() { s = \"a\"; } public override int F() => 1; }", "static int Main() { return 0; }", "Field 's' needs an initializer")),
        ("lambda in a struct constructor diagnostic", () => AssertProgramError("struct P { public int X; public P(int x) { X = x; () -> int f = () => X; } }", "static int Main() { return 0; }", "constructor of a struct cannot use 'this'")),
        ("lambda assigns a readonly field diagnostic", () => AssertProgramError("class A { readonly int x; public A() { () -> void f = () => x = 1; } }", "static int Main() { return 0; }", "is readonly")),
        ("lambda in a struct method assigns a field diagnostic", () => AssertProgramError("struct P { public int X; public void F() { () -> void f = () => X = 1; } }", "static int Main() { return 0; }", "cannot change it")),
        ("lambda parameter hides a variable diagnostic", () => AssertProgramError("", "static void F(int x) { (int) -> int f = x => x; } static int Main() { return 0; }", "'x' is already declared")),
        ("static function value diagnostic", () => AssertProgramError("class A { public static readonly () -> int F = () => 1; }", "static int Main() { return 0; }", "cannot safely share")),
        ("cannot infer a lambda parameter diagnostic", () => AssertProgramError("", "static R G<T, R>((T) -> R f) => panic(); static void F() { G(x => 1); } static int Main() { return 0; }", "Cannot infer 'T'")),
        ("this in a static lambda diagnostic", () => AssertProgramError("class A { int v; public static () -> int F() => () => v; }", "static int Main() { return 0; }", "needs an instance")),
        ("value for a void lambda diagnostic", () => AssertProgramError("", "static void F() { () -> void f = () => 5; } static int Main() { return 0; }", "cannot return a value")),
        ("lambda in a switch arm uses its pattern variable", () => AssertProgram("", "static int Main() { Option<int> o = Some(3); (int) -> int f = o switch { Some(var n) => x => x + n, None => x => x }; return f(39); }", 42)),
        ("lambda in a switch arm prefers the pattern variable to a field", () => AssertProgram("class A { int n = 100; public (int) -> int F(Option<int> o) { (int) -> int f = o switch { Some(var n) => x => x + n, None => x => x }; return f; } }", "static int Main() => new A().F(Some(3))(39);", 42)),
        ("lambda in a constructor's method rechecks readonly fields diagnostic", () => AssertProgramError("class Node(int v) { public int Value = v; } class A { readonly Node? n; public A() { n = new Node(5); var f = Make(); n = null; f(); } () -> int Make() { if (n != null) { return () => n.Value; } return () => 0; } }", "static int Main() => 42;", "might be null")),
        ("assigning an untested captured pattern variable", () => AssertProgram("", "static int F(bool b, Option<int> o) { if (b && o is Some(var n)) { n = n + 1; } else { n = 7; } () -> int f = () => n; return f(); } static int Main() => F(false, None) + F(true, Some(34));", 42)),
        ("abstract class without derived classes", () => AssertProgram("interface I { } abstract class Shape : I { public abstract int Area(); }", "static int F(Shape s) => s.Area(); static bool G(I i) => i is Shape; static int Main() => 42;", 42)),
        ("matching a lambda diagnostic", () => AssertProgramError("", "static int Main() { if ((x => x) is _) { return 1; } return 0; }", "type")),
        ("discarding a lambda diagnostic", () => AssertProgramError("", "static int Main() { (_, var c) = (x => x, 5); return c; }", "type")),
        ("discarding a switch without a type diagnostic", () => AssertProgramError("", "static int Main() { var b = true; (_, var c) = (b switch { true => None, false => null }, 5); return c; }", "type")),
        ("static initializer ignores unrelated lambdas", () => AssertProgram("class S { public static readonly int V = Program.Apply(() => 40); }", "public static int Apply(() -> int f) => f(); static int Main() => Apply(() => S.V + 2);", 42)),
        ("static initializer ignores unrelated overrides", () => AssertProgram("class X { public virtual int F() => 40; } class Y : X { public override int F() => S.V + 2; } class S { public static readonly int V = new X().F(); }", "static int Main() => new Y().F();", 42)),
        ("private base property does not hide a method", () => AssertProgram("class A { int P { get; set; } } class B : A { int P() => 42; public int G() => P(); }", "static int Main() => new B().G();", 42)),
        ("private base property does not hide a type", () => AssertProgram("class T { public static int Make() => 42; } class A { int T { get; set; } } class B : A { public int G() => T.Make(); }", "static int Main() => new B().G();", 42)),
        ("switch on a variable that is reassigned after a lambda", () => AssertProgram("class N { public int V = 5; } ", "static int F(N? x) { if (x != null) { () -> int f = () => x switch { null => 7, var n => n.V }; x = null; return f(); } return 0; } static int Main() => F(new N()) * 6;", 42)),
        ("abstract property with a value diagnostic", () => AssertProgramError("abstract class A { public abstract int X => true; }", "static int Main() => 42;", "have no bodies")),
        ("switch mixes literals and small integers", () => AssertProgram("", "static byte F(bool c, byte y) { byte b = c switch { true => 1, false => y }; return b; } static int Main() => F(true, 3) + F(false, 41);", 42)),
        ("matching a lambda inside Some diagnostic", () => AssertProgramError("", "static int Main() { if (Some(x => x) is _) { return 1; } return 0; }", "Cannot tell the type")),
        ("pattern variables skipped in a loop are created each time", () => AssertProgram("", "static int Main() { var fs = new (() -> int)[4](i => () => 0); var i = 0; while (i < 4) { Option<int> o = Some(i); if (i % 2 == 0 || o is Some(var n)) { n = i * 10; } else { n = 0; } fs[i] = () => { n = n + 1; return n; }; i = i + 1; } fs[1](); return fs[0]() + fs[1]() + fs[2]() - 1 + fs[3]() - 22; }", 42)),
        ("nested skipped pattern variables", () => AssertProgram("", "static int F(bool a, bool b, Option<(int, int)> o) { if (a && (b || o is Some((var x, var y))) && o is Some((var p, var q))) { return p + q; } x = 1; y = 2; p = 3; q = 4; () -> void f = () => { x = x * 2; y = y * 2; p = p * 2; q = q * 2; }; f(); return x + y + p + q; } static int Main() => F(false, false, None) + F(true, false, None) + F(true, true, Some((1, 1)));", 42)),
        ("lambda in a field initializer uses a pattern variable", () => AssertProgram("class A { public (int) -> int F = Some(40) switch { Some(var n) => x => x + n, None => x => x }; }", "static int Main() => new A().F(2);", 42)),
        ("nested switches with lambdas", () => AssertProgram("", "static int Main() { Option<int> o = Some(30); (int) -> int f = o switch { Some(var n) => (n > 5) switch { true => x => x + n, false => x => n }, None => x => x }; return f(12); }", 42)),
        ("switch of small integers without a target", () => AssertProgram("", "static int Main() { byte y = 41; var z = true switch { true => y, false => 300 }; return z + 1; }", 42)),
        ("static initializer sees objects of another field", () => AssertProgram("class S { public static readonly int V = W.X; } class W { public static readonly int X = new B().F(); } class A { public virtual int F() => 1; } class B : A { public override int F() => 42; }", "static int Main() => S.V;", 42)),
        ("static initializer reads itself through a lambda diagnostic", () => AssertProgramError("class S { public static readonly int V = Run(() => V); static int Run(() -> int f) => f(); }", "static int Main() => 42;", "depends on itself")),
        ("static initializer reads itself through an override diagnostic", () => AssertProgramError("class A { public virtual int F() => 1; } class B : A { public override int F() => S.V; } class S { public static readonly int V = Make().F(); static A Make() => new B(); }", "static int Main() => 42;", "depends on itself")),
        ("inference needs to know that a variable is reassigned", () => AssertProgram("class N { public int V = 5; } ", "static T Pick<T>(T a, T b) => a; static int F(N? x) { if (x != null) { () -> int f = () => { var y = Pick(x, null); if (y == null) { return 42; } return y.V; }; x = null; return f(); } return 0; } static int Main() => F(new N());", 42)),
        ("the first of several errors is reported diagnostic", () => AssertProgramError("", "static int Main() { int x = true; int y = false; return z; }", "Expected 'int', found 'bool'")),
        ("errors after a lambda are reported once it is known diagnostic", () => AssertProgramError("", "static int Main() { var n = 1; () -> void f = () => n = 2; f(); return m; }", "Unknown variable 'm'")),
        ("inaccessible property diagnostic", () => AssertProgramError("class A { int P { get; set; } } class B : A { public int G() => P; }", "static int Main() => 42;", "Property 'P' of 'A' is private")),
        ("interface property with a value diagnostic", () => AssertProgramError("interface I { int X => 1; }", "static int Main() => 42;", "Expected '(' after the method name")),
        ("enums are sendable", () => AssertProgram("enum Color { Red, Green = 42 } readonly class A(Color c) { public readonly Color C = c; public static readonly A One = new A(Color.Green); }", "static T Share<T>(T x) where T : ISendable => x; static int Main() => (int)Share(A.One.C) + (int)Share(Color.Red);", 42)),
        ("pointers in a readonly class diagnostic", () => AssertProgramError("readonly class A { readonly int* p; public A(int* q) { p = q; } }", "static int Main() => 42;", "p")),
        ("sendable function captures a pointer diagnostic", () => AssertProgramError("", "static int Main() { unsafe { int* p = null; Sendable<() -> int> f = () => *p; return f(); } }", "not sendable")),
        ("sendable functions from switch cases", () => AssertProgram("", "static Sendable<(int) -> int> F(Option<int> o) => o switch { Some(var n) => x => x + n, None => x => x }; static int Main() => F(Some(40))(2);", 42)),
        ("sendable function captures a reassigned pattern variable diagnostic", () => AssertProgramError("", "static int Main() { Option<int> o = Some(1); if (o is Some(var n)) { Sendable<() -> int> f = () => n; n = 2; return f(); } return 0; }", "n")),
        ("static objects with cleanup and functions", () => AssertProgram("class L { public int V; } readonly class R(Sendable<(int) -> int> f) { readonly Sendable<(int) -> int> f = f; public int Use(int x) { var l = new L(); using (var d = new D(l)) { l.V = f(x); } return l.V; } } class D(L l) : IDisposable { L l = l; public void Dispose() { l.V = l.V + 1; } }  class S { public static readonly int Base = 40; public static readonly R One = new R(x => x + Base); public static readonly int V = One.Use(1); }", "static int Main() => S.V;", 42)),
        ("static cycle through an object of another field diagnostic", () => AssertProgramError("readonly class R(Sendable<() -> int> f) { readonly Sendable<() -> int> f = f; public int Use() => f(); } class S { public static readonly R One = new R(() => V); public static readonly int V = One.Use(); }", "static int Main() => 42;", "depends on itself")),
        ("readonly enum diagnostic", () => AssertProgramError("readonly enum Color { Red }", "static int Main() => 42;", "cannot be 'readonly'")),
        ("else if", () => AssertProgram("", "static int Pick(int n) { if (n < 0) { return 1; } else if (n == 0) { return 2; } else if (n < 10) { return 3; } else { return 4; } } static int Main() { return Pick(0 - 5) * 1000 / 100 + Pick(0) * 5 + Pick(5) * 4 + Pick(50) * 2 + 2; }", 42)),
        ("else if without else", () => AssertProgram("", "static int Main() { var n = 5; var r = 40; if (n == 1) { r = 1; } else if (n == 5) { r = r + 2; } return r; }", 42)),
        ("else if assigns on every path", () => AssertProgram("", "static int Main() { var n = 5; int r; if (n == 1) { r = 1; } else if (n == 2) { r = 2; } else { r = 42; } return r; }", 42)),
        ("else if missing return diagnostic", () => AssertProgramError("", "static int Main() { var n = 5; if (n == 1) { return 1; } else if (n == 2) { return 2; } }", "does not return on every path")),
        ("else if pattern variable scope diagnostic", () => AssertProgramError("", "static int Main() { var o = Some(1); if (o is None) { return 1; } else if (o is Some(int v)) { return v; } return v; }", "'v'")),
        ("endless branching instantiation diagnostic", () => AssertProgramError("struct P<T> { public T A; public P(T a) { A = a; } }", "static int F<T>(T x, int n) { if (n == 0) { return 0; } return F(new P<T>(x), n - 1) + F(Some(x), n - 1); } static int Main() { return F(1, 3); }", "endlessly many")),
        ("nested structs with almost too many fields", () => AssertProgram(
            DoublingStructs(9), "static int Main() { var x = new L9(); x.B.A.A.A.A.A.A.A.A.A = 42; var y = x; return y.B.A.A.A.A.A.A.A.A.A + y.A.A.A.A.A.A.A.A.A.A; }", 42)),
        ("nested structs with far too many fields diagnostic", () => AssertProgramError(
            DoublingStructs(60), "static int Main() { return 42; }", "more than 1000 fields")),
        ("type test that always succeeds diagnostic", () => AssertProgramError("interface I { } class C : I { }", "static bool F(C c) { return c is I; } static int Main() { return 0; }", "'C' always implements 'I'")),
        ("type test on a type parameter diagnostic", () => AssertProgramError("class C { }", "static bool F<T>(T c) { return c is C; } static int Main() { return 0; }", "'is' cannot test a value of type parameter 'T'")),
        ("unused None and Ok values", () => AssertProgram("", "static int Main() { var a = 0; (a, _) = (40, None); if ((None, 1) is (_, var b) && None is _) { return a + b + (Ok(2), 1).Item2; } return 0; }", 42)),
        ("hash of None diagnostic", () => AssertProgramError("", "static int Main() { return None.GetHashCode(); }", "has no equality")),
        ("equality of None and None diagnostic", () => AssertProgramError("", "static int Main() { if (None == None) { return 1; } return 0; }", "Operator '==' is not defined for 'None'")),
        ("field named None", () => AssertProgram("class A { public int None = 42; public int G() { return None; } }", "static int Main() { return new A().G(); }", 42)),
        ("type named None", () => AssertProgram("class None { public int V = 42; }", "static int Main() { return new None().V; }", 42)),
        ("repeated where clause diagnostic", () => AssertProgramError("interface I { }", "static int F<T>(T a) where T : I where T : IEquatable { return 0; } static int Main() { return 0; }", "already has a 'where' clause")),
        ("interface method hides inherited one", () => AssertProgram("interface A { int F(); } interface B : A { int F(); } class X : B { public int F() { return 21; } }", "static int Main() { B b = new X(); A a = b; return b.F() + a.F(); }", 42)),
        ("patterns in field initializers", () => AssertProgram("class A(Option<int> o) { public bool X = o is Some(var v) && v > 3; public bool Y = o is Some(var v) && v > 4; }", "static int Main() { var a = new A(Some(5)); if (a.X && a.Y) { return 42; } return 0; }", 42)),
        ("return unit values", () => AssertProgram("", "static T Id<T>(T x) { return x; } static void F() { return Id(()); } static () G() { var u = (); return u; } static int Main() { F(); G(); return 42; }", 42)),
        ("static field null narrowing", () => AssertProgram("class A<T> { public static readonly string? S = \"q\"; }", "static int F(string s) { return 21; } static int Main() { if (A<int>.S == null || A<string>.S == null) { return 0; } return F(A<int>.S) + F(A<string>.S); }", 42)),
        ("static field narrowing per instantiation diagnostic", () => AssertProgramError("class A<T> { public static readonly string? S = \"q\"; }", "static int F(string s) { return 21; } static int Main() { if (A<int>.S == null) { return 0; } return F(A<string>.S); }", "Expected 'string', found 'string?'")),
        ("var pattern keeps narrowing", () => AssertProgram(NodeType, "static int F(Node? a) { var c = 0; while (a != null && a is var m) { c = c + m.Value; a = m.Next; } return c; } static int Main() { return F(new Node(40, new Node(2, null))); }", 42)),
        ("struct growing exponentially diagnostic", () => AssertProgramError("struct A<T> { Option<A<(T, T)>> X; }", "static int Main() { return 0; }", "Struct 'A' contains itself")),
        ("unit values", () => AssertProgram("", "static T Id<T>(T x) { return x; } static () F() { return (); } static int Main() { var u = Id(()); F(); if (u == () && Some(()) is Some()) { return 42; } return 1; }", 42)),
        ("void interface call diagnostic", () => AssertProgramError("interface I { void F(); }", "static void G(I i) { var x = i.F(); } static int Main() { return 0; }", "void call")),
        ("tuple type pattern", () => AssertProgram("", "static int Main() { if (Some((1, (40, \"s\"))) is Some((var a, (int, string) b))) { return a + b.Item1 + 1; } return 0; }", 42)),
        ("type test on open interface", () => AssertProgram("interface I<T> { } class A<T> : I<T> { }", "static int F<T>() { I<T> x = new A<T>(); if (x is A<int>) { return 40; } if (x is A<string>) { return 2; } return 0; } static int Main() { return F<int>() + F<string>() + F<long>(); }", 42)),
        ("constructor chain in generic class", () => AssertProgram("class C<T> { public T V; public int N; public C(T v, int n) { V = v; N = n; } public C(T v) : this(v, 40) { } }", "static int Main() { return new C<string>(\"a\").N + (int)new C<long>(2L).V; }", 42)),
        ("static initializer panics before Main", () => AssertProgramPanic("class A { static readonly int X = 1 % 0; }", "static int Main() { return 0; }", "remainder by zero")),
        .. EnumTests,
        .. LoopTests,
        .. BitTests,
        .. TextTests,
        .. FloatTests,
        .. UsingTests,
        .. UnsafeTests,
        .. SendabilityTests.All,
        .. NamespaceTests.All,
        .. UnionTests.All,
        .. ExtensionTests.All,
        .. LibraryTests.All,
        .. ProjectTests.All,
        .. PackageTests.All,
        .. AsyncTests.All,
        .. ThreadTests.All,
        .. CollectionTests.All,
        .. TextLibraryTests.All,
        .. FileTests.All,
        .. NetworkTests.All,
        .. SystemTests.All,
        .. BenchmarkTests.All,
        .. BudgetTests.All,
        .. OptimizerTests.All,
        .. CopyPropagationTests.All,
        .. DeadCodeTests.All,
        .. ConstantFoldingTests.All,
        .. InlinerTests.All,
        .. DevirtualizationTests.All,
        .. DebugInfoTests.All,
        .. DebuggerTests.All,
        .. CommonSubexpressionsTests.All,
        .. DeadStoresTests.All,
        .. LoopInvariantsTests.All,
        .. LoopInversionTests.All,
        .. ShortLoopsTests.All,
        .. ObjectSplittingTests.All,
        .. RangeChecksTests.All,
        .. RegisterTests.All,
        .. NativeMirTests.All,
        .. ConstantDivisionTests.All,
        .. FuzzTests.All,
        .. StressTests.All,
    ];

    /// <summary>Another way to compile a program, which must not change what it does.</summary>
    private sealed record Variant(string Name, IReadOnlyList<PhysicalRegister> Registers, bool IsDebug = false);

    // Every native test also runs with these, so spilling and debug builds are covered by small programs.
    private static readonly Variant[] Variants =
    [
        new("no registers", []),
        new("2 registers", [PhysicalRegister.Rsi, PhysicalRegister.Rbx]),
        new("--debug", RegisterAllocator.AllRegisters, IsDebug: true),
    ];

    /// <param name="arguments">Optionally, text that the names of the tests to run must contain, or a part of them such as '1/2'. 'fuzz 0 60' tries changed programs for 60 s from seed 0, and 'stress 0 60' does the same with the programs in tests/stress.</param>
    public static int Main(string[] arguments)
    {
        if (arguments is ["fuzz", .. var fuzzing] && fuzzing.Length != 0)
            return FuzzTests.RunLong(fuzzing);
        if (arguments is ["stress", _, _, ..])
            return StressTests.RunLong(arguments[1..]);
        var failures = 0;
        var tests = Tests.Concat(ForeignTests).Concat(ConformanceTests.FindAll()).Concat(FindDocumentExamples()).Concat(FindExamplePrograms()).ToArray();
        if (arguments is [var part] && part.Split('/') is [var first, var second] && int.TryParse(first, out var number) && int.TryParse(second, out var count))
            tests = tests.Where((_, index) => index % count == number - 1).ToArray();
        else if (arguments is [var text])
            tests = tests.Where(test => test.Name.Contains(text, StringComparison.Ordinal)).ToArray();
        var options = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) };
        Parallel.ForEach(tests, options, test =>
        {
            try
            {
                test.Body();
                Console.WriteLine($"PASS {test.Name}");
            }
            catch (Exception exception)
            {
                Interlocked.Increment(ref failures);
                Console.Error.WriteLine($"FAIL {test.Name}: {exception.Message}");
            }
        });

        Console.WriteLine($"{tests.Length - failures}/{tests.Length} tests passed");
        return failures == 0 ? 0 : 1;
    }

    /// <summary>
    /// The examples in LANGUAGE.md. Those with a Main exit with 42, or print an error. The others are
    /// types or statements, which only have to compile and run.
    /// </summary>
    private static IEnumerable<(string Name, Action Body)> FindDocumentExamples()
    {
        var document = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "LANGUAGE.md"));
        var examples = Regex.Matches(document, @"^```csharp\r?\n(.*?)^```", RegexOptions.Multiline | RegexOptions.Singleline);
        return examples.Select((example, index) => ($"document example {index + 1}", (Action)(() => AssertExample(example.Groups[1].Value))));
    }

    private static IEnumerable<(string Name, Action Body)> FindExamplePrograms() =>
        Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "examples"), "*.ava").Select(path => ($"example {Path.GetFileName(path)}", (Action)(() =>
        {
            var (exitCode, error) = BuildAndRun([File.ReadAllText(path)]);
            Assert.Equal(Path.GetFileName(path) == "ControlFlow.ava" ? 55 : 42, exitCode, error);
        })));

    /// <summary>Structs that each have the one before twice.</summary>
    private static string DoublingStructs(int count) =>
        "struct L0 { public int A; } " + string.Join(" ", Enumerable.Range(1, count).Select(level => $"struct L{level} {{ public L{level - 1} A; public L{level - 1} B; }}"));

    private static void AssertExample(string example)
    {
        var hasTypes = Regex.IsMatch(example, @"^(public |abstract |sealed |readonly )*(class|struct|interface|enum) ", RegexOptions.Multiline);

        // Examples of whole types must show the 'using' that they need.
        Assert.True(!hasTypes || Import(example) == example, "The example lacks a 'using'.");
        var hasMain = example.Contains(" Main(", StringComparison.Ordinal);
        var source = hasMain ? example
            : !hasTypes ? $"class Program {{ static void Use(int x) {{ }} static void Main() {{ {example} }} }}"
            : example.Contains("class Program\n{", StringComparison.Ordinal)
                ? example.Replace("class Program\n{", "class Program\n{ static void Main() { }", StringComparison.Ordinal)
                : $"{example} class Program {{ static void Main() {{ }} }}";
        var (exitCode, error) = BuildAndRun(source);
        var expected = !hasMain || example.Contains(" Result<(), FileError> Main()", StringComparison.Ordinal) ? 0 : example.Contains(" Result<(), NotFound> Main()", StringComparison.Ordinal) ? 1 : 42;
        Assert.Equal(expected, exitCode, $"Expected '{expected}', got '{exitCode}'. {error}\n{example}");
        Assert.Equal(expected == 1, error.StartsWith("Error: ", StringComparison.Ordinal), error);
    }

    private static void AssemblyPipeline()
    {
        var assembly = AvaCompiler.CompileToAssembly(WrapClass("static int Get(int n) { if (n == 0) { return 40; } return Get(n - 1); } static int Main() { return Get(1) + 2; }"));
        Assert.Contains(".intel_syntax noprefix", assembly);
        Assert.Contains("Ava_Program_Main", assembly);
        Assert.Contains("call ava_panic_overflow", assembly);
        Assert.Contains("jo .LAva_Program_Main_panic0", assembly);
    }

    private static void DwarfLineTable()
    {
        const string source = """
            class Program {
                static int Main() {
                    var step = 1;
                    var x = Get(1);
                    if (x == 0) {
                        x = 1;
                    }
                    while (x != 42) {
                        x = x + step;
                    }
                    return x;
                }
                static int Get(int n) { if (n == 0) { return 40; } return Get(n - 1); }
            }
            """;
        var directory = Path.Combine(Path.GetTempPath(), $"ava-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var sourcePath = Path.Combine(directory, "lines.ava");
            var executablePath = Path.Combine(directory, "lines");
            File.WriteAllText(sourcePath, source);
            var buildResult = CliProgram.Main(["build", sourcePath, "-o", executablePath]).GetAwaiter().GetResult();
            Assert.Equal(0, buildResult, "Native build failed.");

            var startInfo = new ProcessStartInfo("objdump")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
            };
            foreach (var argument in new[] { "-d", "-l", "--no-show-raw-insn", "--disassemble=Ava_Program_Main", executablePath })
                startInfo.ArgumentList.Add(argument);
            using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not start objdump.");
            var listing = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            Assert.Equal(0, process.ExitCode, "objdump failed.");

            const string prefix = "./lines.ava:";
            var lines = listing.Split('\n')
                .Where(line => line.StartsWith(prefix, StringComparison.Ordinal))
                .Select(line => int.Parse(line[prefix.Length..].Split(' ')[0]))
                .ToArray();
            // Line 3 only names a constant, so it has no code. The test of the loop on line 8 comes after its body. The last 9 is the out-of-line overflow panic.
            // The 2 and 8 before it are the out-of-line safepoint calls of the function and the loop. The second 5 is the empty else path, which must not map to the then body on line 6.
            Assert.Equal("2,4,5,6,9,8,11,2,8,9", string.Join(',', lines));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static void AssertNative(string body, int expectedExitCode, bool includeClass = true)
    {
        var (exitCode, error) = BuildAndRun(includeClass ? Wrap(body) : WrapClass(body));
        Assert.Equal(expectedExitCode, exitCode, error);
    }

    internal static void AssertPanic(string body, string expectedMessage, bool includeClass = true)
    {
        var source = includeClass ? Wrap(body) : WrapClass(body);
        var (exitCode, error) = BuildAndRun(source);
        Assert.Contains(expectedMessage, error);
        Assert.True(exitCode != 0, $"Expected a panic, but exit code was {exitCode}.");
    }

    private static void AssertCompileError(string body, string expectedMessage, bool includeClass = true)
    {
        var source = includeClass ? Wrap(body) : WrapClass(body);
        var exception = Assert.Throws<CompilationException>(() => AvaCompiler.CompileToAssembly(Import(source)));
        Assert.Contains(expectedMessage, exception.Message);
    }

    private const string NodeType = "class Node(int value, Node? next) { public int Value = value; public Node? Next = next; } ";

    private const string ShapeTypes = "interface IShape { int Area(); int Scale(int by); } class Square(int side) : IShape { int side = side; public int Area() { return side * side; } public int Scale(int by) { return side * by; } } struct Rect : IShape { public int W; public int H; public Rect(int w, int h) { W = w; H = h; } public int Area() { return W * H; } public int Scale(int by) { return W * by + H; } } ";

    private const string ListType = "class List<T> { T[]? items; int count; public void Add(T item) { var old = items; if (old == null) { items = new T[4](item); } else { if (count == old.Length) { var larger = new T[count * 2](item); var i = 0; while (i < count) { larger[i] = old[i]; i = i + 1; } items = larger; } else { old[count] = item; } } count = count + 1; } public int Count() { return count; } public Option<T> Get(int i) { var a = items; if (a == null || i < 0 || i >= count) { return None; } return Some(a[i]); } } ";

    private static void AssertMainResult(string body, int expectedExitCode, string expectedError, string errorType = "Bad")
    {
        var (exitCode, error) = BuildAndRun($$"""
            readonly class Bad(string text) : IError { readonly string text = text; public string Message() { return text; } }
            readonly struct Code : IError { readonly int value; public Code(int v) { value = v; } public string Message() { if (value == 7) { return "seven"; } return "other"; } }
            class Program { static Result<int, Bad> Fail() { return Err(new Bad("é failed")); } static Result<(), {{errorType}}> Main() { {{body}} } }
            """);
        Assert.Equal(expectedExitCode, exitCode);
        Assert.Equal(expectedError, error);
    }

    private static void SharedCode()
    {
        var assembly = AvaCompiler.CompileToAssembly("""
            class A { } class B { }
            class Program {
                // Code that calls itself is not put in place of its calls.
                static T Same<T>(T x) { return Same(x); }
                static int Main() { Same(new A()); Same(new B()); Same("s"); Same(1); Same(2); Same(3L); return 0; }
            }
            """);
        Assert.Contains("\nAva_Program_Same_2:", assembly);
        Assert.Contains("\nAva_Program_Same_3:", assembly, negate: true);
    }

    /// <summary>Runs a program that allocates far more than the given number of MiB.</summary>
    private static void AssertHeapLimited(int limit, string members)
    {
        var environment = new[] { ("AVA_GC_HEAP_LIMIT", $"{limit}"), ("AVA_GC_NURSERY", "1") };
        var (exitCode, error) = BuildAndRun(NodeType + WrapClass(members), environment, stress: false);
        Assert.Equal(42, exitCode, $"Expected 42, got {exitCode}. {error}");
    }

    internal static void AssertProgram(string types, string members, int expectedExitCode)
    {
        var (exitCode, error) = BuildAndRun($"{types} {WrapClass(members)}");
        Assert.Equal(expectedExitCode, exitCode, $"Expected '{expectedExitCode}', got '{exitCode}'. {error}");
    }

    internal static void AssertProgramPanic(string types, string members, string expectedMessage)
    {
        var (exitCode, error) = BuildAndRun($"{types} {WrapClass(members)}");
        Assert.Contains(expectedMessage, error);
        Assert.True(exitCode != 0, "Expected a panic, but the program succeeded.");
    }

    internal static void AssertProgramFailure(string types, string members, int expectedExitCode, string expectedError)
    {
        var (exitCode, error) = BuildAndRun($"{types} {WrapClass(members)}");
        Assert.Equal(expectedExitCode, exitCode);
        Assert.Equal(expectedError, error);
    }

    internal static void AssertProgramError(string types, string members, string expectedMessage)
    {
        var exception = Assert.Throws<CompilationException>(
            () => AvaCompiler.CompileToAssembly(Import($"{types} {WrapClass(members)}")));
        Assert.Contains(expectedMessage, exception.Message);
    }

    /// <summary>C code calls Ava functions, so both compilers must agree on struct layout and passing.</summary>
    private static void CCallingConvention()
    {
        const string source = """
            struct Small { public sbyte A; public ushort B; public int C; public bool D; }
            struct Big { public byte A; public long B; public short C; }
            class Program
            {
                static Small EchoSmall(int x, Small s) { s.C = s.C + x; return s; }
                static Big EchoBig(int x, Big b, sbyte y) { b.B = b.B + x + y; return b; }
                static long Mixed(int a, long b, int c, int d, int e, Small s, int f, Big g, Small t)
                {
                    return a + b + c + d + e + s.A + s.B + s.C + f * 2 + g.A + g.B + g.C + t.A + t.B + t.C;
                }
                static int Main() { return 0; }
            }
            """;
        const string driver = """
            #include <stdbool.h>
            #include <stdint.h>
            struct small { int8_t a; uint16_t b; int32_t c; bool d; };
            struct big { uint8_t a; int64_t b; int16_t c; };
            struct small Ava_Program_EchoSmall(int32_t, struct small);
            struct big Ava_Program_EchoBig(int32_t, struct big, int8_t);
            int64_t Ava_Program_Mixed(int32_t, int64_t, int32_t, int32_t, int32_t, struct small, int32_t, struct big, struct small);
            int main(void) {
                struct small s = { -3, 65000, -100000, true };
                struct big b = { 250, -5000000000, -30000 };
                struct small s2 = Ava_Program_EchoSmall(7, s);
                if (s2.a != -3 || s2.b != 65000 || s2.c != -99993 || s2.d != true) return 1;
                struct big b2 = Ava_Program_EchoBig(9, b, -2);
                if (b2.a != 250 || b2.b != -4999999993 || b2.c != -30000) return 2;
                struct small t = { 1, 2, 3, false };
                int64_t expected = 1 + 2 + 3 + 4 + 5 + (-3 + 65000 - 100000) + 12 + (250 - 5000000000 - 30000) + 6;
                if (Ava_Program_Mixed(1, 2, 3, 4, 5, s, 6, b, t) != expected) return 3;
                return 42;
            }
            """;
        RunWithHost(source, driver, ["Ava_Program_EchoSmall", "Ava_Program_EchoBig", "Ava_Program_Mixed"], result =>
            Assert.Equal(42, result.ExitCode, $"Expected 42, got {result}."));
    }

    /// <summary>Handles follow objects as they move, and pinned objects stay where they are.</summary>
    private static void GcHandlesAndPins()
    {
        const string members = """
            static Node Make(int v) { return new Node(v, new Node(v + 1, null)); }
            static int[] Numbers(int n) { return new int[n](7); }
            static int Check(Node n) { var m = n.Next; if (m == null) { return -1; } return m.Value - n.Value; }
            static void Replace(Node n, int v) { n.Next = new Node(v, null); }
            static void Link(Node from, Node to) { from.Next = to; }
            static int Churn(int n) { var i = 0; Node? kept = null; while (i < n) { kept = new Node(i, null); var a = new int[50]; i = i + 1; } return n; }
            static int Main() { return 0; }
            """;
        const string driver = """
            #include <stdint.h>
            #include <stdlib.h>
            #include "ava_runtime.h"
            typedef struct ava_object object;
            object *Ava_Program_Make(int32_t); object *Ava_Program_Numbers(int32_t); int32_t Ava_Program_Check(object *);
            void Ava_Program_Replace(object *, int32_t); int32_t Ava_Program_Churn(int32_t);
            void Ava_Program_Link(object *, object *);
            enum { COUNT = 300 };
            int main(void) {
                int churn = getenv("AVA_GC_STRESS") ? 20 : 40000;
                int count = getenv("AVA_GC_STRESS") ? 40 : COUNT;
                ava_thread_register();
                ava_thread_enter();

                /* An old object refers to a pinned new one, which moves once it is no longer pinned. */
                struct ava_handle *holder = ava_handle_create(Ava_Program_Make(10), false);
                Ava_Program_Churn(churn);
                struct ava_handle *target = ava_handle_create(Ava_Program_Make(15), true);
                Ava_Program_Link(ava_handle_get(holder), ava_handle_get(target));
                Ava_Program_Churn(churn);
                if (Ava_Program_Check(ava_handle_get(holder)) != 5) return 7;
                ava_handle_free(target);
                Ava_Program_Churn(churn);
                if (Ava_Program_Check(ava_handle_get(holder)) != 5) return 8;

                struct ava_handle *handles[COUNT], *pins[COUNT], *numbers[COUNT];
                object *addresses[COUNT], *number_addresses[COUNT], *first[COUNT];
                for (int i = 0; i < count; i++) {
                    handles[i] = ava_handle_create(Ava_Program_Make(i), false);
                    first[i] = ava_handle_get(handles[i]);
                    addresses[i] = Ava_Program_Make(i);
                    pins[i] = ava_handle_create(addresses[i], true);
                    if (i % 10 == 0) Ava_Program_Churn(churn / 40);
                    number_addresses[i] = Ava_Program_Numbers(1000 + i);
                    numbers[i] = ava_handle_create(number_addresses[i], true);
                }
                int moved = 0;
                for (int round = 0; round < 6; round++) {
                    Ava_Program_Churn(churn);
                    for (int i = 0; i < count; i++) {
                        moved += ava_handle_get(handles[i]) != first[i];
                        int expected = round == 0 ? 1 : round;
                        if (Ava_Program_Check(ava_handle_get(handles[i])) != expected) return 1;
                        if (pins[i]) {
                            if (ava_handle_get(pins[i]) != addresses[i]) return 2;
                            if (Ava_Program_Check(addresses[i]) != expected) return 3;
                            Ava_Program_Replace(ava_handle_get(pins[i]), i + round + 1);
                        }
                        Ava_Program_Replace(ava_handle_get(handles[i]), i + round + 1);
                        if (numbers[i]) {
                            if (ava_handle_get(numbers[i]) != number_addresses[i]) return 4;
                            int32_t *values = ava_object_contents(number_addresses[i]);
                            for (int n = 0; n < 1000 + i; n++) if (values[n] != 7 + round) return 5; else values[n]++;
                        }
                        /* Leave ever larger gaps between the remaining pins. */
                        if (i % 6 == round) {
                            ava_handle_free(pins[i]); pins[i] = NULL;
                            ava_handle_free(numbers[i]); numbers[i] = NULL;
                        }
                    }
                }
                if (moved == 0) return 6;
                for (int i = 0; i < count; i++) ava_handle_free(handles[i]);
                ava_thread_leave();
                ava_thread_unregister();
                return 42;
            }
            """;
        RunWithHost(
            NodeType + WrapClass(members),
            driver,
            ["Ava_Program_Make", "Ava_Program_Numbers", "Ava_Program_Check", "Ava_Program_Replace", "Ava_Program_Link", "Ava_Program_Churn"],
            result => Assert.Equal(42, result.ExitCode, $"Expected 42, got {result}."),
            stress: true);
    }

    /// <summary>One thread spins without allocating and others come and go while all of them collect.</summary>
    private static void GcThreads()
    {
        const string members = """
            static int Work(int rounds, int seed) {
                Node? list = null; var i = 0; var sum = 0;
                while (i < rounds) {
                    list = new Node(seed + i, list);
                    if (i % 100 == 99) { list = null; }
                    var a = new Node?[20](list); var last = a[19];
                    if (last != null) { sum = sum + last.Value - seed - i; }
                    i = i + 1;
                }
                return sum;
            }
            static int[] Flag() { return new int[1]; }
            static void Raise(int[] flag) { flag[0] = 1; }
            static int Spin(int[] flag, Node n) { var m = new Node(41, n); while (flag[0] == 0) { } return m.Value + n.Value; }
            static Node One() { return new Node(1, null); }
            static int Main() { return 0; }
            """;
        const string driver = """
            #include <pthread.h>
            #include <stdint.h>
            #include <stdlib.h>
            #include <unistd.h>
            #include "ava_runtime.h"
            typedef struct ava_object object;
            int32_t Ava_Program_Work(int32_t, int32_t); object *Ava_Program_Flag(void); void Ava_Program_Raise(object *);
            int32_t Ava_Program_Spin(object *, object *); object *Ava_Program_One(void);
            static struct ava_handle *flag;
            static int rounds;
            static void *work(void *argument) {
                long result = 0;
                for (int i = 0; i < 5; i++) {
                    ava_thread_register();
                    for (int j = 0; j < 4; j++) {
                        ava_thread_enter();
                        result |= Ava_Program_Work(rounds, (int)(long)argument * 1000 + i);
                        ava_thread_leave();
                        usleep(100);
                    }
                    ava_thread_unregister();
                }
                return (void *)result;
            }
            static void *spin(void *unused) {
                (void)unused;
                ava_thread_register();
                ava_thread_enter();
                object *one = Ava_Program_One();
                long result = Ava_Program_Spin(ava_handle_get(flag), one);
                ava_thread_leave();
                ava_thread_unregister();
                return (void *)result;
            }
            int main(void) {
                rounds = getenv("AVA_GC_STRESS") ? 30 : 30000;
                alarm(30);
                ava_thread_register();
                ava_thread_enter();
                flag = ava_handle_create(Ava_Program_Flag(), false);
                ava_thread_leave();
                pthread_t spinner, workers[4];
                pthread_create(&spinner, NULL, spin, NULL);
                for (long i = 0; i < 4; i++) pthread_create(&workers[i], NULL, work, (void *)i);
                void *result;
                for (int i = 0; i < 4; i++) { pthread_join(workers[i], &result); if (result) return 1; }
                ava_thread_enter();
                Ava_Program_Raise(ava_handle_get(flag));
                ava_thread_leave();
                pthread_join(spinner, &result);
                return (int)(long)result;
            }
            """;
        RunWithHost(
            NodeType + WrapClass(members),
            driver,
            ["Ava_Program_Work", "Ava_Program_Flag", "Ava_Program_Raise", "Ava_Program_Spin", "Ava_Program_One"],
            result => Assert.Equal(42, result.ExitCode, $"Expected 42, got {result}."),
            stress: true);
    }

    private static void GcUnregisteredThread() => RunWithHost(
        NodeType + WrapClass("static Node Make() { return new Node(1, null); } static int Main() { return 0; }"),
        "void *Ava_Program_Make(void); int main(void) { Ava_Program_Make(); return 0; }",
        ["Ava_Program_Make"],
        result => Assert.Contains("this thread has not entered the runtime", result.Error));

    /// <summary>Equal literals are one object, so only a host can supply equal strings that are distinct.</summary>
    private static void HostStrings() => RunWithHost(
        WrapClass("""
            static bool Same<T>(T a, T b) where T : IEquatable { return a == b; }
            static int Hash<T>(T a) where T : IEquatable { return a.GetHashCode(); }
            static bool Direct(string a, string b) { return a == b; }
            static bool Shared(string a, string b) { return Same(a, b) && Same(Some((1, a)), Some((1, b))); }
            static bool Hashes(string a, string b) { return a.GetHashCode() == b.GetHashCode() && Hash(a) == Hash(b) && Hash(a) == a.GetHashCode(); }
            static int Main() { return 0; }
            """),
        """
        #include <stdbool.h>
        #include <stdint.h>
        struct text { uint64_t header; uint32_t hash; int32_t length; char bytes[8]; };
        static struct text a = {3, 0, 3, "abc"}, b = {3, 0, 3, "abc"}, c = {3, 0, 3, "abd"}, d = {3, 0, 4, "abcd"};
        bool Ava_Program_Direct(void *, void *), Ava_Program_Shared(void *, void *), Ava_Program_Hashes(void *, void *);
        void ava_thread_register(void), ava_thread_enter(void);
        int main(void) {
            ava_thread_register();
            ava_thread_enter();
            if (!Ava_Program_Direct(&a, &b) || Ava_Program_Direct(&a, &c) || Ava_Program_Direct(&a, &d)) return 1;
            if (!Ava_Program_Shared(&a, &b) || Ava_Program_Shared(&a, &c) || Ava_Program_Shared(&a, &d)) return 2;
            if (!Ava_Program_Hashes(&a, &b) || Ava_Program_Hashes(&a, &c)) return 3;
            return 0;
        }
        """,
        ["Ava_Program_Direct", "Ava_Program_Shared", "Ava_Program_Hashes"],
        result => Assert.Equal(0, result.ExitCode, $"Host failed: {result}."));

    /// <summary>Constant strings are read-only data outside the heap, which collections must not write to.</summary>
    private static void GcStringHandles() => RunWithHost(
        NodeType + WrapClass("""
            static string Text() { return "hello"; }
            static bool Check(string s) { return s == "hello"; }
            static void Churn() { var i = 0; while (i < 1000000) { var x = new int[2]; i = i + 1; } }
            static int Main() { return 0; }
            """),
        """
        #include "ava_runtime.h"
        typedef struct ava_object object;
        object *Ava_Program_Text(void);
        bool Ava_Program_Check(object *);
        void Ava_Program_Churn(void);
        int main(void) {
            ava_thread_register();
            ava_thread_enter();
            object *text = Ava_Program_Text();
            struct ava_handle *handle = ava_handle_create(text, false), *pin = ava_handle_create(text, true);
            Ava_Program_Churn();
            return ava_handle_get(handle) == text && ava_handle_get(pin) == text && Ava_Program_Check(text) ? 0 : 1;
        }
        """,
        ["Ava_Program_Text", "Ava_Program_Check", "Ava_Program_Churn"],
        result => Assert.Equal(0, result.ExitCode, $"Host failed: {result}."));

    /// <summary>With the nursery full of pins, new boxes start out old but may refer to a pinned young object.</summary>
    private static void GcOldBoxes() => RunWithHost(
        NodeType + "interface I { } struct Holder : I { public Node N; public Holder(Node n) { N = n; } } " + WrapClass("""
            static Node Make(int v) { return new Node(v, null); }
            static int[] Block() { return new int[15000]; }
            static I Wrap(Node n) { return (I)new Holder(n); }
            static bool Holds(I box, Node n) { return box is Holder h && h.N == n && h.N.Value == 42; }
            static void Churn() { var i = 0; while (i < 200000) { var x = new int[2]; i = i + 1; } }
            static int Main() { return 0; }
            """),
        """
        #include "ava_runtime.h"
        typedef struct ava_object object;
        object *Ava_Program_Make(int), *Ava_Program_Block(void), *Ava_Program_Wrap(object *);
        bool Ava_Program_Holds(object *, object *);
        void Ava_Program_Churn(void);
        enum { BLOCKS = 40, BOXES = 40000 };
        static struct ava_handle *blocks[BLOCKS], *boxes[BOXES];
        int main(void) {
            ava_thread_register();
            ava_thread_enter();
            object *node = Ava_Program_Make(42);
            struct ava_handle *pin = ava_handle_create(node, true), *handle = ava_handle_create(node, false);
            for (int i = 0; i < BLOCKS; i++) blocks[i] = ava_handle_create(Ava_Program_Block(), true);
            for (int i = 0; i < BOXES; i++) boxes[i] = ava_handle_create(Ava_Program_Wrap(node), false);
            ava_handle_free(pin);
            for (int i = 0; i < BLOCKS; i++) ava_handle_free(blocks[i]);
            Ava_Program_Churn();
            if (ava_handle_get(handle) == node) return 1;
            for (int i = 0; i < BOXES; i++)
                if (!Ava_Program_Holds(ava_handle_get(boxes[i]), ava_handle_get(handle))) return 2;
            return 0;
        }
        """,
        ["Ava_Program_Make", "Ava_Program_Block", "Ava_Program_Wrap", "Ava_Program_Holds", "Ava_Program_Churn"],
        result => Assert.Equal(0, result.ExitCode, $"Host failed: {result}."));

    /// <summary>Links Ava functions into a C program, in each way, and checks what it does.</summary>
    private static void RunWithHost(
        string source,
        string driver,
        string[] exports,
        Action<(int ExitCode, string Error)> check,
        bool stress = false)
    {
        var directory = Path.Combine(Path.GetTempPath(), $"ava-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var driverPath = Path.Combine(directory, "driver.c");
            var assemblyPath = Path.Combine(directory, "ava.s");
            var executablePath = Path.Combine(directory, "host");
            File.WriteAllText(driverPath, driver);
            foreach (var variant in Variants.Append(new Variant("all registers", RegisterAllocator.AllRegisters)))
            {
                // Functions have no export syntax yet, so the test exports them and drops Ava's own main.
                var assembly = AvaCompiler.CompileToAssembly(new SourceSet([new SourceText("host.ava", Import(source))]), variant.Registers, variant.IsDebug)
                    .Replace(".globl main", $".globl {string.Join(", ", exports)}", StringComparison.Ordinal);
                File.WriteAllText(assemblyPath, assembly);
                var include = $"-I{Path.GetDirectoryName(CliProgram.RuntimePath)}";
                Assert.Equal(0, BuildNative(executablePath, include, driverPath, assemblyPath), "Host build failed.");
                check(Run(executablePath, [], [("AVA_GC_NURSERY", "1")]));
                if (stress)
                    check(Run(executablePath, [], [("AVA_GC_NURSERY", "1"), ("AVA_GC_STRESS", "1")]));
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>Imports the library's namespaces that a test's source needs, unless it does so itself.</summary>
    internal static string Import(string source)
    {
        if (source.Contains("using Ava.", StringComparison.Ordinal))
            return source;
        var threading = Regex.IsMatch(source, @"\b(Lock|LockKind|Channel|AtomicInt|AtomicLong)\b") ? "using Ava.Threading; " : "";
        var memory = Regex.IsMatch(source, @"\b(Arena|Memory\.\w+)\b") ? "using Ava.Memory; " : "";
        return threading + memory + source;
    }

    /// <param name="stress">Pass false for programs that allocate too much to collect every time.</param>
    internal static (int ExitCode, string Error) BuildAndRun(
        string source,
        (string Name, string Value)[]? environment = null,
        bool stress = true) => BuildAndRun([Import(source)], environment, stress);

    internal static (int ExitCode, string Error) BuildAndRun(
        string[] files,
        (string Name, string Value)[]? environment = null,
        bool stress = true)
    {
        var directory = Path.Combine(Path.GetTempPath(), $"ava-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var sources = new SourceSet(files.Select((text, index) => new SourceText(Path.Combine(directory, $"test{index}.ava"), text)).ToArray());
            var executablePath = Path.Combine(directory, "test");
            foreach (var file in sources.Files)
                File.WriteAllText(file.Name, file.Text);
            var buildResult = CliProgram.Main(["build", .. sources.Files.Select(file => file.Name), "-o", executablePath]).GetAwaiter().GetResult();
            Assert.Equal(0, buildResult, "Native build failed.");

            var result = Run(executablePath, [], environment);
            if (stress)
                AssertSurvivesStress(executablePath, environment ?? [], result);
            foreach (var variant in Variants)
            {
                var assemblyPath = Path.Combine(directory, "variant.s");
                File.WriteAllText(assemblyPath, AvaCompiler.CompileToAssembly(sources, variant.Registers, variant.IsDebug));
                Assert.Equal(0, BuildNative(executablePath, assemblyPath), $"The build with {variant.Name} failed.");
                var other = Run(executablePath, [], environment);
                Assert.True(other == result, $"With {variant.Name}: {other}; normally: {result}.");
                if (stress)
                    AssertSurvivesStress(executablePath, environment ?? [], result);
            }
            return result;
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>Collecting at every safepoint must not change what a program does.</summary>
    private static void AssertSurvivesStress(string executablePath, (string Name, string Value)[] environment, (int ExitCode, string Error) expected)
    {
        var stressed = Run(executablePath, [], [.. environment, ("AVA_GC_STRESS", "1"), ("AVA_GC_NURSERY", "1")]);
        Assert.True(stressed == expected, $"Under GC stress: {stressed}; normally: {expected}.");
    }

    internal static int BuildNative(string executablePath, params string[] inputs) =>
        Run("cc", ["-pthread", .. inputs, CliProgram.RuntimePath, "-lm", "-o", executablePath]).ExitCode;

    internal static (int ExitCode, string Error) Run(
        string fileName,
        IEnumerable<string>? arguments = null,
        IEnumerable<(string Name, string Value)>? environment = null)
    {
        var startInfo = new ProcessStartInfo(fileName)
        {
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardInput = true,
        };
        foreach (var argument in arguments ?? [])
            startInfo.ArgumentList.Add(argument);
        foreach (var (name, value) in environment ?? [])
            startInfo.Environment[name] = value;
        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException($"Could not start '{fileName}'.");
        process.StandardInput.Close();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, error);
    }

    private static string Wrap(string body) => $"class Program {{ static int Main() {{ {body} }} }}";

    internal static string WrapClass(string members) => $"class Program {{ {members} }}";
}

internal static class Assert
{
    public static void Equal<T>(T expected, T actual, string? message = null) where T : notnull
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException(message ?? $"Expected '{expected}', got '{actual}'.");
    }

    public static void True(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    public static void Contains(string expected, string actual, bool negate = false)
    {
        if (actual.Contains(expected, StringComparison.Ordinal) == negate)
            throw new InvalidOperationException($"Expected {(negate ? "no " : string.Empty)}'{expected}' in:\n{actual}");
    }

    public static T Throws<T>(Action action) where T : Exception
    {
        try
        {
            action();
        }
        catch (T exception)
        {
            return exception;
        }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }
}
