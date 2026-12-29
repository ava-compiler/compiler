namespace Ava.Compiler;

/// <summary>
/// Removes the safepoints of loops that certainly end soon, such as one that counts to 40. The collector then waits a few
/// microseconds longer for this thread, and the loop does not ask in every pass whether it should stop.
/// </summary>
internal static class ShortLoops
{
    /// <summary>The most instructions that may run without a safepoint.</summary>
    private const int Limit = 10_000;

    public static IReadOnlyList<MirBasicBlock> Run(IReadOnlyList<MirBasicBlock> blocks, Optimizer.Context context)
    {
        if (!blocks.Any(block => block.Predecessors.Count > 1 && block.Terminator is MirBranch && block.Instructions.Any(located => located.Instruction is MirSafepoint)))
            return blocks;
        var byId = blocks.ToDictionary(block => block.Id);
        var numbers = new Dictionary<int, MirInstruction>();
        foreach (var (instruction, _) in blocks.SelectMany(block => block.Instructions))
        {
            if (instruction is MirConstant or MirBinary)
                numbers.Add(MirValues.Definitions(instruction).Single().Value, instruction);
        }

        // How many instructions can run in the loop that starts with a block, or null if that is not known.
        var loops = new Dictionary<int, Int128?>();
        var hasChanged = false;
        foreach (var (header, members) in new Dominators(blocks).FindLoops(byId))
        {
            // Inner loops come first. Their blocks no longer count one by one, and neither does what is inside of them.
            Int128? length = members.Any(context.Pauses.Contains) ? null : 0;
            foreach (var member in members)
                length += loops.TryGetValue(member, out var inner) ? inner : LengthOf(byId[member], isHeader: member == header);
            length *= CountPasses(byId[header], members, numbers) + 1;
            if (!(length <= Limit))
                length = null;
            hasChanged |= length is not null;
            foreach (var member in members)
            {
                loops[member] = 0;
                if (length is not null)
                    byId[member] = byId[member] with { Instructions = [.. byId[member].Instructions.Where(located => located.Instruction is not MirSafepoint)] };
            }
            loops[header] = length;
        }
        return hasChanged ? [.. blocks.Select(block => byId[block.Id])] : blocks;
    }

    /// <summary>
    /// How many instructions the block has, or null if one of them can take any time. A safepoint elsewhere than at the start
    /// of a loop shows that there is something else to stop for.
    /// </summary>
    private static Int128? LengthOf(MirBasicBlock block, bool isHeader) =>
        block.Instructions.Any(located => located.Instruction is MirCall or MirAllocateObject or MirAllocateArray || located.Instruction is MirSafepoint && !isHeader)
            ? null : 1 + block.Instructions.Count(located => located.Instruction is not (MirConstant or MirSafepoint));

    /// <summary>
    /// The most passes of a loop that starts by comparing a number with a constant, if the number starts as a constant and
    /// each pass moves it closer.
    /// </summary>
    private static Int128? CountPasses(MirBasicBlock header, HashSet<int> members, Dictionary<int, MirInstruction> numbers)
    {
        if (header.Terminator is not MirBranch branch || members.Contains(branch.TrueTarget) == members.Contains(branch.FalseTarget) ||
            numbers.GetValueOrDefault(branch.Condition) is not MirBinary { OperandType: var type } comparison || !type.IsInteger() ||
            header.Phis.FirstOrDefault(phi => phi.Destination == comparison.Left) is not { } phi || ConstantOf(comparison.Right) is not { } limit)
            return null;
        var (minimum, maximum) = type.IntegerRange();

        // The last number with which the loop goes on, and which way to it is up.
        var (last, direction) = (comparison.Operator, members.Contains(branch.TrueTarget)) switch
        {
            (MirBinaryOperator.Less, true) or (MirBinaryOperator.GreaterEqual, false) => (limit - 1, 1),
            (MirBinaryOperator.LessEqual, true) or (MirBinaryOperator.Greater, false) => (limit, 1),
            (MirBinaryOperator.Greater, true) or (MirBinaryOperator.LessEqual, false) => (limit + 1, -1),
            (MirBinaryOperator.GreaterEqual, true) or (MirBinaryOperator.Less, false) => (limit, -1),
            _ => (limit, 0),
        };
        if (direction == 0)
            return null;

        Int128 distance = 0;
        var step = Int128.MaxValue;
        foreach (var (source, value) in phi.Sources)
        {
            if (!members.Contains(source))
            {
                if (ConstantOf(value) is not { } start)
                    return null;
                distance = Int128.Max(distance, (last - start) * direction + 1);
                continue;
            }
            if (numbers.GetValueOrDefault(value) is not MirBinary { Operator: MirBinaryOperator.Add or MirBinaryOperator.Subtract } next ||
                next.Left != phi.Destination || next.OperandType != type || ConstantOf(next.Right) is not { } change)
                return null;
            change *= next.Operator == MirBinaryOperator.Add ? direction : -direction;

            // Going past the last number must not wrap around, which would start all over.
            if (change <= 0 || last + change * direction < minimum || last + change * direction > maximum)
                return null;
            step = Int128.Min(step, change);
        }
        return (distance + step - 1) / step;

        Int128? ConstantOf(int value)
        {
            if (numbers.GetValueOrDefault(value) is not MirConstant constant)
                return null;
            var bits = ConstantEvaluator.Normalize(constant.Value, type);
            return type.IsUnsigned() ? bits : unchecked((long)bits);
        }
    }
}
