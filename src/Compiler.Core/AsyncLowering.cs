namespace Ava.Compiler;

/// <summary>
/// Turns the body of an async function into code that returns at an 'await' and goes on from there when it
/// is called again. What it still needs then is kept in an object, the frame, that the closure refers to.
/// Going on loads the frame into the same values, so from here on a value can have several definitions,
/// which all give it the same contents.
/// </summary>
/// <param name="closure">The closure of the body, which is its only parameter and so value 0.</param>
/// <param name="parameters">The values that every call provides, so that they need not be kept.</param>
internal sealed class AsyncLowering(ClosureType closure, FrameType frame, ulong frameTypeIndex, IReadOnlySet<int> parameters, int nextValue)
{
    private const int Self = 0;

    private readonly Dictionary<int, MirBasicBlock> blocks = new();
    private int nextValue = nextValue;
    private int nextBlock;

    /// <param name="pauses">The blocks where the function pauses. Each has one predecessor and goes to where the function goes on.</param>
    public IReadOnlyList<MirBasicBlock> Lower(IReadOnlyList<MirBasicBlock> source, IEnumerable<int> pauses)
    {
        foreach (var block in source)
            blocks.Add(block.Id, block);
        nextBlock = blocks.Keys.Max() + 1;
        var resumed = pauses.Where(blocks.ContainsKey).ToArray();
        if (resumed.Length == 0)
            return source;

        var kept = FindKeptValues(resumed);
        frame.ReferenceCount = kept.Values.Max(values => values.Count(value => value.Type == ScalarType.Reference));
        frame.NumberCount = kept.Values.Max(values => values.Count(value => value.Type != ScalarType.Reference));

        var start = nextBlock++;
        RenameEntry(start);
        for (var index = 0; index < resumed.Length; index++)
            SplitPause(resumed[index], index + 1, Locate(kept[resumed[index]]));
        AddDispatch(start, resumed);
        return blocks.Values.OrderBy(block => block.Id).ToArray();
    }

    /// <summary>The values that are used after each pause and that the frame therefore has to keep.</summary>
    private Dictionary<int, List<(int Value, ScalarType Type)>> FindKeptValues(IReadOnlyList<int> pauses)
    {
        var types = new Dictionary<int, ScalarType>();
        var defined = new Dictionary<int, HashSet<int>>();
        var usedFirst = new Dictionary<int, HashSet<int>>();
        foreach (var block in blocks.Values)
        {
            var (own, used) = (new HashSet<int>(), new HashSet<int>());
            foreach (var phi in block.Phis)
            {
                own.Add(phi.Destination);
                types[phi.Destination] = phi.Type;
            }
            foreach (var (instruction, _) in block.Instructions)
            {
                used.UnionWith(MirValues.Uses(instruction).Where(value => !own.Contains(value)));
                foreach (var (value, type) in MirValues.Definitions(instruction))
                {
                    own.Add(value);
                    if (instruction is not MirConstant)
                        types[value] = type;
                }
            }
            used.UnionWith(MirValues.Uses(block.Terminator).Where(value => !own.Contains(value)));
            defined.Add(block.Id, own);
            usedFirst.Add(block.Id, used);
        }

        var liveIn = blocks.Keys.ToDictionary(id => id, id => new HashSet<int>(usedFirst[id]));
        bool changed;
        do
        {
            changed = false;
            foreach (var block in blocks.Values.Reverse())
            {
                var live = LiveOut(block);
                live.ExceptWith(defined[block.Id]);
                var count = liveIn[block.Id].Count;
                liveIn[block.Id].UnionWith(live);
                changed |= liveIn[block.Id].Count != count;
            }
        }
        while (changed);

        // Constants have no type here, because the instructions that use them contain them.
        return pauses.ToDictionary(id => id, id => LiveOut(blocks[id])
            .Where(value => types.ContainsKey(value) && !parameters.Contains(value))
            .Order()
            .Select(value => (value, types[value]))
            .ToList());

        HashSet<int> LiveOut(MirBasicBlock block)
        {
            var live = new HashSet<int>();
            foreach (var successor in MirValues.Successors(block.Terminator))
            {
                live.UnionWith(liveIn[successor]);
                foreach (var phi in blocks[successor].Phis)
                    live.Add(phi.Sources[block.Id]);
            }
            return live;
        }
    }

    /// <summary>Assigns each value a field of the frame. Pauses reuse each other's.</summary>
    private List<(int Value, ScalarType Type, int Offset)> Locate(IEnumerable<(int Value, ScalarType Type)> values)
    {
        var (references, numbers) = (0, frame.ReferenceCount);
        return values
            .Select(value => (value.Value, value.Type,
                ObjectType.FieldsOffset + 8 * (value.Type == ScalarType.Reference ? references++ : numbers++)))
            .ToList();
    }

    /// <summary>The first block has to be the entry, so what is there now moves.</summary>
    private void RenameEntry(int start)
    {
        var entry = blocks[0];
        foreach (var successor in MirValues.Successors(entry.Terminator).Distinct())
        {
            var block = blocks[successor];
            blocks[successor] = block with { Predecessors = block.Predecessors.Select(id => id == 0 ? start : id).ToArray() };
            foreach (var phi in block.Phis)
            {
                if (phi.Sources.Remove(0, out var value))
                    phi.Sources.Add(start, value);
            }
        }
        blocks[start] = entry with { Id = start };
        blocks.Remove(0);
    }

