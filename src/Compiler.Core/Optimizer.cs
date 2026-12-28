namespace Ava.Compiler;

/// <summary>
/// Improves the code of one function before <see cref="AsyncLowering"/>, while every value still has a single
/// definition. No pass may change what a program does, which includes its panics and their order.
/// </summary>
internal static class Optimizer
{
    /// <param name="Pauses">
    /// Blocks where an async function pauses. They may be removed if they cannot be reached. Otherwise each keeps
    /// its number, its single predecessor, and its jump to where the function goes on.
    /// </param>
    /// <param name="ParameterCount">The parameters are the values below this. They have no instruction that defines them.</param>
    public sealed record Context(IReadOnlySet<int> Pauses, int ParameterCount);

    /// <summary>Takes the blocks that can be reached, the first of which is the entry, and returns such blocks.</summary>
    private delegate IReadOnlyList<MirBasicBlock> Pass(IReadOnlyList<MirBasicBlock> blocks, Context context);

    private static readonly Pass[] Passes =
    [
        ConstantFolding.Run,
        JumpThreading.Run,
        CopyPropagation.Run,
        CommonSubexpressions.Run,
        RangeChecks.Run,
        LoopInvariants.Run,
        DeadCode.Run,
    ];

    public static MirFunction Optimize(MirFunction function)
    {
        return function with { Blocks = Optimize(function.Blocks, new Context(function.Pauses, function.ParameterCount)) };
    }

    internal static IReadOnlyList<MirBasicBlock> Optimize(IReadOnlyList<MirBasicBlock> blocks, Context context)
    {
        MirVerifier.Check(blocks, context, "building");
        foreach (var pass in Passes)
        {
            blocks = pass(blocks, context);
            MirVerifier.Check(blocks, context, pass.Method.DeclaringType!.Name);
        }
        return blocks;
    }
}
