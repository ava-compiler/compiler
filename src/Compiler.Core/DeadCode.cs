namespace Ava.Compiler;

/// <summary>
/// Removes calculations that nothing needs, and joins or skips blocks that only pass control on. Arrays stay even if they
/// are not used, because programs that measure or test the collector make garbage on purpose. For objects, see
/// <see cref="ObjectSplitting"/>.
/// </summary>
internal static class DeadCode
{
    public static IReadOnlyList<MirBasicBlock> Run(IReadOnlyList<MirBasicBlock> blocks, Optimizer.Context context) =>
        new Function(blocks, context).Clean();

    /// <summary>A block that can be changed in place.</summary>
    private sealed class Block(MirBasicBlock source)
    {
        public int Id { get; } = source.Id;
        public List<MirPhi> Phis { get; } = [.. source.Phis.Select(phi => phi with { Sources = new(phi.Sources) })];
        public List<LocatedMirInstruction> Instructions { get; } = [.. source.Instructions];
        public HashSet<int> Predecessors { get; } = [.. source.Predecessors];
        public MirTerminator Terminator { get; set; } = source.Terminator;
        public int TerminatorOffset { get; set; } = source.TerminatorOffset;
    }

    private sealed class Function
    {
        private readonly IReadOnlyList<MirBasicBlock> source;
        private readonly IReadOnlySet<int> pauses;
        private readonly int entry;
        private readonly Dictionary<int, Block> blocks;

        // The instruction or phi that gives each value. Parameters have none.
        private readonly Dictionary<int, MirInstruction> instructions = [];
        private readonly Dictionary<int, MirPhi> phis = [];

        // What to use instead of the phis of joined blocks.
        private readonly Dictionary<int, int> replacements = [];
        private bool changed;

        public Function(IReadOnlyList<MirBasicBlock> source, Optimizer.Context context)
        {
            this.source = source;
            pauses = context.Pauses;
            entry = source[0].Id;
            blocks = source.ToDictionary(block => block.Id, block => new Block(block));
            foreach (var block in blocks.Values)
            {
                foreach (var phi in block.Phis)
                    phis.Add(phi.Destination, phi);
                foreach (var (instruction, _) in block.Instructions)
                {
                    foreach (var (value, _) in MirValues.Definitions(instruction))
                        instructions.Add(value, instruction);
                }
            }
        }

        public IReadOnlyList<MirBasicBlock> Clean()
        {
            // Without a branch, what calculated its condition may have no use any more, which can empty more blocks.
            do
                RemoveUnused();
            while (SkipEmptyBlocks());
            JoinBlocks();
            return changed ? Finish() : source;
        }

        /// <summary>
        /// Finds what is needed instead of what is not, so that values in a loop that only need each other go too.
        /// </summary>
        private void RemoveUnused()
        {
            var needed = new HashSet<int>();
            var pending = new Stack<int>();
            foreach (var block in blocks.Values)
            {
                foreach (var (instruction, _) in block.Instructions)
                {
                    if (HasEffect(instruction))
                        Need(MirValues.Uses(instruction));
                }
                Need(MirValues.Uses(block.Terminator));
            }
            while (pending.TryPop(out var value))
            {
                if (phis.TryGetValue(value, out var phi))
                    Need(phi.Sources.Values);
                else if (instructions.TryGetValue(value, out var instruction))
                    Need(MirValues.Uses(instruction));
            }

            foreach (var block in blocks.Values)
            {
                var removed = block.Phis.RemoveAll(phi => !needed.Contains(phi.Destination)) + block.Instructions.RemoveAll(located =>
                    !HasEffect(located.Instruction) && !MirValues.Definitions(located.Instruction).Any(definition => needed.Contains(definition.Value)));
                changed |= removed != 0;
            }

            void Need(IEnumerable<int> values)
            {
                foreach (var value in values)
                {
                    if (needed.Add(value))
                        pending.Push(value);
                }
            }
        }

        private bool HasEffect(MirInstruction instruction) =>
            DeadCode.HasEffect(instruction, value => instructions.GetValueOrDefault(value) as MirConstant);

        /// <summary>Lets the predecessors of empty blocks go directly to where these go. Returns whether that made a branch useless.</summary>
        private bool SkipEmptyBlocks()
        {
            var lostBranch = false;
            foreach (var block in blocks.Values.ToArray())
            {
                if (!CanSkip(block, out var target))
                    continue;
                blocks.Remove(block.Id);
                target.Predecessors.Remove(block.Id);
                foreach (var id in block.Predecessors)
                {
                    var predecessor = blocks[id];
                    var redirected = Redirect(predecessor.Terminator, block.Id, target.Id);
                    lostBranch |= predecessor.Terminator is MirBranch && redirected is MirGoto;
                    predecessor.Terminator = redirected;
                    target.Predecessors.Add(id);
                }
                foreach (var phi in target.Phis)
                {
                    phi.Sources.Remove(block.Id, out var value);
                    foreach (var id in block.Predecessors)
                        phi.Sources[id] = value;
                }
                changed = true;
            }
            return lostBranch;
        }

