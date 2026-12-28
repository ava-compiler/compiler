using System.Diagnostics;

namespace Ava.Compiler;

/// <summary>Finds mistakes of the passes in debug builds, before they become programs that do the wrong thing.</summary>
internal static class MirVerifier
{
    /// <param name="step">What produced the blocks.</param>
    [Conditional("DEBUG")]
    public static void Check(IReadOnlyList<MirBasicBlock> blocks, Optimizer.Context context, string step)
    {
        if (FindProblem(blocks, context) is { } problem)
            throw new InvalidOperationException($"Wrong MIR after {step}: {problem}");
    }

    /// <summary>Requires matching edges, one definition for each value, and that it comes before all uses on every path.</summary>
    internal static string? FindProblem(IReadOnlyList<MirBasicBlock> blocks, Optimizer.Context context)
    {
        var byId = new Dictionary<int, MirBasicBlock>();
        foreach (var block in blocks)
        {
            if (!byId.TryAdd(block.Id, block))
                return $"block {block.Id} exists twice";
        }
        var predecessors = blocks.ToDictionary(block => block.Id, _ => new HashSet<int>());
        foreach (var block in blocks)
        {
            foreach (var successor in MirValues.Successors(block.Terminator))
            {
                if (!predecessors.TryGetValue(successor, out var sources))
                    return $"block {block.Id} goes to block {successor}, which does not exist";
                sources.Add(block.Id);
            }
        }

        // Where each value is defined. Phis come before all instructions, and parameters before the first block.
        var definitions = new Dictionary<int, (int Block, int Index)>();
        for (var value = 0; value < context.ParameterCount; value++)
            definitions.Add(value, (blocks[0].Id, -2));
        foreach (var block in blocks)
        {
            if (!predecessors[block.Id].SetEquals(block.Predecessors))
                return $"block {block.Id} lists the predecessors {string.Join(' ', block.Predecessors)} instead of {string.Join(' ', predecessors[block.Id])}";
            if (context.Pauses.Contains(block.Id) && (block.Predecessors.Count != 1 || block.Terminator is not MirGoto))
                return $"block {block.Id}, a pause, changed its shape";
            if (context.Pauses.Contains(block.Id) && (byId[block.Predecessors[0]].Terminator is not MirBranch branch || branch.TrueTarget != block.Id || branch.FalseTarget == block.Id))
                return $"block {block.Id}, a pause, is not reached by the true side of a branch";
            foreach (var phi in block.Phis)
            {
                if (!predecessors[block.Id].SetEquals(phi.Sources.Keys))
                    return $"phi {phi.Destination} has sources for {string.Join(' ', phi.Sources.Keys)}, but block {block.Id} comes after {string.Join(' ', predecessors[block.Id])}";
                if (!definitions.TryAdd(phi.Destination, (block.Id, -1)))
                    return $"value {phi.Destination} has two definitions";
            }
            foreach (var (index, (instruction, _)) in block.Instructions.Index())
            {
                foreach (var (value, _) in MirValues.Definitions(instruction))
                {
                    if (!definitions.TryAdd(value, (block.Id, index)))
                        return $"value {value} has two definitions";
                }
            }
        }

        var dominators = new Dominators(blocks);
        foreach (var block in blocks)
        {
            if (!dominators.IsReachable(block.Id))
                return $"block {block.Id} cannot be reached";
            foreach (var phi in block.Phis)
            {
                foreach (var (source, value) in phi.Sources)
                {
                    if (!IsDefined(value, source, int.MaxValue))
                        return $"phi {phi.Destination} uses value {value}, which block {source} does not have";
                }
            }
            foreach (var (index, (instruction, _)) in block.Instructions.Index())
            {
                foreach (var value in MirValues.Uses(instruction).Where(value => !IsDefined(value, block.Id, index)))
                    return $"{instruction} in block {block.Id} uses value {value} before it is defined";
            }
            foreach (var value in MirValues.Uses(block.Terminator).Where(value => !IsDefined(value, block.Id, int.MaxValue)))
                return $"the end of block {block.Id} uses value {value} before it is defined";
        }
        return null;

        bool IsDefined(int value, int block, int index) => definitions.TryGetValue(value, out var definition) &&
            (definition.Block == block ? definition.Index < index : dominators.Dominates(definition.Block, block));
    }
}
