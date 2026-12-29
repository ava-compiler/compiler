namespace Ava.Compiler;

/// <summary>
/// Repairs a function after copies of a block were added. The block no longer comes before all uses of its values, so
/// these now depend on the way that control took. This adds a phi where such ways meet.
/// </summary>
internal static class Renaming
{
    /// <param name="blocks">
    /// The function, in which all uses still have the names of the original block. Only the instructions of the copies have
    /// their own names. The sources of phis change in place.
    /// </param>
    /// <param name="copies">For each copy what it calls the values of the original. All have the same values.</param>
    /// <returns>A number that no value has, and neither has any above it.</returns>
    public static int Run(Dictionary<int, MirBasicBlock> blocks, MirBasicBlock origin, Dictionary<int, Dictionary<int, int>> copies, int nextValue) =>
        new Renamer(blocks, origin, copies, nextValue).Run();

    private sealed class Renamer(Dictionary<int, MirBasicBlock> blocks, MirBasicBlock origin, Dictionary<int, Dictionary<int, int>> copies, int nextValue)
    {
        private readonly HashSet<int> values = [.. copies.Values.First().Keys];

        // What each value is called at the start of a block.
        private readonly Dictionary<(int Block, int Value), int> starts = [];
        private readonly Stack<(int Block, int Value, MirPhi Phi)> unfinished = new();
        private readonly List<(int Block, MirPhi Phi)> phis = [];

        // What to use instead of phis that always get the same value.
        private readonly Dictionary<int, int> replacements = [];
        private int nextValue = nextValue;

        public int Run()
        {
            var types = origin.Phis.Select(phi => (Value: phi.Destination, phi.Type))
                .Concat(origin.Instructions.SelectMany(located => MirValues.Definitions(located.Instruction)))
                .ToDictionary(item => item.Value, item => item.Type);

            // All names must be known before using any, because only then it is clear which phis are needed.
            var changed = new List<int>();
            foreach (var (id, block) in blocks)
            {
                if (id == origin.Id)
                    continue;
                foreach (var (predecessor, value) in block.Phis.SelectMany(phi => phi.Sources).Where(source => values.Contains(source.Value)))
                    FindAtEnd(predecessor, value);
                if (copies.ContainsKey(id))
                    continue;
                var used = block.Instructions.SelectMany(located => MirValues.Uses(located.Instruction)).Concat(MirValues.Uses(block.Terminator)).Where(values.Contains).ToHashSet();
                foreach (var value in used)
                    FindAtStart(id, value);
                if (used.Count != 0)
                    changed.Add(id);
            }
            while (unfinished.TryPop(out var item))
            {
                foreach (var predecessor in blocks[item.Block].Predecessors)
                    item.Phi.Sources.Add(predecessor, FindAtEnd(predecessor, item.Value));
            }
            RemoveUseless();

            foreach (var (id, block) in blocks)
            {
                if (id == origin.Id)
                    continue;
                foreach (var phi in block.Phis)
                {
                    foreach (var (predecessor, value) in phi.Sources.Where(source => values.Contains(source.Value)).ToArray())
                        phi.Sources[predecessor] = Resolve(FindAtEnd(predecessor, value));
                }
            }
            foreach (var id in changed)
            {
                var block = blocks[id];
                blocks[id] = MirValues.ReplaceUses(block with { Phis = [] }, value => values.Contains(value) ? Resolve(FindAtStart(id, value)) : value) with { Phis = block.Phis };
            }
            foreach (var added in phis.Where(item => !replacements.ContainsKey(item.Phi.Destination)).GroupBy(item => item.Block, item => item.Phi))
            {
                foreach (var phi in added)
                {
                    foreach (var (predecessor, value) in phi.Sources.ToArray())
                        phi.Sources[predecessor] = Resolve(value);
                }
                blocks[added.Key] = blocks[added.Key] with { Phis = [.. blocks[added.Key].Phis, .. added] };
            }
            return nextValue;

            int FindAtEnd(int block, int value) =>
                block == origin.Id ? value : copies.TryGetValue(block, out var names) ? names[value] : FindAtStart(block, value);

            int FindAtStart(int block, int value)
            {
                var way = new List<int>();
                int name;
                while (!starts.TryGetValue((block, value), out name))
                {
                    way.Add(block);
                    if (blocks[block].Predecessors is [var only])
                    {
                        if (only == origin.Id || copies.ContainsKey(only))
                        {
                            name = FindAtEnd(only, value);
                            break;
                        }
                        block = only;
                        continue;
                    }
                    name = nextValue++;
                    var phi = new MirPhi(name, types[value], []);
                    phis.Add((block, phi));
                    unfinished.Push((block, value, phi));
                    break;
                }
                foreach (var passed in way)
                    starts[(passed, value)] = name;
                return name;
            }
        }

        /// <summary>A loop inside of where a value stays the same would otherwise look as if it changed the value.</summary>
        private void RemoveUseless()
        {
            bool found;
            do
            {
                found = false;
                foreach (var (_, phi) in phis)
                {
                    if (replacements.ContainsKey(phi.Destination))
                        continue;
                    var sources = phi.Sources.Values.Select(Resolve).Where(value => value != phi.Destination).Distinct().Take(2).ToArray();
                    if (sources is not [var only])
                        continue;
                    replacements.Add(phi.Destination, only);
                    found = true;
                }
            }
            while (found);
        }

        private int Resolve(int value)
        {
            while (replacements.TryGetValue(value, out var next))
                value = next;
            return value;
        }
    }
}
