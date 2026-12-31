using Ava.Compiler;
using CliProgram = Ava.Cli.Program;

namespace Ava.Compiler.Tests;

/// <summary>Calls between Ava and C, attributes, and struct layout.</summary>
internal static partial class Program
{
    private const string Abs = "[Import(\"abs\")] static extern int Abs(int x); ";

    private const string Union = "struct U { [Offset(0)] public int I; [Offset(0)] public long L; [Offset(8)] public byte B; } ";

    private static readonly (string Name, Action Body)[] ForeignTests =
    [
        ("foreign call", () => AssertProgram("", Abs + "static int Main() { unsafe { return Abs(-42); } }", 42)),
        ("foreign call through type", () => AssertProgram("class C { [Import(\"abs\")] public static extern int Abs(int x); }", "static int Main() { unsafe { return C.Abs(-42); } }", 42)),
        ("foreign call in lambda", () => AssertProgram("", Abs + "static int Main() { unsafe { (int) -> int f = x => Abs(x) + 1; return f(-41); } }", 42)),
        ("foreign call in generic function", () => AssertProgram("", Abs + "static T F<T>(T x, int y, int z) { var i = 0; unsafe { while (i < z) { i = i + Abs(y); } } if (i == 5) { return x; } return panic(); } static int Main() { return F(new int[] { 42 }, -1, 5)[0]; }", 42)),
        ("foreign name that is a register or operator", () => AssertWithC(
            "class Program { [Import(\"add\")] static extern int A(int x); [Import(\"r10\")] static extern int B(int x); static int Main() { unsafe { return A(1) + B(2); } } }",
            "int add(int x) { return x + 9; } int r10(int x) { return x + 30; }")),
        ("unused import needs no library", () => AssertProgram("", "[Import(\"no_such_function\")] static extern void F(); static int Main() { return 42; }", 42)),
        ("variable arguments", () => AssertProgram("", "[Import(\"syscall\")] static extern long Call(long number, int a); static int Main() { unsafe { if (Call(3L, -1) == -1L) { return 42; } } return 0; }", 42)),
        ("unsafe block flow", () => AssertProgram("", "static int F() { unsafe { return 1; } } static int Main() { int x; unsafe { x = 40; } while (true) { unsafe { x = x + F(); if (x == 42) { break; } continue; } } return x; }", 42)),
        ("null check after assignment in unsafe", () => AssertProgramError("class Node { public void F() { } }", "static int Main() { Node? n = new Node(); while (true) { n.F(); unsafe { n = null; } } }", "null")),

        ("foreign signatures", ForeignSignatures),
        ("foreign small values", ForeignSmallValues),
        ("foreign stack arguments", ForeignStackArguments),
        ("strings to C", ForeignStrings),
        ("string with a zero to C", () => AssertProgramPanic("", "[Import(\"puts\")] static extern int Put(string s); static int Main() { unsafe { return Put(\"a\\0b\"); } }", "contains a zero character")),

        ("callback", () => AssertWithC(
            "class Program { [Import(\"twice\")] static extern int Twice((int) -> int f, int x); static int Next(int x) { return x + 1; } static int Main() { unsafe { return Twice(Next, 40); } } }",
            "int twice(int (*f)(int), int x) { return f(f(x)); }")),
        ("callback of another type", () => AssertWithC(
            "class A { public static int Next(int x) { return x + 1; } } class Program { [Import(\"twice\")] static extern int Twice((int) -> int f, int x); static int Main() { unsafe { return Twice(A.Next, 40); } } }",
            "int twice(int (*f)(int), int x) { return f(f(x)); }")),
        ("callback that is foreign", () => AssertWithC(
            "class Program { [Import(\"twice\")] static extern int Twice((int) -> int f, int x); [Import(\"abs\")] static extern int Abs(int x); static int Main() { unsafe { return Twice(Abs, -42); } } }",
            "int twice(int (*f)(int), int x) { return f(f(x)); }")),
        ("null callback", () => AssertWithC(
            "class Program { [Import(\"has\")] static extern bool Has((() -> void)? f); static void F() { } static int Main() { unsafe { if (Has(F) && !Has(null)) { return 42; } } return 0; } }",
            "#include <stdbool.h>\nbool has(void (*f)(void)) { return f != 0; }")),
        ("callback kept by C", () => AssertProgram("class Node { }", "[Import(\"atexit\")] static extern int AtExit(() -> void f); static void F() { var i = 0; while (i < 100) { var x = new int[2]; i = i + 1; } } static int Main() { unsafe { AtExit(F); } return 42; }", 42)),
        ("callback panic", () => AssertProgramPanic("", "[Import(\"atexit\")] static extern int AtExit(() -> void f); static void F() { panic(); } static int Main() { unsafe { AtExit(F); } return 42; }", "Ava panic")),
        ("collection during callback", CollectionDuringCallback),
        ("collection during blocking call", CollectionDuringBlockingCall),
        ("tasks on threads of C", () => AssertWithC(
            "class Program { static readonly Channel<int> C = new Channel<int>(1); [Import(\"start\"), Blocking] static extern void Start(() -> void f); static async Task Later(int x) { await Task.Delay(1); await C.Send(x); } static void Work() { _ = C.Send(1); _ = Later(2); } static async Task<int> Main() { var i = 0; while (i < 14) { unsafe { Start(Work); } i = i + 1; } var sum = 0; while (i > 0) { i = i - 1; if ((await C.Receive(), await C.Receive()) is (Some(var x), Some(var y))) { sum = sum + x + y; } } return sum; } }",
            "#include <pthread.h>\n#include <semaphore.h>\n#include \"ava_runtime.h\"\nstatic sem_t ready; static void *run(void *f) { ava_thread_register(); sem_post(&ready); ((void (*)(void))f)(); ava_thread_unregister(); return 0; }\nvoid start(void (*f)(void)) { pthread_t t; sem_init(&ready, 0, 0); pthread_create(&t, 0, run, (void *)f); pthread_detach(t); sem_wait(&ready); }")),
        ("tasks started by a callback in a blocking call", () => AssertWithC(
            "class Program { static readonly AtomicInt N = new AtomicInt(0); [Import(\"run\"), Blocking] static extern void Run(() -> void f, () -> bool isDone); [Import(\"usleep\"), Blocking] static extern int Sleep(uint time); static async Task Later() { await Task.Delay(0); N.Add(21); } static void Work() { _ = Later(); _ = Later(); unsafe { Sleep(1u); } } static bool IsDone() => N.Load() == 42; static async Task<int> Main() { unsafe { Run(Work, IsDone); } return N.Load(); } }",
            "#include <stdbool.h>\n#include <unistd.h>\nvoid run(void (*f)(void), bool (*done)(void)) { f(); while (!done()) usleep(100); }")),
        ("callback on unregistered thread", () =>
        {
            var (exitCode, error) = BuildWithC(
                "class Program { [Import(\"start\"), Blocking] static extern void Start(() -> void f); static void F() { } static int Main() { unsafe { Start(F); } return 0; } }",
                "#include <pthread.h>\nstatic void *run(void *f) { ((void (*)(void))f)(); return 0; }\nvoid start(void (*f)(void)) { pthread_t t; pthread_create(&t, 0, run, (void *)f); pthread_join(t, 0); }");
            Assert.Contains("C code called Ava code on a thread that is not registered", error);
            Assert.True(exitCode != 0, "Expected an error.");
        }),

        ("pointers to C", () => AssertWithC(
            "struct P { public int X; public byte* Next; } class Program { [Import(\"sum\")] static extern int Sum(int* p, int n); [Import(\"last\")] static extern int* Last(int* p, int n); [Import(\"fill\")] static extern void Fill(P* p, void* next); static int Main() { var a = new int[] { 10, 11, 12 }; unsafe { fixed (int* p = a) { *Last(p, 3) = 14; var q = (P*)Memory.Allocate(sizeof(P)); Fill(q, q); var r = q->X; if (q->Next != (byte*)q) { return 1; } Memory.Free(q); return Sum(p, 3) + r; } } } }",
            "int sum(int *p, int n) { int s = 0; while (n) s += p[--n]; return s; } int *last(int *p, int n) { return p + n - 1; } struct P { int x; void *next; }; void fill(struct P *p, void *next) { p->x = 7; p->next = next; }")),
        ("pinned array during a callback that collects", () => AssertWithC(
            "class Node { } class Program { [Import(\"run\"), Blocking] static extern int Run(int* p, () -> void f); static void Make() { var i = 0; while (i < 20000) { var x = new int[2]; i = i + 1; } } static int Main() { var a = new int[8](1); unsafe { fixed (int* p = a) { var before = p; if (Run(p, Make) != 1 || before != p) { return 0; } } } return a[3]; } }",
            "int run(volatile int *p, void (*f)(void)) { int x = p[3]; f(); p[3] = 42; return x; }")),
        ("enums to and from C", () => AssertWithC(
            "enum Color : byte { Red, Green = 5, Blue } struct S { public Color C; public int X; } class Program { [Import(\"next\")] static extern Color Next(Color c); [Import(\"twice\")] static extern Color Twice((Color) -> Color f, Color c); [Import(\"swap\")] static extern S Swap(S s); static Color Up(Color c) => c switch { Color.Red => Color.Green, _ => Color.Blue }; static int Main() { unsafe { var s = new S(); s.C = Color.Green; s.X = 30; if (Next(Color.Red) != Color.Green || Twice(Up, Color.Red) != Color.Blue) { return 0; } s = Swap(s); return s.X + (int)s.C; } } }",
            "typedef unsigned char color; long next(int c) { return (c & 255) == 0 ? 0x7f05 : 6; } color twice(color (*f)(color), color c) { return f(f(c)); } struct S { color c; int x; }; struct S swap(struct S s) { s.x += s.c + 1; s.c = 6; return s; }")),
        ("unnamed enum value from C", () =>
        {
            var (exitCode, error) = BuildWithC(
                "enum Color : byte { Red, Green = 5, Blue } class Program { [Import(\"next\")] static extern Color Next(); static int Main() { unsafe { Next(); } return 0; } }",
                "unsigned char next(void) { return 3; }");
            Assert.Contains("not a member of the enum", error);
            Assert.True(exitCode != 0, "Expected a panic.");
        }),
        ("unnamed enum value to a callback", () =>
        {
            var (exitCode, error) = BuildWithC(
                "enum Color : byte { Red, Green = 5, Blue } class Program { [Import(\"call\")] static extern void Call((Color) -> void f); static void F(Color c) { } static int Main() { unsafe { Call(F); } return 0; } }",
                "void call(void (*f)(unsigned char)) { f(3); }");
            Assert.Contains("not a member of the enum", error);
            Assert.True(exitCode != 0, "Expected a panic.");
        }),
        ("overlapping and packed fields through pointers", () => AssertProgram(Union + "[Pack(1)] struct K { public byte A; public long B; public U V; } ", "static int Main() { unsafe { using var a = new Arena(); var p = (U*)a.Allocate(4 * sizeof(U)); var u = p + 1; u->L = 4294967338L; u->B = (byte)1; var k = (K*)a.Allocate(3 * sizeof(K)); k[1].B = -5L; k[1].V = *u; k[1].A = (byte)9; k[2] = k[1]; if (u->I == 42 && k[2].B == -5L && k[2].V.I == 42 && k[0].B == 0L && sizeof(K) == 25) { return k[2].V.I * k[2].V.B; } } return 0; }", 42)),
        ("enum attribute diagnostic", () => AssertProgramError("[Pack(1)] enum E { A }", "static int Main() { return 0; }", "Pack")),

        ("switch on an unnamed enum value from memory", () => AssertProgramPanic("enum E { A = 1, B }", "static int F(E e) => e switch { E.A => 1, E.B => 2 }; static int Main() { unsafe { var p = (E*)Memory.Allocate(sizeof(E)); return F(*p); } }", "Ava panic")),
        ("packed struct", () => AssertProgram("[Pack(1)] struct P { public byte A; public long B; public short C; public int D; } class Box(P p) { public P V = p; }", """
            static P Make(byte a, long b) { var p = new P(); p.A = a; p.B = b; p.C = (short)-2; p.D = 70000; return p; }
            static P Echo(int x, P p) { p.D = p.D + x; return p; }
            static int Main() {
                var list = new P[3](Make(200, 1L)); list[1] = Echo(5, Make(7, -9L)); list[2].B = 77L;
                var box = new Box(list[1]); box.V.C = 4;
                var t = (true, box.V);
                if (list[0].A != 200 || list[0].B != 1L || list[0].D != 70000 || list[2].B != 77L || list[2].A != 200) { return 1; }
                if (list[1] != Echo(5, Make(7, -9L)) || t.Item2.B != -9L || t.Item2.C != 4 || t.Item2.D != 70005) { return 2; }
                if (list[1].GetHashCode() != Echo(5, Make(7, -9L)).GetHashCode()) { return 3; }
                return 42;
            }
            """, 42)),
        ("offsets without overlap", () => AssertProgram("struct S { [Offset(8)] public int A; [Offset(0)] public byte B; }", "static int Main() { S s; s.A = 40; s.B = 2; var t = s; if (s == t) { return t.A + t.B; } return 0; }", 42)),
        ("overlapping fields", () => AssertProgram(Union + "class Box { public U V; }", """
            static readonly U Shared = new U();
            static U Make(long l) { var u = new U(); unsafe { u.L = l; } u.B = 9; return u; }
            static int Main() {
                var list = new U[2]; list[1] = Make(4294967298L);
                var box = new Box(); box.V = list[1];
                var some = Some(box.V);
                unsafe {
                    if (list[1].I != 2 || Make(5L).I != 5 || box.V.L != 4294967298L || Shared.L != 0L) { return 1; }
                    box.V.I = 7; list[1].I = 3; var u = box.V; u.I = 8;
                    if (box.V.L != 4294967303L || list[1].L != 4294967299L || u.L != 4294967304L || u.B != 9) { return 2; }
                    if (some is Some(var v) && v.L == 4294967298L && v is { I: 2 }) { return 42; }
                }
                return 3;
            }
            """, 42)),
        ("overlapping structs", () => AssertProgram("struct A { public short X; public short Y; } struct U { [Offset(0)] public A P; [Offset(0)] public int I; [Offset(2)] public (byte, byte) T; public U(int i) { unsafe { I = i; } } public int Low() { unsafe { return P.X; } } }", """
            static int Main() {
                unsafe {
                    var u = new U(66051);
                    if (u.P.Y != 1 || u.Low() != 515 || u.T.Item1 != 1 || u.T.Item2 != 0) { return 1; }
                    u.P.X = 0; u.T.Item2 = 1;
                    if (u.I != 16842752) { return 2; }
                    () -> int f = () => u.I; u.T = (0, 0); u.P.X = 42;
                    return f();
                }
            }
            """, 42)),

        ("overlap with Option, lambdas, and loops", () => AssertProgram(Union, """
            static Option<U> Some42(int i) { if (i == 0) { return None; } var u = new U(); unsafe { u.I = i; } return Some(u); }
            static Option<int> Read() { var u = Some42(20)?; unsafe { return Some(Some42(20)?.I + u.I); } }
            static int Main() {
                var u = new U(); var i = 0;
                while (i < 2) { () -> void f = () => { unsafe { u.I = u.I + 1; } }; f(); i = i + 1; }
                unsafe { return Read() switch { Some(var x) => x + u.I, None => 0 }; }
            }
            """, 42)),
        ("overlap beside a type without a zero value", () => AssertProgramError(
            "enum E { A = 1, B } struct W { [Offset(0)] public int I; [Offset(0)] public uint J; [Offset(4)] public E K; public W(int x) { } }", "static int Main() => (int)new W(1).K;",
            "Field 'K' needs an initializer, because 'E' has no zero value")),
        ("overlap beside an initialized field", () => AssertProgram(
            "enum E { A = 1, B = 42 } struct W(E k) { [Offset(0)] public int I; [Offset(0)] public uint J; [Offset(4)] public E K = k; }", "static int Main() => (int)new W(E.B).K;", 42)),
        ("overlap in constructors", () => AssertProgram("struct V { [Offset(0)] public int I = 38; [Offset(0)] public long L; public V(int k) { unsafe { I = I + k; } } } class C { public V V; public int K; public C() { unsafe { V.I = 40; K = V.I + 2; } } } struct W { public V V; public string S; public W(V v) { V = v; S = \"a\"; } }", "static int Main() { unsafe { var w = new W(new V(4)); if (new C().K == 42 && w.S == \"a\") { return w.V.I; } } return 0; }", 42)),
        ("static initializer through callback", () => AssertWithC(
            "class A { public static readonly int Y = 41; public static int Add(int x) { return x + Y; } } class Program { [Import(\"call\")] static extern int Call((int) -> int f); static int F() { unsafe { return Call(A.Add); } } static readonly int X = F(); static int Main() { return X; } }",
            "int call(int (*f)(int)) { return f(1); }")),

        ("foreign call outside unsafe", () => AssertProgramError("", Abs + "static int Main() { return Abs(-1); }", "Function 'Abs' can only be used in unsafe code")),
        ("foreign call after unsafe", () => AssertProgramError("", Abs + "static int Main() { unsafe { } return Abs(-1); }", "'unsafe' block")),
        ("unknown attribute", () => AssertProgramError("[Obsolete] class C { }", "static void Main() { }", "There is no attribute 'Obsolete'")),
        ("attribute target", () => AssertProgramError("[Pack(1)] class C { }", "static void Main() { }", "[Pack] is for a struct, not for a class.")),
        ("attribute on constructor", () => AssertProgramError("class C { [Blocking] public C() { } }", "static void Main() { }", "[Blocking] is for a function, not for a constructor.")),
        ("attribute on property", () => AssertProgramError("struct C { [Offset(0)] public int P => 1; }", "static void Main() { }", "[Offset] is for a field, not for a property.")),
        ("attribute on interface method", () => AssertProgramError("interface C { [Blocking] void F(); }", "static void Main() { }", "not for a member of an interface")),
        ("attribute arguments", () => AssertProgramError("[Pack(3)] struct C { }", "static void Main() { }", "This must be [Pack(n)], where n is 1, 2, 4, or 8.")),
        ("attribute without arguments", () => AssertProgramError("", "[Import] static extern void F(); static void Main() { }", "This must be [Import(\"getpid\")]")),
        ("attribute argument type", () => AssertProgramError("", "[Import(5)] static extern void F(); static void Main() { }", "This must be [Import(\"getpid\")]")),
        ("import name", () => AssertProgramError("", "[Import(\"a b\")] static extern void F(); static void Main() { }", "This must be [Import(\"getpid\")]")),
        ("blocking argument", () => AssertProgramError("", "[Import(\"f\"), Blocking(1)] static extern void F(); static void Main() { }", "[Blocking], without arguments")),
        ("repeated attribute", () => AssertProgramError("[Pack(1)] [Pack(2)] struct C { }", "static void Main() { }", "[Pack] is repeated.")),
        ("extern without import", () => AssertProgramError("", "static extern void F(); static void Main() { }", "needs [Import(\"name\")]")),
        ("import without extern", () => AssertProgramError("", "[Import(\"f\")] static void F() { } static void Main() { }", "must be 'static extern'")),
        ("extern instance method", () => AssertProgramError("", "[Import(\"f\")] extern void F(); static void Main() { }", "must be 'static'")),
        ("extern with body", () => AssertProgramError("", "[Import(\"f\")] static extern void F() { } static void Main() { }", "has no body")),
        ("extern field", () => AssertProgramError("", "static extern int F; static void Main() { }", "Only a function can be 'extern'.")),
        ("extern Main", () => AssertProgramError("", "[Import(\"f\")] static extern int Main();", "Main cannot be a C function.")),
        ("blocking without import", () => AssertProgramError("", "[Blocking] static void F() { } static void Main() { }", "only for functions with [Import]")),
        ("generic extern", () => AssertProgramError("", "[Import(\"f\")] static extern void F<T>(int x); static void Main() { }", "cannot be generic")),
        ("extern in generic type", () => AssertProgramError("class C<T> { [Import(\"f\")] static extern void F(int x); }", "static void Main() { }", "cannot be generic")),
        ("object to C", () => AssertProgramError("class Node { }", "[Import(\"f\")] static extern void F(Node n); static void Main() { }", "C cannot use 'Node', because it contains references")),
        ("array to C", () => AssertProgramError("", "[Import(\"f\")] static extern void F((int, int[]) n); static void Main() { }", "because it contains references")),
        ("option to C", () => AssertProgramError("", "[Import(\"f\")] static extern void F(Option<int> n); static void Main() { }", "C has no type like 'Option<int>'.")),
        ("unit to C", () => AssertProgramError("", "[Import(\"f\")] static extern void F(() n); static void Main() { }", "C has no type like 'void'.")),
        ("string from C", () => AssertProgramError("", "[Import(\"f\")] static extern string F(); static void Main() { }", "Only the parameters of an 'extern' function can pass a string")),
        ("function from C", () => AssertProgramError("", "[Import(\"f\")] static extern () -> void F(); static void Main() { }", "Only the parameters of an 'extern' function can pass a function")),
        ("string in callback", () => AssertProgramError("", "[Import(\"f\")] static extern void F((string) -> void f); static void Main() { }", "can pass a string")),
        ("lambda to C", () => AssertProgramError("", "[Import(\"f\")] static extern void F(() -> void f); static void Main() { unsafe { F(() => { }); } }", "C can only call a static function")),
        ("function value to C", () => AssertProgramError("", "[Import(\"f\")] static extern void F(() -> void f); static void Main() { () -> void g = () => { }; unsafe { F(g); } }", "C can only call a static function")),
        ("method to C", () => AssertProgramError("", "[Import(\"f\")] static extern void F(() -> void f); void G() { } static void Main() { unsafe { F(G); } }", "C can only call a static function")),
        ("null to C function parameter", () => AssertProgramError("", "[Import(\"f\")] static extern void F(() -> void f); static void Main() { unsafe { F(null); } }", "C can only call a static function")),
        ("private function to C", () => AssertProgramError("class A { static void G() { } }", "[Import(\"f\")] static extern void F(() -> void f); static void Main() { unsafe { F(A.G); } }", "is private")),
        ("generic function to C", () => AssertProgramError("class A<T> { public static void G() { } }", "[Import(\"f\")] static extern void F(() -> void f); static void Main() { unsafe { F(A<int>.G); } }", "because it is generic")),
        ("callback signature", () => AssertProgramError("", "[Import(\"f\")] static extern void F((int) -> int f); static long G(int x) { return x; } static void Main() { unsafe { F(G); } }", "C calls this as a '(int) -> int', but 'G' is a '(int) -> long'.")),
        ("overlap outside unsafe", () => AssertProgramError(Union, "static void Main() { var u = new U(); u.B = 1; u.I = 2; }", "Field 'I' shares its bytes with another field")),
        ("overlap in method outside unsafe", () => AssertProgramError("struct V { [Offset(0)] int A; [Offset(0)] int B; public int F() { return A; } }", "static void Main() { }", "shares its bytes")),
        ("overlap in pattern outside unsafe", () => AssertProgramError(Union, "static void Main() { var u = new U(); if (u is { I: 1 }) { } }", "shares its bytes")),
        ("overlap unassigned", () => AssertProgramError(Union, "static void Main() { U u; unsafe { u.I = 1; } }", "might not be assigned")),
        ("overlap equality", () => AssertProgramError(Union, "static void Main() { var u = new U(); if (u == u) { } }", "'==' is not defined for 'U'")),
        ("offset with reference", () => AssertProgramError("struct S { [Offset(0)] string A; }", "static void Main() { }", "Field 'A' contains a reference")),
        ("pack with nested reference", () => AssertProgramError("struct T { Slice<int> X; } [Pack(4)] struct S { T A; }", "static void Main() { }", "Field 'A' contains a reference")),
        ("missing offset", () => AssertProgramError("struct S { [Offset(0)] int A; int B; }", "static void Main() { }", "Field 'B' needs an [Offset]")),
        ("offset alignment", () => AssertProgramError("struct S { [Offset(2)] int A; }", "static void Main() { }", "must be a multiple of 4")),
        ("offset too large", () => AssertProgramError("struct S { [Offset(65536)] int A; }", "static void Main() { }", "n is from 0 to 65535")),
        ("offset in class", () => AssertProgramError("class S { [Offset(0)] int A; }", "static void Main() { }", "[Offset] is only for the fields of a struct")),
        ("offset in generic struct", () => AssertProgramError("struct S<T> { [Offset(0)] int A; }", "static void Main() { }", "A generic struct cannot have")),
        ("linker arguments", LinkerArguments),
    ];

