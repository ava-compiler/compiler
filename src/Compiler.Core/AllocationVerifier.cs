using System.Collections.Immutable;
using System.Diagnostics;

namespace Ava.Compiler;

/// <summary>
/// Follows what is in each register and spill slot, and finds operands that would read something else. Only debug builds
/// of the compiler check this.
/// </summary>
internal static class AllocationVerifier
{
    /// <summary>The virtual registers whose value is in each place, however the code is reached.</summary>
    private sealed class State(Dictionary<MachineOperand, ImmutableHashSet<int>> contents)
    {
        public Dictionary<MachineOperand, ImmutableHashSet<int>> Contents { get; } = contents;

        public bool Has(int register, MachineOperand location) => Contents.TryGetValue(location, out var registers) && registers.Contains(register);

        /// <summary>Keeps what is also in the other state, and returns whether that is less than before.</summary>
        public bool Restrict(State other)
        {
            var isLess = false;
            foreach (var (location, registers) in Contents.ToArray())
            {
                var common = other.Contents.TryGetValue(location, out var others) ? registers.Intersect(others) : [];
                isLess |= common.Count != registers.Count;
                Set(location, common);
            }
            return isLess;
        }

        /// <summary>Places without a known value are left out, so that there is less to copy and compare.</summary>
        public void Set(MachineOperand location, ImmutableHashSet<int> registers)
        {
            if (registers.IsEmpty)
                Contents.Remove(location);
            else
                Contents[location] = registers;
        }
    }

    [Conditional("DEBUG")]
    public static void Check(RegisterAllocation allocation)
    {
        if (FindProblem(allocation) is { } problem)
            throw new InvalidOperationException($"Wrong registers in {allocation.Function.Symbol}: {problem}.");
    }

    public static string? FindProblem(RegisterAllocation allocation)
    {
        var function = allocation.Function;
        var blocks = function.Blocks;
        var indices = Enumerable.Range(0, blocks.Count).ToDictionary(index => blocks[index].Id);
        var before = new State?[blocks.Count];
        before[0] = new State([]);

        // Where each virtual register has been in any state. Large functions have too many places to search them all.
        var places = new Dictionary<int, HashSet<MachineOperand>>();

        // The order of the blocks, in which most come after those that lead to them, needs the fewest visits.
        var pending = new SortedSet<int> { 0 };
        while (pending.Count != 0)
        {
            var index = pending.Min;
            pending.Remove(index);
            var state = new State(new(before[index]!.Contents));
            foreach (var (instruction, _) in blocks[index].Instructions)
                Execute(instruction, state, blocks[index].Id);
            foreach (var successor in blocks[index].Terminator!.Successors.Select(successor => indices[successor]))
            {
                if (before[successor] is not { } known)
                    before[successor] = new State(new(state.Contents));
                else if (!known.Restrict(state))
                    continue;
                pending.Add(successor);
            }
        }

        var references = Liveness.FindSafepointReferences(function);
        foreach (var (block, state) in blocks.Zip(before).Where(pair => pair.Second is not null))
        {
            foreach (var (instruction, _) in block.Instructions)
            {
                foreach (var use in instruction.Uses.OfType<VirtualRegister>())
                {
                    var location = allocation.Locate(use, block.Id);
                    if (!state!.Has(use.Id, location))
                        return $"{instruction} in block {block.Id} reads {use}, which is not in {location}";
                    if (FixedRegisters.ChangesEarly(instruction) && FixedRegisters.ChangedBy(instruction).Any(register => location == new FixedRegister(register)))
                        return $"{instruction} in block {block.Id} changes {use} before it reads it";
                }
                Execute(instruction, state!, block.Id);
                foreach (var reference in instruction is ISafepoint ? references[instruction] : [])
                {
                    foreach (var location in allocation.FindReferences(reference, block.Id).Where(location => !state!.Has(reference, location)))
                        return $"register {reference} is not in {location} during {instruction} in block {block.Id}";
                }
            }
        }
        return null;

        void Execute(MachineInstruction instruction, State state, int blockId)
        {
            foreach (var register in FixedRegisters.ChangedBy(instruction))
                state.Contents.Remove(new FixedRegister(register));
            var moves = instruction switch
            {
                MachineMove move => [move],
                MachineParallelMove parallel => parallel.Moves,
                _ => [],
            };
            var results = instruction.Definitions.Select(definition => (Definition: definition, Location: allocation.Locate(definition, blockId),
                Copied: moves.FirstOrDefault(move => move.Destination == definition) is { } move
                    ? state.Contents.GetValueOrDefault(allocation.Locate(move.Source, blockId)) : null)).ToArray();
            foreach (var (_, location, _) in results)
                state.Contents.Remove(location);
            foreach (var (definition, location, copied) in results)
            {
                // A new value makes the ones before useless wherever they are.
                if (definition is VirtualRegister { Id: var register })
                {
                    foreach (var other in places.GetValueOrDefault(register) ?? [])
                    {
                        if (state.Contents.TryGetValue(other, out var registers))
                            state.Set(other, registers.Remove(register));
                    }
                    Put((copied ?? []).Add(register), location);
                }
                else if (copied is not null)
                {
                    Put(copied, location);
                }
            }

            void Put(ImmutableHashSet<int> registers, MachineOperand location)
            {
                state.Set(location, registers);
                foreach (var register in registers)
                {
                    if (!places.TryGetValue(register, out var known))
                        places.Add(register, known = []);
                    known.Add(location);
                }
            }
        }
    }
}
