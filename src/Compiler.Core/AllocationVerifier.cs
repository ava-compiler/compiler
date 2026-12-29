using System.Diagnostics;

namespace Ava.Compiler;

/// <summary>
/// Follows what is in each register and spill slot, and finds operands that would read something else. Only debug builds
/// of the compiler check this.
/// </summary>
internal static class AllocationVerifier
{
    [Conditional("DEBUG")]
    public static void Check(MachineFunction function, RegisterAllocation allocation)
    {
        if (FindProblem(function, allocation) is { } problem)
            throw new InvalidOperationException($"Wrong registers in {function.Symbol}: {problem}.");
    }

    public static string? FindProblem(MachineFunction function, RegisterAllocation allocation)
    {
        var blocks = function.Blocks;
        var indices = Enumerable.Range(0, blocks.Count).ToDictionary(index => blocks[index].Id);
        var locations = allocation.Locations;
        var sharing = Enumerable.Range(0, locations.Count).GroupBy(register => locations[register]).ToDictionary(group => group.Key, group => group.ToArray());

        // For each block, which virtual registers are in their location however the block is reached.
        var valid = new HashSet<int>?[blocks.Count];
        valid[0] = [];
        var pending = new Stack<int>([0]);
        while (pending.TryPop(out var index))
        {
            HashSet<int> state = [.. valid[index]!];
            foreach (var (instruction, _) in blocks[index].Instructions)
                Execute(instruction, state);
            foreach (var successor in blocks[index].Terminator!.Successors.Select(successor => indices[successor]))
            {
                if (valid[successor] is not { } known)
                    valid[successor] = [.. state];
                else if (known.RemoveWhere(register => !state.Contains(register)) == 0)
                    continue;
                pending.Push(successor);
            }
        }

        var references = Liveness.FindSafepointReferences(function);
        for (var index = 0; index < blocks.Count; index++)
        {
            if (valid[index] is not { } state)
                continue;
            foreach (var (instruction, _) in blocks[index].Instructions)
            {
                foreach (var use in instruction.Uses.OfType<VirtualRegister>())
                {
                    if (!state.Contains(use.Id))
                        return $"{instruction} in block {blocks[index].Id} reads {use}, which is not in {locations[use.Id]}";
                    if (FixedRegisters.ChangesEarly(instruction) && FixedRegisters.ChangedBy(instruction).Any(register => locations[use.Id] == new FixedRegister(register)))
                        return $"{instruction} in block {blocks[index].Id} changes {use} before it reads it";
                }
                Execute(instruction, state);
                if (instruction is ISafepoint && references[instruction].Except(instruction.Definitions.OfType<VirtualRegister>().Select(definition => definition.Id))
                    .Where(register => !state.Contains(register)).Select(register => (int?)register).FirstOrDefault() is int lost)
                    return $"register {lost} does not survive {instruction} in block {blocks[index].Id}";
            }
        }
        return null;

        void Execute(MachineInstruction instruction, HashSet<int> state)
        {
            foreach (var register in FixedRegisters.ChangedBy(instruction))
                Overwrite(new FixedRegister(register), state);
            var moves = instruction switch
            {
                MachineMove move => [move],
                MachineParallelMove parallel => parallel.Moves,
                _ => [],
            };
            foreach (var definition in instruction.Definitions)
            {
                // A copy to the same place leaves what is there.
                var location = definition is VirtualRegister { Id: var register } ? locations[register] : definition;
                if (!moves.Any(move => move.Destination == definition && move.Source is VirtualRegister { Id: var source } && locations[source] == location))
                    Overwrite(location, state);
            }
            state.UnionWith(instruction.Definitions.OfType<VirtualRegister>().Select(definition => definition.Id));
        }

        void Overwrite(MachineOperand location, HashSet<int> state)
        {
            if (sharing.TryGetValue(location, out var registers))
                state.ExceptWith(registers);
        }
    }
}
