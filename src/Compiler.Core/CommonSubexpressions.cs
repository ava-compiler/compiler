namespace Ava.Compiler;

/// <summary>
/// Uses the first result again where something is calculated, checked, or loaded a second time. That is only so
/// where every way to the second place goes through the first one. A load can also use what was stored before.
/// </summary>
internal static class CommonSubexpressions
{
    public static IReadOnlyList<MirBasicBlock> Run(IReadOnlyList<MirBasicBlock> blocks, Optimizer.Context context) =>
        new Finder(blocks, context.Pauses).Run();

    private sealed class Finder
    {
        private readonly IReadOnlyList<MirBasicBlock> source;
        private readonly Dictionary<int, MirBasicBlock> blocks;
        private readonly Dominators dominators;
        private readonly MemoryVersions memory;

        // For each calculation, with the version of the memory that it reads, the last block that needed it, and its result there.
        private readonly Dictionary<(MirInstruction Calculation, int Version), (int Block, int Value)> known = [];

        // What to use instead of values that are calculated again.
        private readonly Dictionary<int, int> replacements = [];

        // The first of several constants or addresses that are the same. All of them stay, because having them costs nothing.
        private readonly Dictionary<int, int> equals = [];
        private readonly Dictionary<object, int> firsts = [];

        public Finder(IReadOnlyList<MirBasicBlock> source, IReadOnlySet<int> pauses)
        {
            this.source = source;
            blocks = source.ToDictionary(block => block.Id);
            dominators = new Dominators(source);
            memory = new MemoryVersions(blocks, dominators.Order, pauses);
        }

        public IReadOnlyList<MirBasicBlock> Run()
        {
            var removed = new HashSet<MirInstruction>(ReferenceEqualityComparer.Instance);
            foreach (var id in dominators.Order)
            {
                memory.Enter(id);
                foreach (var (instruction, _) in blocks[id].Instructions)
                {
                    if (IsKnown(instruction, id))
                        removed.Add(instruction);
                    memory.Pass(instruction);
                    if (instruction is MirStore { Memory: MirMemory.Ordinary, IsStatic: false } store)
                    {
                        var load = new MirLoad(0, store.Address, store.Type, Owner: store.Owner);
                        if (memory.VersionFor(load) is int version)
                            known[(Normalize(load), version)] = (id, Resolve(store.Value));
                    }
                }
            }
            if (removed.Count == 0)
                return source;
            return [.. source.Select(block => MirValues.ReplaceUses(
                block with { Instructions = [.. block.Instructions.Where(located => !removed.Contains(located.Instruction))] },
                Resolve))];
        }

        private bool IsKnown(MirInstruction instruction, int block)
        {
            switch (instruction)
            {
                case MirConstant constant:
                    AddEqual(constant.Destination, constant.Value);
                    return false;
                case MirSymbolAddress address:
                    AddEqual(address.Destination, address.Symbol);
                    return false;
                case MirUnary or MirBinary or MirConversion or MirScale:
                    return Find(instruction, 0, block, MirValues.Definitions(instruction).Single().Value);
                case MirBoundsCheck:
                    return Find(instruction, 0, block, 0);
                case MirLoad load:
                    return memory.VersionFor(load) is int version && Find(load, version, block, load.Destination);
                default:
                    return false;
            }
        }

        private bool Find(MirInstruction instruction, int version, int block, int result)
        {
            var calculation = Normalize(instruction);
            if (!TryFind(calculation, out var first) && !(WithCheck(calculation) is { } withCheck && TryFind(withCheck, out first)))
            {
                known[(calculation, version)] = (block, result);
                return false;
            }
            if (instruction is not MirBoundsCheck)
                replacements.Add(result, first);
            return true;

            bool TryFind(MirInstruction wanted, out int value)
            {
                var isKnown = known.TryGetValue((wanted, version), out var found) && dominators.Dominates(found.Block, block);
                value = found.Value;
                return isKnown;
            }
        }

        /// <summary>If a check for overflow passed, the result is also that of the calculation without the check.</summary>
        private static MirInstruction? WithCheck(MirInstruction calculation) => calculation switch
        {
            MirUnary { IsUnchecked: true } unary => unary with { IsUnchecked = false },
            MirBinary { IsUnchecked: true } binary => binary with { IsUnchecked = false },
            MirConversion { IsUnchecked: true } conversion => conversion with { IsUnchecked = false },
            _ => null,
        };

