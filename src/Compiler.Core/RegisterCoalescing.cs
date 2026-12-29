namespace Ava.Compiler;

/// <summary>
/// Finds virtual registers that are copied to each other and never needed at the same time, so that they can have the
/// same location and the copy disappears. Most are the values of loops, which are copied for the next pass.
/// </summary>
internal static class RegisterCoalescing
{
    /// <param name="ranges">Where each virtual register is live.</param>
    /// <param name="weights">The copies that run most often come first.</param>
    /// <returns>The group of each virtual register.</returns>
    public static RegisterGroup[] Run(MachineFunction function, LiveRanges[] ranges, BlockWeights weights)
    {
        var groups = Enumerable.Range(0, function.RegisterTypes.Count).ToArray();
        var copies = function.Blocks.Index()
            .OrderByDescending(item => weights[item.Index])
            .SelectMany(item => item.Item.Instructions)
            .SelectMany(located => located.Instruction switch
            {
                MachineMove move => [move],
                MachineParallelMove parallel => parallel.Moves,
                _ => Enumerable.Empty<MachineMove>(),
            });
        foreach (var copy in copies)
        {
            if (copy is not { Destination: VirtualRegister destination, Source: VirtualRegister source } ||
                !HaveSameKind(function.RegisterTypes[destination.Id], function.RegisterTypes[source.Id]))
                continue;
            var (first, second) = (Find(destination.Id), Find(source.Id));
            if (first == second)
                continue;
            if (ranges[first].Combine(ranges[second]) is not { } combined)
                continue;
            groups[second] = first;
            ranges[first] = combined;
        }
        var result = new RegisterGroup[groups.Length];
        for (var register = 0; register < groups.Length; register++)
        {
            var first = Find(register);
            result[register] = result[first] ??= new RegisterGroup(first, ranges[first]);
        }
        return result;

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
}
