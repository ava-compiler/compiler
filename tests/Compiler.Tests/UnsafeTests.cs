namespace Ava.Compiler.Tests;

internal static partial class Program
{
    private const string PointType = "struct Point { public byte Tag; public int X; public long Y; public int Sum => X + (int)Y; } ";

    /// <summary>Makes a full collection happen, stressed or not, without keeping anything alive.</summary>
    private const string Collect = "static void Collect() { var i = 0; while (i < 10) { var unused = new long[1000000]; i = i + 1; } } ";

    // A property, because the order in which the fields of a partial class are initialized is not defined.
    private static (string Name, Action Body)[] UnsafeTests =>
    [
        // Pointers.
        ("pointer read and write", () => AssertUnsafe("var p = (int*)Memory.Allocate(8); *p = 40; p[1] = 2; var r = *p + p[1]; Memory.Free(p); return r;")),
        ("pointer members", () => AssertUnsafe("var p = (Point*)Memory.Allocate(2 * sizeof(Point)); p->X = 30; (*p).Y = 10L; p[1] = *p; p[1].X = p->X + 2; var r = p[1].Sum; Memory.Free(p); return r;")),
        ("pointer element sizes", () => AssertUnsafe("""
            var bytes = (byte*)Memory.Allocate(64);
            var i = 0;
            while (i < 64) { bytes[i] = (byte)(i + 190); i = i + 1; }
            var ok = *(sbyte*)(bytes + 5) == -61 && *(ushort*)bytes == 190 + 191 * 256 && ((short*)bytes)[1] < 0 && ((uint*)bytes)[3] > 3000000000U && ((long*)bytes)[7] == *(long*)(bytes + 56);
            *(sbyte*)bytes = (sbyte)-1; *(short*)(bytes + 2) = (short)-2; *(long*)(bytes + 8) = -3L;
            ok = ok && bytes[0] == 255 && bytes[1] == 191 && bytes[2] == 254 && bytes[3] == 255 && bytes[4] == 194 && bytes[15] == 255 && bytes[16] == 206;
            Memory.Free(bytes);
            if (ok) { return 42; }
            return 0;
            """)),
        ("pointer arithmetic", () => AssertUnsafe("""
            var p = (Point*)Memory.Allocate(10 * sizeof(Point));
            var q = p + 7;
            var one = 1;
            var ok = q - p == 7L && p - q == -7L && q - 7 == p && 7 + p == q && q[-7L].X == 0 && (long)q - (long)p == 7L * sizeof(Point) && q - 3L == p + 4UL && p + (byte)one == p - (-one);
            ok = ok && q > p && p < q && p <= p && p >= p && !(p > q) && p != q && (int*)p == (int*)(p + 0U);
            Memory.Free(p);
            if (ok) { return 42; }
            return 0;
            """)),
        ("pointer addresses compare as unsigned", () => AssertUnsafe("var high = (int*)-8L; var low = (int*)8; if (high > low && high >= low && low < high && (ulong)high == 18446744073709551608UL && (long)high == -8L && high + 4 == low) { return 42; } return 0;")),
        ("ordering with null", () => AssertUnsafe("int* p = null; var q = (int*)8; if (null <= p && p >= null && !(null < p) && null < q && q > null) { return 42; } return 0;")),
        ("subtracting from null", () => AssertProgramError("", "static unsafe int Main() { int* p = null; return (int)(null - p); }", "This operator is not defined for 'null' and 'int*'")),
        ("atomic operation that never returns", () => AssertProgramPanic("class C { public int X; }", "static unsafe int F(C c) { Atomic.Exchange(c.X, panic()); } static int Main() { unsafe { return F(new C()); } }", "panic")),
        ("null pointers", () => AssertUnsafe("int* p = null; void* v = null; var n = new int*[3]; if (p == null && null == v && !(p != null) && n[2] == null && p == v && (long)p == 0L && (int*)null == p) { return 42; } return 0;")),
        ("pointer values everywhere", () => AssertUnsafe("""
            var p = (int*)Memory.Allocate(4);
            *p = 6;
            var pair = (p, 1);
            Option<int*> some = Some(p);
            int** pp = (int**)Memory.Allocate(sizeof(int*));
            *pp = p;
            var list = new int*[2](p);
            () -> int read = () => *p;
            var sum = *pair.Item1 + **pp + *list[1] + *Id(p) + read() + Apply(p, q => q[0]);
            if (some is Some(var q2)) { sum = sum + *q2; }
            if (p.GetHashCode() != pair.Item1.GetHashCode()) { return 0; }
            Memory.Free(p); Memory.Free(pp);
            return sum;
            """, "static T Id<T>(T x) => x; static unsafe R Apply<R>(int* p, (int*) -> R f) => f(p);")),
        ("linked structs in raw memory", () => AssertProgram("struct Node { public int Value; public Node* Next; }", """
            static unsafe Node* Push(Node* head, int value) { var n = (Node*)Memory.Allocate(sizeof(Node)); n->Value = value; n->Next = head; return n; }
            static unsafe int Main()
            {
                Node* head = null;
                var i = 0;
                while (i < 7) { head = Push(head, i * 2); i = i + 1; }
                var sum = head->Next->Next->Value - 8;
                while (head != null) { sum = sum + head->Value; var next = head->Next; Memory.Free(head); head = next; }
                return sum;
            }
            """, 42)),
        ("pointers as arguments and results", () => AssertUnsafe("long a = 1L; var r = F(1, null, 3, null, 5, (void*)6, (long*)7, 8); return (int)(long)r.Item1 + r.Item2;", "static unsafe (void*, int) F(int a, int* b, int c, int* d, int e, void* f, long* g, int h) => ((void*)((long)f * 5 + (long)g), h - 3);")),
        ("pointer to a phantom generic struct", () => AssertProgram("struct Tagged<T> { public int V; public Tagged<(T, T)>* Next; }", "static unsafe int F<T>() { var p = (Tagged<T>*)Memory.Allocate(sizeof(Tagged<T>)); p->V = 21; var r = p->V; if (p->Next != null) { r = 0; } Memory.Free(p); return r; } static unsafe int Main() => F<int>() + F<string>();", 42)),
        ("pointer evaluation order", () => AssertUnsafe("var p = (int*)Memory.Allocate(40); var n = 0; () -> int next = () => { n = n + 1; return n; }; p[next()] = next(); p[next() + 1] = next() * 10; var r = p[1] + p[4]; Memory.Free(p); return r;")),
        ("struct method through a pointer", () => AssertProgram("struct S { public int V; public int Twice() => V * 2; }", "static unsafe int Main() { var p = (S*)Memory.Allocate(sizeof(S)); p->V = 21; var r = p->Twice(); Memory.Free(p); return r; }", 42)),
        ("sizeof", () => AssertUnsafe("if (sizeof(Point) == 16 && sizeof(byte) == 1 && sizeof(int*) == 8 && sizeof((short, bool)) == 4 && sizeof(Option<long>) == 16) { long n = sizeof(long); return (int)n + 34; } return 0;")),
        ("multiplication is not a declaration", () => AssertProgram("", "static int Main() { var a = 6; var b = 7; int c = a * b; c = (a) * b; return (a * b) - a * b + c; }", 42)),
        ("unsafe members", () => AssertProgram("abstract class B { protected int* p; public unsafe B(int* q) { p = q; } public abstract unsafe int* P { get; } public virtual unsafe int F() => *p; } class D : B { public unsafe D(int* q) : base(q) { } public override unsafe int* P => p; public override int F() => 20; public unsafe int* Q { get; set; } }", "static unsafe int Main() { var m = (int*)Memory.Allocate(4); *m = 11; var d = new D(m); d.Q = d.P; B b = d; var r = b.F() + *b.P + *d.Q; Memory.Free(m); return r; }", 42)),
        ("null dereference ends the program", () =>
        {
            var (exitCode, _) = BuildAndRun(WrapClass("static unsafe int Main() { int* p = null; return *p; }"));
            Assert.True(exitCode != 0, "Expected a crash.");
        }),

        // Unchecked operations.
        ("unchecked arithmetic", () => AssertUnsafe("""
            var i = 2147483647; var u = 4294967295U; var l = 9223372036854775807L; var ul = 18446744073709551615UL; var z = 0;
            if (unchecked(i + 1) == -2147483647 - 1 && unchecked(i * i) == 1 && unchecked(-(-i - 1)) < 0 && unchecked(u + 2U) == 1U && unchecked(0U - u) == 1U && unchecked(u * u) == 1U
                && unchecked(l + 1L) < 0L && unchecked(l * 2L) == -2L && unchecked(ul + 2UL) == 1UL && unchecked(ul * ul) == 1UL && unchecked(0UL - 1UL) == ul && unchecked(7 / z) == 0) { return 42; }
            return 0;
            """)),
        ("unchecked casts", () => AssertUnsafe("""
            var i = -1; var n = 511; var l = -4294967295L; byte b = 200;
            if (unchecked((byte)i) == 255 && unchecked((sbyte)n) == -1 && unchecked((sbyte)b) == -56 && unchecked((ushort)i) == 65535 && unchecked((short)40000) == -25536 && unchecked((uint)i) == 4294967295U
                && unchecked((int)l) == 1 && unchecked((ulong)i) == 18446744073709551615UL && unchecked((byte)(n + 2)) == 1 && unchecked((long)(uint)i) == 4294967295L && unchecked((int)(sbyte)b) + 57 == 1) { return 42; }
            return 0;
            """)),
        ("unchecked does not reach into calls", () => AssertPanicUnsafe("return unchecked(F(2147483647));", "integer overflow", "static int F(int x) => x + 1;")),
        ("unchecked does not reach into lambdas", () => AssertPanicUnsafe("var n = 2147483647; return unchecked(G(() => n + 1));", "integer overflow", "static int G(() -> int f) => f();")),
        ("checked after unchecked", () => AssertPanicUnsafe("var n = 2147483647; var a = unchecked(n + 1); return n + 1;", "integer overflow")),
        ("unchecked remainder by zero", () => AssertPanicUnsafe("var z = 0; return unchecked(1 % z);", "remainder by zero")),

        // Fixed.
        ("fixed array", () => AssertUnsafe("var a = new int[] { 1, 2, 3 }; fixed (int* p = a) { p[0] = 37; Collect(); *(p + 1) = a[0] + p[1]; Collect(); } return a[1] + a[2];")),
        ("fixed array of structs", () => AssertUnsafe("var a = new Point[3]; fixed (Point* p = a) { p[2].X = 40; Collect(); p[2].Y = 2L; } return a[2].Sum;")),
        ("fixed slice", () => AssertUnsafe("var a = new long[] { 1L, 2L, 3L, 4L }; var s = a[1..][1..]; fixed (long* p = s) { Collect(); p[1] = p[0] + 36L; p[-1L] = 3L; } return (int)(a[3] + a[1]);")),
        ("fixed empty slice", () => AssertUnsafe("var s = new Slice<int>(); fixed (int* p = s) { if (p != null) { return 1; } Collect(); } fixed (int* p = new int[0]) { Collect(); return 42; }")),
        ("fixed keeps a temporary alive", () => AssertUnsafe("fixed (int* p = new int[5](7)) { Collect(); return p[0] + p[4] * 5; }")),
        ("fixed twice", () => AssertUnsafe("var a = new int[1](5); fixed (int* p = a) { fixed (int* q = a) { *q = 6; } Collect(); *p = *p * 7; Collect(); return a[0]; }")),
        ("fixed array stays while others move", () => AssertUnsafe("""
            var before = new long[2000](1L);
            Collect();
            var a = new int[4](1);
            fixed (int* p = a)
            {
                var start = (long)p;
                before = new long[1];
                Collect();
                fixed (int* q = a) { if ((long)q != start) { return 1; } }
                *p = 41;
            }
            return a[0] + a[1];
            """)),
        ("pins are released on every exit", PinsAreReleased),
        ("raw pointers are not references", () => AssertUnsafe("""
            var a = new int[8](3);
            Holder h = new Holder(null);
            int* hoisted = null;
            fixed (int* p = a) { h = new Holder(p); hoisted = p; }
            var stale = h.P;
            var saved = (long)stale;
            var list = new int*[100](stale);
            var some = Some((stale, a));
            () -> void change = () => hoisted = hoisted + 1;
            var i = 0;
            while (i < 4) { Collect(); change(); i = i + 1; }
            var wild = (byte*)12345;
            Collect();
            if ((long)stale == saved && (long)h.P == saved && (long)list[99] == saved && (long)hoisted == saved + 16L && (long)wild == 12345L && some is Some((var q, var b)) && (long)q == saved && b[7] == 3) { return 42; }
            return 0;
            """, types: "class Holder { public int* P; public unsafe Holder(int* p) { P = p; } } ")),
        ("stack maps omit raw pointers", () =>
        {
            const string body = "static void G() {{ G(); }} static unsafe {0} F({0} p) {{ G(); G(); return p; }} static int Main() {{ return 0; }}";
            static string Maps(string type) => AvaCompiler.CompileToAssembly(WrapClass(string.Format(null, body, type))).Split("ava_stack_maps:")[1].Split("ava_type_count")[0];
            Assert.Equal(Maps("long"), Maps("int*"));
            Assert.True(Maps("string") != Maps("int*"), "Expected a map that lists a reference.");
        }),

        // Memory and arenas.
        ("memory is zeroed and may be empty", () => AssertUnsafe("var p = (long*)Memory.Allocate(80000); var i = 0; while (i < 10000) { if (p[i] != 0L) { return 1; } i = i + 1; } Memory.Free(p); var q = Memory.Allocate(0); if (q == null) { return 2; } Memory.Free(q); Memory.Free(null); return 42;")),
        ("negative allocation", () => AssertPanicUnsafe("Memory.Allocate(-1); return 0;", "invalid allocation size")),
        ("impossible allocation", () => AssertPanicUnsafe("Memory.Allocate(9223372036854775807L); return 0;", "out of memory")),
        ("arena", () => AssertUnsafe("""
            var arena = new Arena();
            var round = 0;
            while (round < 3)
            {
                Point* last = null;
                var i = 0;
                while (i < 20000)
                {
                    var p = (Point*)arena.Allocate(sizeof(Point));
                    if (p->X != 0 || p->Y != 0L || p == last || (long)p % 16L != 0L) { return 1; }
                    if (last != null && last->X != i - 1) { return 2; }
                    p->X = i; p->Y = -1L;
                    last = p;
                    i = i + 1;
                }
                var large = (byte*)arena.Allocate(10000000);
                large[9999999] = (byte)1;
                if (*(byte*)arena.Allocate(1) != 0 || arena.Allocate(0) == null) { return 3; }
                arena.Reset();
                round = round + 1;
            }
            arena.Dispose();
            arena.Dispose();
            return 42;
            """)),
        ("arena allocation after dispose", () => AssertPanicUnsafe("var arena = new Arena(); arena.Dispose(); arena.Allocate(1); return 0;", "the arena is disposed")),
        ("arena reset after dispose", () => AssertPanicUnsafe("var arena = new Arena(); arena.Dispose(); arena.Reset(); return 0;", "the arena is disposed")),
        ("arena negative allocation", () => AssertPanicUnsafe("new Arena().Allocate(-5); return 0;", "invalid allocation size")),
        ("arena clears what was used before", () => AssertProgram("", "static unsafe int Main() { var a = new Arena(); for (var r = 0; r < 5; r++) { for (var i = 1; i < 60; i++) { var n = i * i * 37 % 9000 + r * 1000; var p = (byte*)a.Allocate(n); if ((long)p % 16L != 0L) { return 1; } for (var j = 0; j < n; j++) { if (p[j] != 0) { return 2; } p[j] = 255; } } a.Reset(); } a.Dispose(); a.Dispose(); return 42; }", 42)),
        ("arena with a size that is too large", () => AssertProgramPanic("", "static unsafe int Main() { new Arena().Allocate(9223372036854775807L); return 0; }", "out of memory")),
        ("used library code is there", () => Assert.Contains("Arena_Allocate:", AvaCompiler.CompileToAssembly("using Ava.Memory; " + Wrap("unsafe { new Arena().Allocate(1); new Arena().Allocate(2); } return 0;")))),
        ("unused library code is left out", () => Assert.Contains("Arena_Allocate:", AvaCompiler.CompileToAssembly(Wrap("return 0;")), negate: true)),

        // What safe code cannot do.
        ("safe dereference diagnostic", () => AssertSafeError("static int F(int* p) => *p;", "Pointers can only be used in unsafe code")),
        ("safe pointer member diagnostic", () => AssertSafeError("static int F(Point* p) => p->X;", "Pointers can only be used in unsafe code")),
        ("safe pointer local diagnostic", () => AssertSafeError("static void F() { int* p = null; }", "Pointers can only be used in unsafe code")),
        ("safe inferred pointer diagnostic", () => AssertSafeError("static unsafe int* G() => null; static void F() { var p = Id(G()); } static T Id<T>(T x) => x;", "Function 'G' can only be used in unsafe code")),
        ("safe hidden pointer diagnostic", () => AssertSafeError("static (int, int*) G() { unsafe { return (1, null); } } static void F() { var p = G(); }", "Pointers can only be used in unsafe code")),
        ("safe pointer assignment diagnostic", () => AssertSafeError("int* p; void F() { p = null; }", "Pointers can only be used in unsafe code")),
        ("safe pointer cast diagnostic", () => AssertSafeError("static void F() { var p = (int*)5; }", "Pointers can only be used in unsafe code")),
        ("safe lambda with a pointer diagnostic", () => AssertSafeError("static void F() { (int*) -> int f = p => 1; }", "Pointers can only be used in unsafe code")),
        ("safe fixed diagnostic", () => AssertSafeError("static void F() { fixed (int* p = new int[1]) { } }", "'fixed' can only be used in unsafe code")),
        ("safe unchecked diagnostic", () => AssertSafeError("static int F(int x) => unchecked(x + 1);", "'unchecked' can only be used in unsafe code")),
        ("safe sizeof diagnostic", () => AssertSafeError("static int F() => sizeof(int);", "'sizeof' can only be used in unsafe code")),
        ("safe call diagnostic", () => AssertSafeError("static unsafe void G() { } static void F() { unsafe { G(); } G(); }", "Function 'G' can only be used in unsafe code")),
        ("safe lambda call diagnostic", () => AssertSafeError("static unsafe void G() { } static void F() { () -> void f = () => G(); }", "Function 'G' can only be used in unsafe code")),
        ("safe allocation diagnostic", () => AssertSafeError("static void F() { Memory.Free(null); }", "Function 'Free' can only be used in unsafe code")),
        ("safe arena diagnostic", () => AssertSafeError("static void F() { var a = new Arena(); }", "This constructor of 'Arena' can only be used in unsafe code")),
        ("safe unsafe property diagnostic", () => AssertSafeError("static unsafe int P { get => 1; set { } } static void F() { P = 1; }", "Property 'P' can only be used in unsafe code")),
        ("field initializer is safe diagnostic", () => AssertProgramError("class A { int x = G(); static unsafe int G() => 1; unsafe A() { } }", "static int Main() { return 0; }", "Function 'G' can only be used in unsafe code")),
        ("implicit unsafe base constructor diagnostic", () => AssertProgramError("class A { public unsafe A() { } } class B : A { }", "static int Main() { return 0; }", "This constructor of 'A' can only be used in unsafe code")),
        ("unsafe override diagnostic", () => AssertProgramError("class A { public virtual void F() { } } class B : A { public override unsafe void F() { } }", "static int Main() { return 0; }", "safe code can call it as 'A.F'")),
        ("unsafe implementation diagnostic", () => AssertProgramError("interface I { void F(); } class B : I { public unsafe void F() { } }", "static int Main() { return 0; }", "safe code can call it as 'I.F'")),
        ("runtime functions are hidden diagnostic", () => AssertUnsafeError("ava_memory_allocate(1L);", "Unknown function 'ava_memory_allocate'")),

        // What unsafe code cannot do.
        ("pointer to a reference diagnostic", () => AssertUnsafeError("string* p = null;", "A pointer cannot point to 'string', because it is a managed reference")),
        ("pointer to a struct with a reference diagnostic", () => AssertProgramError("struct S { public int[] A; } class C { S* p; }", "static int Main() { return 0; }", "A pointer cannot point to 'S', because it contains")),
        ("pointer to a slice diagnostic", () => AssertUnsafeError("Slice<int>* p = null;", "A pointer cannot point to 'Slice<int>'")),
        ("pointer to a type parameter diagnostic", () => AssertProgramError("class C<T> { T* p; }", "static int Main() { return 0; }", "A pointer cannot point to 'T', because it could stand for a managed reference")),
        ("pointer to a generic struct diagnostic", () => AssertProgramError("struct S<T> { public T V; } class C<T> { S<T>* p; }", "static int Main() { return 0; }", "A pointer cannot point to 'S<T>'")),
        ("sizeof a reference diagnostic", () => AssertUnsafeError("var n = sizeof(string);", "'sizeof' cannot measure 'string'")),
        ("void pointer dereference diagnostic", () => AssertUnsafeError("void* p = null; var x = *p;", "does not say what it points to")),
        ("void pointer arithmetic diagnostic", () => AssertUnsafeError("void* p = null; p = p + 1;", "does not say what it points to")),
        ("implicit pointer conversion diagnostic", () => AssertUnsafeError("int* p = null; long* q = p;", "Expected 'long*', found 'int*'")),
        ("pointer from an integer diagnostic", () => AssertUnsafeError("int* p = 0;", "Expected 'int*', found 'int'")),
        ("pointer to a small integer diagnostic", () => AssertUnsafeError("int* p = null; var n = (int)p;", "Cannot cast 'int*' to 'int'")),
        ("pointer sum diagnostic", () => AssertUnsafeError("int* p = null; var n = p + p;", "This operator is not defined for 'int*' and 'int*'")),
        ("pointer difference of types diagnostic", () => AssertUnsafeError("int* p = null; var n = p - (long*)p;", "This operator is not defined for 'int*' and 'long*'")),
        ("dereference of a number diagnostic", () => AssertUnsafeError("var n = *5;", "Only a pointer can be dereferenced")),
        ("pointer pattern diagnostic", () => AssertUnsafeError("int* p = null; var b = p is null;", "Patterns cannot test a pointer")),
        ("nullable pointer diagnostic", () => AssertUnsafeError("int*? p = null;", "'?' applies only to reference types")),
        ("static pointer diagnostic", () => AssertProgramError("class A { static readonly int* P; }", "static int Main() { return 0; }", "threads cannot safely share")),
        ("readonly field through a pointer diagnostic", () => AssertProgramError("struct S { public readonly int V; }", "static unsafe void F(S* p) { p->V = 1; } static int Main() { return 0; }", "is readonly")),
        ("fixed type diagnostic", () => AssertUnsafeError("fixed (byte* p = new int[1]) { }", "needs a pointer of type 'int*', not 'byte*'")),
        ("fixed string diagnostic", () => AssertUnsafeError("fixed (byte* p = \"a\") { }", "'fixed' needs an array or a slice, not 'string'")),
        ("fixed array of references diagnostic", () => AssertUnsafeError("fixed (string* p = new string[0](\"\")) { }", "A pointer cannot point to 'string'")),
        ("fixed null diagnostic", () => AssertUnsafeError("int[]? a = null; fixed (int* p = a) { }", "might be null")),
        ("fixed pointer assignment diagnostic", () => AssertUnsafeError("fixed (int* p = new int[1]) { p = null; }", "belongs to a 'fixed' statement")),
        ("fixed pointer in a lambda diagnostic", () => AssertUnsafeError("fixed (int* p = new int[1]) { () -> int f = () => *p; }", "A lambda cannot use 'p'")),
        ("fixed pointer scope diagnostic", () => AssertUnsafeError("fixed (int* p = new int[1]) { } *p = 1;", "Unknown variable 'p'")),
        ("assignment in fixed before narrowing diagnostic", () => AssertUnsafeError("string? s = \"a\"; if (s != null) { while (true) { string t = s; fixed (int* p = new int[1]) { unsafe { s = null; } } } }", "Expected 'string', found 'string?'")),
        ("unsafe field diagnostic", () => AssertProgramError("class A { unsafe int* p; }", "static int Main() { return 0; }", "A field cannot be 'unsafe'")),
        ("own arena", () => AssertProgram("class Arena { public int F() => 42; }", "static int Main() { return new Arena().F(); }", 42)),
        ("unsafe assignment and return flow", () => AssertProgram("", "static int F(int n) { int r; unsafe { fixed (int* p = new int[1](n)) { r = *p; if (n > 5) { return r; } } } return r + 1; } static int Main() => F(1) + F(40);", 42)),
        ("diverging fixed target", () => AssertProgram("", "static unsafe int F() { fixed (int* p = panic()) { return *p; } } static int Main() { return 42; }", 42)),
        ("using an arena", () => AssertProgram("", "static int Main() { unsafe { using var a = new Arena(); var p = (int*)a.Allocate(8 * sizeof(int)); p[3] = 42; return p[3]; } }", 42)),
        ("using and fixed release in reverse order", () => AssertProgram("class D(int[] l, int n) : IDisposable { int[] l = l; int n = n; public void Dispose() { l[0] = l[0] * 10 + n; } } ", "static int F(int[] l, int how) { var i = 0; while (i < 2) { i = i + 1; using var a = new D(l, 1); unsafe { fixed (int* p = l) { using var b = new D(l, 2); if (how == 0) { break; } if (how == 1) { return p[0]; } if (how == 2) { continue; } } } } return l[0]; } static int Main() { var a = new int[1]; var b = new int[1]; var c = new int[1]; if (F(a, 0) == 21 && F(b, 1) == 0 && b[0] == 21 && F(c, 2) == 2121) { return 42; } return 1; }", 42)),
        ("enums in unmanaged memory", () => AssertProgram("enum Color : byte { Red, Green = 5, Blue } struct P { public Color C; public int X; }", "static int Main() { unsafe { using var a = new Arena(); var p = (P*)a.Allocate(4 * sizeof(P)); p[2].C = Color.Blue; p[2].X = 36; if (p[1].C == Color.Red) { return p[2].X + (int)p[2].C; } return 0; } }", 42)),
        ("an error in an unsafe block does not leave later code unsafe diagnostic", () => AssertProgramError("", "static int Main() { unsafe { int x = true; } var s = sizeof(int); return s; }", "Expected 'int', found 'bool'")),
    ];

