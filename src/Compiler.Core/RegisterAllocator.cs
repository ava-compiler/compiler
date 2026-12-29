namespace Ava.Compiler;

/// <param name="Function">The function with the moves between places that values change on their way.</param>
/// <param name="Locations">A <see cref="FixedRegister"/> or <see cref="SpillSlot"/> for each virtual register.</param>
/// <param name="Exceptions">Where a block, given by its ID, finds the virtual registers that are not there.</param>
public sealed record RegisterAllocation(
    MachineFunction Function,
    IReadOnlyList<MachineOperand> Locations,
    IReadOnlyDictionary<int, Dictionary<int, LoopLocation>> Exceptions,
    IReadOnlyList<PhysicalRegister> SavedRegisters,
    int SpillSlotCount)
{
    public MachineOperand Locate(MachineOperand operand, int blockId) => operand is not VirtualRegister { Id: var register } ? operand
        : Exceptions.TryGetValue(blockId, out var exceptions) && exceptions.TryGetValue(register, out var exception) ? exception.Register
        : Locations[register];

    /// <summary>All places where the collector must update a reference.</summary>
    public IEnumerable<MachineOperand> FindReferences(int register, int blockId) =>
        Exceptions.TryGetValue(blockId, out var exceptions) && exceptions.TryGetValue(register, out var exception)
            ? exception.IsAlsoInSlot ? [exception.Register, Locations[register]] : [exception.Register]
            : [Locations[register]];
}

/// <summary>The register that a spilled value has during a loop.</summary>
/// <param name="IsAlsoInSlot">Whether nothing changes the value in the loop, so that the spill slot has it too.</param>
public sealed record LoopLocation(FixedRegister Register, bool IsAlsoInSlot);

