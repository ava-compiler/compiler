namespace Ava.Compiler;

/// <summary>
/// Copies the test at the start of a loop to its end, so that the loop starts with its body. What the body calculates
/// first then runs whenever the loop does, so <see cref="LoopInvariants"/> can move it out even if it may panic. That is
/// common in tables: 'y * width + x' in a loop over x. Other loops stay as they are, because the copy would only make the
/// code larger: the order of the machine code already saves the jump.
/// </summary>
internal static class LoopInversion
{
    /// <summary>The most instructions to copy.</summary>
    private const int Limit = 8;

    public static IReadOnlyList<MirBasicBlock> Run(IReadOnlyList<MirBasicBlock> blocks, Optimizer.Context context) => Run(blocks, context, isForced: false);

    /// <param name="isForced">Whether to change all loops that allow it, to test this with more of them.</param>
    internal static IReadOnlyList<MirBasicBlock> Run(IReadOnlyList<MirBasicBlock> blocks, Optimizer.Context context, bool isForced)
    {
        // Most functions have no loop, or nothing that can panic besides bounds checks. That is quick to find out.
        if (!blocks.Any(block => block.Predecessors.Count > 1 && block.Terminator is MirBranch) ||
            !isForced && !blocks.Any(block => block.Instructions.Any(located => IsCheckedCalculation(located.Instruction))))
            return blocks;
        var byId = blocks.ToDictionary(block => block.Id);
        var loops = new Dominators(blocks).FindLoops(byId).ToArray();
        return loops.Length == 0 ? blocks : new Inverter(blocks, byId, loops, context, isForced).Run();
    }

    private static bool IsCheckedCalculation(MirInstruction instruction) =>
        instruction is MirUnary or MirBinary or MirConversion && DeadCode.HasEffect(instruction, _ => null);

    private sealed class Inverter
    {
        private readonly IReadOnlyList<MirBasicBlock> source;
        private readonly Dictionary<int, MirBasicBlock> blocks;
        private readonly (int Header, HashSet<int> Blocks)[] loops;
        private readonly Optimizer.Context context;
        private readonly bool isForced;
        private readonly List<int> layout;
        private readonly Dictionary<int, MirConstant> constants = [];
        private int nextValue;
        private int nextBlock;

        public Inverter(
            IReadOnlyList<MirBasicBlock> source, Dictionary<int, MirBasicBlock> blocks, (int Header, HashSet<int> Blocks)[] loops, Optimizer.Context context,
            bool isForced)
        {
            this.source = source;
            this.blocks = blocks;
            this.loops = loops;
            this.context = context;
            this.isForced = isForced;
            layout = [.. source.Select(block => block.Id)];
            nextBlock = layout.Max() + 1;
            nextValue = context.ParameterCount;
            foreach (var constant in source.SelectMany(block => block.Instructions).Select(located => located.Instruction).OfType<MirConstant>())
                constants.Add(constant.Destination, constant);
        }

        public IReadOnlyList<MirBasicBlock> Run()
        {
            var candidates = loops.Where(loop => CanInvert(loop.Header, loop.Blocks)).ToArray();
            if (candidates.Length == 0)
                return source;
            foreach (var block in source)
            {
                // The sources of phis change in place.
                if (block.Phis.Count != 0)
                    blocks[block.Id] = block with { Phis = [.. block.Phis.Select(phi => phi with { Sources = new Dictionary<int, int>(phi.Sources) })] };
                foreach (var phi in block.Phis)
                    nextValue = Math.Max(nextValue, phi.Destination + 1);
                foreach (var (instruction, _) in block.Instructions)
                {
                    foreach (var (value, _) in MirValues.Definitions(instruction))
                        nextValue = Math.Max(nextValue, value + 1);
                }
            }
            foreach (var (header, members) in candidates)
                Invert(header, members);
            return LoopInvariants.Run([.. layout.Select(id => blocks[id])], context);
        }