    private static void ForeignSignatures() => AssertWithC("""
        struct Small { public sbyte A; public ushort B; public int C; public bool D; }
        struct Big { public byte A; public long B; public short C; }
        [Pack(1)] struct Packed { public byte Kind; public int Length; public long Rest; }
        [Pack(1)] struct Tight { public byte Kind; public int Length; }
        struct Outer { public short A; public Tight T; }
        [Pack(2)] struct Half { public short A; public int B; public short C; }
        struct Tagged { [Offset(0)] public byte Tag; [Offset(8)] public int I; [Offset(8)] public long L; }
        class Program
        {
            [Import("small")] static extern Small CSmall(Small s, int x);
            [Import("big")] static extern Big CBig(int a, int b, int c, int d, int e, Big g, sbyte f, ushort h);
            [Import("packed")] static extern Packed CPacked(int a, Packed p, int x);
            [Import("tight")] static extern Tight CTight(int a, Tight p, int x);
            [Import("outer")] static extern Outer COuter(Outer p, int x);
            [Import("half")] static extern Half CHalf(Half p, int x);
            [Import("tagged")] static extern Tagged CTagged(Tagged t);
            [Import("pair")] static extern (int, (long, bool)) CPair((byte, long) p);
            static int Main()
            {
                unsafe
                {
                    var s = new Small(); s.A = (sbyte)-5; s.B = 65000; s.C = -7; s.D = true;
                    var r = CSmall(s, 10);
                    if (r.A != -6 || r.B != 65001 || r.C != 3 || r.D) { return 1; }
                    var b = new Big(); b.A = 9; b.B = 5000000000L; b.C = (short)-3;
                    var g = CBig(1, 2, 3, 4, 5, b, (sbyte)-6, 7);
                    if (g.A != 10 || g.B != 5000000016L || g.C != -4) { return 2; }
                    var p = new Packed(); p.Kind = 3; p.Length = 100; p.Rest = -1L;
                    var q = CPacked(1, p, 11);
                    if (q.Kind != 4 || q.Length != 111 || q.Rest != -12L) { return 3; }
                    var t = new Tight(); t.Kind = 3; t.Length = 100;
                    var u = CTight(1, t, 11);
                    if (u.Kind != 4 || u.Length != 111) { return 4; }
                    var o = new Outer(); o.A = 3; o.T = t;
                    o = COuter(o, 11);
                    if (o.A != 4 || o.T.Kind != 2 || o.T.Length != 111) { return 5; }
                    var h = new Half(); h.A = 1; h.B = 2; h.C = 3;
                    h = CHalf(h, 11);
                    if (h.A != 12 || h.B != 13 || h.C != 14) { return 6; }
                    var v = new Tagged(); v.Tag = 1; v.I = -1;
                    v = CTagged(v);
                    if (v.Tag != 2 || v.I != -1 || v.L != 8589934591L) { return 7; }
                    if (CPair((250, -5L)) != (250, (-5L, true))) { return 8; }
                    return 42;
                }
            }
        }
        """, """
        #include <stdbool.h>
        #include <stdint.h>
        struct small { int8_t a; uint16_t b; int32_t c; bool d; };
        struct big { uint8_t a; int64_t b; int16_t c; };
        #pragma pack(push, 1)
        struct packed { uint8_t kind; int32_t length; int64_t rest; };
        struct tight { uint8_t kind; int32_t length; };
        #pragma pack(pop)
        struct outer { int16_t a; struct tight t; };
        #pragma pack(push, 2)
        struct half { int16_t a; int32_t b; int16_t c; };
        #pragma pack(pop)
        struct tagged { uint8_t tag; union { int32_t i; int64_t l; } v; };
        struct bytes { uint8_t a; int64_t b; };
        struct pair { int32_t a; struct { int64_t b; bool c; } d; };
        struct small small(struct small s, int x) { s.a--; s.b++; s.c += x; s.d = !s.d; return s; }
        struct big big(int a, int b, int c, int d, int e, struct big g, int8_t f, uint16_t h) { g.b += a + b + c + d + e + f + h; g.a++; g.c--; return g; }
        struct packed packed(int a, struct packed p, int x) { p.kind += a; p.length += x; p.rest -= x; return p; }
        struct tight tight(int a, struct tight p, int x) { p.kind += a; p.length += x; return p; }
        struct outer outer(struct outer o, int x) { o.a++; o.t.kind--; o.t.length += x; return o; }
        struct half half(struct half h, int x) { h.a += x; h.b += x; h.c += x; return h; }
        struct tagged tagged(struct tagged t) { t.tag++; t.v.l += (int64_t)1 << 32; return t; }
        struct pair pair(struct bytes b) { struct pair p = { b.a, { b.b, true } }; return p; }
        """);

