using static Ava.Compiler.Tests.OptimizerTests;

namespace Ava.Compiler.Tests;

/// <summary>Tests which loops keep the safepoint that stops them for the collector.</summary>
internal static class ShortLoopsTests
{
    private const MirBinaryOperator Add = MirBinaryOperator.Add;
    private const MirBinaryOperator Subtract = MirBinaryOperator.Subtract;

    public static readonly (string Name, Action Body)[] All =
    [
        Short("up to a constant", 0, MirBinaryOperator.Less, 40, Add, 1),
        Short("up to and with a constant", 0, MirBinaryOperator.LessEqual, 40, Add, 3),
        Short("down to a constant", 40, MirBinaryOperator.Greater, 0, Subtract, 1),
        Short("down to and with a constant", 40, MirBinaryOperator.GreaterEqual, 0, Add, -1),
        Short("until a test holds", 0, MirBinaryOperator.GreaterEqual, 40, Add, 1, isInverted: true),
        Short("no passes", 50, MirBinaryOperator.Less, 40, Add, 1),
        Short("large steps", 0, MirBinaryOperator.Less, 1_000_000_000, Add, 1_000_000),
        Long("many passes", 0, MirBinaryOperator.Less, 1_000_000, Add, 1),
        Long("a wrong direction", 0, MirBinaryOperator.Less, 40, Subtract, 1),
        Long("no step", 0, MirBinaryOperator.Less, 40, Add, 0),
        Long("until it is equal", 0, MirBinaryOperator.NotEqual, 40, Add, 1),
        Long("a number that wraps around", 0, MirBinaryOperator.LessEqual, int.MaxValue, Add, 1_000_000_000),
        Long("a number that wraps around below", 10, MirBinaryOperator.GreaterEqual, int.MinValue, Subtract, 1_000_000_000),

        // As an int, the limit is -1.
        Short("signs matter", 5, MirBinaryOperator.Less, uint.MaxValue, Add, 1),
        Long("no signs matter", 5, MirBinaryOperator.Less, uint.MaxValue, Add, 1, ScalarType.UInt),

        ("short loops: a call", () => AssertKept(1, Loop(new MirCall([], "F", [], AvaType.Unit)))),
        ("short loops: an allocation", () => AssertKept(1, Loop(new MirAllocateArray(9, 0, 0)))),
        ("short loops: another safepoint", () => AssertKept(2, Loop(new MirSafepoint()))),
        ("short loops: a pause", () => AssertKept(1, Loop(), pause: 2)),
        ("short loops: a limit that is not constant", () => AssertKept(1, [.. Loop().Select(block => block.Id != 1 ? block
            : block with { Instructions = [.. block.Instructions.Select(located => located.Instruction is MirBinary test ? located with { Instruction = test with { Right = 0 } } : located)] })])),

        // The inner loops alone are short, but not always what is around them.
        Counts("two short loops", 0, "for (var i = 0; i < 10; i++) { for (var j = 0; j < 10; j++) { sum = sum + i * j; } }"),
        Counts("a long loop around a short one", 1, "for (var i = 0; i < n; i++) { for (var j = 0; j < 10; j++) { sum = sum + i * j; } }"),
        Counts("a short loop around a long one", 2, "for (var i = 0; i < 10; i++) { for (var j = 0; j < n; j++) { sum = sum + i * j; } }"),
        Counts("too much together", 1, "for (var i = 0; i < 1000; i++) { for (var j = 0; j < 100; j++) { sum = sum + i % 7 * j; } }"),
        Counts("a loop that continues and breaks", 0, "for (var i = 0; i < 10; i++) { if (i == n) { continue; } if (i > n + 5) { break; } sum = sum + i; }"),
        Counts("a number that the body changes", 1, "for (var i = 0; i < 10; i++) { if (sum == n) { i = 0; } sum = sum + 1; }"),
        ("short loops: results", () => Program.AssertProgram(
            "", "static int F(int n) { var sum = 0; for (var i = 0; i < 10; i++) { for (var j = 9; j >= 0; j = j - 2) { if (j == n) { continue; } sum = sum + i - j; } } return sum; } static int Main() => F(3) + 82;", 42)),
    ];

    private static (string, Action) Short(string name, long start, MirBinaryOperator test, long limit, MirBinaryOperator change, long step, ScalarType type = ScalarType.Int, bool isInverted = false) =>
        ($"short loops: {name}", () => AssertKept(0, Loop(start, test, limit, change, step, type, isInverted)));

    private static (string, Action) Long(string name, long start, MirBinaryOperator test, long limit, MirBinaryOperator change, long step, ScalarType type = ScalarType.Int) =>
        ($"short loops: {name}", () => AssertKept(1, Loop(start, test, limit, change, step, type, isInverted: false)));

    private static MirBasicBlock[] Loop(params MirInstruction[] body) => Loop(0, MirBinaryOperator.Less, 40, Add, 1, ScalarType.Int, isInverted: false, body);

    /// <summary>A loop that counts. Value 0 is an int and 1 is a bool.</summary>
    private static MirBasicBlock[] Loop(
        long start, MirBinaryOperator test, long limit, MirBinaryOperator change, long step, ScalarType type, bool isInverted, params MirInstruction[] body) =>
    [
        Block(0, [], new MirGoto(1), Constant(2, start), Constant(3, limit), Constant(4, step)),
        Block(1, [0, 3], isInverted ? new MirBranch(6, 4, 2) : new MirBranch(6, 2, 4), new MirSafepoint(), new MirBinary(6, test, 5, 3, type)) with
        {
            Phis = [new MirPhi(5, type, new() { [0] = 2, [3] = 7 })],
        },
        Block(2, [1], new MirGoto(3), body),
        Block(3, [2], new MirGoto(1), new MirBinary(7, change, 5, 4, type, IsUnchecked: true)),
        Block(4, [1], new MirReturn([])),
    ];

    private static MirConstant Constant(int destination, long value) => new(destination, unchecked((ulong)value), ScalarType.Int);

    private static void AssertKept(int expected, MirBasicBlock[] blocks, int? pause = null)
    {
        // A pause is reached by a branch.
        if (pause is int id)
            blocks[1] = blocks[1] with { Terminator = new MirBranch(6, id, 4) };
        var context = new Optimizer.Context(pause is int block ? new HashSet<int> { block } : [], 2);
        Assert.Equal("", MirVerifier.FindProblem(blocks, context) ?? "");
        var result = ShortLoops.Run(blocks, context);
        Assert.Equal("", MirVerifier.FindProblem(result, context) ?? "");
        Assert.Equal(expected, result.SelectMany(item => item.Instructions).Count(located => located.Instruction is MirSafepoint));
    }

    private static (string, Action) Counts(string name, int expected, string loops) => ($"short loops: {name}", () =>
    {
        var code = AvaCompiler.CompileToAssembly($"class Program {{ static int F(int n) {{ if (n > 50) {{ return F(n - 1); }} var sum = 0; {loops} return sum; }} static int Main() => F(60); }}");
        var function = code[code.IndexOf("\nAva_Program_F:", StringComparison.Ordinal)..].Split(".size")[0];

        // A function that calls itself also has one at its start.
        Assert.Equal(expected + 1, function.Split("cmp DWORD PTR ava_safepoint_requested").Length - 1);
    });
}
