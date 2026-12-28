namespace Ava.Compiler;

/// <summary>
/// Lets a block jump over the next one if it is known where that one goes from here. That is common after matching: one
/// path creates 'None' and the other 'Some', and what comes next asks which it is.
/// </summary>
internal static class JumpThreading
{
    public static IReadOnlyList<MirBasicBlock> Run(IReadOnlyList<MirBasicBlock> blocks, Optimizer.Context context) =>
        new Threader(blocks, context).Run();

    private sealed class Threader
    {
        private readonly IReadOnlyList<MirBasicBlock> source;
        private readonly IReadOnlySet<int> pauses;
        private readonly Dictionary<int, MirBasicBlock> blocks;
        private readonly Dictionary<int, MirConstant> constants = [];
        private readonly List<int> added = [];
        private int nextValue;
        private int nextBlock;

        public Threader(IReadOnlyList<MirBasicBlock> source, Optimizer.Context context)
        {
            this.source = source;
            pauses = context.Pauses;
            blocks = source.ToDictionary(block => block.Id);
            nextBlock = blocks.Keys.Max() + 1;
            nextValue = context.ParameterCount;
            foreach (var block in source)
            {
                foreach (var phi in block.Phis)
                    nextValue = Math.Max(nextValue, phi.Destination + 1);
                foreach (var (instruction, _) in block.Instructions)
                {
                    foreach (var (value, _) in MirValues.Definitions(instruction))
                        nextValue = Math.Max(nextValue, value + 1);
                    if (instruction is MirConstant constant)
                        constants.Add(constant.Destination, constant);
                }
            }
        }

        public IReadOnlyList<MirBasicBlock> Run()
        {
            var candidates = source.Where(IsOnlyTest).Select(block => block.Id).ToArray();
            if (candidates.Length == 0)
                return source;

            // The sources of phis change in place.
            foreach (var block in source.Where(block => block.Phis.Count != 0))
                blocks[block.Id] = block with { Phis = [.. block.Phis.Select(phi => phi with { Sources = new Dictionary<int, int>(phi.Sources) })] };
            var dominators = new Dominators(source);
            var changed = false;
            foreach (var id in candidates)
            {
                // Going into a loop at another place than its start would hide it from other passes. Its start is also
                // the only block whose own values can come back to it. Each change can make a block such a start.
                if (!blocks.TryGetValue(id, out var block) || !IsOnlyTest(block) || block.Predecessors.Any(predecessor => dominators.Dominates(id, predecessor)) ||
                    !Thread(block))
                    continue;
                changed = true;
                dominators = new Dominators(CurrentBlocks());
            }
            return changed ? CurrentBlocks() : source;
        }

        private IReadOnlyList<MirBasicBlock> CurrentBlocks() =>
            [.. source.Select(block => block.Id).Concat(added).Where(blocks.ContainsKey).Select(id => blocks[id])];

        /// <summary>Whether the block does nothing but find out where to go, from phis and constants.</summary>
        private bool IsOnlyTest(MirBasicBlock block) =>
            block.Terminator is MirBranch branch && branch.TrueTarget != branch.FalseTarget && block.Phis.Count != 0 && !pauses.Contains(block.Id) &&
            !pauses.Contains(branch.TrueTarget) && !pauses.Contains(branch.FalseTarget) &&
            block.Instructions.All(located => located.Instruction is MirConstant or MirUnary or MirBinary or MirConversion) &&
            block.Instructions.Count(located => located.Instruction is not MirConstant) <= 3;

        private bool Thread(MirBasicBlock block)
        {
            var branch = (MirBranch)block.Terminator;

            // What the block's values are in the blocks that go around it.
            var copies = new Dictionary<int, Dictionary<int, int>>();
            foreach (var predecessor in block.Predecessors)
            {
                if (pauses.Contains(predecessor) || blocks[predecessor].Terminator is MirBranch { TrueTarget: var first, FalseTarget: var second } && first == second)
                    continue;
                if (Evaluate(block, predecessor) is not { } values || !values.TryGetValue(branch.Condition, out var condition) || condition is not ulong result)
                    continue;

                var target = result != 0 ? branch.TrueTarget : branch.FalseTarget;
                var id = nextBlock++;
                var names = new Dictionary<int, int>();
                var instructions = new List<LocatedMirInstruction>();
                foreach (var phi in block.Phis)
                    names.Add(phi.Destination, phi.Sources[predecessor]);
                foreach (var (instruction, offset) in block.Instructions)
                {
                    var (value, type) = MirValues.Definitions(instruction).Single();
                    var constant = new MirConstant(nextValue++, values[value]!.Value, type);
                    instructions.Add(new LocatedMirInstruction(constant, offset));
                    constants.Add(constant.Destination, constant);
                    names.Add(value, constant.Destination);
                }
                blocks.Add(id, new MirBasicBlock(id, [], instructions, [predecessor], new MirGoto(target), block.TerminatorOffset));
                added.Add(id);
                copies.Add(id, names);

                blocks[predecessor] = blocks[predecessor] with { Terminator = Redirect(blocks[predecessor].Terminator, block.Id, id) };
                foreach (var phi in blocks[target].Phis)
                    phi.Sources.Add(id, names.GetValueOrDefault(phi.Sources[block.Id], phi.Sources[block.Id]));
                blocks[target] = blocks[target] with { Predecessors = [.. blocks[target].Predecessors, id] };
                RemoveEdge(predecessor, block.Id);
            }
            if (copies.Count == 0)
                return false;
            RemoveUnreachable();
            foreach (var value in copies.Values.First().Keys)
                Rename(value, block, copies);
            return true;
        }