    /// <summary>C may leave anything in the part of a register that a small value does not fill.</summary>
    private static void ForeignSmallValues() => AssertWithC("""
        class Program
        {
            [Import("small")] static extern sbyte Small();
            [Import("yes")] static extern bool Yes();
            [Import("no")] static extern bool No();
            [Import("call")] static extern int Call((sbyte, bool) -> int f);
            static int F(sbyte a, bool b) { if (b) { return 0; } return a; }
            static int Main()
            {
                unsafe
                {
                    if (Small() != -128 || !Yes() || No() || Call(F) != -123) { return 1; }
                    return 42;
                }
            }
        }
        """, """
        __asm__(
            ".globl small, yes, no, call\n"
            "small: mov $0x12345680, %eax\n ret\n"
            "yes: mov $0x7f01, %eax\n ret\n"
            "no: mov $0x7f00, %eax\n ret\n"
            "call: push %rbx\n mov %rdi, %rax\n mov $0x55555585, %edi\n mov $0xff00, %esi\n call *%rax\n pop %rbx\n ret\n");
        """);

    /// <summary>More than six arguments in both directions. The callee finds a multiple of 16 only if the stack is aligned.</summary>
    private static void ForeignStackArguments() => AssertWithC("""
        class Program
        {
            [Import("sum")] static extern long Sum(int a, long b, int c, int d, int e, int f, sbyte g, long h, bool i);
            [Import("sum8")] static extern long Sum8(int a, long b, int c, int d, int e, int f, sbyte g, long h);
            [Import("call")] static extern long Call((int, long, int, int, int, int, sbyte, long, bool) -> long f);
            static long Add(int a, long b, int c, int d, int e, int f, sbyte g, long h, bool i)
            {
                if (!i) { return 0L; }
                unsafe { return a + b + c + d + e + f + g + h + Sum8(1, 1L, 1, 1, 1, 1, (sbyte)1, 1L) - 8; }
            }
            static int Main()
            {
                unsafe
                {
                    if (Sum(1, 2L, 3, 4, 5, 6, (sbyte)-7, 5000000000L, true) != 5000000014L) { return 1; }
                    if (Sum8(1, 2L, 3, 4, 5, 6, (sbyte)-7, 5000000000L) != 5000000014L) { return 2; }
                    if (Call(Add) != 5000000014L) { return 3; }
                    return 42;
                }
            }
        }
        """, """
        #include <stdbool.h>
        #include <stdint.h>
        int64_t sum8(int a, int64_t b, int c, int d, int e, int f, int8_t g, int64_t h) {
            _Alignas(16) volatile char local[16]; local[0] = 0;
            return (uintptr_t)__builtin_frame_address(0) % 16 == 0 ? a + b + c + d + e + f + g + h : -1;
        }
        int64_t sum(int a, int64_t b, int c, int d, int e, int f, int8_t g, int64_t h, bool i) {
            _Alignas(16) volatile char local[16]; local[0] = 0;
            return i && (uintptr_t)__builtin_frame_address(0) % 16 == 0 ? a + b + c + d + e + f + g + h : -1;
        }
        int64_t call(int64_t (*f)(int, int64_t, int, int, int, int, int8_t, int64_t, bool)) { return f(1, 2, 3, 4, 5, 6, -7, 5000000000, true); }
        """);

