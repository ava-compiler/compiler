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
        ("all passes: random code", () => Assert.True(RandomMir.CompareOptimized(1, 1500) > 1500, "Too few runs came to an end.")),
    ];

    /// <summary>A block without phis. Add them with 'with'.</summary>
    internal static MirBasicBlock Block(int id, int[] predecessors, MirTerminator terminator, params MirInstruction[] instructions) =>
        new(id, [], [.. instructions.Select(instruction => new LocatedMirInstruction(instruction, 0))], predecessors, terminator, 0);

    private static void CheckProblem(string expected, params MirBasicBlock[] blocks) => Assert.Equal(expected, MirVerifier.FindProblem(blocks, NoContext) ?? "");
}
