namespace Ava.Compiler;

/// <summary>
/// Uses the original instead of its copies. Copies are phis that always get the same value, and
/// conversions and overlays that leave a value as it is.
/// </summary>
internal static class CopyPropagation
{
    public static IReadOnlyList<MirBasicBlock> Run(IReadOnlyList<MirBasicBlock> blocks, Optimizer.Context context)
    {
        var copies = new Copies();
        foreach (var (instruction, _) in blocks.SelectMany(block => block.Instructions))
            FindCopies(instruction, copies);

        var phis = blocks.SelectMany(block => block.Phis).ToDictionary(phi => phi.Destination);
        FindSingleSources(phis, copies);
        return copies.Count == 0 ? blocks : [.. blocks.Select(block => Rewrite(block, copies))];
    }

    private static void FindCopies(MirInstruction instruction, Copies copies)
    {
        if (instruction is MirConversion conversion && KeepsValue(conversion))
            copies.Add(conversion.Destination, conversion.Operand);
        if (instruction is not MirOverlay overlay)
            return;
        foreach (var (leaf, destination) in overlay.Loads)
        {
            // The last store that touches these bytes decides, and it has to be of exactly them.
            var last = overlay.Stores.Where(store => Overlap(store.Leaf, leaf)).Select(store => ((Leaf Leaf, int Value)?)store).LastOrDefault();
            if (last is var (stored, value) && stored.Offset == leaf.Offset && stored.Type == leaf.Type)
                copies.Add(destination, value);
        }
    }

    private static bool Overlap(Leaf left, Leaf right) =>
        left.Offset < right.Offset + right.Type.Size() && right.Offset < left.Offset + left.Type.Size();

    /// <summary>
    /// Whether a register holds the same bits before and after the conversion, which also cannot panic.
    /// Integers of up to 32 bits are kept extended to 32 bits, and what is above those does not matter.
    /// </summary>
    private static bool KeepsValue(MirConversion conversion)
    {
        var (source, target) = (conversion.SourceType, conversion.TargetType);
        if (source == target)
            return true;
        if (!source.IsInteger() || !target.IsInteger() || source.Is64Bit() != target.Is64Bit())
            return false;
        if (conversion.IsUnchecked && target.Size() >= 4)
            return true;
        var (sourceMinimum, sourceMaximum) = source.IntegerRange();
        var (targetMinimum, targetMaximum) = target.IntegerRange();
        return targetMinimum <= sourceMinimum && sourceMaximum <= targetMaximum;
    }

    /// <summary>
    /// Finds the phis that only ever get one value, alone or as a group that refers to itself, which nested loops
    /// produce (section 3.2 of Braun et al., "Simple and Efficient Construction of Static Single Assignment Form").
    /// </summary>
    private static void FindSingleSources(Dictionary<int, MirPhi> phis, Copies copies)
    {
        var pending = new Stack<HashSet<int>>();
        PushGroups(phis.Keys.Where(phi => !copies.Contains(phi)).ToHashSet());
        while (pending.TryPop(out var group))
        {
            var outside = group.SelectMany(SourcesOf).Where(source => !group.Contains(source)).Distinct().Take(2).ToArray();
            if (outside.Length == 1)
            {
                foreach (var phi in group)
                    copies.Add(phi, outside[0]);
            }
            else if (group.Count > 1)
            {
                // The phis that merge values from outside have to stay, but others may only pass one of these on.
                PushGroups(group.Where(phi => SourcesOf(phi).All(group.Contains)).ToHashSet());
            }
        }

        IEnumerable<int> SourcesOf(int phi) => phis[phi].Sources.Values.Select(copies.Resolve);

        // The first group has to be on top, because the others may use its phis.
        void PushGroups(HashSet<int> members)
        {
            foreach (var group in FindGroups(members, SourcesOf).AsEnumerable().Reverse())
                pending.Push(group);
        }
    }

    /// <summary>
    /// Divides phis into groups in which each depends on all others (Tarjan's strongly connected components).
    /// A group comes after those that it uses.
    /// </summary>
    private static List<HashSet<int>> FindGroups(HashSet<int> members, Func<int, IEnumerable<int>> sourcesOf)
    {
        var groups = new List<HashSet<int>>();
        var numbers = new Dictionary<int, int>();

        // The lowest number that each phi reaches. Phis whose group is complete have none.
        var lowest = new Dictionary<int, int>();
        var ungrouped = new Stack<int>();
        var path = new Stack<(int Phi, Queue<int> Sources)>();
        foreach (var start in members.Where(phi => !numbers.ContainsKey(phi)))
        {
            Enter(start);
            while (path.TryPeek(out var top))
            {
                var (phi, sources) = top;
                if (sources.TryDequeue(out var source))
                {
                    if (!numbers.TryGetValue(source, out var number))
                        Enter(source);
                    else if (lowest.ContainsKey(source))
                        lowest[phi] = Math.Min(lowest[phi], number);
                    continue;
                }

                path.Pop();
                if (path.TryPeek(out var user))
                    lowest[user.Phi] = Math.Min(lowest[user.Phi], lowest[phi]);
                if (lowest[phi] == numbers[phi])
                    groups.Add(TakeGroup(phi));
            }
        }
        return groups;

        void Enter(int phi)
        {
            lowest.Add(phi, numbers.Count);
            numbers.Add(phi, numbers.Count);
            ungrouped.Push(phi);
            path.Push((phi, new Queue<int>(sourcesOf(phi).Where(members.Contains))));
        }

        HashSet<int> TakeGroup(int first)
        {
            var group = new HashSet<int>();
            int phi;
            do
            {
                phi = ungrouped.Pop();
                lowest.Remove(phi);
                group.Add(phi);
            }
            while (phi != first);
            return group;
        }
    }

    private static MirBasicBlock Rewrite(MirBasicBlock block, Copies copies) => MirValues.ReplaceUses(
        block with
        {
            Phis = [.. block.Phis.Where(phi => !copies.Contains(phi.Destination))],
            Instructions = [.. block.Instructions
                .Select(located => located.Instruction is MirOverlay overlay
                    ? located with { Instruction = overlay with { Loads = [.. overlay.Loads.Where(load => !copies.Contains(load.Destination))] } }
                    : located)
                .Where(located => located.Instruction switch
                {
                    MirConversion conversion => !copies.Contains(conversion.Destination),
                    MirOverlay overlay => overlay.Loads.Count != 0,
                    _ => true,
                })],
        },
        copies.Resolve);

    /// <summary>What to use instead of each copy.</summary>
    private sealed class Copies
    {
        private readonly Dictionary<int, int> originals = [];

        public int Count => originals.Count;

        public bool Contains(int value) => originals.ContainsKey(value);

        public void Add(int copy, int original) => originals.Add(copy, original);

        /// <summary>Follows copies of copies to their end, and shortens the way for the next time.</summary>
        public int Resolve(int value)
        {
            var original = value;
            while (originals.TryGetValue(original, out var next))
                original = next;
            while (value != original)
            {
                var next = originals[value];
                originals[value] = original;
                value = next;
            }
            return original;
        }
    }
}
