namespace Ava.Compiler;

/// <param name="Locations">A <see cref="FixedRegister"/> or <see cref="SpillSlot"/> for each virtual register.</param>
public sealed record RegisterAllocation(
    IReadOnlyList<MachineOperand> Locations,
    IReadOnlyList<PhysicalRegister> SavedRegisters,
    int SpillSlotCount);

/// <summary>
/// Linear scan over one live interval per group of <see cref="RegisterCoalescing"/>. A value lives in one register or one
/// spill slot for its whole life, and values live across a call use only callee-saved registers.
/// rax and rdx are left to the instruction selector, r11, xmm14, and xmm15 to the emitter. Calls
/// change every register for floating-point numbers.
/// </summary>
public static class RegisterAllocator
{
    public static readonly IReadOnlyList<PhysicalRegister> AllRegisters =
    [
        PhysicalRegister.Rsi,
        PhysicalRegister.Rdi,
        PhysicalRegister.Rcx,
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

    private sealed class Interval(int register)
    {
        public int Register { get; } = register;
        public int Start { get; private set; } = int.MaxValue;
        public int End { get; private set; } = -1;
        public double Weight { get; set; }
        public bool CrossesCall { get; set; }
        public List<MachineOperand> Hints { get; } = new();
        public PhysicalRegister? Assigned { get; set; }

        /// <summary>Short, frequently used intervals are the most expensive to spill.</summary>
        public double SpillCost => Weight / (End - Start + 1);

        public void Include(int position)
        {
            Start = Math.Min(Start, position);
            End = Math.Max(End, position);
        }
    }

    public static RegisterAllocation Allocate(MachineFunction function, IReadOnlyList<PhysicalRegister> registers)
    {
        var liveOut = Liveness.ComputeLiveOut(function);
        var loopDepths = ComputeLoopDepths(function);
        var groups = RegisterCoalescing.Run(function, liveOut, loopDepths);
        var intervals = BuildIntervals(function, groups, liveOut, loopDepths);
        var active = new List<Interval>();
        foreach (var current in intervals.Where(interval => interval.End >= 0).OrderBy(interval => interval.Start))
        {
            active.RemoveAll(interval => interval.End < current.Start);
            var isFloat = function.RegisterTypes[current.Register].IsFloat();
            var allowed = registers.Where(register => IsFloat(register) == isFloat && (!current.CrossesCall || IsCalleeSaved(register))).ToArray();
            var free = allowed.Where(register => active.All(interval => interval.Assigned != register)).ToArray();
            if (free.Length != 0)
            {
                current.Assigned = ChooseRegister(current, free, intervals, groups);
                active.Add(current);
                continue;
            }

            var cheapest = active
                .Where(interval => allowed.Contains(interval.Assigned!.Value))
                .MinBy(interval => interval.SpillCost);
            if (cheapest is null || cheapest.SpillCost >= current.SpillCost)
                continue;
            current.Assigned = cheapest.Assigned;
            cheapest.Assigned = null;
            active.Remove(cheapest);
            active.Add(current);
        }

        var spillSlotCount = 0;
        var locations = new MachineOperand[intervals.Length];
        foreach (var interval in intervals.Where(interval => groups[interval.Register] == interval.Register))
        {
            locations[interval.Register] = interval.Assigned is { } register
                ? new FixedRegister(register)
                : new SpillSlot(interval.End < 0 ? 0 : spillSlotCount++);
        }

        for (var register = 0; register < locations.Length; register++)
            locations[register] = locations[groups[register]];

        // The collector cannot find what C code saves, so its caller must save everything that C may.
        var saved = (function.CallsForeign ? AllRegisters : intervals.Select(interval => interval.Assigned).OfType<PhysicalRegister>())
            .Where(IsCalleeSaved)
            .Distinct()
            .Order()
            .ToArray();
        return new RegisterAllocation(locations, saved, spillSlotCount);
    }

    private static PhysicalRegister ChooseRegister(
        Interval current,
        IReadOnlyList<PhysicalRegister> free,
        IReadOnlyList<Interval> intervals,
        int[] groups)
    {
        foreach (var hint in current.Hints)
        {
            var wanted = hint switch
            {
                FixedRegister physical => physical.Register,
                VirtualRegister other => intervals[groups[other.Id]].Assigned,
                _ => null,
            };
            if (wanted is { } register && free.Contains(register))
                return register;
        }
        return free[0];
    }

    /// <summary>
    /// Instruction i reads its operands at position 2i and writes its results at 2i + 1, so a
    /// result may reuse the register of an operand that ends there.
    /// </summary>
    private static Interval[] BuildIntervals(MachineFunction function, int[] groups, ulong[][] liveOut, int[] loopDepths)
    {
        var intervals = Enumerable.Range(0, function.RegisterTypes.Count).Select(id => new Interval(id)).ToArray();
        var calls = new List<int>();
        var position = 0;

        for (var index = 0; index < function.Blocks.Count; index++)
        {
            var block = function.Blocks[index];
            var blockStart = position;
            var weight = Math.Pow(10, Math.Min(loopDepths[index], 6));
            var defined = new HashSet<int>();
            foreach (var (instruction, _) in block.Instructions)
            {
                foreach (var use in instruction.Uses.OfType<VirtualRegister>())
                {
                    var interval = intervals[groups[use.Id]];
                    if (!defined.Contains(interval.Register))
                        interval.Include(blockStart);
                    interval.Include(position);
                    interval.Weight += weight;
                }
                foreach (var definition in instruction.Definitions.OfType<VirtualRegister>())
                {
                    var interval = intervals[groups[definition.Id]];
                    defined.Add(interval.Register);
                    interval.Include(position + 1);
                    interval.Weight += weight;
                }
                switch (instruction)
                {
                    case MachineCall or MachineRuntimeCall or MachineForeignCall:
                        calls.Add(position);
                        break;
                    case MachineMove move:
                        AddHints(intervals, groups, move);
                        break;
                    case MachineParallelMove parallel:
                        foreach (var move in parallel.Moves)
                            AddHints(intervals, groups, move);
                        break;
                }
                position += 2;
            }

            // Values that pass through without being mentioned still occupy the whole block.
            foreach (var id in Liveness.SetBits(liveOut[index]).Select(register => groups[register]))
            {
                if (!defined.Contains(id))
                    intervals[id].Include(blockStart);
                intervals[id].Include(position);
            }
            position += 2;
        }

        foreach (var interval in intervals)
        {
            var next = calls.BinarySearch(interval.Start);
            next = next < 0 ? ~next : next;
            interval.CrossesCall = next < calls.Count && calls[next] < interval.End;
        }
        return intervals;
    }

    private static void AddHints(Interval[] intervals, int[] groups, MachineMove move)
    {
        if (move.Destination is VirtualRegister destination)
            intervals[groups[destination.Id]].Hints.Add(move.Source);
        if (move.Source is VirtualRegister source)
            intervals[groups[source.Id]].Hints.Add(move.Destination);
    }

    /// <summary>Counts, for each block, the backward jumps in emission order that span it.</summary>
    private static int[] ComputeLoopDepths(MachineFunction function)
    {
        var indices = Enumerable.Range(0, function.Blocks.Count).ToDictionary(index => function.Blocks[index].Id);
        var depths = new int[function.Blocks.Count];
        for (var source = 0; source < function.Blocks.Count; source++)
        {
            foreach (var successor in function.Blocks[source].Terminator!.Successors)
            {
                for (var index = indices[successor]; index <= source; index++)
                    depths[index]++;
            }
        }
        return depths;
    }

    private static bool IsCalleeSaved(PhysicalRegister register) =>
        register is PhysicalRegister.Rbx or >= PhysicalRegister.R12 and <= PhysicalRegister.R15;

    public static bool IsFloat(PhysicalRegister register) => register >= PhysicalRegister.Xmm0;
}
