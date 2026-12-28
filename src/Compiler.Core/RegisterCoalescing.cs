namespace Ava.Compiler;

/// <summary>
/// Finds virtual registers that are copied to each other and never needed at the same time, so that they can have the
/// same location and the copy disappears. Most are the values of loops, which are copied for the next pass.
/// </summary>
internal static class RegisterCoalescing
{
    /// <param name="loopDepths">How many loops each block is in. The copies of inner loops come first.</param>
    /// <returns>For each virtual register the one that stands for its group.</returns>
    public static int[] Run(MachineFunction function, ulong[][] liveOut, IReadOnlyList<int> loopDepths)
    {
        var groups = Enumerable.Range(0, function.RegisterTypes.Count).ToArray();
        var copies = function.Blocks.Index()
            .OrderByDescending(item => loopDepths[item.Index])
            .SelectMany(item => item.Item.Instructions)
            .SelectMany(located => located.Instruction switch
            {
                MachineMove move => [move],
                MachineParallelMove parallel => parallel.Moves,
                _ => Enumerable.Empty<MachineMove>(),
            });
        List<(int Start, int End)>[]? ranges = null;
        foreach (var copy in copies)
        {
            if (copy is not { Destination: VirtualRegister destination, Source: VirtualRegister source } ||
                !HaveSameKind(function.RegisterTypes[destination.Id], function.RegisterTypes[source.Id]))
                continue;
            var (first, second) = (Find(destination.Id), Find(source.Id));
            if (first == second)
                continue;
            ranges ??= FindLiveRanges(function, liveOut);
            if (Combine(ranges[first], ranges[second]) is not { } combined)
                continue;
            groups[second] = first;
            ranges[first] = combined;
        }
        for (var register = 0; register < groups.Length; register++)
            groups[register] = Find(register);
        return groups;

        int Find(int register)
        {
            while (groups[register] != register)
                register = groups[register] = groups[groups[register]];
            return register;
        }
    }

    /// <summary>The collector must find references and nothing else, and a copy of 32 bits changes a register of 64.</summary>
    private static bool HaveSameKind(ScalarType left, ScalarType right) => left.IsFloat() == right.IsFloat() &&
        left.Is64Bit() == right.Is64Bit() && (left == ScalarType.Reference) == (right == ScalarType.Reference);

    /// <summary>
    /// Finds exactly where each register holds something that is still needed. The positions are those of
    /// <see cref="RegisterAllocator"/>. A result that nothing needs still takes the place where it is written.
    /// </summary>
    private static List<(int Start, int End)>[] FindLiveRanges(MachineFunction function, ulong[][] liveOut)
    {
        var ranges = Enumerable.Range(0, function.RegisterTypes.Count).Select(_ => new List<(int Start, int End)>()).ToArray();
        var blockStart = 0;
        for (var index = 0; index < function.Blocks.Count; index++)
        {
            var instructions = function.Blocks[index].Instructions;
            var position = blockStart + 2 * instructions.Count;
            var next = position + 2;
            var ends = Liveness.SetBits(liveOut[index]).ToDictionary(register => register, _ => position + 1);
            for (var place = instructions.Count - 1; place >= 0; place--)
            {
                position -= 2;
                foreach (var definition in instructions[place].Instruction.Definitions.OfType<VirtualRegister>())
                    ranges[definition.Id].Add((position + 1, ends.Remove(definition.Id, out var end) ? end : position + 1));
                foreach (var use in instructions[place].Instruction.Uses.OfType<VirtualRegister>())
                    ends.TryAdd(use.Id, position);
            }
            foreach (var (register, end) in ends)
                ranges[register].Add((blockStart, end));
            blockStart = next;
        }
        foreach (var list in ranges)
            list.Sort();
        return ranges;
    }

    /// <summary>Returns the ranges of both together, or null if some overlap.</summary>
    private static List<(int Start, int End)>? Combine(List<(int Start, int End)> left, List<(int Start, int End)> right)
    {
        var result = new List<(int Start, int End)>(left.Count + right.Count);
        var (first, second) = (0, 0);
        while (first < left.Count || second < right.Count)
        {
            var range = second == right.Count || (first < left.Count && left[first].Start < right[second].Start) ? left[first++] : right[second++];
            if (result.Count != 0 && range.Start <= result[^1].End)
                return null;
            if (result.Count != 0 && range.Start == result[^1].End + 1)
                result[^1] = (result[^1].Start, range.End);
            else
                result.Add(range);
        }
        return result;
    }
}
