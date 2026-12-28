namespace Ava.Compiler;

/// <summary>
/// Turns the fields of objects that nothing outside the function can see into plain values, so that the objects need not
/// be created. After inlining, that is common for lambdas, the variables that they share, enumerators, and builders.
/// </summary>
internal static class ObjectSplitting
{
    /// <returns>The same blocks if there is no such object. Otherwise there can be more of them now, because one held the other.</returns>
    public static IReadOnlyList<MirBasicBlock> Run(IReadOnlyList<MirBasicBlock> blocks, Optimizer.Context context)
    {
        var objects = FindObjects(blocks);
        return objects.Count == 0 ? blocks : new Splitter(blocks, context, objects).Run();
    }

    private sealed class SplitObject(int typeIndex)
    {
        public int TypeIndex => typeIndex;
        public Dictionary<int, ScalarType> Fields { get; } = [];
    }

    /// <summary>The objects whose reference only serves to use their fields and to compare it.</summary>
    private static Dictionary<int, SplitObject> FindObjects(IReadOnlyList<MirBasicBlock> blocks)
    {
        var objects = blocks.SelectMany(block => block.Instructions).Select(located => located.Instruction).OfType<MirAllocateObject>()
            .ToDictionary(allocation => allocation.Destination, allocation => new SplitObject(allocation.TypeIndex));
        if (objects.Count == 0)
            return objects;
        foreach (var block in blocks)
        {
            foreach (var value in block.Phis.SelectMany(phi => phi.Sources.Values).Concat(MirValues.Uses(block.Terminator)))
                objects.Remove(value);
            foreach (var (instruction, _) in block.Instructions)
            {
                switch (instruction)
                {
                    case MirLoad load:
                        AddField(load.Address, load.Type);
                        break;
                    case MirStore store:
                        AddField(store.Address, store.Type);
                        objects.Remove(store.Value);
                        break;
                    case MirBinary { Operator: MirBinaryOperator.Equal or MirBinaryOperator.NotEqual }:
                        break;
                    default:
                        foreach (var value in MirValues.Uses(instruction))
                            objects.Remove(value);
                        break;
                }
            }
        }
        foreach (var (value, _) in objects.Where(item => HasOverlap(item.Value)).ToArray())
            objects.Remove(value);
        return objects;

        void AddField(MirAddress address, ScalarType type)
        {
            if (address.Index is int index)
                objects.Remove(index);
            if (objects.TryGetValue(address.Base, out var target) && (address.Index is not null || !target.Fields.TryAdd(address.Displacement, type) && target.Fields[address.Displacement] != type))
                objects.Remove(address.Base);
        }
    }

    /// <summary>Fields can share bytes, and then writing one changes the other.</summary>
    private static bool HasOverlap(SplitObject target)
    {
        var end = 0;
        foreach (var (offset, type) in target.Fields.OrderBy(field => field.Key))
        {
            if (offset < end)
                return true;
            end = offset + type.Size();
        }
        return false;
    }

    private sealed class Splitter
    {
        private readonly IReadOnlyList<MirBasicBlock> source;
        private readonly Dictionary<int, MirBasicBlock> blocks;
        private readonly Dictionary<int, SplitObject> objects;

        // What each field holds at the end of the blocks that change it, and at the start of others.
        private readonly Dictionary<(int Block, int Object, int Offset), int> ends = [];
        private readonly Dictionary<(int Block, int Object, int Offset), int> starts = [];
        private readonly Stack<(int Block, int Object, int Offset, MirPhi Phi)> unfinished = new();
        private readonly Dictionary<int, List<MirPhi>> phis = [];
        private readonly Dictionary<int, int> replacements = [];
        private int nextValue;

        public Splitter(IReadOnlyList<MirBasicBlock> source, Optimizer.Context context, Dictionary<int, SplitObject> objects)
        {
            this.source = source;
            this.objects = objects;
            blocks = source.ToDictionary(block => block.Id);
            nextValue = source
                .SelectMany(block => block.Phis.Select(phi => phi.Destination)
                    .Concat(block.Instructions.SelectMany(located => MirValues.Definitions(located.Instruction)).Select(definition => definition.Value)))
                .Append(context.ParameterCount - 1).Max() + 1;
        }

