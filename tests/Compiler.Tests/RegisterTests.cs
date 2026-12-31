using System.Text.RegularExpressions;

namespace Ava.Compiler.Tests;

/// <summary>Tests which registers values are in. Programs also run with few registers.</summary>
internal static class RegisterTests
{
    private const string Unchecked = "static int Cut(long n, int depth) { if (depth > 0) { return Cut(n, depth - 1); } unsafe { return unchecked((int)n); } } ";

    public static readonly (string Name, Action Body)[] All =
    [
        ("registers: a loop over an array copies and widens nothing", () =>
        {
            var code = CodeOf("static long F(int[] a) { var sum = 0L; for (var i = 0; i < a.Length; i++) { sum += a[i]; } return sum; } static int Main() => (int)(F(new int[] { 40, 2 }) + F(new int[0]));");
            var loop = LoopOf(code);
            Assert.Equal(1, Regex.Count(loop, @"\bmovsxd r\w+, DWORD PTR \[r\w+ \+ r\w+\*4 \+ 16\]"));
            Assert.Equal(1, Regex.Count(loop, @"\bmov"));
            Assert.Equal(0, Regex.Count(loop, @"\bjmp\b"));
        }),
        ("registers: a comparison that is not true and a constant index", () =>
        {
            const string Members = "static int F(int[] a, bool isOff) { var sum = 0; for (var i = 0; i < 9; i++) { if (!(a[i] < 5) && !isOff) { sum = sum + a[2]; } } return sum; } static int Main() => F(new int[9](i => i + 1), false) * 2 + F(new int[9], true) + 12;";
            var loop = LoopOf(CodeOf(Members));
            Assert.Equal(0, Regex.Count(loop, @"\b(set|xor)"));
            Program.AssertProgram("", Members, 42);
        }),
        ("registers: blocks that lead to a panic come last", () =>
        {
            var code = CodeOf("static int F(int[] a) { var sum = 0; while (sum < 100) { if (a[0] < 0) { panic(); } sum = sum + a[0]; } return sum; } static int Main() => F(new int[] { 42 }) - 84;");
            Assert.True(code.IndexOf("call ava_panic\n", StringComparison.Ordinal) > code.LastIndexOf("ret", StringComparison.Ordinal), code);
        }),
        ("registers: a sum that is live across a call is in a register during a loop", () =>
        {
            const string Members = "static double G(double x, int n) { if (n > 0) { return G(x, n - 1); } return x; } " +
                "static double F(double[] a) { var sum = 0.0; for (var i = 0; i < 3; i++) { for (var j = 0; j < a.Length; j++) { sum += a[j]; } sum = sum + G(1.0, i); } return sum; } " +
                "static int Main() => (int)F(new double[] { 6.0, 7.0 });";
            var code = AvaCompiler.CompileToAssembly(Program.WrapClass(Members));
            var addition = Regex.Match(code, @"addsd (\w+), QWORD PTR \[r\w+ \+ r\w+\*8 \+ 16\]");
            Assert.True(addition.Success && addition.Groups[1].Value != "xmm15", code); // The emitter uses it for values in memory.
            Program.AssertProgram("", Members, 42);
        }),
        ("registers: a function that only calls the runtime in rare cases has no frame", () =>
        {
            const string Members = "static int Main() { var i = 0; while (i < 42) { i++; } return i; }";
            var code = CodeOf(Members);
            code = code[code.IndexOf("Ava_Program_Main:", StringComparison.Ordinal)..];
            Assert.True(code.IndexOf("push rbp", StringComparison.Ordinal) > code.IndexOf("ret", StringComparison.Ordinal), code);
            Program.AssertProgram("", Members, 42);
        }),
        ("registers: the address of a result is loaded once", () =>
        {
            const string Types = "struct Triple(long a, long b, long c) { public long A = a; public long B = b; public long C = c; } ";
            const string Members =
                "static Triple Make(int depth) { if (depth == 0) { return new Triple(5000000000L, 2L, 3L); } var a = Make(depth - 1); var b = Make(depth - 1); " +
                "return new Triple(a.A - b.A + 20L, a.B + b.B, a.C + b.C); } " +
                "static int Main() { var t = Make(2); return (int)(t.A + t.B + t.C) + 2; }";
            var code = AvaCompiler.CompileToAssembly(Types + Program.WrapClass(Members));
            Assert.True(Regex.IsMatch(code, @"mov QWORD PTR \[rax\], \w+\s+mov QWORD PTR \[rax \+ 8\], \w+\s+mov QWORD PTR \[rax \+ 16\], \w+"), code);
            Program.AssertProgram(Types, Members, 42);
        }),
        ("registers: the check of an allocation", () =>
        {
            VirtualRegister[] registers = [new(0), new(1)];
            var block = new MachineBlock(0) { Terminator = new MachineReturn() };
            foreach (var register in registers)
                block.Instructions.Add(new(new MachineMove(register, new Immediate(1), Is64Bit: false), 0));
            block.Instructions.Add(new(new MachineCompare(registers[0], registers[1], Is64Bit: false), 0));
            var function = new MachineFunction("F", [block], [ScalarType.Int, ScalarType.Int], 0, 0, 0);
            Assert.True(AllocationVerifier.FindProblem(Allocate(PhysicalRegister.Rcx)) is null, "Different registers are fine.");
            Assert.True(AllocationVerifier.FindProblem(Allocate(PhysicalRegister.Rax)) is not null, "Both are in the same register.");

            RegisterAllocation Allocate(PhysicalRegister second) =>
                new(function, [new FixedRegister(PhysicalRegister.Rax), new FixedRegister(second)], new Dictionary<int, Dictionary<int, LoopLocation>>(), [], 0);
        }),
        Runs("references that are in a register and a slot, or only in one of them",
            "static int G(int n) { if (n > 0) { return G(n - 1); } return 1; } " +
            "static int F(Node a, Node b, Node c, Node d, Node e, Node f, Node g) { var sum = 0; var last = a; for (var i = 0; i < 4; i++) { sum = sum + G(i); " +
            "for (var j = 0; j < 5; j++) { last = new Node(j, last); sum = sum + a.N + b.N + c.N + d.N + e.N + f.N + g.N; g = f; f = last; } sum = sum + G(1) + g.N + last.N; } return sum + a.N + b.N + c.N + d.N + e.N; } " +
            "static int Main() => F(new Node(1, null), new Node(2, null), new Node(3, null), new Node(4, null), new Node(5, null), new Node(6, null), new Node(7, null)) % 200;",
            39, "sealed class Node(int n, Node? next) { public readonly int N = n; public readonly Node? Next = next; }"),
        Runs("values that take each other's place", "static int Main() { var a = 1; var b = 2; var c = 3; for (var i = 0; i < 100; i++) { (a, b, c) = (b, c, a); } return a * 10 + b * 7 + c; }", 20 + 21 + 1),
        Runs("the last value and the one before", "static int F(int n) { var a = 0; var b = 1; while (n > 0) { var next = a + b; a = b; b = next; n--; } return a * 2 - b; } static int Main() => F(9) + 42 - 13;", 34 * 2 - 55 + 42 - 13),
        Runs("a value that is used after the next one is known", "static int Main() { var sum = 0; var i = 0; while (i < 6) { var next = i + 1; sum = sum + i * next; i = next; } return sum - 28; }", 70 - 28),
        Runs("references and allocations", "static int Main() { var a = new Node(1, null); var b = new Node(2, null); for (var i = 0; i < 20; i++) { var c = new Node(a.N, b); a = b; b = c; } var n = 0; Node? at = b; while (at != null) { n = n + 1; at = at.Next; } return a.N * 10 + b.N + n + 9; }", 42, "sealed class Node(int n, Node? next) { public int N = n; public Node? Next = next; } "),

        // The upper half of the long is not part of the index.
        Runs("an index that was a long", Unchecked + "static int F(int[] a, long n) { var i = Cut(n, 1); if (i >= 0 && i < a.Length) { return a[i]; } return 0; } static int Main() => F(new int[] { 1, 2, 42 }, 4294967298L) + F(new int[] { 1 }, -4294967295L);", 42),
        Runs("a struct of two ints", "static int G(P p, int[] a, int depth) { if (depth > 0) { return G(p, a, depth - 1); } if (p.I >= 0 && p.I < a.Length) { return a[p.I]; } return 0; } static int Main() { var p = new P(); p.I = 2; p.J = -1; return G(p, new int[] { 1, 2, 42 }, 1); }", 42, "struct P { public int I; public int J; } "),
        Runs("small numbers from memory", "static long F(sbyte[] a, byte[] b, short[] c, uint[] d, int[] e) { var sum = 0L; for (var i = 0; i < a.Length; i++) { sum += (long)a[i] + (long)b[i] + (long)c[i] + (long)d[i] + (long)e[i]; } return sum; } static int Main() => (int)(F(new sbyte[] { -128 }, new byte[] { 255 }, new short[] { -32768 }, new uint[] { 4294967295u }, new int[] { -2147483647 }) - 4294967295L + 2147483647L + 32641L + 42L);", 42),
        Runs("an index from an array", "static int F(byte[] a, int[] b, int[] c) { var sum = 0; for (var i = 0; i < a.Length; i++) { sum = sum + c[a[i]] + c[b[i]]; } return sum; } static int Main() => F(new byte[] { 0, 1 }, new int[] { 1, 2 }, new int[] { 2, 10, 20 });", 42),
        ("registers: a negative index from an array", () => Program.AssertPanic("static int F(int[] b, int[] c) => c[b[0]]; static int Main() => F(new int[] { -1 }, new int[] { 2, 10 });", "index out of range", includeClass: false)),
    ];

    private static (string, Action) Runs(string name, string members, int expected, string types = "") =>
        ($"registers: {name}", () => Program.AssertProgram(types, members, expected));

    /// <summary>From the jump into the first loop to the one that repeats it.</summary>
    private static string LoopOf(string code)
    {
        var start = code.IndexOf("jmp", StringComparison.Ordinal) + 3;
        return code[start..code.IndexOf(" jl ", start, StringComparison.Ordinal)];
    }

    private static string CodeOf(string members)
    {
        var assembly = AvaCompiler.CompileToAssembly(Program.WrapClass(members));
        return Regex.Match(assembly, @"^Ava_Program_\w+:.*?ava_safepoint_requested.*?\.size", RegexOptions.Multiline | RegexOptions.Singleline).Value;
    }
}
