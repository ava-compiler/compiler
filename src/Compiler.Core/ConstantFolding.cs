namespace Ava.Compiler;

/// <summary>
/// Calculates in advance what depends only on constants, and removes the blocks that are then never reached
/// (Wegman and Zadeck's sparse conditional constant propagation). What would panic stays as it is.
/// </summary>
internal static class ConstantFolding
{
    public static IReadOnlyList<MirBasicBlock> Run(IReadOnlyList<MirBasicBlock> blocks, Optimizer.Context context)
    {
        var folder = new Folder(blocks, context.Pauses);
        folder.FindConstants(blocks[0]);
        return folder.Rewrite(blocks);
    }

    private sealed class Folder
    {
        private readonly IReadOnlySet<int> pauses;
        private readonly Dictionary<int, MirBasicBlock> blocks;

        // What to look at again if a value turns out not to be constant. Phis are listed with the block that the value comes from.
        private readonly Dictionary<int, List<(int Block, object User, int Source)>> users = [];

        // The constant that each value is so far, or null if it is not constant. That is also so for values without an entry.
        private readonly Dictionary<int, ulong?> values = [];
        private readonly HashSet<int> reached = [];
        private readonly HashSet<(int From, int To)> edges = [];
        private readonly Stack<(int From, int To)> newEdges = [];
        private readonly Stack<int> changed = [];

        // Values that are the same as others.
        private readonly Dictionary<int, int> copies = [];

        public Folder(IReadOnlyList<MirBasicBlock> blocks, IReadOnlySet<int> pauses)
        {
            this.pauses = pauses;
            this.blocks = blocks.ToDictionary(block => block.Id);
            foreach (var block in blocks)
            {
                foreach (var phi in block.Phis)
                {
                    foreach (var (source, value) in phi.Sources)
                        AddUser(value, (block.Id, phi, source));
                }
                foreach (var (instruction, _) in block.Instructions)
                {
                    if (instruction is not (MirUnary or MirBinary or MirConversion or MirScale))
                        continue;
                    foreach (var value in MirValues.Uses(instruction))
                        AddUser(value, (block.Id, instruction, block.Id));
                }
                if (block.Terminator is MirBranch branch)
                    AddUser(branch.Condition, (block.Id, branch, block.Id));
            }
        }

        private void AddUser(int value, (int, object, int) user)
        {
            if (!users.TryGetValue(value, out var list))
                users.Add(value, list = []);
            list.Add(user);
        }

        /// <summary>
        /// Assumes that nothing is reached and that phis are constant until something shows otherwise. Each value
        /// changes at most once from constant to not constant, so this ends.
        /// </summary>
        public void FindConstants(MirBasicBlock entry)
        {
            VisitBlock(entry);
            while (true)
            {
                if (newEdges.TryPop(out var edge))
                    FollowEdge(edge.From, edge.To);
                else if (changed.TryPop(out var value))
                    VisitUsers(value);
                else
                    return;
            }
        }

        private void FollowEdge(int from, int to)
        {
            if (!edges.Add((from, to)))
                return;
            var block = blocks[to];
            foreach (var phi in block.Phis)
                VisitPhi(phi, from);
            if (!reached.Contains(to))
                VisitBlock(block);
        }

        private void VisitBlock(MirBasicBlock block)
        {
            reached.Add(block.Id);
            foreach (var (instruction, _) in block.Instructions)
                VisitInstruction(instruction);
            VisitTerminator(block.Id, block.Terminator);
        }

        private void VisitUsers(int value)
        {
            foreach (var (block, user, source) in users.GetValueOrDefault(value, []))
            {
                if (user is MirPhi phi)
                {
                    if (edges.Contains((source, block)))
                        VisitPhi(phi, source);
                }
                else if (reached.Contains(block))
                {
                    if (user is MirInstruction instruction)
                        VisitInstruction(instruction);
                    else
                        VisitTerminator(block, (MirTerminator)user);
                }
            }
        }

        private void VisitPhi(MirPhi phi, int source)
        {
            ulong? value = phi.Type != ScalarType.Reference && ValueOf(phi.Sources[source]) is ulong constant
                ? ConstantEvaluator.Normalize(constant, phi.Type)
                : null;
            SetValue(phi.Destination, values.TryGetValue(phi.Destination, out var others) && others != value ? null : value);
        }

        private void VisitInstruction(MirInstruction instruction)
        {
            if (DestinationOf(instruction) is int destination)
                SetValue(destination, ConstantEvaluator.Evaluate(instruction, ValueOf));
        }