/// <summary>
/// Gives each group of <see cref="RegisterCoalescing"/> one register or one spill slot for its whole life. Groups can share
/// a register if they are never needed at the same time, and those that are used most for their length choose first. What
/// stays in a slot still gets a register for loops that use it, if one is free there.
/// r11, xmm14, and xmm15 are left to the emitter.
/// </summary>
public sealed class RegisterAllocator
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
    internal const double SaveCost = 2;

    private readonly MachineFunction function;
    private readonly IReadOnlyList<PhysicalRegister> registers;
    private readonly BlockWeights weights;
    private readonly RegisterGroup[] groups;
    private readonly Dictionary<PhysicalRegister, PositionSet> occupied;
    private readonly HashSet<PhysicalRegister> saved = [];

    private RegisterAllocator(MachineFunction function, IReadOnlyList<PhysicalRegister> registers)
    {
        this.function = function;
        this.registers = registers;
        weights = new BlockWeights(function);
        groups = RegisterCoalescing.Run(function, LiveRanges.Find(function, Liveness.ComputeLiveOut(function)), weights);
        CountAccesses();

        var length = LiveRanges.LengthOf(function);
        occupied = registers.ToDictionary(register => register, _ => new PositionSet(length));
        foreach (var (register, range) in FixedRegisters.FindRanges(function))
        {
            if (occupied.TryGetValue(register, out var positions))
                positions.Add(range);
        }

        // The collector cannot find what C code saves, so its caller must save everything that C may.
        if (function.CallsForeign)
            saved.UnionWith(AllRegisters.Where(IsCalleeSaved));
    }

    public static RegisterAllocation Allocate(MachineFunction function, IReadOnlyList<PhysicalRegister> registers)
    {
        var allocation = new RegisterAllocator(function, registers).Allocate();
        AllocationVerifier.Check(allocation);
        return allocation;
    }

    private RegisterAllocation Allocate()
    {
        var order = groups.Distinct().Where(group => !group.Ranges.IsEmpty).OrderByDescending(group => group.Weight / group.Ranges.Length).ToArray();
        foreach (var group in order)
            Assign(group, group.Weight > SaveCost);

        // Others may have made a register worth saving.
        foreach (var group in order.Where(group => group.Assigned is null && saved.Count != 0))
            Assign(group, maySave: false);

        var spillSlotCount = 0;
        foreach (var group in order.Where(group => group.Assigned is null))
            group.Slot = new SpillSlot(spillSlotCount++);
        var splitting = new LoopSplitting(function, groups, weights, FindFree);
        splitting.Run([.. order.Where(group => group.Slot is not null)]);
        MachineOperand[] locations = [.. groups.Select(group => group.Assigned is { } register ? new FixedRegister(register) : (MachineOperand?)group.Slot ?? new SpillSlot(0))];
        return new RegisterAllocation(splitting.Function, locations, splitting.Exceptions, [.. saved.Order()], spillSlotCount);
    }

    private void Assign(RegisterGroup group, bool maySave) =>
        group.Assigned = FindFree(group, group.Ranges, maySave);

    /// <summary>Takes the best register that is free in the ranges, or returns null.</summary>
    private PhysicalRegister? FindFree(RegisterGroup group, LiveRanges ranges, bool maySave)
    {
        var isFloat = function.RegisterTypes[group.Register].IsFloat();
        PhysicalRegister? best = null;
        var bestGain = 0.0;
        foreach (var register in registers)
        {
            var mustSave = IsCalleeSaved(register) && !saved.Contains(register);
            if (IsFloat(register) != isFloat || mustSave && !maySave)
                continue;
            var gain = CountCopies(group, register) - (mustSave ? SaveCost : 0);
            if ((best is null || gain > bestGain) && !occupied[register].Overlaps(ranges))
                (best, bestGain) = (register, gain);
        }
        if (best is { } found)
        {
            occupied[found].Add(ranges);
            if (IsCalleeSaved(found))
                saved.Add(found);
        }
        return best;
    }

    /// <summary>How many copies disappear if the group has the register.</summary>
    private double CountCopies(RegisterGroup group, PhysicalRegister register)
    {
        var count = 0.0;
        foreach (var (other, weight) in group.Copies)
        {
            var location = other is VirtualRegister { Id: var id } ? groups[id].Assigned : (other as FixedRegister)?.Register;
            count += location == register ? weight : 0;
        }
        return count;
    }

    private void CountAccesses()
    {
        foreach (var (index, block) in function.Blocks.Index())
        {
            var weight = weights[index];
            foreach (var (instruction, _) in block.Instructions)
            {
                foreach (var use in instruction.Uses.OfType<VirtualRegister>())
                    groups[use.Id].AddAccess(index, weight, isDefinition: false);
                foreach (var definition in instruction.Definitions.OfType<VirtualRegister>())
                    groups[definition.Id].AddAccess(index, weight, isDefinition: true);
                if (instruction is MachineMove single)
                    AddCopy(single, weight);
                foreach (var move in (instruction as MachineParallelMove)?.Moves ?? [])
                    AddCopy(move, weight);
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

    internal static bool IsCalleeSaved(PhysicalRegister register) =>
        register is PhysicalRegister.Rbx or >= PhysicalRegister.R12 and <= PhysicalRegister.R15;

    public static bool IsFloat(PhysicalRegister register) => register >= PhysicalRegister.Xmm0;
}

/// <summary>Virtual registers that are never needed at the same time and share a place.</summary>
/// <param name="register">The one that stands for the group.</param>
internal sealed class RegisterGroup(int register, LiveRanges ranges)
{
    public int Register { get; } = register;
    public LiveRanges Ranges { get; } = ranges;

    /// <summary>How often something reads or writes it.</summary>
    public double Weight { get; private set; }

    /// <summary>The same for each block that does, in order.</summary>
    public List<(int Block, double Weight, bool IsChanged)> Accesses { get; } = [];

    /// <summary>What it is copied from or to, and how often.</summary>
    public List<(MachineOperand Other, double Weight)> Copies { get; } = [];

    public PhysicalRegister? Assigned { get; set; }
    public SpillSlot? Slot { get; set; }

    public void AddAccess(int block, double weight, bool isDefinition)
    {
        Weight += weight;
        if (Accesses.Count != 0 && Accesses[^1] is var last && last.Block == block)
            Accesses[^1] = (block, last.Weight + weight, last.IsChanged || isDefinition);
        else
            Accesses.Add((block, weight, isDefinition));
    }
}

/// <summary>
/// Estimates how often each block runs: ten times as often for each loop around it, and never if it leads to a panic. A
/// loop is what a jump back in emission order spans.
/// </summary>
internal sealed class BlockWeights
{
    private readonly double[] weights;

    public BlockWeights(MachineFunction function)
    {
        var blocks = function.Blocks;
        var indices = Enumerable.Range(0, blocks.Count).ToDictionary(index => blocks[index].Id);
        var ends = new int[blocks.Count];
        var depthChanges = new int[blocks.Count + 1];
        for (var source = 0; source < blocks.Count; source++)
        {
            foreach (var successor in blocks[source].Terminator!.Successors)
            {
                if (indices[successor] <= source)
                    ends[indices[successor]] = source + 1;
            }
        }
        for (var start = 0; start < blocks.Count; start++)
        {
            if (ends[start] == 0)
                continue;
            Loops.Add((start, ends[start] - 1));
            depthChanges[start]++;
            depthChanges[ends[start]]--;
        }
        weights = new double[blocks.Count];
        for (var (index, depth) = (0, 0); index < blocks.Count; index++)
        {
            depth += depthChanges[index];
            weights[index] = blocks[index].Terminator is MachinePanic ? 0 : Math.Pow(10, Math.Min(depth, 6));
        }
    }

    public double this[int block] => weights[block];

    /// <summary>The first and the last block of each loop.</summary>
    public List<(int First, int Last)> Loops { get; } = [];
}