    private static void ForeignStrings() => AssertWithC("""
        class Program
        {
            [Import("measure")] static extern int Measure(string a, int x, string? b);
            static int Main()
            {
                unsafe
                {
                    if (Measure("12345678", 100, null) != 8 + 100 - 1) { return 1; }
                    if (Measure("", 0, "é") != 200) { return 2; }
                    return 42;
                }
            }
        }
        """, """
        #include <string.h>
        int measure(char *a, int x, char *b) { int n = (int)strlen(a); memset(a, 'x', n); return n + x + (b ? (int)strlen(b) * 100 : -1); }
        """);

    // Both make lists and add them up. Keep leaves references in every frame, some of them in registers.
    private const string ListMembers = """
        static Node Make(int n) { Node? list = null; var i = 0; while (i < n) { list = new Node(i, list); i = i + 1; } return new Node(n, list); }
        static int Sum(Node n) { var sum = 0; Node? current = n; while (current != null) { sum = sum + current.Value; current = current.Next; } return sum; }
        static int Churn(int n) { return Sum(Make(n)); }
        static int Keep(int n) {
            var a = Make(3); var b = Make(4); var c = new Node(5, a);
            unsafe { var inner = Apply(Churn, n); return inner + Sum(a) + Sum(b) + Sum(c); }
        }
        static int Deep(int n) {
            var a = new Node(n, null); var b = Make(2);
            if (n == 0) { return Keep(3) + Sum(a) + Sum(b); }
            var inner = 0;
            unsafe { inner = Apply(Deep, 1); }
            return inner + Sum(a) + Sum(b);
        }
        """;

