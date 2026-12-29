namespace Ava.Compiler;

/// <summary>Moves what gives the same in every pass of a loop to before the loop.</summary>
internal static class LoopInvariants
{
    public static IReadOnlyList<MirBasicBlock> Run(IReadOnlyList<MirBasicBlock> blocks, Optimizer.Context context) =>
        new Mover(blocks, context).Run();

    private sealed class Mover
    {
        private readonly IReadOnlyList<MirBasicBlock> source;
        private readonly Optimizer.Context context;
        private readonly Dictionary<int, MirBasicBlock> blocks;
        private readonly Dominators dominators;
        private readonly (int Header, HashSet<int> Blocks)[] loops;

        // The blocks as they will be in the function, and so that each comes after those that dominate it.
        private readonly List<int> layout;
        private readonly List<int> order;

        // The block that defines each value, except parameters.
        private readonly Dictionary<int, int> homes = [];
        private readonly Dictionary<int, MirConstant> constants = [];
        private readonly HashSet<int> statics = [];

        // What is certainly an array, and not null.
        private readonly HashSet<int> arrays;

        // How each object is used, and in which blocks before anything moved. Now that can be earlier.
        private readonly Dictionary<int, List<(int Block, TypeDefinition? Owner, bool IsLength)>> accesses = [];
        private int nextValue;
        private bool hasChanged;

        public Mover(IReadOnlyList<MirBasicBlock> source, Optimizer.Context context)
        {
            this.source = source;
            this.context = context;
            blocks = source.ToDictionary(block => block.Id);
            dominators = new Dominators(source);
            loops = [.. dominators.FindLoops(blocks)];
            layout = [.. source.Select(block => block.Id)];
            order = [.. dominators.Order];
            nextValue = context.ParameterCount;
            arrays = [.. context.Arrays];
        }

        public IReadOnlyList<MirBasicBlock> Run()
        {
            if (loops.Length == 0)
                return source;
            foreach (var block in source)
            {
                foreach (var phi in block.Phis)
                    AddHome(phi.Destination, block.Id);
                foreach (var (instruction, _) in block.Instructions)
                {
                    foreach (var (value, _) in MirValues.Definitions(instruction))
                        AddHome(value, block.Id);
                    Learn(instruction, block.Id);
                }
            }
            FindArrayPhis();
            foreach (var (header, members) in loops)
                MoveOut(header, members);
            return hasChanged ? [.. layout.Select(id => blocks[id])] : source;
        }

        private void AddHome(int value, int block)
        {
            homes.Add(value, block);
            nextValue = Math.Max(nextValue, value + 1);
        }

        private void Learn(MirInstruction instruction, int block)
        {
            switch (instruction)
            {
                case MirConstant constant:
                    constants.Add(constant.Destination, constant);
                    break;
                case MirSymbolAddress address:
                    statics.Add(address.Destination);
                    break;
                case MirAllocateArray allocation:
                    arrays.Add(allocation.Destination);
                    break;
                case MirCall { ReturnType: ArrayType } call:
                    arrays.Add(call.Destinations[0]);
                    break;
                case MirLoad load:
                    if (load.IsArray)
                        arrays.Add(load.Destination);
                    if (load.Memory != MirMemory.Shared)
                        AddAccess(load.Address.Base, (block, load.Owner, IsLength(load)));
                    break;
                case MirStore { IsStatic: false } store:
                    AddAccess(store.Address.Base, (block, store.Owner, false));
                    break;
            }
        }

        /// <summary>Finds the phis that only get arrays, which can come from each other.</summary>
        private void FindArrayPhis()
        {
            var phis = source.SelectMany(block => block.Phis).Where(phi => phi.Type == ScalarType.Reference).ToDictionary(phi => phi.Destination);
            int[] others;
            do
            {
                others = [.. phis.Values.Where(phi => phi.Sources.Values.Any(value => !arrays.Contains(value) && !phis.ContainsKey(value))).Select(phi => phi.Destination)];
                foreach (var value in others)
                    phis.Remove(value);
            }
            while (others.Length != 0);
            arrays.UnionWith(phis.Keys);
        }

        private void AddAccess(int start, (int, TypeDefinition?, bool) access)
        {
            if (!accesses.TryGetValue(start, out var list))
                accesses.Add(start, list = []);
            list.Add(access);
        }

        private static bool IsLength(MirLoad load) =>
            load is { Memory: MirMemory.Fixed, Type: ScalarType.Int, Address: { Index: null, Displacement: ArrayType.LengthOffset } };

