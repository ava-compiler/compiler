namespace Ava.Compiler;

/// <param name="Locations">A <see cref="FixedRegister"/> or <see cref="SpillSlot"/> for each virtual register.</param>
public sealed record RegisterAllocation(
    IReadOnlyList<MachineOperand> Locations,
    IReadOnlyList<PhysicalRegister> SavedRegisters,
    int SpillSlotCount);

/// <summary>
/// Gives each group of <see cref="RegisterCoalescing"/> one register or one spill slot for its whole life. Groups can share
/// a register if they are never needed at the same time, and those that are used most for their length choose first.
/// r11, xmm14, and xmm15 are left to the emitter.
/// </summary>
public static class RegisterAllocator
{
    // The registers with the shortest instructions come first.
    public static readonly IReadOnlyList<PhysicalRegister> AllRegisters =
    [
        PhysicalRegister.Rax,
        PhysicalRegister.Rcx,
        PhysicalRegister.Rdx,
        PhysicalRegister.Rsi,
        PhysicalRegister.Rdi,
        PhysicalRegister.R8,
        PhysicalRegister.R9,
        PhysicalRegister.R10,
        PhysicalRegister.Rbx,
        PhysicalRegister.R12,
        PhysicalRegister.R13,
        PhysicalRegister.R14,
        PhysicalRegister.R15,
        PhysicalRegister.Xmm0,
        PhysicalRegister.Xmm1,
        PhysicalRegister.Xmm2,
        PhysicalRegister.Xmm3,
        PhysicalRegister.Xmm4,
        PhysicalRegister.Xmm5,
        PhysicalRegister.Xmm6,
        PhysicalRegister.Xmm7,
        PhysicalRegister.Xmm8,
        PhysicalRegister.Xmm9,
        PhysicalRegister.Xmm10,
        PhysicalRegister.Xmm11,
        PhysicalRegister.Xmm12,
        PhysicalRegister.Xmm13,
    ];

    /// <summary>What a function does to save a register that belongs to its caller: a store and a load.</summary>
    private const double SaveCost = 2;

    private sealed class Group(int register, LiveRanges ranges)
    {
        public int Register { get; } = register;
        public LiveRanges Ranges { get; } = ranges;

        /// <summary>How often something reads or writes it.</summary>
        public double Weight { get; set; }

        /// <summary>What it is copied from or to, and how often.</summary>
        public List<(MachineOperand Other, double Weight)> Copies { get; } = [];

        public PhysicalRegister? Assigned { get; set; }
    }