    /// <summary>The frames under the C code hold references that a collection in the callback must find and update.</summary>
    private static void CollectionDuringCallback() => AssertWithC(NodeType + WrapClass(ListMembers + """
        [Import("apply")] static extern int Apply((int) -> int f, int n);
        static int Main() {
            var keep = Make(10); var i = 0;
            while (i < 40) {
                unsafe {
                    if (Apply(Churn, 10) != 165 || Apply(Keep, 3) != 1 + 3 * 27) { return 1; }
                    if (Apply(Deep, 2) != 34 + 38) { return 2; }
                }
                i = i + 1;
            }
            if (Sum(keep) == 55) { return 42; }
            return 3;
        }
        """), "int apply(int (*f)(int), int n) { int sum = 0; for (int i = 0; i < n; i++) sum += f(i); return sum; }");

    /// <summary>Another thread collects over and over while Ava code waits for a blocking call, as do two others.</summary>
    private static void CollectionDuringBlockingCall() => AssertWithC(NodeType + WrapClass("""
        static Node Make(int n) { Node? list = null; var i = 0; while (i < n) { list = new Node(i, list); i = i + 1; } return new Node(n, list); }
        static int Sum(Node n) { var sum = 0; Node? current = n; while (current != null) { sum = sum + current.Value; current = current.Next; } return sum; }
        [Import("run"), Blocking] static extern int Run((int) -> int work, (int) -> int wait);
        [Import("wait_for_collections"), Blocking] static extern int WaitForCollections(int x);
        static int Work(int n) { var sum = 0; var i = 0; while (i < n) { sum = Sum(Make(20)); i = i + 1; } return sum; }
        static int Wait(int n) {
            var a = Make(n); var b = Make(n + 1);
            unsafe { if (WaitForCollections(n) != n + 1) { return 0; } }
            return Sum(a) + Sum(b);
        }
        static int Main() {
            var a = Make(10); var b = new Node(1, a); var i = 0;
            while (i < 3) {
                unsafe { if (Run(Work, Wait) != 210 + 2 * (15 + 21)) { return 1; } }
                if (Sum(a) != 55 || Sum(b) != 56) { return 2; }
                i = i + 1;
            }
            return 42;
        }
        """), """
        #include <pthread.h>
        #include <stdlib.h>
        #include <unistd.h>
        #include "ava_runtime.h"
        static int (*work)(int), (*wait_in_ava)(int);
        static volatile int done;
        static void *work_on_thread(void *result) {
            ava_thread_register();
            for (int i = 0; i < 10; i++) *(int *)result = work(getenv("AVA_GC_STRESS") ? 5 : 20000);
            ava_thread_unregister();
            __atomic_store_n(&done, 1, __ATOMIC_RELEASE);
            return 0;
        }
        int wait_for_collections(int x) { while (!__atomic_load_n(&done, __ATOMIC_ACQUIRE)) usleep(100); return x + 1; }
        static void *wait_on_thread(void *result) {
            ava_thread_register();
            *(int *)result = wait_in_ava(5);
            ava_thread_unregister();
            return 0;
        }
        int run(int (*new_work)(int), int (*new_wait)(int)) {
            pthread_t threads[3];
            int results[3];
            alarm(60);
            done = 0; work = new_work; wait_in_ava = new_wait;
            pthread_create(&threads[0], 0, work_on_thread, &results[0]);
            pthread_create(&threads[1], 0, wait_on_thread, &results[1]);
            pthread_create(&threads[2], 0, wait_on_thread, &results[2]);
            for (int i = 0; i < 3; i++) pthread_join(threads[i], 0);
            return results[0] + results[1] + results[2];
        }
        """);

