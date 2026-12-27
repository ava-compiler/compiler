using System.Diagnostics;
using Ava.Compiler;
using CliProgram = Ava.Cli.Program;

namespace Ava.Compiler.Tests;

internal static class Program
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
            "static int Main(int value) { return value; }", "Main must be 'static int Main()' or 'static void Main()'", includeClass: false)),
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
        ("unknown field diagnostic", () => AssertProgramError("struct P { public int X; public int Y; }", "static int Main() { var p = new P(); return p.Z; }", "Type 'P' has no field 'Z'")),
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
        ("nullable value type diagnostic", () => AssertProgramError("", "static int Main() { int? x = 1; return 0; }", "'?' applies only to class and array types, not 'int'")),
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
        ("struct method diagnostic", () => AssertProgramError("struct A { public int F() { return 1; } }", "static int Main() { return 0; }", "Struct instance methods are not supported")),
        ("static field diagnostic", () => AssertProgramError("class A { static int X; }", "static int Main() { return 0; }", "Static fields are not supported")),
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
                var root = new Node(0, null); var i = 0; var sum = 0L;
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
                if (n == 0) { var i = 0; while (i < 300000) { var x = new Node(i, a); i = i + 1; } return 0; }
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
    ];

    // Every native test also runs with these, so spilling is covered by small programs.
    private static readonly PhysicalRegister[][] ScarceRegisters =
    [
        [],
        [PhysicalRegister.Rsi, PhysicalRegister.Rbx],
    ];

    /// <param name="arguments">Optionally, text that the names of the tests to run must contain.</param>
    public static int Main(string[] arguments)
    {
        var failures = 0;
        var tests = Tests.Where(test => arguments.Length == 0 || test.Name.Contains(arguments[0], StringComparison.Ordinal)).ToArray();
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

    private static void AssemblyPipeline()
    {
        var assembly = AvaCompiler.CompileToAssembly(Wrap("return 40 + 2;"));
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
                    var x = 40;
                    if (x == 0) {
                        x = 1;
                    }
                    while (x < 42) {
                        x = x + 1;
                    }
                    return x;
                }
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

            var lines = listing.Split('\n')
                .Where(line => line.StartsWith($"{sourcePath}:", StringComparison.Ordinal))
                .Select(line => int.Parse(line[(sourcePath.Length + 1)..].Split(' ')[0]))
                .ToArray();
            // Line 3 only names a constant, so it has no code. The last 8 is the out-of-line overflow panic.
            // The 7 before it is the loop's out-of-line safepoint call. The second 4 is the empty else path, which must not map to the then body on line 5.
            Assert.Equal("2,4,5,4,7,8,10,7,8", string.Join(',', lines));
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

    private static void AssertPanic(string body, string expectedMessage, bool includeClass = true)
    {
        var source = includeClass ? Wrap(body) : WrapClass(body);
        var (exitCode, error) = BuildAndRun(source);
        Assert.Contains(expectedMessage, error);
        Assert.True(exitCode != 0, $"Expected a panic, but exit code was {exitCode}.");
    }

    private static void AssertCompileError(string body, string expectedMessage, bool includeClass = true)
    {
        var source = includeClass ? Wrap(body) : WrapClass(body);
        var exception = Assert.Throws<CompilationException>(() => AvaCompiler.CompileToAssembly(source));
        Assert.Contains(expectedMessage, exception.Message);
    }

    private const string NodeType = "class Node(int value, Node? next) { public int Value = value; public Node? Next = next; } ";

    /// <summary>Runs a program that allocates far more than the given number of MiB.</summary>
    private static void AssertHeapLimited(int limit, string members)
    {
        var environment = new[] { ("AVA_GC_HEAP_LIMIT", $"{limit}"), ("AVA_GC_NURSERY", "1") };
        var (exitCode, error) = BuildAndRun(NodeType + WrapClass(members), environment, stress: false);
        Assert.Equal(42, exitCode, $"Expected 42, got {exitCode}. {error}");
    }

    private static void AssertProgram(string types, string members, int expectedExitCode)
    {
        var (exitCode, error) = BuildAndRun($"{types} {WrapClass(members)}");
        Assert.Equal(expectedExitCode, exitCode, $"Expected '{expectedExitCode}', got '{exitCode}'. {error}");
    }

    private static void AssertProgramPanic(string types, string members, string expectedMessage)
    {
        var (exitCode, error) = BuildAndRun($"{types} {WrapClass(members)}");
        Assert.Contains(expectedMessage, error);
        Assert.True(exitCode != 0, "Expected a panic, but the program succeeded.");
    }

    private static void AssertProgramError(string types, string members, string expectedMessage)
    {
        var exception = Assert.Throws<CompilationException>(
            () => AvaCompiler.CompileToAssembly($"{types} {WrapClass(members)}"));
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

    /// <summary>Links Ava functions into a C program, with each set of registers, and checks what it does.</summary>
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
            foreach (var registers in ScarceRegisters.Append(RegisterAllocator.AllRegisters))
            {
                // Functions have no export syntax yet, so the test exports them and drops Ava's own main.
                var assembly = AvaCompiler.CompileToAssembly(source, "host.ava", registers)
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

    /// <param name="stress">Pass false for programs that allocate too much to collect every time.</param>
    private static (int ExitCode, string Error) BuildAndRun(
        string source,
        (string Name, string Value)[]? environment = null,
        bool stress = true)
    {
        var directory = Path.Combine(Path.GetTempPath(), $"ava-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var sourcePath = Path.Combine(directory, "test.ava");
            var executablePath = Path.Combine(directory, "test");
            File.WriteAllText(sourcePath, source);
            var buildResult = CliProgram.Main(["build", sourcePath, "-o", executablePath]).GetAwaiter().GetResult();
            Assert.Equal(0, buildResult, "Native build failed.");

            var result = Run(executablePath, [], environment);
            if (stress)
                AssertSurvivesStress(executablePath, result);
            foreach (var registers in ScarceRegisters)
            {
                var assemblyPath = Path.Combine(directory, "scarce.s");
                File.WriteAllText(assemblyPath, AvaCompiler.CompileToAssembly(source, sourcePath, registers));
                Assert.Equal(0, BuildNative(executablePath, assemblyPath), "Scarce-register build failed.");
                var scarce = Run(executablePath, [], environment);
                Assert.True(scarce == result, $"With {registers.Length} registers: {scarce}; with all: {result}.");
                if (stress)
                    AssertSurvivesStress(executablePath, result);
            }
            return result;
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>Collecting at every safepoint must not change what a program does.</summary>
    private static void AssertSurvivesStress(string executablePath, (int ExitCode, string Error) expected)
    {
        var stressed = Run(executablePath, [], [("AVA_GC_STRESS", "1"), ("AVA_GC_NURSERY", "1")]);
        Assert.True(stressed == expected, $"Under GC stress: {stressed}; normally: {expected}.");
    }

    private static int BuildNative(string executablePath, params string[] inputs) =>
        Run("cc", ["-pthread", .. inputs, CliProgram.RuntimePath, "-o", executablePath]).ExitCode;

    private static (int ExitCode, string Error) Run(
        string fileName,
        IEnumerable<string>? arguments = null,
        IEnumerable<(string Name, string Value)>? environment = null)
    {
        var startInfo = new ProcessStartInfo(fileName)
        {
            UseShellExecute = false,
            RedirectStandardError = true,
        };
        foreach (var argument in arguments ?? [])
            startInfo.ArgumentList.Add(argument);
        foreach (var (name, value) in environment ?? [])
            startInfo.Environment[name] = value;
        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException($"Could not start '{fileName}'.");
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, error);
    }

    private static string Wrap(string body) => $"class Program {{ static int Main() {{ {body} }} }}";

    private static string WrapClass(string members) => $"class Program {{ {members} }}";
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