        /// <summary>What the values are if control comes from this block. Returns null if some instruction gives no constant.</summary>
        private Dictionary<int, ulong?>? Evaluate(MirBasicBlock block, int predecessor)
        {
            var values = new Dictionary<int, ulong?>();
            foreach (var phi in block.Phis)
                values.Add(phi.Destination, constants.TryGetValue(phi.Sources[predecessor], out var constant) ? constant.Value : null);
            foreach (var (instruction, _) in block.Instructions)
            {
                var result = instruction is MirConstant own ? own.Value : ConstantEvaluator.Evaluate(
                    instruction, value => values.TryGetValue(value, out var known) ? known : constants.TryGetValue(value, out var other) ? other.Value : null);
                if (result is null)
                    return null;
                values.Add(MirValues.Definitions(instruction).Single().Value, result);
            }
            return values;
        }

        private static MirTerminator Redirect(MirTerminator terminator, int from, int to) => terminator is MirBranch branch
            ? branch with { TrueTarget = branch.TrueTarget == from ? to : branch.TrueTarget, FalseTarget = branch.FalseTarget == from ? to : branch.FalseTarget }
            : new MirGoto(to);

        private void RemoveEdge(int from, int to)
        {
            blocks[to] = blocks[to] with { Predecessors = [.. blocks[to].Predecessors.Where(predecessor => predecessor != from)] };
            foreach (var phi in blocks[to].Phis)
                phi.Sources.Remove(from);
        }

        /// <summary>Removes the blocks that nothing leads to any more. They can be loops, which lead to themselves.</summary>
        private void RemoveUnreachable()
        {
            var reached = new HashSet<int> { source[0].Id };
            var pending = new Stack<int>(reached);
            while (pending.TryPop(out var id))
            {
                foreach (var successor in MirValues.Successors(blocks[id].Terminator).Where(reached.Add))
                    pending.Push(successor);
            }
            foreach (var id in blocks.Keys.Where(id => !reached.Contains(id)).ToArray())
            {
                foreach (var successor in MirValues.Successors(blocks[id].Terminator).Where(reached.Contains).Distinct())
                    RemoveEdge(id, successor);
                blocks.Remove(id);
            }
        }

        /// <summary>
        /// The block no longer comes before all uses of its values, so these now depend on the way that control took. Adds
        /// a phi where such ways meet. Some may always get the same value, which <see cref="CopyPropagation"/> removes.
        /// </summary>
        private void Rename(int value, MirBasicBlock origin, Dictionary<int, Dictionary<int, int>> copies)
        {
            var type = origin.Phis.Where(phi => phi.Destination == value).Select(phi => (ScalarType?)phi.Type).SingleOrDefault() ??
                origin.Instructions.SelectMany(located => MirValues.Definitions(located.Instruction)).Single(definition => definition.Value == value).Type;
            var starts = new Dictionary<int, int>();
            var unfinished = new Stack<(int Block, MirPhi Phi)>();
            var phis = new List<(int Block, MirPhi Phi)>();
            foreach (var (id, block) in blocks.ToArray())
            {
                if (id == origin.Id || copies.ContainsKey(id))
                    continue;
                foreach (var phi in block.Phis)
                {
                    foreach (var (predecessor, _) in phi.Sources.Where(source => source.Value == value).ToArray())
                        phi.Sources[predecessor] = FindAtEnd(predecessor);
                }
                if (block.Instructions.Any(located => MirValues.Uses(located.Instruction).Contains(value)) || MirValues.Uses(block.Terminator).Contains(value))
                {
                    var name = FindAtStart(id);
                    blocks[id] = MirValues.ReplaceUses(blocks[id] with { Phis = [] }, used => used == value ? name : used) with { Phis = block.Phis };
                }
            }
            while (unfinished.TryPop(out var item))
            {
                foreach (var predecessor in blocks[item.Block].Predecessors)
                    item.Phi.Sources.Add(predecessor, FindAtEnd(predecessor));
            }
            foreach (var (id, phi) in phis)
                blocks[id] = blocks[id] with { Phis = [.. blocks[id].Phis, phi] };

            int FindAtEnd(int id) => id == origin.Id ? value : copies.TryGetValue(id, out var names) ? names[value] : FindAtStart(id);

            int FindAtStart(int id)
            {
                var way = new List<int>();
                int name;
                while (!starts.TryGetValue(id, out name))
                {
                    way.Add(id);
                    if (blocks[id].Predecessors is [var only])
                    {
                        if (only == origin.Id || copies.ContainsKey(only))
                        {
                            name = FindAtEnd(only);
                            break;
                        }
                        id = only;
                        continue;
                    }
                    name = nextValue++;
                    var phi = new MirPhi(name, type, []);
                    phis.Add((id, phi));
                    unfinished.Push((id, phi));
                    break;
                }
                foreach (var passed in way)
                    starts[passed] = name;
                return name;
            }
        }
    }
}