        /// <summary>Whether the loop starts with a cheap test that can leave it, and does not have one at its end already.</summary>
        private bool CanInvert(int header, HashSet<int> members)
        {
            var block = blocks[header];
            return header != source[0].Id && block.Terminator is MirBranch branch &&
                branch.TrueTarget != header && branch.FalseTarget != header && members.Contains(branch.TrueTarget) != members.Contains(branch.FalseTarget) &&
                !members.Any(context.Pauses.Contains) && !MirValues.Successors(branch).Any(context.Pauses.Contains) &&
                block.Instructions.All(located => CanCopy(located.Instruction)) && block.Instructions.Count(located => IsCopied(located.Instruction)) <= Limit &&
                !block.Predecessors.Any(predecessor => members.Contains(predecessor) && MirValues.Successors(blocks[predecessor].Terminator).Any(target => !members.Contains(target))) &&
                (isForced || StartsWithFixedCheck(blocks[members.Contains(branch.TrueTarget) ? branch.TrueTarget : branch.FalseTarget], members));
        }

        /// <summary>Whether the body starts with a calculation that can panic but is the same in every pass.</summary>
        private bool StartsWithFixedCheck(MirBasicBlock body, HashSet<int> members)
        {
            // Another loop that starts here runs its own start more often.
            if (body.Predecessors.Count != 1)
                return false;
            var defined = members.SelectMany(member => blocks[member].Phis.Select(phi => phi.Destination)
                .Concat(blocks[member].Instructions.SelectMany(located => MirValues.Definitions(located.Instruction)).Select(definition => definition.Value))).ToHashSet();
            var changes = members.SelectMany(member => blocks[member].Instructions).Select(located => located.Instruction)
                .Where(instruction => instruction is MirStore || MirValues.IsBarrier(instruction)).ToArray();
            foreach (var (instruction, _) in body.Instructions)
            {
                var hasEffect = DeadCode.HasEffect(instruction, constants.GetValueOrDefault);
                var isFixed = !MirValues.Uses(instruction).Any(defined.Contains) && instruction switch
                {
                    MirLoad load => load.Memory == MirMemory.Fixed ||
                        load is { Memory: MirMemory.Ordinary, Address.Index: null } && !changes.Any(MemoryArea.Of(load).MayChangeAt),
                    MirConstant or MirSymbolAddress or MirUnary or MirBinary or MirConversion or MirScale or MirBoundsCheck => true,
                    _ => false,
                };
                if (!isFixed && hasEffect)
                    return false;
                if (!isFixed)
                    continue;
                if (hasEffect && instruction is not MirBoundsCheck)
                    return true;
                foreach (var (value, _) in MirValues.Definitions(instruction))
                    defined.Remove(value);
            }
            return false;
        }

        private static bool CanCopy(MirInstruction instruction) => instruction is MirSafepoint or MirConstant or MirSymbolAddress or
            MirUnary or MirBinary or MirConversion or MirScale or MirLoad or MirBoundsCheck;

        /// <summary>The first test comes before the whole loop, so what is the same in every pass need not be copied.</summary>
        private static bool IsCopied(MirInstruction instruction) => instruction is not (MirConstant or MirSymbolAddress);

