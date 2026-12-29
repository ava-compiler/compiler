namespace Ava.Compiler.Tests;

/// <summary>The checks that all passes share. Each pass has tests in a file of its own.</summary>
internal static class OptimizerTests
{
    internal static readonly Optimizer.Context NoContext = new(new HashSet<int>(), 0);

    public static (string Name, Action Body)[] All =>
    [
        ("MIR check: valid", () => CheckProblem("", Block(0, [], new MirGoto(1), new MirConstant(0, 1, ScalarType.Int)), Block(1, [0], new MirReturn([0])))),
        ("MIR check: a value that one path does not define", () => CheckProblem("the end of block 3 uses value 1 before it is defined",
            Block(0, [], new MirBranch(0, 1, 2), new MirConstant(0, 1, ScalarType.Bool)),
            Block(1, [0], new MirGoto(3), new MirConstant(1, 1, ScalarType.Int)),
            Block(2, [0], new MirGoto(3)),
            Block(3, [1, 2], new MirReturn([1])))),
        ("MIR check: wrong predecessors", () => CheckProblem("block 1 lists the predecessors  instead of 0",
            Block(0, [], new MirGoto(1)), Block(1, [], new MirReturn([])))),
        ("MIR check: two definitions", () => CheckProblem("value 0 has two definitions",
            Block(0, [], new MirReturn([]), new MirConstant(0, 1, ScalarType.Int), new MirConstant(0, 1, ScalarType.Int)))),
        ("MIR check: a loop that cannot be reached", () => CheckProblem("block 1 cannot be reached",
            Block(0, [], new MirReturn([])), Block(1, [1], new MirGoto(1)))),
        ("jump threading: both ways are known", () => CheckThreading("0>1,2 1>6 2>7 4>. 5>. 6>4 7>5", isSecondKnown: true, new MirReturn([]))),
        ("jump threading: one way is known", () => CheckThreading("0>1,2 1>6 2>3 3>4,5 4>. 5>. 6>4", isSecondKnown: false, new MirReturn([]))),
        ("jump threading: a loop that nothing leads to any more", () => CheckThreading("0>1,2 1>6 2>7 4>. 6>4 7>4", isSecondKnown: true, new MirGoto(5), second: 1)),
        ("jump threading: matching in a loop", () => Program.AssertProgram(
            "sealed class Node(int n, Option<Node> next) { public readonly int N = n; public readonly Option<Node> Next = next; }",
            "static int Sum(Option<Node> first) { var sum = 0; var at = first; while (at is Some(var node)) { sum = sum + node.N; if (node.Next is Some(var next) && next.N > 5) { sum = sum + 1; } at = node.Next; } return sum; } " +
            "static int Main() => Sum(Some(new Node(30, Some(new Node(4, Some(new Node(7, None)))))));", 42)),
        ("jump threading: random code", () => Assert.True(RandomMir.CompareThreaded(1, 1500) > 40, "Too few functions changed.")),
        ("object splitting: random code", () => Assert.True(RandomMir.CompareSplit(1, 1500) > 300, "Too few functions changed.")),
        ("loop inversion: random code", () => Assert.True(RandomMir.CompareInverted(1, 6000) > 50, "Too few functions changed.")),
        ("dead stores: random code", () => Assert.True(RandomMir.CompareWithoutDeadStores(1, 1500) > 100, "Too few functions changed.")),
        ("all passes: random code with objects", () => Assert.True(RandomMir.CompareOptimized(1, 1500, usesObjects: true) > 1500, "Too few runs came to an end.")),
        ("all passes: random code", () => Assert.True(RandomMir.CompareOptimized(1, 1500) > 1500, "Too few runs came to an end.")),
    ];

    /// <summary>A block without phis. Add them with 'with'.</summary>
    internal static MirBasicBlock Block(int id, int[] predecessors, MirTerminator terminator, params MirInstruction[] instructions) =>
        new(id, [], [.. instructions.Select(instruction => new LocatedMirInstruction(instruction, 0))], predecessors, terminator, 0);

    private static void CheckProblem(string expected, params MirBasicBlock[] blocks) => Assert.Equal(expected, MirVerifier.FindProblem(blocks, NoContext) ?? "");

    /// <summary>Block 3 only asks whether block 1 or 2 came before it. Block 1 says yes.</summary>
    private static void CheckThreading(string expected, bool isSecondKnown, MirTerminator end, ulong second = 0)
    {
        MirBasicBlock[] blocks =
        [
            Block(0, [], new MirBranch(0, 1, 2), new MirConstant(1, 1, ScalarType.Bool), new MirConstant(2, second, ScalarType.Bool)),
            Block(1, [0], new MirGoto(3)),
            Block(2, [0], new MirGoto(3)),
            Block(3, [1, 2], new MirBranch(3, 4, 5)) with { Phis = [new MirPhi(3, ScalarType.Bool, new() { [1] = 1, [2] = isSecondKnown ? 2 : 0 })] },
            Block(4, [3], new MirReturn([])),
            Block(5, end is MirGoto ? [3, 5] : [3], end),
        ];
        var context = new Optimizer.Context(new HashSet<int>(), 1);
        var result = JumpThreading.Run(blocks, context);
        Assert.Equal("", MirVerifier.FindProblem(result, context) ?? "");
        Assert.Equal(expected, string.Join(' ', result.OrderBy(block => block.Id).Select(block =>
            $"{block.Id}>{(block.Terminator is MirReturn ? "." : string.Join(',', MirValues.Successors(block.Terminator)))}")));
    }
}
