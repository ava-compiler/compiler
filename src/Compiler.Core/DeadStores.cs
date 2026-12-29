namespace Ava.Compiler;

/// <summary>
/// Removes stores that nothing can observe, because their bytes are overwritten before anything reads them, or
/// because they already have the value that is stored.
/// </summary>
/// <remarks>
/// This only follows blocks that go to a single next one, or that have a single previous one. Combining what is known
/// where paths meet found nothing more in the library, and looking through loops very little. So an overwrite only
/// counts if it is certain to come, unless the program panics before, and then nothing reads memory any more.
///
/// The collector never misses a store that was removed: the place still has a reference that was stored with a write
/// barrier of its own, or null.
/// </remarks>
internal static class DeadStores
{
    /// <summary>How many facts to remember, so that the time stays linear. It is always safe to forget some.</summary>
    private const int Limit = 64;

    public static IReadOnlyList<MirBasicBlock> Run(IReadOnlyList<MirBasicBlock> blocks, Optimizer.Context context) =>
        MayHaveDeadStores(blocks) ? new Function(blocks, context.Pauses).Clean() : blocks;

    /// <summary>
    /// Whether an address is stored to twice, a loaded value goes back to where it was, or a new object gets a zero. That is
    /// not so in most functions, and quick to find out.
    /// </summary>
    private static bool MayHaveDeadStores(IReadOnlyList<MirBasicBlock> blocks)
    {
        if (!blocks.Any(block => block.Instructions.Any(located => IsCandidate(located.Instruction))))
            return false;
        var stores = new Dictionary<MirAddress, MirStore>();
        var loads = new Dictionary<int, MirAddress>();
        var zeros = new HashSet<int>();
        var allocations = new HashSet<int>();
        foreach (var (instruction, _) in blocks.SelectMany(block => block.Instructions))
        {
            switch (instruction)
            {
                case MirStore store when IsCandidate(store):
                    if (!stores.TryAdd(store.Address, store))
                        return true;
                    break;
                case MirLoad load:
                    loads.Add(load.Destination, load.Address);
                    break;
                case MirConstant { Value: 0 } constant:
                    zeros.Add(constant.Destination);
                    break;
                case MirAllocateObject allocation:
                    allocations.Add(allocation.Destination);
                    break;
                case MirAllocateArray allocation:
                    allocations.Add(allocation.Destination);
                    break;
            }
        }
        return stores.Values.Any(store =>
            zeros.Contains(store.Value) && allocations.Contains(store.Address.Base) || loads.TryGetValue(store.Value, out var address) && address == store.Address);
    }

    /// <summary>
    /// Static data is never part of an object, and has no stores outside its initializers. Loads of fixed memory
    /// are ignored too, because no candidate writes what they read.
    /// </summary>
    private static bool IsCandidate(MirInstruction instruction) => instruction is MirStore { IsStatic: false, Memory: MirMemory.Ordinary };

    /// <summary>The bytes from Start up to End, counted like the displacement of an address.</summary>
    private readonly record struct Place(int Base, int? Index, int Scale, int Start, int End)
    {
        public static Place Of(MirAddress address, ScalarType type) =>
            new(address.Base, address.Index, address.Scale, address.Displacement, address.Displacement + type.Size());

        /// <summary>Whether the places are apart if their bytes are, whatever the bases, which all are starts of objects.</summary>
        public bool IsComparable(Place other) => Index == other.Index && (Index is null || Scale == other.Scale);

        public bool Contains(Place other) => Base == other.Base && IsComparable(other) && Start <= other.Start && other.End <= End;

        public bool Intersects(Place other) => Start < other.End && other.Start < End;
    }

    /// <param name="Value">
    /// The value that the place has. Null for what is true for each byte alone: in the walk backward that it will be
    /// overwritten, and in the walk forward that it is zero.
    /// </param>
    private readonly record struct Fact(Place Place, int? Value = null);

    private sealed class Function
    {
        private readonly IReadOnlyList<MirBasicBlock> source;
        private readonly IReadOnlySet<int> pauses;

        // Each block comes after those that dominate it.
        private readonly MirBasicBlock[] ordered;

        // The order in which values are defined. Parameters have no entry.
        private readonly Dictionary<int, int> positions = [];
        private readonly HashSet<int> allocations = [];
        private readonly Dictionary<int, MirConstant> constants = [];

        // The first value that is each constant.
        private readonly Dictionary<ulong, int> firstConstants = [];
        private readonly HashSet<(int Block, int Index)> removed = [];

        // What is known at the current instruction, oldest first.
        private List<Fact> facts = [];

        public Function(IReadOnlyList<MirBasicBlock> source, IReadOnlySet<int> pauses)
        {
            this.source = source;
            this.pauses = pauses;
            var byId = source.ToDictionary(block => block.Id);
            ordered = [.. new Dominators(source).Order.Select(id => byId[id])];
            foreach (var block in ordered)
            {
                foreach (var phi in block.Phis)
                    positions.Add(phi.Destination, positions.Count);
                foreach (var (instruction, _) in block.Instructions)
                {
                    foreach (var (value, _) in MirValues.Definitions(instruction))
                    {
                        positions.Add(value, positions.Count);
                        if (instruction is MirAllocateObject or MirAllocateArray)
                            allocations.Add(value);
                        if (instruction is MirConstant constant)
                            constants.Add(value, constant);
                    }
                }
            }
        }

