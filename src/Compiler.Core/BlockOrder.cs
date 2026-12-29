namespace Ava.Compiler;

/// <summary>Decides where the blocks of a function go, so that the code that runs most often jumps least.</summary>
internal static class BlockOrder
{
    /// <returns>The blocks that can be reached, with the entry block first.</returns>
    public static List<MachineBlock> Find(IReadOnlyList<MachineBlock> blocks)
    {
        var order = FindReversePostorder(blocks);
        var panics = FindPanics(order);
        order.RemoveAll(block => panics.Contains(block.Id));
        RotateLoops(order, blocks.Count, panics);
        order.AddRange(blocks.Where(block => panics.Contains(block.Id)));
        return order;
    }

    /// <summary>Finds the blocks that always lead to a panic. They only make the way longer for all others.</summary>
    private static HashSet<int> FindPanics(IReadOnlyList<MachineBlock> order)
    {
        var panics = new HashSet<int>();
        foreach (var block in order.Skip(1).Reverse())
        {
            if (block.Terminator is MachinePanic || block.Terminator!.Successors is { Count: > 0 } successors && successors.All(panics.Contains))
                panics.Add(block.Id);
        }
        return panics;
    }

    /// <summary>Visiting the false successor first places loop bodies before what follows the loop.</summary>
    private static List<MachineBlock> FindReversePostorder(IReadOnlyList<MachineBlock> blocks)
    {
        var postorder = new List<MachineBlock>();
        var visited = new bool[blocks.Count];
        var pending = new Stack<(MachineBlock Block, int NextSuccessor)>();
        visited[0] = true;
        pending.Push((blocks[0], blocks[0].Terminator!.Successors.Count - 1));
        while (pending.TryPop(out var item))
        {
            var (block, next) = item;
            if (next < 0)
            {
                postorder.Add(block);
                continue;
            }
            pending.Push((block, next - 1));
            var successor = blocks[block.Terminator!.Successors[next]];
            if (visited[successor.Id])
                continue;
            visited[successor.Id] = true;
            pending.Push((successor, successor.Terminator!.Successors.Count - 1));
        }
        postorder.Reverse();
        return postorder;
    }

    /// <summary>
    /// Puts the test of a loop after its body. Each pass then only takes the jump of the test, and not another one back
    /// to it. Entering the loop takes one more.
    /// </summary>
    /// <param name="count">The number of all blocks.</param>
    /// <param name="panics">The blocks that are not in the order.</param>
    private static void RotateLoops(List<MachineBlock> order, int count, HashSet<int> panics)
    {
        var positions = new int[count];
        UpdatePositions(0, order.Count);

        // The last block that jumps back to each block, for inner loops before those around them.
        var ends = new Dictionary<int, int>();
        foreach (var block in order)
        {
            foreach (var successor in Successors(block).Where(successor => positions[successor] <= positions[block.Id]))
                ends[successor] = block.Id;
        }
        foreach (var (header, lastBlock) in ends.OrderByDescending(loop => positions[loop.Key]).ToArray())
        {
            var (start, end) = (positions[header], positions[lastBlock]);

            // Nothing can go before the entry block, and a last block that may leave the loop is a test at the end already.
            if (start == 0 || start >= end || order[end].Terminator is not MachineJump)
                continue;
            var test = start;
            while (test < end && !Successors(order[test]).Any(successor => positions[successor] > end))
                test++;
            if (test == end)
                continue;
            var moved = order.GetRange(start, test - start + 1);
            order.RemoveRange(start, moved.Count);
            order.InsertRange(end - moved.Count + 1, moved);
            UpdatePositions(start, end + 1);
        }

        IEnumerable<int> Successors(MachineBlock block) => block.Terminator!.Successors.Where(successor => !panics.Contains(successor));

        void UpdatePositions(int from, int to)
        {
            for (var index = from; index < to; index++)
                positions[order[index].Id] = index;
        }
    }
}