        /// <summary>Makes instructions that do the same the same.</summary>
        private MirInstruction Normalize(MirInstruction instruction)
        {
            var normal = MirValues.ReplaceDefinitions(MirValues.ReplaceUses(instruction, Number), _ => 0);
            return normal switch
            {
                MirBinary binary when binary.Left > binary.Right && !binary.OperandType.IsFloat() && binary.Operator is
                    MirBinaryOperator.Add or MirBinaryOperator.Multiply or MirBinaryOperator.And or MirBinaryOperator.Or or
                    MirBinaryOperator.Xor or MirBinaryOperator.Equal or MirBinaryOperator.NotEqual => binary with { Left = binary.Right, Right = binary.Left },
                MirBoundsCheck check => check with { Kind = default },
                MirLoad load => load with { IsArray = false },
                _ => normal,
            };
        }

        private void AddEqual(int value, object content)
        {
            if (!firsts.TryAdd(content, value))
                equals.Add(value, firsts[content]);
        }

        private int Number(int value)
        {
            value = Resolve(value);
            return equals.GetValueOrDefault(value, value);
        }

        // What replaces a value is never replaced itself.
        private int Resolve(int value) => replacements.GetValueOrDefault(value, value);
    }

    /// <summary>
    /// Numbers the states of each area that is loaded from. If the number is the same in two places, one of which every
    /// way to the other goes through, nothing changed the area between them.
    /// </summary>
    private sealed class MemoryVersions
    {
        private readonly Dictionary<MemoryArea, int> areas = [];
        private readonly Dictionary<int, int[]> versionsAtStart = [];
        private readonly IReadOnlySet<int> pauses;

        // The number that the instruction at which the walk is gives to what it changes.
        private int position;
        private readonly Dictionary<int, int> firstPositions = [];
        private int[] current = [];

        public MemoryVersions(Dictionary<int, MirBasicBlock> blocks, IReadOnlyList<int> order, IReadOnlySet<int> pauses)
        {
            this.pauses = pauses;
            foreach (var (instruction, _) in blocks.Values.SelectMany(block => block.Instructions))
            {
                if (instruction is MirLoad { Memory: MirMemory.Ordinary } load)
                    areas.TryAdd(MemoryArea.Of(load), areas.Count);
            }
            position = 1;
            foreach (var id in order)
            {
                firstPositions.Add(id, position);
                position += blocks[id].Instructions.Count + 1;
            }
            foreach (var (area, index) in areas)
                FindVersions(area, index, blocks, order);
        }

        /// <summary>
        /// Assumes that a block starts with what the block before it left. If there are several that differ, the block has a
        /// version of its own from then on, so each does this at most once.
        /// </summary>
        private void FindVersions(MemoryArea area, int index, Dictionary<int, MirBasicBlock> blocks, IReadOnlyList<int> order)
        {
            var changes = new Dictionary<int, int>();
            foreach (var id in order)
            {
                var last = blocks[id].Instructions.Count - 1;
                while (last >= 0 && !area.MayChangeAt(blocks[id].Instructions[last].Instruction))
                    last--;
                if (last >= 0)
                    changes.Add(id, firstPositions[id] + last);
                else if (pauses.Contains(id))
                    changes.Add(id, -firstPositions[id]);
            }

            var starts = new Dictionary<int, int> { [order[0]] = 0 };
            bool changed;
            do
            {
                changed = false;
                foreach (var id in order.Skip(1))
                {
                    var own = -firstPositions[id];
                    if (starts.TryGetValue(id, out var before) && before == own)
                        continue;
                    int? common = pauses.Contains(id) ? own : null;
                    foreach (var predecessor in blocks[id].Predecessors)
                    {
                        if (!changes.TryGetValue(predecessor, out var version) && !starts.TryGetValue(predecessor, out version))
                            continue;
                        common = common is null || common == version ? version : own;
                    }
                    if (starts.ContainsKey(id) && common == before)
                        continue;
                    starts[id] = common!.Value;
                    changed = true;
                }
            }
            while (changed);
            foreach (var (id, version) in starts)
            {
                if (!versionsAtStart.TryGetValue(id, out var versions))
                    versionsAtStart.Add(id, versions = new int[areas.Count]);
                versions[index] = version;
            }
        }

        public void Enter(int block)
        {
            position = firstPositions[block];
            current = versionsAtStart.GetValueOrDefault(block, []);
        }

        /// <summary>Goes on to the next instruction of the block.</summary>
        public void Pass(MirInstruction instruction)
        {
            if (instruction is MirStore || MirValues.IsBarrier(instruction))
            {
                foreach (var (area, index) in areas)
                {
                    if (area.MayChangeAt(instruction))
                        current[index] = position;
                }
            }
            position++;
        }

        /// <summary>The version of what the load reads here, or null if that can change at any time or if nothing loads it.</summary>
        public int? VersionFor(MirLoad load) => load.Memory switch
        {
            MirMemory.Fixed => 0,
            MirMemory.Ordinary when areas.TryGetValue(MemoryArea.Of(load), out var index) => current[index],
            _ => null,
        };
    }
}
