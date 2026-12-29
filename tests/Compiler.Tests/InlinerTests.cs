using System.Text.RegularExpressions;
using static Ava.Compiler.Tests.OptimizerTests;
using static Ava.Compiler.Tests.Program;

namespace Ava.Compiler.Tests;

internal static class InlinerTests
{
    private static readonly ProgramFacts NoFacts = new(
        new Dictionary<string, IReadOnlyDictionary<int, DispatchTarget>>(), new Dictionary<string, IReadOnlyList<DictionarySlot>>(), new Dictionary<string, IReadOnlySet<int>>(), new HashSet<string>());

    public static (string Name, Action Body)[] All =>
    [
        ("inlining: two calls in a block whose value a phi uses", () =>
        {
            // Block 0 is divided, so the phi in block 2 has to name its last part.
            var caller = Function("Main", 1,
                Block(0, [], new MirBranch(0, 1, 2), Call(1, "F", 0), Call(2, "F", 1)),
                Block(1, [0], new MirGoto(2)),
                Block(2, [0, 1], new MirReturn([3])) with { Phis = [new MirPhi(3, ScalarType.Int, new() { [0] = 2, [1] = 1 })] });
            var called = Function("F", 1,
                Block(0, [], new MirBranch(0, 1, 2)),
                Block(1, [0], new MirReturn([1]), new MirUnary(1, MirUnaryOperator.Negate, 0, ScalarType.Int)),
                Block(2, [0], new MirReturn([0])));
            var result = Run(caller, called);
            Assert.Equal(0, Calls(result).Count());
            Assert.Equal(2, result.Blocks.SelectMany(block => block.Instructions).Count(located => located.Instruction is MirUnary));
        }),
        ("inlining: the safepoint for recursion goes", () =>
        {
            var called = Function("F", 0, Block(0, [], new MirReturn([0]), new MirSafepoint(), Call(0, "G")));
            var result = Run(Function("Main", 0, Block(0, [], new MirReturn([0]), new MirSafepoint(), Call(0, "F"))), called);
            Assert.Equal(1, result.Blocks.SelectMany(block => block.Instructions).Count(located => located.Instruction is MirSafepoint));
            Assert.Equal("G", Calls(result).Single().Symbol!);
        }),
        ("inlining: not before a panic", () =>
        {
            var caller = Function("Main", 0, Block(0, [], new MirUnreachable(), Call(0, "F"), new MirPanic()));
            Assert.True(ReferenceEquals(caller, Inliner.Run(caller, _ => One("F"), new InlinedLocations())), "The caller changed.");
        }),
        ("inlining: what cannot be", () =>
        {
            Assert.True(Inliner.CanInline(One("F")), "simple");
            Assert.True(!Inliner.CanInline(One("F") with { IsKept = true }), "kept");
            Assert.True(!Inliner.CanInline(One("F") with { IsCallback = true }), "callback");
            Assert.True(!Inliner.CanInline(One("F") with { Pauses = new HashSet<int> { 0 } }), "async");
            Assert.True(!Inliner.CanInline(Function("F", 0, Block(0, [], new MirUnreachable(), new MirPanic()))), "never returns");
            Assert.True(!Inliner.CanInline(Function("F", 0, Block(0, [], new MirReturn([0]), Call(0, "F")))), "recursion");
            Assert.True(!Inliner.CanInline(Function("F", 0, Block(0, [], new MirReturn([0]), Call(0, "getpid") with { Foreign = ForeignCall.Ordinary }))), "C function");
        }),
        ("inlining: chain of locations", () =>
        {
            // H is in G, which is in F, which is in Main. The locations are 1 to 4 in that order.
            var locations = new InlinedLocations();
            MirFunction Put(MirFunction caller, MirFunction called) => Inliner.Run(caller, _ => called, locations);
            MirFunction Caller(string name, string called, int offset) => At(Function(name, 0, Block(0, [], new MirReturn([0]), Call(0, called))), offset);
            var inner = Put(Caller("G", "H", 2), At(One("H"), 1));
            var result = Put(Caller("Main", "F", 4), Put(Caller("F", "G", 3), inner));
            var place = result.Blocks.SelectMany(block => block.Instructions).Single(located => located.Instruction is MirConstant).SourceOffset;
            var chain = new List<string> { $"{locations.OffsetOf(place)}" };
            while (locations.CallOf(place) is var (call, function))
            {
                chain.Add($"{function} {locations.OffsetOf(call)}");
                place = call;
            }
            Assert.Equal("1, H 2, G 3, F 4", string.Join(", ", chain));
        }),
        ("inlining: functions that are not used any more go", () =>
        {
            var functions = ProgramOptimizer.Optimize(
                [Function("Main", 0, Block(0, [], new MirReturn([0]), Call(0, "F"))) with { IsKept = true }, One("F"), One("Unused")], NoFacts, ["Main"], new InlinedLocations());
            Assert.Equal("Main Unused", string.Join(' ', functions.Select(function => function.Symbol)));
        }),
        ("inlining: functions that call each other", () => AssertProgram("",
            "static bool IsEven(int n) { if (n == 0) { return true; } return IsOdd(n - 1); } static bool IsOdd(int n) { if (n == 0) { return false; } return IsEven(n - 1); } static int Main() { if (IsEven(10) && IsOdd(7) && !IsEven(3)) { return 42; } return 1; }", 42)),
        ("inlining: arguments are calculated once and in order", () => AssertProgram("class Counter { public int N = 0; public int Next() { N = N * 10 + 1; return N; } }",
            "static int Two(int a, int b) => a * 2 + b - a; static int Unused(int a) => 31; static int Main() { var c = new Counter(); return Two(c.Next(), c.Next()) + Unused(c.Next()) - 1 + (c.N - 111); }", 42)),
        ("inlining: generic code with a dictionary", () => AssertProgram(
            "class Box<T>(T value) { public T Value = value; public T[] Many() => new T[2](Value); } interface I { } class A(int x) : I { public int X = x; } class C : I { }",
            "static T First<T>(T x) { var b = new Box<T>(x); return b.Many()[1]; } static bool Is<T>(I o) => o is T; static int Main() { if (!Is<A>(new A(1)) || Is<A>(new C()) || !Is<C>(new C())) { return 1; } return First(new A(40)).X + First(\"ab\").Length; }", 42)),
        ("inlining: structs and several results", () => AssertProgram("struct V(int x, long y) { public int X = x; public long Y = y; public V Plus(V o) => new V(X + o.X, Y + o.Y); }",
            "static (int, long) Split(V v) { if (v.X > 5) { return (v.X, v.Y); } return (0, 0L); } static int Main() { var v = new V(1, 2L); for (var i = 0; i < 4; i++) { v = v.Plus(v); } var (a, b) = Split(v); return a + (int)b - 6; }", 42)),
        ("inlining: a panic in a called function", () => AssertPanic(
            "static int At(int[] a, int i) => a[i]; static int Main() { return At(new int[3], 3); }", "index out of range", includeClass: false)),
        ("inlining: calls in an async function", () => AssertProgram("class A(int x) { public int X = x; public A Next() => new A(X + 1); }",
            "static async Task<int> Main() { var a = new A(0); for (var i = 0; i < 21; i++) { a = a.Next(); await Task.Delay(0); a = a.Next(); } return a.X; }", 42)),
        ("inlining: benchmarks and Main stay", () =>
        {
            var assembly = AvaCompiler.CompileToAssembly(WrapClass("[Bench] static int F() => 1; static int G() => 2; static int Main() => F() + G();"));
            Assert.Equal("F Main main_entry", string.Join(' ', Regex.Matches(assembly, @"^Ava_Program_(\w+):", RegexOptions.Multiline).Select(match => match.Groups[1].Value).Where(name => !name.StartsWith("new", StringComparison.Ordinal)).Order(StringComparer.Ordinal)));
        }),
    ];