        private bool CanSkip(Block block, out Block target)
        {
            target = block;
            if (block.Id == entry || block.Phis.Count != 0 || block.Instructions.Count != 0 || block.Terminator is not MirGoto jump || jump.Target == block.Id)
                return false;
            // An async function goes on in the block after a pause, so that stays too.
            if (pauses.Contains(block.Id) || pauses.Contains(jump.Target) || block.Predecessors.Any(pauses.Contains))
                return false;
            target = blocks[jump.Target];
            if (target.Phis.Count == 0)
                return true;

            // Several predecessors would each need a copy of the moves for the phis.
            if (block.Predecessors.Count != 1)
                return false;
            var predecessor = block.Predecessors.Single();
            return !target.Predecessors.Contains(predecessor) || target.Phis.All(phi => phi.Sources[predecessor] == phi.Sources[block.Id]);
        }

        private static MirTerminator Redirect(MirTerminator terminator, int from, int to)
        {
            if (terminator is not MirBranch branch)
                return new MirGoto(to);
            var trueTarget = branch.TrueTarget == from ? to : branch.TrueTarget;
            var falseTarget = branch.FalseTarget == from ? to : branch.FalseTarget;
            return trueTarget == falseTarget ? new MirGoto(to) : new MirBranch(branch.Condition, trueTarget, falseTarget);
        }

        /// <summary>Appends blocks to their only predecessor if that goes nowhere else.</summary>
        private void JoinBlocks()
        {
            foreach (var block in blocks.Values.ToArray())
            {
                // The block may have been appended to another one before.
                while (blocks.ContainsKey(block.Id) && block.Terminator is MirGoto { Target: var next } && CanJoin(block, blocks[next]))
                    Append(block, blocks[next]);
            }
        }

        private bool CanJoin(Block block, Block next) =>
            next.Id != entry && next != block && next.Predecessors.Count == 1 && !pauses.Contains(block.Id) && !pauses.Contains(next.Id);

        private void Append(Block block, Block next)
        {
            foreach (var phi in next.Phis)
                replacements.Add(phi.Destination, phi.Sources[block.Id]);
            block.Instructions.AddRange(next.Instructions);
            block.Terminator = next.Terminator;
            block.TerminatorOffset = next.TerminatorOffset;
            blocks.Remove(next.Id);
            foreach (var successor in MirValues.Successors(next.Terminator).Distinct().Select(id => blocks[id]))
            {
                successor.Predecessors.Remove(next.Id);
                successor.Predecessors.Add(block.Id);
                foreach (var phi in successor.Phis)
                {
                    phi.Sources.Remove(next.Id, out var value);
                    phi.Sources.Add(block.Id, value);
                }
            }
            changed = true;
        }

        private MirBasicBlock[] Finish()
        {
            var result = source
                .Where(block => blocks.ContainsKey(block.Id))
                .Select(block => blocks[block.Id])
                .Select(block => new MirBasicBlock(block.Id, block.Phis, block.Instructions, [.. block.Predecessors], block.Terminator, block.TerminatorOffset));
            return replacements.Count == 0 ? [.. result] : [.. result.Select(block => MirValues.ReplaceUses(block, Resolve))];
        }

        private int Resolve(int value)
        {
            while (replacements.TryGetValue(value, out var source))
                value = source;
            return value;
        }
    }
    /// <summary>Whether the instruction can do more than give a value, such as panic.</summary>
    internal static bool HasEffect(MirInstruction instruction, Func<int, MirConstant?> findConstant) => instruction switch
    {
        // References that are not null always point to an object, and a wrong raw pointer has no defined effect.
        MirConstant or MirSymbolAddress or MirScale or MirLoad or MirOverlay => false,
        MirUnary unary => unary is { Operator: MirUnaryOperator.Negate, IsUnchecked: false } && !unary.OperandType.IsFloat(),
        MirConversion conversion => !conversion.IsUnchecked && CanOverflow(conversion.SourceType, conversion.TargetType),
        MirBinary binary => CanPanic(binary, findConstant),
        _ => true,
    };

    private static bool CanOverflow(ScalarType source, ScalarType target)
    {
        if (source.IsFloat() || target.IsFloat())
            return false;
        var (sourceMinimum, sourceMaximum) = source.IntegerRange();
        var (targetMinimum, targetMaximum) = target.IntegerRange();
        return sourceMinimum < targetMinimum || sourceMaximum > targetMaximum;
    }

    private static bool CanPanic(MirBinary binary, Func<int, MirConstant?> findConstant)
    {
        if (binary.OperandType.IsFloat())
            return false;
        switch (binary.Operator)
        {
            case MirBinaryOperator.Add or MirBinaryOperator.Subtract or MirBinaryOperator.Multiply:
                return !binary.IsUnchecked;
            case MirBinaryOperator.Divide or MirBinaryOperator.Remainder:
            {
                // Dividing by zero gives zero, but there is no remainder. The smallest number overflows if divided by -1.
                long? divisor = findConstant(binary.Right) is { Value: var value }
                    ? binary.OperandType.Is64Bit() ? unchecked((long)value) : unchecked((int)value)
                    : null;
                return binary.Operator == MirBinaryOperator.Remainder && divisor is null or 0
                    || !binary.OperandType.IsUnsigned() && divisor is null or -1;
            }
            default:
                return false;
        }
    }
}
