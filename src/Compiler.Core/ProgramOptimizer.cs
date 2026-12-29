namespace Ava.Compiler;

/// <summary>Improves the functions of a program with what is known about the others, before <see cref="AsyncLowering"/>.</summary>
internal sealed class ProgramOptimizer
{
    /// <summary>The size up to which a function's code replaces every call of it.</summary>
    private const int SmallSize = 20;

    /// <summary>The size up to which the code of a function that is called at a single place goes there.</summary>
    private const int SingleUseSize = 200;

    /// <summary>A function that has become this large gets no more code of others.</summary>
    private const int LargestSize = 2000;

    /// <summary>Code that was put in place of a call can contain calls that only now can be replaced.</summary>
    private const int Rounds = 4;

    private readonly IReadOnlyList<MirFunction> source;
    private readonly ProgramFacts facts;
    private readonly InlinedLocations locations;
    private readonly Dictionary<string, MirFunction> functions;
    private readonly HashSet<string> roots;

    // The size of each function that is finished, or null if its code cannot be used elsewhere.
    private readonly Dictionary<string, int?> sizes = [];
    private readonly HashSet<string> started = [];
    private readonly Dictionary<string, int> callCounts;

    private ProgramOptimizer(IReadOnlyList<MirFunction> source, ProgramFacts facts, IEnumerable<string> roots, InlinedLocations locations)
    {
        this.source = source;
        this.facts = facts;
        this.locations = locations;
        functions = source.ToDictionary(function => function.Symbol);
        callCounts = source.SelectMany(FindUses).CountBy(symbol => symbol).ToDictionary();

        // Functions that nobody calls were not removed before either. C code that is linked to the program may use them.
        this.roots =
        [
            .. roots,
            .. facts.Dispatch.Values.SelectMany(row => row.Values).Select(target => target.Symbol),
            .. functions.Keys.Where(symbol => !callCounts.ContainsKey(symbol)),
        ];
    }

    /// <param name="roots">The functions that are called from outside.</param>
    /// <returns>The functions that are still used.</returns>
    public static IReadOnlyList<MirFunction> Optimize(
        IReadOnlyList<MirFunction> functions, ProgramFacts facts, IEnumerable<string> roots, InlinedLocations locations) =>
        new ProgramOptimizer(functions, facts, roots, locations).Run();

    private MirFunction[] Run()
    {
        foreach (var function in OrderByCalls())
            Finish(function);
        var used = FindUsed();
        return [.. source.Where(function => used.Contains(function.Symbol)).Select(function => functions[function.Symbol])];
    }

    private void Finish(MirFunction function)
    {
        if (!started.Add(function.Symbol))
            return;
        var improved = Improve(function);
        functions[function.Symbol] = improved;
        sizes.Add(function.Symbol, Inliner.CanInline(improved) ? SizeOf(improved) : null);
    }

    private MirFunction Improve(MirFunction function)
    {
        for (var round = 0; round < Rounds; round++)
        {
            Phases.Ended?.Invoke("choice of functions");
            var direct = Devirtualization.Run(function, facts);
            Phases.Ended?.Invoke(nameof(Devirtualization));
            var size = SizeOf(direct);
            var changed = Inliner.Run(direct, call => Choose(call, ref size), locations);
            Phases.Ended?.Invoke(nameof(Inliner));
            if (ReferenceEquals(changed, function))
                break;
            function = Optimizer.Optimize(changed);
        }

        // Without calls there is no recursion.
        var entry = function.Blocks[0];
        if (Inliner.StartsWithSafepoint(entry) && !function.Blocks.SelectMany(block => block.Instructions).Any(located => MirValues.MayRecurse(located.Instruction)))
            function = function with { Blocks = [entry with { Instructions = [.. entry.Instructions.Skip(1)] }, .. function.Blocks.Skip(1)] };
        return function;
    }

    private MirFunction? Choose(MirCall call, ref int callerSize)
    {
        if (call.Symbol is null || !functions.TryGetValue(call.Symbol, out var called))
            return null;

        // The order does not consider calls that were not direct before.
        Finish(called);

        // Functions that call each other are not all finished, so this also ends for them.
        if (!sizes.TryGetValue(call.Symbol, out var known) || known is not int size)
            return null;
        var isSingleUse = callCounts.GetValueOrDefault(call.Symbol) == 1 && !roots.Contains(call.Symbol);
        if (size > (isSingleUse ? SingleUseSize : SmallSize) || callerSize + size > LargestSize)
            return null;
        callerSize += size;
        return functions[call.Symbol];
    }

    /// <summary>About how many instructions the processor gets.</summary>
    private static int SizeOf(MirFunction function) => function.Blocks.Sum(block =>
        (block.Terminator is MirBranch ? 1 : 0) + block.Instructions.Sum(located => located.Instruction switch
        {
            MirConstant or MirSafepoint => 0,
            MirCall call => 3 + call.Arguments.Count,
            MirOverlay overlay => overlay.Stores.Count + overlay.Loads.Count,
            _ => 1,
        }));

    /// <summary>The functions, each after those that it calls, as far as they do not call each other.</summary>
    private List<MirFunction> OrderByCalls()
    {
        var ordered = new List<MirFunction>();
        var visited = new HashSet<string>();
        var path = new Stack<(MirFunction Function, Queue<string> Uses)>();
        foreach (var start in source)
        {
            Enter(start.Symbol);
            while (path.TryPeek(out var top))
            {
                if (top.Uses.TryDequeue(out var used))
                    Enter(used);
                else
                    ordered.Add(path.Pop().Function);
            }
        }
        return ordered;

        void Enter(string symbol)
        {
            if (functions.TryGetValue(symbol, out var function) && visited.Add(symbol))
                path.Push((function, new Queue<string>(FindUses(function))));
        }
    }

    private HashSet<string> FindUsed()
    {
        var used = new HashSet<string>();
        var pending = new Stack<string>(roots);
        while (pending.TryPop(out var symbol))
        {
            if (!functions.TryGetValue(symbol, out var function) || !used.Add(symbol))
                continue;
            foreach (var next in FindUses(function))
                pending.Push(next);
        }
        return used;
    }

    /// <summary>The symbols that the function calls or takes the address of, once for each time.</summary>
    private static IEnumerable<string> FindUses(MirFunction function) => function.Blocks
        .SelectMany(block => block.Instructions)
        .Select(located => located.Instruction switch
        {
            MirCall call => call.Symbol,
            MirSymbolAddress address => address.Symbol,
            _ => null,
        })
        .OfType<string>();
}