    private static MirFunction Function(string symbol, int parameterCount, params MirBasicBlock[] blocks) =>
        new(symbol, [.. Enumerable.Repeat(AvaType.Int, parameterCount)], null, AvaType.Int, blocks, 0);

    private static MirFunction One(string symbol) => Function(symbol, 0, Block(0, [], new MirReturn([0]), new MirConstant(0, 1, ScalarType.Int)));

    private static MirCall Call(int destination, string symbol, params int[] arguments) =>
        new([destination], symbol, [.. arguments.Select(argument => new MirArgument(AvaType.Int, [argument]))], AvaType.Int);

    private static MirFunction At(MirFunction function, int offset) => function with
    {
        Blocks = [.. function.Blocks.Select(block => block with
        {
            Instructions = [.. block.Instructions.Select(located => located with { SourceOffset = offset })],
            TerminatorOffset = offset,
        })],
    };

    private static MirFunction Run(MirFunction caller, MirFunction called)
    {
        var result = Inliner.Run(caller, call => call.Symbol == called.Symbol ? called : null, new InlinedLocations());
        Assert.Equal("", MirVerifier.FindProblem(result.Blocks, new Optimizer.Context(result.Pauses, result.ParameterCount)) ?? "");
        return result;
    }

    private static IEnumerable<MirCall> Calls(MirFunction function) =>
        function.Blocks.SelectMany(block => block.Instructions).Select(located => located.Instruction).OfType<MirCall>();
}
