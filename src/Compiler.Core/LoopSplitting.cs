namespace Ava.Compiler;

/// <summary>
/// Gives spilled values a register during loops, if one is free there. They are loaded before the loop, and stored after
/// it if it changes them. So a value that is live across a call only stays in memory where the call is. A block has one
/// place for each value, so the only moves are between blocks.
/// </summary>
internal sealed class LoopSplitting
{
    private readonly RegisterGroup[] groups;
    private readonly BlockWeights weights;
    private readonly Func<RegisterGroup, LiveRanges, bool, PhysicalRegister?> findFree;

    /// <summary>The first position of each block, and one after the last block.</summary>
    private readonly int[] starts;
    private readonly List<(int From, int To)> edges = [];
    private readonly List<(RegisterGroup Group, int First, int Last, LoopLocation Location)> splits = [];

    /// <param name="findFree">Takes a register for a group in some of its ranges. The last parameter is whether it may be one that must be saved.</param>
    public LoopSplitting(
        MachineFunction function, RegisterGroup[] groups, BlockWeights weights, Func<RegisterGroup, LiveRanges, bool, PhysicalRegister?> findFree)
    {
        this.groups = groups;
        this.weights = weights;
        this.findFree = findFree;
        Function = function;
        starts = new int[function.Blocks.Count + 1];
        for (var index = 0; index < function.Blocks.Count; index++)
            starts[index + 1] = starts[index] + 2 * function.Blocks[index].Instructions.Count + 2;
    }

    /// <summary>The function, with the moves after <see cref="Run"/>.</summary>
    public MachineFunction Function { get; private set; }

    /// <summary>For the ID of a block, the virtual registers that are not in their slot.</summary>
    public Dictionary<int, Dictionary<int, LoopLocation>> Exceptions { get; } = [];

    public void Run(IReadOnlyList<RegisterGroup> spilled)
    {
        if (weights.Loops.Count == 0 || spilled.Count == 0)
            return;
        var indices = Function.Blocks.Index().ToDictionary(item => item.Item.Id, item => item.Index);
        foreach (var (index, block) in Function.Blocks.Index())
            edges.AddRange(block.Terminator!.Successors.Distinct().Select(successor => (index, indices[successor])));

        var loops = weights.Loops.OrderByDescending(loop => loop.Last - loop.First)
            .Select(loop => (loop.First, loop.Last, Crossings: edges.Where(edge => Contains(loop, edge.From) != Contains(loop, edge.To)).ToArray())).ToArray();
        foreach (var group in spilled.OrderByDescending(group => group.Weight))
        {
            foreach (var (first, last, crossings) in loops)
                Split(group, first, last, crossings);
        }
        if (splits.Count != 0)
            AddMoves();
    }

    private static bool Contains((int First, int Last) loop, int block) => block >= loop.First && block <= loop.Last;

    private void Split(RegisterGroup group, int first, int last, (int From, int To)[] crossings)
    {
        var accesses = group.Accesses.Where(access => Contains((first, last), access.Block)).ToArray();
        if (accesses.Length == 0 || splits.Exists(split => split.Group == group && Contains((split.First, split.Last), first)))
            return;
        var isChanged = accesses.Any(access => access.IsChanged);
        var gain = accesses.Sum(access => access.Weight);
        foreach (var (from, to) in crossings)
        {
            // Leaving without a change needs no store.
            if ((isChanged || !Contains((first, last), from)) && IsLiveInto(group, to))
                gain -= Math.Min(weights[from], weights[to]);
        }
        if (gain > 0 && findFree(group, group.Ranges.Within(starts[first], starts[last + 1] - 1), gain > RegisterAllocator.SaveCost) is { } register)
            splits.Add((group, first, last, new LoopLocation(new FixedRegister(register), !isChanged)));
    }

    private bool IsLiveInto(RegisterGroup group, int block) => group.Ranges.Contains(starts[block]);

    private void AddMoves()
    {
        var members = Enumerable.Range(0, groups.Length).ToLookup(register => groups[register]);
        foreach (var (group, first, last, location) in splits)
        {
            for (var index = first; index <= last; index++)
            {
                if (!Exceptions.TryGetValue(Function.Blocks[index].Id, out var exceptions))
                    Exceptions.Add(Function.Blocks[index].Id, exceptions = []);
                foreach (var register in members[group])
                    exceptions.Add(register, location);
            }
        }

        var moves = edges.Select(edge => (edge.From, edge.To, Moves: FindMoves(edge.From, edge.To))).ToArray();
        var blocks = Function.Blocks.ToList();
        var nextId = blocks.Max(block => block.Id) + 1;
        foreach (var entries in moves.GroupBy(edge => edge.To).Where(entries => entries.Any(edge => edge.Moves.Count != 0)))
        {
            var target = Function.Blocks[entries.Key];
            var targetOffset = target.Instructions.Count != 0 ? target.Instructions[0].SourceOffset : target.TerminatorOffset;
            if (entries.All(edge => edge.Moves.SequenceEqual(entries.First().Moves)))
            {
                target.Instructions.Insert(0, new LocatedMachineInstruction(new MachineParallelMove(entries.First().Moves), targetOffset));
                continue;
            }
            foreach (var (from, _, list) in entries.Where(edge => edge.Moves.Count != 0))
            {
                var source = Function.Blocks[from];
                var move = new LocatedMachineInstruction(new MachineParallelMove(list), source.TerminatorOffset);
                if (source.Terminator is MachineJump)
                {
                    source.Instructions.Add(move);
                    continue;
                }
                var between = new MachineBlock(nextId++) { Terminator = new MachineJump(target.Id), TerminatorOffset = source.TerminatorOffset };
                between.Instructions.Add(move);
                blocks.Add(between);
                var branch = (MachineBranch)source.Terminator!;
                source.Terminator = branch with
                {
                    TrueTarget = branch.TrueTarget == target.Id ? between.Id : branch.TrueTarget,
                    FalseTarget = branch.FalseTarget == target.Id ? between.Id : branch.FalseTarget,
                };
            }
        }
        Function = Function with { Blocks = blocks };
    }

    private List<MachineMove> FindMoves(int from, int to)
    {
        var moves = new List<MachineMove>();
        foreach (var group in splits.Select(split => split.Group).Distinct())
        {
            var (source, target) = (FindSplit(from), FindSplit(to));
            if (source == target || !IsLiveInto(group, to))
                continue;
            var is64Bit = Function.RegisterTypes[group.Register].Is64Bit();
            var location = (MachineOperand?)source?.Register ?? group.Slot!;
            if (target is not null)
                moves.Add(new MachineMove(target.Register, location, is64Bit));
            if (source is { IsAlsoInSlot: false } && target is null or { IsAlsoInSlot: true })
                moves.Add(new MachineMove(group.Slot!, location, is64Bit));

            LoopLocation? FindSplit(int block) =>
                splits.Find(split => split.Group == group && Contains((split.First, split.Last), block)).Location;
        }
        return moves;
    }
}
