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
    public sealed record Context(IReadOnlySet<int> Pauses, int ParameterCount)
    {
        /// <summary>The parameters that are arrays, and not null.</summary>
        public IReadOnlyList<int> Arrays { get; init; } = [];
    }

    /// <summary>Takes the blocks that can be reached, the first of which is the entry, and returns such blocks.</summary>
    private delegate IReadOnlyList<MirBasicBlock> Pass(IReadOnlyList<MirBasicBlock> blocks, Context context);

    // These show each other what they can do, so they run again after an object is gone.
    private static readonly Pass[] FirstPasses =
    [
        ConstantFolding.Run,
        JumpThreading.Run,
        CopyPropagation.Run,
    ];

    private static readonly Pass[] Passes =
    [
        CommonSubexpressions.Run,
        DeadStores.Run,
        RangeChecks.Run,
        LoopInvariants.Run,
        ShortLoops.Run,
        LoopInversion.Run,
        DeadCode.Run,
    ];

    public static MirFunction Optimize(MirFunction function)
    {
        var context = new Context(function.Pauses, function.ParameterCount) { Arrays = [.. FindArrays(function.ParameterTypes)] };
        return function with { Blocks = Optimize(function.Blocks, context) };
    }

    /// <summary>Finds mistakes in code that is to stay as it is.</summary>
    public static MirFunction Check(MirFunction function)
    {
        MirVerifier.Check(function.Blocks, new Context(function.Pauses, function.ParameterCount), "building");
        return function;
    }

    private static IEnumerable<int> FindArrays(IReadOnlyList<AvaType> parameters)
    {
        var value = 0;
        foreach (var type in parameters)
        {
            if (type is ArrayType)
                yield return value;
            value += type.Leaves.Count;
        }
    }

    internal static IReadOnlyList<MirBasicBlock> Optimize(IReadOnlyList<MirBasicBlock> blocks, Context context)
    {
        MirVerifier.Check(blocks, context, "building");
        IReadOnlyList<MirBasicBlock> before;
        do
        {
            foreach (var pass in FirstPasses)
                Apply(pass);
            before = blocks;
            Apply(ObjectSplitting.Run);
        }
        while (!ReferenceEquals(blocks, before));
        foreach (var pass in Passes)
            Apply(pass);
        return blocks;

        void Apply(Pass pass)
        {
            blocks = pass(blocks, context);
            Phases.Ended?.Invoke(pass.Method.DeclaringType!.Name);
            MirVerifier.Check(blocks, context, pass.Method.DeclaringType!.Name);
        }
    }
}