    private static void LinkerArguments()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"ava-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var source = Path.Combine(directory, "test.ava");
            var program = Path.Combine(directory, "test");
            var objectFile = Path.Combine(directory, "helper.o");
            File.WriteAllText(source, "class Program { [Import(\"helper\")] static extern int Helper(); static int Main() { unsafe { return Helper(); } } }");
            File.WriteAllText(Path.Combine(directory, "helper.c"), "int helper(void) { return 42; }");
            Assert.Equal(0, Run("cc", ["-c", Path.Combine(directory, "helper.c"), "-o", objectFile]).ExitCode);
            Assert.Equal(0, Run("ar", ["rcs", Path.Combine(directory, "libhelper.a"), objectFile]).ExitCode);
            foreach (var arguments in new[] { new[] { "-L", directory, "-l", "helper" }, [$"-L{directory}", "-lhelper", "-lm"], [Path.Combine(directory, "libhelper.a")] })
            {
                Assert.Equal(0, CliProgram.Main(["build", source, "-o", program, .. arguments]).GetAwaiter().GetResult(), "Native build failed.");
                Assert.Equal(42, Run(program).ExitCode);
            }
            Assert.Equal(1, CliProgram.Main(["build", source, "-o", program]).GetAwaiter().GetResult(), "The function should be missing.");
            Assert.Equal(2, CliProgram.Main(["build", source, "-l"]).GetAwaiter().GetResult(), "The library name should be missing.");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static void AssertWithC(string source, string foreignSource)
    {
        var (exitCode, error) = BuildWithC(source, foreignSource);
        Assert.Equal(42, exitCode, $"Expected 42, got {exitCode}. {error}");
    }