    /// <summary>Keeps values and returns where the function pauses. The block that did so now goes on from there.</summary>
    private void SplitPause(int resumed, int state, IReadOnlyList<(int Value, ScalarType Type, int Offset)> kept)
    {
        var block = blocks[resumed];
        var origin = blocks[block.Predecessors.Single()];
        var position = block.TerminatorOffset;
        var pause = nextBlock++;
        var branch = (MirBranch)origin.Terminator;
        blocks[origin.Id] = origin with { Terminator = branch with { TrueTarget = pause } };

        var last = pause;
        IReadOnlyList<int> lastPredecessors = [origin.Id];
        if (kept.Count != 0)
        {
            var allocate = nextBlock++;
            last = nextBlock++;
            lastPredecessors = [pause, allocate];

            // The first pause creates the frame, and the others reuse it.
            var existing = nextValue++;
            var nothing = nextValue++;
            var isMissing = nextValue++;
            Add(pause, [origin.Id], position, new MirBranch(isMissing, allocate, last),
                new MirLoad(existing, AddressOf(closure.FrameField), ScalarType.Reference),
                new MirConstant(nothing, 0, ScalarType.Reference),
                new MirBinary(isMissing, MirBinaryOperator.Equal, existing, nothing, ScalarType.Reference));
            var typeIndex = nextValue++;
            var created = nextValue++;
            Add(allocate, [pause], position, new MirGoto(last),
                new MirConstant(typeIndex, frameTypeIndex, ScalarType.Long),
                new MirAllocateObject(created, frame, typeIndex),
                new MirStore(AddressOf(closure.FrameField), created, ScalarType.Reference));
        }

        var stores = new List<MirInstruction>();
        var target = nextValue++;
        if (kept.Count != 0)
            stores.Add(new MirLoad(target, AddressOf(closure.FrameField), ScalarType.Reference));
        foreach (var (value, type, offset) in kept)
            stores.Add(new MirStore(new MirAddress(target, null, 1, offset), value, type));

        // References that an earlier pause left behind would keep objects alive.
        var unused = nextValue++;
        stores.Add(new MirConstant(unused, 0, ScalarType.Reference));
        for (var index = kept.Count(value => value.Type == ScalarType.Reference); kept.Count != 0 && index < frame.ReferenceCount; index++)
            stores.Add(new MirStore(new MirAddress(target, null, 1, ObjectType.FieldsOffset + 8 * index), unused, ScalarType.Reference));
        var number = nextValue++;
        stores.Add(new MirConstant(number, (ulong)state, ScalarType.Int));
        stores.Add(new MirStore(AddressOf(closure.StateField), number, ScalarType.Int));
        Add(last, lastPredecessors, position, new MirReturn([]), [.. stores]);

        var source = nextValue++;
        IEnumerable<MirInstruction> loads = kept.Count == 0 ? [] :
        [
            new MirLoad(source, AddressOf(closure.FrameField), ScalarType.Reference),
            .. kept.Select(value => new MirLoad(value.Value, new MirAddress(source, null, 1, value.Offset), value.Type)),
        ];
        blocks[resumed] = block with
        {
            Instructions = [.. loads.Select(load => new LocatedMirInstruction(load, position)), .. block.Instructions],
        };
    }

    /// <summary>Starts with a chain of tests that finds the place to go on from.</summary>
    private void AddDispatch(int start, IReadOnlyList<int> resumed)
    {
        var position = blocks[start].TerminatorOffset;
        var state = nextValue++;
        var id = 0;
        IReadOnlyList<int> predecessors = [];
        IEnumerable<MirInstruction> load = [new MirLoad(state, AddressOf(closure.StateField), ScalarType.Int)];
        for (var number = 0; number < resumed.Count; number++)
        {
            var target = number == 0 ? start : resumed[number - 1];
            var next = number == resumed.Count - 1 ? resumed[number] : nextBlock++;
            var expected = nextValue++;
            var isHere = nextValue++;
            Add(id, predecessors, position, new MirBranch(isHere, target, next),
            [
                .. load,
                new MirConstant(expected, (ulong)number, ScalarType.Int),
                new MirBinary(isHere, MirBinaryOperator.Equal, state, expected, ScalarType.Int),
            ]);
            blocks[target] = blocks[target] with { Predecessors = [id] };
            if (number == resumed.Count - 1)
                blocks[next] = blocks[next] with { Predecessors = [id] };
            load = [];
            predecessors = [id];
            id = next;
        }
    }

    private static MirAddress AddressOf(Field field) => new(Self, null, 1, ObjectType.FieldsOffset + field.Offset);

    private void Add(int id, IReadOnlyList<int> predecessors, int position, MirTerminator terminator, params MirInstruction[] instructions) =>
        blocks.Add(id, new MirBasicBlock(
            id, [], instructions.Select(instruction => new LocatedMirInstruction(instruction, position)).ToArray(),
            predecessors, terminator, position));
}