    /// <summary>An array that is still pinned stays where it is, although a full collection frees what is before it.</summary>
    private static void PinsAreReleased()
    {
        var exits = new (string Body, string Result)[]
        {
            ("fixed (int* p = a) { at = (long)p; } return Some(at);", "end"),
            ("fixed (int* p = a) { return Some((long)p); }", "return"),
            ("while (true) { fixed (int* p = a) { at = (long)p; break; } } return Some(at);", "break"),
            ("var i = 0; while (i < 3) { i = i + 1; fixed (int* p = a) { at = (long)p; if (i < 3) { continue; } } } return Some(at);", "continue"),
            ("fixed (int* p = a) { seen[0] = (long)p; var x = Fail()?; } return Some(at);", "propagate"),
            ("fixed (int* p = a) { fixed (int* q = a) { while (true) { fixed (int* r = a[1..]) { seen[0] = (long)q; if (*r == 1) { Fail()?; } } } } }", "nested propagate"),
            ("while (true) { fixed (int* p = a) { while (true) { fixed (int* q = a) { at = (long)q; break; } } if (at == (long)p) { break; } } } return Some(at);", "nested break"),
            ("fixed (int* p = a) { () -> int f = () => { return 1; }; if (f() == 1) { return Some((long)p); } } return None;", "return after lambda"),
        };
        foreach (var (body, exit) in exits)
        {
            var (exitCode, error) = BuildAndRun(WrapClass($$"""
                {{Collect}}
                static Option<int> Fail() => None;
                static unsafe Option<long> Exit(int[] a, long[] seen) { var at = 0L; {{body}} }
                static unsafe long Address(int[] a) { fixed (int* p = a) { return (long)p; } }
                static unsafe int Main()
                {
                    var before = new long[2000](1L);
                    Collect();
                    var a = new int[4](1);
                    Collect();
                    var seen = new long[1];
                    var at = Exit(a, seen) switch { Some(var x) => x, None => seen[0] };
                    if (before[1999] != 1L || Address(a) != at) { return 1; }
                    before = new long[1];
                    Collect();
                    if (Address(a) == at) { return 2; }
                    return 41 + a[3];
                }
                """));
            Assert.Equal(42, exitCode, $"Exit by {exit}: expected 42, got {exitCode}. {error}");
        }
    }

    private static void AssertUnsafe(string body, string members = "", string types = "") =>
        AssertProgram(PointType + types, $"{Collect} {members} static unsafe int Main() {{ {body} }}", 42);

    private static void AssertPanicUnsafe(string body, string expectedMessage, string members = "") =>
        AssertProgramPanic("", $"{members} static unsafe int Main() {{ {body} }}", expectedMessage);

    private static void AssertUnsafeError(string body, string expectedMessage) =>
        AssertProgramError(PointType, $"static unsafe void F() {{ {body} }} static int Main() {{ return 0; }}", expectedMessage);

    private static void AssertSafeError(string members, string expectedMessage) =>
        AssertProgramError(PointType, $"{members} static int Main() {{ return 0; }}", expectedMessage);
}
