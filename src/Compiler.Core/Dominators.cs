namespace Ava.Compiler;

/// <summary>Knows which blocks every way to a block goes through (Cooper, Harvey, and Kennedy's algorithm).</summary>
internal sealed class Dominators
{
    // The blocks in reverse postorder, in which each comes after those that dominate it.
    private readonly List<int> order = [];
    private readonly Dictionary<int, int> places = [];
    private readonly int[] parents;

    /// <param name="blocks">The first one is the entry.</param>
    public Dominators(IReadOnlyList<MirBasicBlock> blocks)
    {
        var byId = blocks.ToDictionary(block => block.Id);
        var visited = new HashSet<int> { blocks[0].Id };
        var pending = new Stack<(int Id, Queue<int> Successors)>();
        pending.Push((blocks[0].Id, new Queue<int>(MirValues.Successors(blocks[0].Terminator))));
        while (pending.TryPeek(out var top))
        {
            if (!top.Successors.TryDequeue(out var next))
                order.Add(pending.Pop().Id);
            else if (visited.Add(next))
                pending.Push((next, new Queue<int>(MirValues.Successors(byId[next].Terminator))));
        }
        order.Reverse();
        for (var place = 0; place < order.Count; place++)
            places.Add(order[place], place);

        parents = new int[order.Count];
        Array.Fill(parents, -1);
        parents[0] = 0;
        bool changed;
        do
        {
            changed = false;
            for (var place = 1; place < order.Count; place++)
            {
                var parent = -1;
                foreach (var predecessor in byId[order[place]].Predecessors)
                {
                    if (places.TryGetValue(predecessor, out var other) && parents[other] >= 0)
                        parent = parent < 0 ? other : FindCommon(parent, other);
                }
                changed |= parents[place] != parent;
                parents[place] = parent;
            }
        }
        while (changed);
    }

    /// <summary>The blocks that can be reached, each after those that dominate it.</summary>
    public IReadOnlyList<int> Order => order;

    public bool IsReachable(int block) => places.ContainsKey(block);

    /// <summary>The closest block that dominates this one, or null for the entry.</summary>
    public int? ParentOf(int block) => places[block] == 0 ? null : order[parents[places[block]]];

    /// <summary>Whether every way to the second block goes through the first one. Each block dominates itself.</summary>
    public bool Dominates(int block, int other)
    {
        var place = places[other];
        while (place > places[block])
            place = parents[place];
        return place == places[block];
    }

    /// <summary>The loops, inner ones before those around them. Loops with the same header count as one.</summary>
    /// <returns>For each loop its header, which every way into the loop goes through, and all its blocks.</returns>
    public IEnumerable<(int Header, HashSet<int> Blocks)> FindLoops(IReadOnlyDictionary<int, MirBasicBlock> blocks)
    {
        foreach (var header in order.AsEnumerable().Reverse())
        {
            var pending = new Stack<int>(blocks[header].Predecessors.Where(predecessor => Dominates(header, predecessor)));
            if (pending.Count == 0)
                continue;
            var members = new HashSet<int> { header };
            while (pending.TryPop(out var member))
            {
                if (!members.Add(member))
                    continue;
                foreach (var predecessor in blocks[member].Predecessors)
                    pending.Push(predecessor);
            }
            yield return (header, members);
        }
    }

    private int FindCommon(int left, int right)
    {
        while (left != right)
        {
            if (left > right)
                left = parents[left];
            else
                right = parents[right];
        }
        return left;
    }
}