        public IReadOnlyList<MirBasicBlock> Clean()
        {
            // In this order, no store is removed because of another one that is removed later.
            FindOverwritten();
            FindRepeated();
            return removed.Count == 0 ? source :
            [
                .. source.Select(block => block with
                {
                    Instructions = [.. block.Instructions.Where((_, index) => !removed.Contains((block.Id, index)))],
                }),
            ];
        }

        /// <summary>Walks backward with the places that will be overwritten before anything reads them.</summary>
        private void FindOverwritten()
        {
            var starts = new Dictionary<int, List<Fact>>();
            foreach (var block in ordered.Reverse())
            {
                // The next block is not known yet if it starts a loop that this one ends.
                facts = block.Terminator is MirGoto jump && starts.TryGetValue(jump.Target, out var next) ? [.. next] : [];
                for (var index = block.Instructions.Count - 1; index >= 0; index--)
                {
                    var instruction = block.Instructions[index].Instruction;
                    if (MirValues.IsBarrier(instruction))
                    {
                        facts.Clear();
                    }
                    else if (instruction is MirLoad { Memory: MirMemory.Ordinary } load)
                    {
                        Forget(Place.Of(load.Address, load.Type));
                    }
                    else if (IsCandidate(instruction))
                    {
                        var store = (MirStore)instruction;
                        var fact = new Fact(Place.Of(store.Address, store.Type));
                        if (IsKnown(fact))
                            removed.Add((block.Id, index));
                        else
                            Learn(fact);
                    }
                }

                // The function pauses at the start of the block.
                if (pauses.Contains(block.Id))
                    facts.Clear();
                starts.Add(block.Id, facts);
            }
        }

        /// <summary>Walks forward with the values that are in memory.</summary>
        private void FindRepeated()
        {
            var ends = new Dictionary<int, List<Fact>>();
            foreach (var block in ordered)
            {
                facts = !pauses.Contains(block.Id) && block.Predecessors is [var previous] && ends.TryGetValue(previous, out var known) ? [.. known] : [];
                foreach (var (index, (instruction, _)) in block.Instructions.Index())
                {
                    if (removed.Contains((block.Id, index)))
                        continue;
                    if (MirValues.IsBarrier(instruction))
                    {
                        facts.Clear();
                    }
                    else if (instruction is MirAllocateObject created)
                    {
                        Learn(new Fact(new Place(created.Destination, null, 1, ObjectType.FieldsOffset, created.Type.ObjectSize)));
                    }
                    else if (instruction is MirAllocateArray array)
                    {
                        Learn(new Fact(AllElements(array.Destination)));
                    }
                    else if (instruction is MirLoad { Memory: MirMemory.Ordinary } load)
                    {
                        Learn(new Fact(Place.Of(load.Address, load.Type), load.Destination));
                    }
                    else if (IsCandidate(instruction))
                    {
                        var store = (MirStore)instruction;
                        var fact = new Fact(Place.Of(store.Address, store.Type), Simplify(store.Value, store.Type));
                        if (IsKnown(fact))
                        {
                            removed.Add((block.Id, index));
                            continue;
                        }
                        Forget(fact.Place);
                        Learn(fact);
                    }
                }
                ends.Add(block.Id, facts);
            }
        }

        private static Place AllElements(int array) => new(array, null, 1, ArrayType.ElementsOffset, int.MaxValue);

        /// <summary>Returns null for zero, and the same number for the same constant.</summary>
        private int? Simplify(int value, ScalarType type)
        {
            // The upper bits of a constant mean nothing if its type is smaller than the place.
            if (!constants.TryGetValue(value, out var constant) || constant.Type.Size() < type.Size())
                return value;
            var bits = constant.Value & (ulong.MaxValue >> (64 - 8 * type.Size()));
            if (bits == 0)
                return null;
            firstConstants.TryAdd(bits, value);
            return firstConstants[bits];
        }

        private bool IsKnown(Fact wanted) => facts.Exists(fact => fact.Value is null
            ? wanted.Value is null && (fact.Place.Contains(wanted.Place) || wanted.Place.Index is not null && fact.Place == AllElements(wanted.Place.Base))
            : fact == wanted);

        private void Learn(Fact fact)
        {
            if (facts.Count == Limit)
                facts.RemoveAt(0);
            facts.Add(fact);
        }

        /// <summary>Forgets what is not certain any more after this place was used.</summary>
        private void Forget(Place place)
        {
            var affected = facts.FindAll(fact => MayOverlap(fact.Place, place));
            facts.RemoveAll(affected.Contains);
            foreach (var fact in affected)
            {
                if (fact.Value is not null || !fact.Place.IsComparable(place))
                    continue;
                if (fact.Place.Start < place.Start)
                    Learn(new Fact(fact.Place with { End = place.Start }));
                if (place.End < fact.Place.End)
                    Learn(new Fact(fact.Place with { Start = place.End }));
            }
        }

        private bool MayOverlap(Place left, Place right) =>
            (!left.IsComparable(right) || left.Intersects(right)) && !AreDistinct(left.Base, right.Base);

        /// <summary>A new object is none of those that were there before it.</summary>
        private bool AreDistinct(int left, int right) => left != right &&
            allocations.Contains(positions.GetValueOrDefault(left, -1) > positions.GetValueOrDefault(right, -1) ? left : right);
    }
}