        public IReadOnlyList<MirBasicBlock> Run()
        {
            // The ends of all blocks must be known before looking for what a block starts with.
            var changed = source.Select(RemoveObjects).ToArray();
            foreach (var (block, loads) in changed)
            {
                foreach (var (value, target, offset) in loads)
                    replacements.Add(value, FindAtStart(block.Id, target, offset));
            }
            while (unfinished.TryPop(out var item))
            {
                foreach (var predecessor in blocks[item.Block].Predecessors)
                    item.Phi.Sources.Add(predecessor, FindAtEnd(predecessor, item.Object, item.Offset));
            }
            return [.. changed.Select(item => MirValues.ReplaceUses(
                item.Block with { Phis = [.. item.Block.Phis, .. phis.GetValueOrDefault(item.Block.Id, [])] }, Resolve))];
        }

        /// <summary>Removes the objects and their loads and stores. Returns the loads of what the block starts with.</summary>
        private (MirBasicBlock Block, List<(int Value, int Object, int Offset)> Loads) RemoveObjects(MirBasicBlock block)
        {
            var instructions = new List<LocatedMirInstruction>(block.Instructions.Count);
            var loads = new List<(int, int, int)>();
            foreach (var located in block.Instructions)
            {
                switch (located.Instruction)
                {
                    case MirAllocateObject allocation when objects.TryGetValue(allocation.Destination, out var target):
                        foreach (var (offset, type) in target.Fields.Where(field => field.Key != 0))
                        {
                            instructions.Add(located with { Instruction = new MirConstant(nextValue, 0, type) });
                            ends[(block.Id, allocation.Destination, offset)] = nextValue++;
                        }
                        break;
                    case MirStore store when objects.ContainsKey(store.Address.Base):
                        ends[(block.Id, store.Address.Base, store.Address.Displacement)] = store.Value;
                        break;
                    case MirLoad { Address: { Base: var from, Displacement: var offset } } load when objects.TryGetValue(from, out var target):
                        if (offset == 0)
                            replacements.Add(load.Destination, target.TypeIndex);
                        else if (ends.TryGetValue((block.Id, from, offset), out var content))
                            replacements.Add(load.Destination, content);
                        else
                            loads.Add((load.Destination, from, offset));
                        break;
                    case MirBinary { Left: var left, Right: var right } comparison when objects.ContainsKey(left) || objects.ContainsKey(right):
                    {
                        // Nothing else refers to the object, not even null.
                        var isTrue = left == right == (comparison.Operator == MirBinaryOperator.Equal);
                        instructions.Add(located with { Instruction = new MirConstant(comparison.Destination, isTrue ? 1UL : 0, ScalarType.Bool) });
                        break;
                    }
                    default:
                        instructions.Add(located);
                        break;
                }
            }
            return (block with { Instructions = instructions }, loads);
        }

        private int FindAtEnd(int block, int target, int offset) =>
            ends.TryGetValue((block, target, offset), out var content) ? content : FindAtStart(block, target, offset);

        /// <summary>All ways to where an object is used go through where it is created, so this never gets to the entry.</summary>
        private int FindAtStart(int block, int target, int offset)
        {
            var way = new List<int>();
            int content;
            while (!starts.TryGetValue((block, target, offset), out content))
            {
                way.Add(block);
                if (blocks[block].Predecessors is [var only])
                {
                    if (ends.TryGetValue((only, target, offset), out content))
                        break;
                    block = only;
                    continue;
                }
                content = nextValue++;
                var phi = new MirPhi(content, objects[target].Fields[offset], []);
                if (!phis.TryGetValue(block, out var added))
                    phis.Add(block, added = []);
                added.Add(phi);
                unfinished.Push((block, target, offset, phi));
                break;
            }
            foreach (var passed in way)
                starts[(passed, target, offset)] = content;
            return content;
        }

        /// <summary>A field can hold what was loaded from another one.</summary>
        private int Resolve(int value)
        {
            while (replacements.TryGetValue(value, out var next))
                value = next;
            return value;
        }
    }
}