    /// <summary>Links a program with C code. Like all programs, it also runs under stress and with few registers.</summary>
    private static (int ExitCode, string Error) BuildWithC(string source, string foreignSource)
    {
        source = Program.Import(source);
        var directory = Path.Combine(Path.GetTempPath(), $"ava-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var sourcePath = Path.Combine(directory, "test.ava");
            var foreignPath = Path.Combine(directory, "foreign.c");
            var objectPath = Path.Combine(directory, "foreign.o");
            var executablePath = Path.Combine(directory, "test");
            File.WriteAllText(sourcePath, source);
            File.WriteAllText(foreignPath, foreignSource);
            var include = $"-I{Path.GetDirectoryName(CliProgram.RuntimePath)}";
            Assert.Equal(0, Run("cc", ["-O2", include, "-c", foreignPath, "-o", objectPath]).ExitCode, "C build failed.");
            Assert.Equal(0, CliProgram.Main(["build", sourcePath, objectPath, "-o", executablePath]).GetAwaiter().GetResult(), "Native build failed.");
            var environment = new[] { ("AVA_GC_NURSERY", "1") };
            var result = Run(executablePath, [], environment);
            AssertSurvivesStress(executablePath, [], result);
            foreach (var variant in Variants)
            {
                var assemblyPath = Path.Combine(directory, "variant.s");
                File.WriteAllText(assemblyPath, AvaCompiler.CompileToAssembly(new SourceSet([new SourceText(sourcePath, source)]), variant.Registers, variant.IsDebug));
                Assert.Equal(0, BuildNative(executablePath, assemblyPath, objectPath), $"The build with {variant.Name} failed.");
                var other = Run(executablePath, [], environment);
                Assert.True(other == result, $"With {variant.Name}: {other}; normally: {result}.");
                AssertSurvivesStress(executablePath, [], result);
            }
            return result;
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