        private void MoveOut(int header, HashSet<int> members)
        {
            // Keeping more values while an async function pauses costs more than it saves.
            var outside = blocks[header].Predecessors.Where(predecessor => !members.Contains(predecessor)).ToArray();
            if (header == source[0].Id || outside.Any(context.Pauses.Contains) || members.Any(context.Pauses.Contains))
                return;

            var changes = members.SelectMany(member => blocks[member].Instructions)
                .Select(located => located.Instruction)
                .Where(instruction => instruction is MirStore || MirValues.IsBarrier(instruction))
                .ToArray();
            var moved = new List<LocatedMirInstruction>();
            var movedValues = new HashSet<int>();
            var remaining = new List<MirBasicBlock>();
            foreach (var member in order.Where(members.Contains))
            {
                var stays = new List<LocatedMirInstruction>();

                // What the loop starts with may also panic outside, because that is what every way into the loop does next.
                var isStart = member == header;
                foreach (var located in blocks[member].Instructions)
                {
                    if (!CanMove(located.Instruction, member, isStart))
                    {
                        isStart = isStart && (located.Instruction is MirSafepoint || !DeadCode.HasEffect(located.Instruction, constants.GetValueOrDefault));
                        stays.Add(located);
                        continue;
                    }
                    moved.Add(located);
                    movedValues.UnionWith(MirValues.Definitions(located.Instruction).Select(definition => definition.Value));
                }
                if (stays.Count != blocks[member].Instructions.Count)
                    remaining.Add(blocks[member] with { Instructions = stays });
            }

            // Constants take no instruction of their own, so they only move along with what uses them.
            if (moved.All(located => located.Instruction is MirConstant))
                return;
            foreach (var block in remaining)
                blocks[block.Id] = block;
            var place = FindEntrance(header, outside, moved[^1].SourceOffset);
            blocks[place] = blocks[place] with { Instructions = [.. blocks[place].Instructions, .. moved] };
            foreach (var value in movedValues)
                homes[value] = place;
            hasChanged = true;

            bool CanMove(MirInstruction instruction, int block, bool canPanic) => MirValues.Uses(instruction).All(IsFixed) && instruction switch
            {
                MirLoad load => IsSame(load) && Exists(load, block),
                MirConstant or MirSymbolAddress or MirUnary or MirBinary or MirConversion or MirScale or MirOverlay =>
                    canPanic || !DeadCode.HasEffect(instruction, constants.GetValueOrDefault),
                MirBoundsCheck => canPanic,
                _ => false,
            };

            bool IsFixed(int value) => movedValues.Contains(value) || !homes.TryGetValue(value, out var home) || !members.Contains(home);

            // Where an element is depends on a check of the index, which stays in the loop.
            bool IsSame(MirLoad load) => load.Memory switch
            {
                MirMemory.Fixed => true,
                MirMemory.Ordinary => load.Address.Index is null && !changes.Any(MemoryArea.Of(load).MayChangeAt),
                _ => false,
            };

            // A branch in the loop may find out that the object is not null, or that it has this field. So this must be
            // the header, which always runs, or the object must have been used in the same way before.
            bool Exists(MirLoad load, int block)
            {
                var start = load.Address.Base;
                if (block == header)
                    return true;
                if (load.Address.Index is not null)
                    return false;
                return statics.Contains(start) || (IsLength(load) && arrays.Contains(start)) ||
                    accesses[start].Any(access => dominators.Dominates(access.Block, header) &&
                        (IsLength(load) ? access.IsLength : load.Owner is not null && access.Owner == load.Owner));
            }
        }

        /// <summary>Returns the block that every way into the loop goes through last, and adds one if there is none.</summary>
        private int FindEntrance(int header, int[] outside, int sourceOffset)
        {
            if (outside is [var only] && blocks[only].Terminator is MirGoto)
                return only;

            var entrance = blocks.Keys.Max() + 1;
            var (inner, phis) = (new List<MirPhi>(), new List<MirPhi>());
            foreach (var phi in blocks[header].Phis)
            {
                var value = phi.Sources[outside[0]];
                if (outside.Any(block => phi.Sources[block] != value))
                {
                    value = nextValue++;
                    phis.Add(new MirPhi(value, phi.Type, outside.ToDictionary(block => block, block => phi.Sources[block])));
                    homes.Add(value, entrance);
                }
                var sources = phi.Sources.Where(source => !outside.Contains(source.Key)).ToDictionary();
                sources.Add(entrance, value);
                inner.Add(phi with { Sources = sources });
            }
            blocks[header] = blocks[header] with { Phis = inner, Predecessors = [entrance, .. blocks[header].Predecessors.Except(outside)] };
            blocks.Add(entrance, new MirBasicBlock(entrance, phis, [], outside, new MirGoto(header), sourceOffset));
            foreach (var block in outside)
            {
                blocks[block] = blocks[block] with
                {
                    Terminator = blocks[block].Terminator switch
                    {
                        MirBranch branch => branch with { TrueTarget = Redirect(branch.TrueTarget), FalseTarget = Redirect(branch.FalseTarget) },
                        _ => new MirGoto(entrance),
                    },
                };
            }
            order.Insert(order.IndexOf(header), entrance);
            layout.Insert(layout.IndexOf(header), entrance);
            foreach (var (_, members) in loops.Where(loop => loop.Header != header && loop.Blocks.Contains(header)))
                members.Add(entrance);
            return entrance;

            int Redirect(int target) => target == header ? entrance : target;
        }
    }
}