        private void Invert(int header, HashSet<int> members)
        {
            var first = blocks[header];
            var branch = (MirBranch)first.Terminator;
            var (body, exit) = members.Contains(branch.TrueTarget) ? (branch.TrueTarget, branch.FalseTarget) : (branch.FalseTarget, branch.TrueTarget);
            var ends = first.Predecessors.Where(members.Contains).ToArray();
            var last = nextBlock++;

            var names = new Dictionary<int, int>();
            var phis = new List<MirPhi>();
            foreach (var phi in first.Phis)
            {
                names.Add(phi.Destination, nextValue);
                phis.Add(new MirPhi(nextValue++, phi.Type, ends.ToDictionary(end => end, end => phi.Sources[end])));
                foreach (var end in ends)
                    phi.Sources.Remove(end);
            }
            var copied = first.Instructions.Where(located => IsCopied(located.Instruction)).ToArray();
            foreach (var (value, _) in copied.SelectMany(located => MirValues.Definitions(located.Instruction)))
                names.Add(value, nextValue++);
            blocks.Add(last, new MirBasicBlock(
                last,
                phis,
                [.. copied.Select(located => located with
                {
                    Instruction = MirValues.ReplaceDefinitions(MirValues.ReplaceUses(located.Instruction, value => names.GetValueOrDefault(value, value)), value => names[value]),
                })],
                ends,
                branch with { Condition = names.GetValueOrDefault(branch.Condition, branch.Condition) },
                first.TerminatorOffset));
            foreach (var end in ends)
                Redirect(end, header, last);

            // The loop still has a safepoint in each pass, now at its end.
            first = first with
            {
                Predecessors = [.. first.Predecessors.Except(ends)],
                Instructions = [.. first.Instructions.Where(located => located.Instruction is not MirSafepoint)],
            };
            blocks[header] = first;
            AddPredecessor(body);
            AddPredecessor(exit);

            // Another loop can start with the body. It must stay another one.
            var start = blocks[body].Predecessors.Count > 2 ? SplitStart() : body;
            layout.Insert(layout.FindLastIndex(members.Contains) + 1, last);
            foreach (var (_, others) in loops.Where(loop => loop.Blocks.Contains(header)))
                others.UnionWith([start, last]);
            members.Remove(header);
            if (AlwaysEnters(first, isTrue: branch.TrueTarget == body))
            {
                blocks[header] = first with { Terminator = new MirGoto(start) };
                blocks[exit] = blocks[exit] with { Predecessors = [.. blocks[exit].Predecessors.Where(predecessor => predecessor != header)] };
                foreach (var phi in blocks[exit].Phis)
                    phi.Sources.Remove(header);
            }
            if (names.Count != 0)
                nextValue = Renaming.Run(blocks, blocks[header], new() { [last] = names }, nextValue);

            void AddPredecessor(int target)
            {
                blocks[target] = blocks[target] with { Predecessors = [.. blocks[target].Predecessors, last] };
                foreach (var phi in blocks[target].Phis)
                    phi.Sources.Add(last, phi.Sources[header]);
            }

            int SplitStart()
            {
                var added = nextBlock++;
                Redirect(header, body, added);
                Redirect(last, body, added);
                blocks.Add(added, new MirBasicBlock(added, [], [], [header, last], new MirGoto(body), first.TerminatorOffset));
                blocks[body] = blocks[body] with { Predecessors = [added, .. blocks[body].Predecessors.Where(predecessor => predecessor != header && predecessor != last)] };
                foreach (var phi in blocks[body].Phis)
                {
                    phi.Sources.Remove(last);
                    phi.Sources.Remove(header, out var value);
                    phi.Sources.Add(added, value);
                }
                layout.Insert(layout.IndexOf(body), added);
                return added;
            }
        }

        private void Redirect(int block, int from, int to) => blocks[block] = blocks[block] with
        {
            Terminator = blocks[block].Terminator is MirBranch branch
                ? branch with { TrueTarget = branch.TrueTarget == from ? to : branch.TrueTarget, FalseTarget = branch.FalseTarget == from ? to : branch.FalseTarget }
                : new MirGoto(to),
        };

        /// <summary>Whether the first test always passes. That is common, for example if a loop counts up to a constant.</summary>
        private bool AlwaysEnters(MirBasicBlock first, bool isTrue)
        {
            var values = new Dictionary<int, ulong?>();
            foreach (var phi in first.Phis)
                values.Add(phi.Destination, phi.Sources.Values.ToArray() is [var only] ? ValueOf(only) : null);
            foreach (var (instruction, _) in first.Instructions)
            {
                foreach (var (value, _) in MirValues.Definitions(instruction))
                    values[value] = ConstantEvaluator.Evaluate(instruction, ValueOf);
            }
            return ValueOf(((MirBranch)first.Terminator).Condition) is ulong result && result != 0 == isTrue;

            ulong? ValueOf(int value) => values.TryGetValue(value, out var known) ? known : constants.TryGetValue(value, out var constant) ? constant.Value : null;
        }
    }
}