    public static RegisterAllocation Allocate(MachineFunction function, IReadOnlyList<PhysicalRegister> registers)
    {
        var weights = FindWeights(function);
        var ranges = LiveRanges.Find(function, Liveness.ComputeLiveOut(function));
        var groupOf = RegisterCoalescing.Run(function, ranges, weights);
        var groups = new Group[ranges.Length];
        foreach (var register in groupOf.Distinct())
            groups[register] = new Group(register, ranges[register]);
        for (var register = 0; register < ranges.Length; register++)
            groups[register] = groups[groupOf[register]];
        CountAccesses(function, groups, weights);

        var length = LiveRanges.LengthOf(function);
        var occupied = registers.ToDictionary(register => register, _ => new PositionSet(length));
        foreach (var (register, range) in FixedRegisters.FindRanges(function))
        {
            if (occupied.TryGetValue(register, out var positions))
                positions.Add(range);
        }

        // The collector cannot find what C code saves, so its caller must save everything that C may.
        var saved = function.CallsForeign ? AllRegisters.Where(IsCalleeSaved).ToHashSet() : [];
        var order = groups.Distinct().Where(group => !group.Ranges.IsEmpty).OrderByDescending(group => group.Weight / group.Ranges.Length).ToArray();
        foreach (var group in order)
            Assign(group, group.Weight > SaveCost);

        // Others may have made a register worth saving.
        foreach (var group in order.Where(group => group.Assigned is null && saved.Count != 0))
            Assign(group, maySave: false);

        var spillSlotCount = 0;
        var locations = new MachineOperand[groups.Length];
        foreach (var group in order)
            locations[group.Register] = group.Assigned is { } register ? new FixedRegister(register) : new SpillSlot(spillSlotCount++);
        for (var register = 0; register < locations.Length; register++)
            locations[register] = locations[groupOf[register]] ?? new SpillSlot(0);
        var allocation = new RegisterAllocation(locations, saved.Order().ToArray(), spillSlotCount);
        AllocationVerifier.Check(function, allocation);
        return allocation;

        void Assign(Group group, bool maySave)
        {
            var isFloat = function.RegisterTypes[group.Register].IsFloat();
            PhysicalRegister? best = null;
            var bestGain = 0.0;
            foreach (var register in registers)
            {
                if (IsFloat(register) != isFloat || !maySave && IsCalleeSaved(register) && !saved.Contains(register))
                    continue;
                var gain = CopiesWith(group, register) - (IsCalleeSaved(register) && !saved.Contains(register) ? SaveCost : 0);
                if ((best is null || gain > bestGain) && !occupied[register].Overlaps(group.Ranges))
                    (best, bestGain) = (register, gain);
            }
            if (best is not { } assigned)
                return;
            group.Assigned = assigned;
            occupied[assigned].Add(group.Ranges);
            if (IsCalleeSaved(assigned))
                saved.Add(assigned);
        }

        double CopiesWith(Group group, PhysicalRegister register) => group.Copies
            .Where(copy => (copy.Other is VirtualRegister other ? groups[other.Id].Assigned : (copy.Other as FixedRegister)?.Register) == register)
            .Sum(copy => copy.Weight);
    }

    private static void CountAccesses(MachineFunction function, Group[] groups, double[] weights)
    {
        foreach (var (index, block) in function.Blocks.Index())
        {
            foreach (var (instruction, _) in block.Instructions)
            {
                foreach (var register in instruction.Uses.Concat(instruction.Definitions).OfType<VirtualRegister>())
                    groups[register.Id].Weight += weights[index];
                if (instruction is MachineMove single)
                    AddCopy(single, weights[index]);
                foreach (var move in (instruction as MachineParallelMove)?.Moves ?? [])
                    AddCopy(move, weights[index]);
            }
        }

        void AddCopy(MachineMove move, double weight)
        {
            if (move.Destination is VirtualRegister destination && move.Source is not Immediate)
                groups[destination.Id].Copies.Add((move.Source, weight));
            if (move.Source is VirtualRegister source)
                groups[source.Id].Copies.Add((move.Destination, weight));
        }
    }

    /// <summary>
    /// Estimates how often each block runs: ten times as often for each loop around it, which is a jump back in emission
    /// order, and never if it leads to a panic.
    /// </summary>
    private static double[] FindWeights(MachineFunction function)
    {
        var blocks = function.Blocks;
        var indices = Enumerable.Range(0, blocks.Count).ToDictionary(index => blocks[index].Id);
        var ends = new int[blocks.Count];
        for (var source = 0; source < blocks.Count; source++)
        {
            foreach (var successor in blocks[source].Terminator!.Successors.Where(successor => indices[successor] <= source))
                ends[indices[successor]] = source + 1;
        }
        var weights = new double[blocks.Count];
        for (var index = 0; index < blocks.Count; index++)
        {
            var depth = 0;
            for (var start = 0; start <= index; start++)
                depth += ends[start] > index ? 1 : 0;
            weights[index] = blocks[index].Terminator is MachinePanic ? 0 : Math.Pow(10, Math.Min(depth, 6));
        }
        return weights;
    }

    internal static bool IsCalleeSaved(PhysicalRegister register) =>
        register is PhysicalRegister.Rbx or >= PhysicalRegister.R12 and <= PhysicalRegister.R15;

    public static bool IsFloat(PhysicalRegister register) => register >= PhysicalRegister.Xmm0;
}