        private void VisitTerminator(int block, MirTerminator terminator)
        {
            if (OnlyTargetOf(terminator) is int target)
            {
                newEdges.Push((block, target));
                return;
            }
            foreach (var successor in MirValues.Successors(terminator))
                newEdges.Push((block, successor));
        }

        private void SetValue(int destination, ulong? value)
        {
            if (values.TryGetValue(destination, out var previous) && previous is not null && value is null)
                changed.Push(destination);
            values[destination] = value;
        }

        private ulong? ValueOf(int value) => values.GetValueOrDefault(value);

        /// <summary>The result of an instruction that can be constant.</summary>
        private static int? DestinationOf(MirInstruction instruction) => instruction switch
        {
            MirConstant constant => constant.Destination,
            MirUnary unary => unary.Destination,
            MirBinary binary => binary.Destination,
            MirConversion conversion => conversion.Destination,
            MirScale scale => scale.Destination,
            _ => null,
        };

        /// <summary>Where a branch on a constant goes. One to a pause stays, because the lowering of async code changes it.</summary>
        private int? OnlyTargetOf(MirTerminator terminator)
        {
            if (terminator is not MirBranch branch || ValueOf(branch.Condition) is not ulong condition)
                return null;
            var target = condition != 0 ? branch.TrueTarget : branch.FalseTarget;
            return pauses.Contains(target) ? null : target;
        }

        public IReadOnlyList<MirBasicBlock> Rewrite(IReadOnlyList<MirBasicBlock> source)
        {
            var result = source.Where(block => reached.Contains(block.Id)).Select(Rewrite).ToArray();
            return copies.Count == 0 ? result : [.. result.Select(block => MirValues.ReplaceUses(block, FindOriginal))];
        }

        private MirBasicBlock Rewrite(MirBasicBlock block)
        {
            var phis = new List<MirPhi>();
            var instructions = new List<LocatedMirInstruction>(block.Instructions.Count);
            foreach (var phi in block.Phis)
            {
                if (ValueOf(phi.Destination) is ulong value)
                    instructions.Add(new LocatedMirInstruction(new MirConstant(phi.Destination, value, phi.Type), block.TerminatorOffset));
                else
                    phis.Add(phi with { Sources = phi.Sources.Where(source => edges.Contains((source.Key, block.Id))).ToDictionary() });
            }
            foreach (var located in block.Instructions)
            {
                if (Rewrite(located.Instruction) is { } instruction)
                    instructions.Add(located with { Instruction = instruction });
            }
            return block with
            {
                Phis = phis,
                Instructions = instructions,
                Predecessors = [.. block.Predecessors.Where(predecessor => edges.Contains((predecessor, block.Id)))],
                Terminator = OnlyTargetOf(block.Terminator) is int target ? new MirGoto(target) : block.Terminator,
            };
        }

        /// <summary>Returns null if the instruction is not needed.</summary>
        private MirInstruction? Rewrite(MirInstruction instruction)
        {
            if (instruction is MirBoundsCheck check && ValueOf(check.Index) is ulong index && ValueOf(check.Limit) is ulong limit)
                return ConstantEvaluator.Succeeds(check, index, limit) ? null : check;
            if (instruction is not MirConstant && DestinationOf(instruction) is int destination && ValueOf(destination) is ulong value)
                return new MirConstant(destination, value, MirValues.Definitions(instruction).Single().Type);
            if (instruction is MirBinary binary && FindSameOperand(binary) is int operand)
            {
                copies.Add(binary.Destination, FindOriginal(operand));
                return null;
            }
            return instruction;
        }

        /// <summary>The operand that an integer calculation returns unchanged because of what the other one is.</summary>
        private int? FindSameOperand(MirBinary binary)
        {
            if (!binary.OperandType.IsInteger())
                return null;
            var (left, right) = (ValueOf(binary.Left), ValueOf(binary.Right));
            return binary.Operator switch
            {
                MirBinaryOperator.Add or MirBinaryOperator.Subtract or MirBinaryOperator.Or or MirBinaryOperator.Xor
                    or MirBinaryOperator.ShiftLeft or MirBinaryOperator.ShiftRight when right == 0 => binary.Left,
                MirBinaryOperator.Multiply or MirBinaryOperator.Divide when right == 1 => binary.Left,
                MirBinaryOperator.Add or MirBinaryOperator.Or or MirBinaryOperator.Xor when left == 0 => binary.Right,
                MirBinaryOperator.Multiply when left == 1 => binary.Right,
                _ => null,
            };
        }

        private int FindOriginal(int value)
        {
            while (copies.TryGetValue(value, out var original))
                value = original;
            return value;
        }
    }
}
