namespace Ava.Compiler;

/// <summary>
/// Removes bounds and overflow checks that always pass, and sign extensions of numbers that are not negative. It finds the range of each number, and which numbers are at
/// most another one plus a constant, from calculations, branches, and earlier checks. What a branch or a check shows
/// holds in the blocks that it dominates, because no value changes there without going through it again.
/// </summary>
/// <remarks>
/// A loop starts with what holds the first time, and is looked at again with less until each way back to its start
/// leaves that true. What is then assumed about its phis holds the first time and, if it did until now, also the next
/// time. Nothing found before that point is used.
/// </remarks>
internal static class RangeChecks
{
    /// <summary>After this many rounds, nothing is assumed about loops, so that there is only one more.</summary>
    private const int MaximumRounds = 8;

    /// <summary>How often to look at loops once more with the ranges that the last round found, which are smaller.</summary>
    private const int Refinements = 2;

    /// <summary>How many other numbers to compare one with, to keep the time for each check constant.</summary>
    private const int SearchLimit = 32;

    /// <summary>How many other numbers to compare the value of a phi with.</summary>
    private const int BoundsPerPhi = 8;

    public static IReadOnlyList<MirBasicBlock> Run(IReadOnlyList<MirBasicBlock> blocks, Optimizer.Context context) =>
        blocks.Any(block => block.Instructions.Any(located => IsCheck(located.Instruction) || IsSignExtension(located.Instruction))) ? new Function(blocks, context).Run() : blocks;

    private static bool IsCheck(MirInstruction instruction) => instruction switch
    {
        MirBoundsCheck => true,
        MirUnary unary => unary is { Operator: MirUnaryOperator.Negate, IsUnchecked: false } && unary.OperandType.IsInteger(),
        MirBinary { IsUnchecked: false, OperandType: var type, Operator: var operation } => type.IsInteger() && operation switch
        {
            MirBinaryOperator.Add or MirBinaryOperator.Subtract or MirBinaryOperator.Multiply or MirBinaryOperator.Remainder => true,

            // This never panics for unsigned types, so other passes may move it to where the divisor can still be zero.
            MirBinaryOperator.Divide => !type.IsUnsigned(),
            _ => false,
        },
        MirConversion conversion => !conversion.IsUnchecked && conversion.SourceType.IsInteger() && conversion.TargetType.IsInteger() &&
            !RangeInType(conversion.TargetType).Contains(RangeInType(conversion.SourceType)),
        _ => false,
    };

    private static bool IsSignExtension(MirInstruction instruction) =>
        instruction is MirConversion { SourceType: var source, TargetType: var target } && source.IsInteger() && !source.IsUnsigned() && !source.Is64Bit() &&
        target.IsInteger() && target.Is64Bit();

    /// <summary>The numbers that a register can hold. Those of small types can be outside their range, but not outside 32 bits.</summary>
    private static Range RangeOf(ScalarType type) => type.Is64Bit()
        ? type.IsUnsigned() ? new(0, ulong.MaxValue) : new(long.MinValue, long.MaxValue)
        : type.IsUnsigned() ? new(0, uint.MaxValue) : new(int.MinValue, int.MaxValue);

    /// <summary>What a load can give, which extends small types.</summary>
    private static Range RangeInMemory(ScalarType type) =>
        type == ScalarType.Bool ? new(0, byte.MaxValue) : type.Size() < 4 ? RangeInType(type) : RangeOf(type);

    private static Range RangeInType(ScalarType type)
    {
        var (minimum, maximum) = type.IntegerRange();
        return new Range(minimum, maximum);
    }

    private readonly record struct Range(Int128 Minimum, Int128 Maximum)
    {
        public bool IsEmpty => Minimum > Maximum;

        public bool Contains(Range other) => Minimum <= other.Minimum && other.Maximum <= Maximum;

        public Range Intersect(Range other) => new(Int128.Max(Minimum, other.Minimum), Int128.Min(Maximum, other.Maximum));

        public Range Unite(Range other) => new(Int128.Min(Minimum, other.Minimum), Int128.Max(Maximum, other.Maximum));

        public Range Add(Int128 offset) => new(Minimum + offset, Maximum + offset);
    }

    /// <summary>A mathematical integer: another value plus a constant, or only a constant, or anything in the range.</summary>
    /// <param name="Root">The other value, or null.</param>
    private readonly record struct Number(int? Root, Int128 Offset, Range Range)
    {
        public Number(Range range) : this(null, 0, range)
        {
        }

        public bool IsConstant => Range.Minimum == Range.Maximum;

        public Number Add(Int128 offset) => new(Root, Offset + offset, Range.Add(offset));
    }

    /// <summary>What holds for the value of a phi, or for one of its sources whenever control comes from there.</summary>
    /// <param name="Bounds">Values that it is at most, each after adding the distance.</param>
    private sealed record Facts(Range Range, IReadOnlyList<(int Root, Int128 Distance)> Bounds);

    private sealed class Function
    {
        private readonly IReadOnlyList<MirBasicBlock> source;
        private readonly Dictionary<int, MirBasicBlock> blocks;
        private readonly Dominators dominators;

        // The blocks that each one dominates directly, and when a walk through all of these enters and leaves it.
        private readonly Dictionary<int, List<int>> children = [];
        private readonly Dictionary<int, (int Enter, int Leave)> times = [];

        // Where each value is defined, by a phi or an instruction. Parameters have none.
        private readonly Dictionary<int, (int Block, object? Definition)> definitions = [];

        // Each value is the number that its register holds if it is read as this type. The type of a parameter is
        // that of any use. Others may read the same register as another type of the same size.
        private readonly ScalarType?[] types;

        // The first of the loads that give the same number because their memory never changes.
        private readonly Dictionary<int, int> sameLoads = [];
        private readonly Dictionary<int, Range> loadRanges = [];

        // The value and the constant whose sum each value is. The ranges are those of the sums' values, in the current block.
        private readonly (int? Root, Int128 Offset)[] numbers;
        private readonly Range[] ranges;

        // For each value, others that it is at most after adding the distance.
        private readonly Dictionary<int, List<(int Root, Int128 Distance)>> bounds = [];

        private readonly List<(int Root, Int128 Distance)> found = [];

        // How to forget what holds only in blocks that are finished. Without a range, it is the last bound of the value.
        private readonly Stack<(int Root, Range? Range)> changes = [];

        private readonly Dictionary<(int Phi, int Source), Facts> sources = [];
        private readonly Dictionary<int, Facts> assumptions = [];
        private readonly HashSet<int> visited = [];
        private readonly HashSet<(int Block, int Index)> passing = [];
        private bool hasLoops;
        private bool isWrong;
        private bool isSettled;
        private int round;

        public Function(IReadOnlyList<MirBasicBlock> source, Optimizer.Context context)
        {
            this.source = source;
            blocks = source.ToDictionary(block => block.Id);
            dominators = new Dominators(source);
            FindTimes();

            for (var value = 0; value < context.ParameterCount; value++)
                definitions.Add(value, (source[0].Id, null));
            foreach (var block in source)
            {
                foreach (var phi in block.Phis)
                    definitions.Add(phi.Destination, (block.Id, phi));
                foreach (var (instruction, _) in block.Instructions)
                {
                    foreach (var (value, _) in MirValues.Definitions(instruction))
                        definitions.Add(value, (block.Id, instruction));
                }
            }

            var count = definitions.Count == 0 ? 0 : definitions.Keys.Max() + 1;
            types = new ScalarType?[count];
            numbers = new (int?, Int128)[count];
            ranges = new Range[count];
            foreach (var block in source)
            {
                foreach (var phi in block.Phis)
                    types[phi.Destination] = phi.Type;
                foreach (var (value, type) in block.Instructions.SelectMany(located => MirValues.Definitions(located.Instruction)))
                    types[value] = type;
            }
            foreach (var block in source)
            {
                foreach (var phi in block.Phis)
                {
                    foreach (var value in phi.Sources.Values)
                        types[value] ??= phi.Type;
                }
                foreach (var (instruction, _) in block.Instructions)
                    FindTypes(instruction);
            }
            FindSameLoads();
        }

        private void FindTimes()
        {
            foreach (var id in dominators.Order)
            {
                children.Add(id, []);
                if (dominators.ParentOf(id) is int parent)
                    children[parent].Add(id);
            }
            var time = 0;
            Walk(id => times[id] = (time++, 0), id => times[id] = times[id] with { Leave = time++ });
        }

        /// <summary>Enters each block before those that it dominates, and leaves it after them.</summary>
        private void Walk(Action<int> enter, Action<int> leave)
        {
            var path = new Stack<(int Block, int Next)>();
            path.Push((source[0].Id, 0));
            enter(source[0].Id);
            while (path.TryPop(out var top))
            {
                if (top.Next == children[top.Block].Count)
                {
                    leave(top.Block);
                    continue;
                }
                var child = children[top.Block][top.Next];
                path.Push((top.Block, top.Next + 1));
                path.Push((child, 0));
                enter(child);
            }
        }

        private void FindTypes(MirInstruction instruction)
        {
            switch (instruction)
            {
                case MirUnary unary:
                    types[unary.Operand] ??= unary.OperandType;
                    break;
                case MirConversion conversion:
                    types[conversion.Operand] ??= conversion.SourceType;
                    break;
                case MirBinary binary:
                    types[binary.Left] ??= binary.OperandType;
                    types[binary.Right] ??= IsShift(binary) ? ScalarType.Int : binary.OperandType;
                    break;
                case MirBoundsCheck check:
                    types[check.Index] ??= check.Type;
                    types[check.Limit] ??= check.Type;
                    break;
                case MirAllocateArray allocation:
                    types[allocation.Length] ??= ScalarType.Long;
                    break;
            }
        }

        /// <summary>
        /// The number that such loads give belongs to the object, so it counts as defined where the object is, even if
        /// the load comes later.
        /// </summary>
        private void FindSameLoads()
        {
            var first = new Dictionary<(int, int, ScalarType), int>();
            foreach (var (instruction, _) in dominators.Order.SelectMany(id => blocks[id].Instructions))
            {
                if (instruction is not MirLoad { Memory: MirMemory.Fixed, Address: { Index: null } address } load || AllocationOf(load) is not null)
                    continue;
                var start = sameLoads.GetValueOrDefault(address.Base, address.Base);
                if (first.TryAdd((start, address.Displacement, load.Type), load.Destination))
                {
                    definitions[load.Destination] = definitions[load.Destination] with { Block = definitions[start].Block };
                    var isLength = IsLength(load);
                    loadRanges.Add(load.Destination, isLength ? new Range(0, int.MaxValue) : RangeInMemory(load.Type));
                }
                sameLoads.Add(load.Destination, first[(start, address.Displacement, load.Type)]);
            }
        }

        /// <summary>Static data and dictionaries are not references, and parameters are not static data.</summary>
        private bool IsLength(MirLoad load) =>
            load is { Memory: MirMemory.Fixed, Type: ScalarType.Int, Address: { Index: null, Displacement: ArrayType.LengthOffset } } &&
            (definitions[load.Address.Base].Definition is null || types[load.Address.Base] == ScalarType.Reference);

        /// <summary>What created the array whose length this loads, if that is known.</summary>
        private MirAllocateArray? AllocationOf(MirLoad load) =>
            IsLength(load) ? definitions[load.Address.Base].Definition as MirAllocateArray : null;

        public IReadOnlyList<MirBasicBlock> Run()
        {
            do
            {
                isWrong = false;
                RunRound();
            }
            while (isWrong);
            isSettled = true;
            for (var refinement = 0; hasLoops && refinement < Refinements; refinement++)
                RunRound();
            return passing.Count == 0 ? source : [.. source.Select(Rewrite)];
        }

        private void RunRound()
        {
            round++;
            visited.Clear();
            passing.Clear();
            foreach (var (load, range) in loadRanges)
                (numbers[load], ranges[load]) = ((load, 0), range);
            for (var value = 0; value < types.Length && definitions.TryGetValue(value, out var place) && place.Definition is null; value++)
                Define(value, Unknown(types[value] ?? ScalarType.Long));

            var starts = new Stack<int>();
            Walk(
                id =>
                {
                    starts.Push(changes.Count);
                    VisitBlock(blocks[id]);
                },
                _ => Forget(starts.Pop()));
        }

        private MirBasicBlock Rewrite(MirBasicBlock block)
        {
            if (!block.Instructions.Index().Any(item => passing.Contains((block.Id, item.Index))))
                return block;
            var instructions = new List<LocatedMirInstruction>(block.Instructions.Count);
            foreach (var (index, located) in block.Instructions.Index())
            {
                if (!passing.Contains((block.Id, index)))
                    instructions.Add(located);
                else if (located.Instruction is not MirBoundsCheck)
                    instructions.Add(located with { Instruction = WithoutCheck(located.Instruction) });
            }
            return block with { Instructions = instructions };
        }

        private static MirInstruction WithoutCheck(MirInstruction instruction) => instruction switch
        {
            MirUnary unary => unary with { IsUnchecked = true },
            MirBinary binary => binary with { IsUnchecked = true },
            _ when IsSignExtension(instruction) => (MirConversion)instruction with { SourceType = ScalarType.UInt },
            _ => (MirConversion)instruction with { IsUnchecked = true },
        };

        private void VisitBlock(MirBasicBlock block)
        {
            if (EntranceOf(block) is int entrance)
                LearnEdge(entrance, block.Id);
            foreach (var phi in block.Phis)
                VisitPhi(phi, block);
            visited.Add(block.Id);
            for (var index = 0; index < block.Instructions.Count; index++)
            {
                if (Visit(block.Instructions[index].Instruction))
                    passing.Add((block.Id, index));
            }

            foreach (var successor in MirValues.Successors(block.Terminator).Distinct().Where(id => blocks[id].Phis.Count != 0))
            {
                var start = changes.Count;
                LearnEdge(block.Id, successor);
                foreach (var phi in blocks[successor].Phis)
                    VisitSource(phi, block.Id, successor);
                Forget(start);
            }
        }

        private void VisitPhi(MirPhi phi, MirBasicBlock block)
        {
            if (!HoldsInteger(phi.Type))
            {
                Define(phi.Destination, Unknown(phi.Type));
                return;
            }

            // What the last round found still holds once the assumptions are right.
            var known = block.Predecessors
                .Where(predecessor => isSettled || visited.Contains(predecessor))
                .Select(predecessor => sources[(phi.Destination, predecessor)])
                .ToArray();
            var facts = Join(known);
            if (known.Length != block.Predecessors.Count)
            {
                hasLoops = true;
                if (round > MaximumRounds)
                    facts = new Facts(RangeOf(phi.Type), []);
                else if (assumptions.TryGetValue(phi.Destination, out var assumption))
                    facts = Weaken(assumption, facts, phi.Type);
                assumptions[phi.Destination] = facts;
            }
            Define(phi.Destination, new Number(facts.Range));
            foreach (var (root, distance) in facts.Bounds)
                AddBound(phi.Destination, root, distance);
        }

        private Facts Join(Facts[] all)
        {
            var range = all[0].Range;
            foreach (var facts in all)
                range = range.Unite(facts.Range);
            var roots = all.SelectMany(facts => facts.Bounds).Select(bound => bound.Root).Distinct().Take(SearchLimit);

            // Bounds that already follow from the ranges are not needed.
            return new Facts(range, [.. roots
                .Select(root => (Root: root, Distance: all.Max(facts => DistanceTo(facts, root))))
                .Where(bound => bound.Distance < range.Maximum - ranges[bound.Root].Minimum)
                .Take(BoundsPerPhi)]);
        }

        private Int128 DistanceTo(Facts facts, int root)
        {
            var distance = facts.Range.Maximum - ranges[root].Minimum;
            foreach (var bound in facts.Bounds)
            {
                if (bound.Root == root)
                    distance = Int128.Min(distance, bound.Distance);
            }
            return distance;
        }

        /// <summary>Drops what other facts do not agree with. That happens at most once for each limit, so this ends.</summary>
        private Facts Weaken(Facts facts, Facts others, ScalarType type)
        {
            var (minimum, maximum) = facts.Range;
            if (others.Range.Minimum < minimum)
                minimum = RangeOf(type).Minimum;
            if (others.Range.Maximum > maximum)
                maximum = RangeOf(type).Maximum;
            return new Facts(new Range(minimum, maximum), [.. facts.Bounds.Where(bound => DistanceTo(others, bound.Root) <= bound.Distance)]);
        }

        private void VisitSource(MirPhi phi, int block, int target)
        {
            if (!HoldsInteger(phi.Type))
                return;
            var number = Read(phi.Sources[block], phi.Type);

            // The phi can only be compared with values that stay the same when control goes to it.
            var stable = new List<(int, Int128)>();
            if (number.Root is int root)
            {
                FindBounds(root);
                foreach (var (other, distance) in found)
                {
                    if (stable.Count < BoundsPerPhi && IsStrictlyInside(target, definitions[other].Block))
                        stable.Add((other, distance + number.Offset));
                }
            }
            var facts = new Facts(number.Range, stable);
            sources[(phi.Destination, block)] = facts;
            if (isSettled || !visited.Contains(target))
                return;

            var assumption = assumptions[phi.Destination];
            var bounds = assumption.Bounds.Where(bound => IsAtMost(number, RootNumber(bound.Root), bound.Distance)).ToArray();
            if (bounds.Length == assumption.Bounds.Count && assumption.Range.Contains(number.Range))
                return;
            isWrong = true;
            assumptions[phi.Destination] = Weaken(assumption with { Bounds = [] }, facts, phi.Type) with { Bounds = bounds };
        }

        /// <summary>The only predecessor from which control comes first, if there is one. The others are the ends of a loop.</summary>
        private int? EntranceOf(MirBasicBlock block)
        {
            int? entrance = null;
            foreach (var predecessor in block.Predecessors)
            {
                if (IsInside(predecessor, block.Id))
                    continue;
                if (entrance is not null)
                    return null;
                entrance = predecessor;
            }
            return entrance;
        }

        private bool IsInside(int block, int other) => block == other || IsStrictlyInside(block, other);

        /// <summary>Whether the second block dominates the first one, and is another one.</summary>
        private bool IsStrictlyInside(int block, int other) =>
            times[other].Enter < times[block].Enter && times[block].Leave < times[other].Leave;

        private static bool HoldsInteger(ScalarType type) => !type.IsFloat() && type != ScalarType.Reference;

        private static bool IsShift(MirBinary binary) => binary.Operator is MirBinaryOperator.ShiftLeft or MirBinaryOperator.ShiftRight;

        private static Number Unknown(ScalarType type) => new(RangeOf(type));

        private Number RootNumber(int root) => new(root, 0, ranges[root]);

        private Number NumberOf(int value) => numbers[value] is (int root, var offset)
            ? RootNumber(root).Add(offset)
            : new Number(new Range(numbers[value].Offset, numbers[value].Offset));

        /// <summary>The number that an instruction gets if it reads the register as this type.</summary>
        private Number Read(int value, ScalarType type) => HasSize(value, type) ? Fit(NumberOf(value), type) ?? Unknown(type) : Unknown(type);

        private bool HasSize(int value, ScalarType type) => types[value] is { } own && own.Is64Bit() == type.Is64Bit();

        /// <summary>
        /// What is left of a number if only as many bits as the type has are kept. Returns null if that depends on
        /// which number of the range it is.
        /// </summary>
        private static Number? Fit(Number number, ScalarType type)
        {
            var range = RangeOf(type);
            if (range.Contains(number.Range))
                return number;
            var modulus = Int128.One << (type.Is64Bit() ? 64 : 32);
            var moved = number.Add(number.Range.Maximum < 0 ? modulus : number.Range.Minimum > 0 ? -modulus : 0);
            return range.Contains(moved.Range) ? moved : null;
        }

        private void Define(int value, Number number)
        {
            ranges[value] = number.Range;
            numbers[value] = number.Root is not null ? (number.Root, number.Offset)
                : number.IsConstant ? (null, number.Range.Minimum)
                : (value, 0);
        }

        /// <summary>Says that the number is in this range from here on. A range without numbers means that nothing gets here.</summary>
        private void Limit(Number number, Range range)
        {
            if (number.Root is not int root)
                return;
            var limited = ranges[root].Intersect(range.Add(-number.Offset));
            if (limited == ranges[root] || limited.IsEmpty)
                return;
            changes.Push((root, ranges[root]));
            ranges[root] = limited;
        }

        private void AddBound(int root, int other, Int128 distance)
        {
            if (root == other)
                return;
            if (!bounds.TryGetValue(root, out var list))
                bounds.Add(root, list = []);
            list.Add((other, distance));
            changes.Push((root, null));
        }

        private void Forget(int count)
        {
            while (changes.Count > count)
            {
                var (root, range) = changes.Pop();
                if (range is { } previous)
                    ranges[root] = previous;
                else
                    bounds[root].RemoveAt(bounds[root].Count - 1);
            }
        }

        /// <summary>Whether the first number is at most the second one plus the distance.</summary>
        private bool IsAtMost(Number number, Number other, Int128 distance)
        {
            if (number.Range.Maximum <= other.Range.Minimum + distance)
                return true;
            return number.Root is int root && other.Root is int otherRoot &&
                FindDistance(root, otherRoot) is { } found && found + number.Offset - other.Offset <= distance;
        }

        /// <summary>How much larger than the other value this one can be, or null if that is not known.</summary>
        private Int128? FindDistance(int root, int other)
        {
            if (root == other)
                return 0;
            if (!bounds.TryGetValue(root, out var list) || list.Count == 0)
                return null;
            FindBounds(root);
            var place = FindPlace(other);
            return place < 0 ? null : found[place].Distance;
        }

        private int FindPlace(int root)
        {
            for (var place = 0; place < found.Count; place++)
            {
                if (found[place].Root == root)
                    return place;
            }
            return -1;
        }

        /// <summary>
        /// Finds what a value is at most, also by way of others, and leaves it in <see cref="found"/>. The distances may
        /// be larger than necessary.
        /// </summary>
        private void FindBounds(int root)
        {
            found.Clear();
            found.Add((root, 0));
            for (var next = 0; next < found.Count; next++)
            {
                if (!bounds.TryGetValue(found[next].Root, out var list))
                    continue;

                // The last ones are of the closest checks.
                for (var index = list.Count - 1; index >= Math.Max(0, list.Count - SearchLimit); index--)
                {
                    var bound = (list[index].Root, Distance: found[next].Distance + list[index].Distance);
                    var place = FindPlace(bound.Root);
                    if (place < 0 && found.Count < SearchLimit)
                        found.Add(bound);
                    else if (place > next && bound.Distance < found[place].Distance)
                        found[place] = bound;
                }
            }
        }

        /// <summary>Learns from a branch what holds if control goes from the first block to the second.</summary>
        private void LearnEdge(int from, int to)
        {
            if (blocks[from].Terminator is MirBranch branch && branch.TrueTarget != branch.FalseTarget)
                LearnCondition(branch.Condition, to == branch.TrueTarget);
        }

        private void LearnCondition(int condition, bool isTrue)
        {
            var pending = new Queue<(int, bool)>([(condition, isTrue)]);
            for (var steps = 0; steps < SearchLimit && pending.TryDequeue(out var next); steps++)
            {
                (condition, isTrue) = next;
                var (block, definition) = definitions[condition];
                switch (definition)
                {
                    case MirUnary { Operator: MirUnaryOperator.Not } unary:
                        pending.Enqueue((unary.Operand, !isTrue));
                        break;
                    case MirBinary binary when MirValues.IsComparison(binary.Operator):
                        LearnComparison(binary, isTrue);
                        break;
                    case MirBinary { OperandType: ScalarType.Bool } binary when binary.Operator == (isTrue ? MirBinaryOperator.And : MirBinaryOperator.Or):
                        pending.Enqueue((binary.Left, isTrue));
                        pending.Enqueue((binary.Right, isTrue));
                        break;
                    case MirPhi phi:
                        LearnFromPhi(phi, block, isTrue, pending);
                        break;
                }
            }
        }

        /// <summary>
        /// The phi of a '&&' is only true if control came from its right side. The conditions of all branches on the
        /// way there then hold too.
        /// </summary>
        private void LearnFromPhi(MirPhi phi, int block, bool isTrue, Queue<(int, bool)> pending)
        {
            var possible = phi.Sources
                .Where(source => numbers[source.Value] is not (null, var constant) || constant == 0 != isTrue || !visited.Contains(source.Key))
                .Take(2)
                .ToArray();

            // Coming from its own loop, the phi's block has already changed what those conditions were about.
            if (possible is not [var (from, value)] || !visited.Contains(from) || IsInside(from, block))
                return;
            pending.Enqueue((value, isTrue));
            var end = dominators.ParentOf(block);
            for (int? place = from; place is int id && id != end && pending.Count < SearchLimit; place = dominators.ParentOf(id))
            {
                if (EntranceOf(blocks[id]) is int entrance && blocks[entrance].Terminator is MirBranch branch && branch.TrueTarget != branch.FalseTarget)
                    pending.Enqueue((branch.Condition, branch.TrueTarget == id));
            }
        }

        private void LearnComparison(MirBinary comparison, bool isTrue)
        {
            var (left, right, type) = (comparison.Left, comparison.Right, comparison.OperandType);
            if (type.IsFloat())
                return;
            switch (comparison.Operator, isTrue)
            {
                case (MirBinaryOperator.Less, true) or (MirBinaryOperator.GreaterEqual, false):
                    LearnAtMost(left, right, -1, type);
                    break;
                case (MirBinaryOperator.LessEqual, true) or (MirBinaryOperator.Greater, false):
                    LearnAtMost(left, right, 0, type);
                    break;
                case (MirBinaryOperator.Greater, true) or (MirBinaryOperator.LessEqual, false):
                    LearnAtMost(right, left, -1, type);
                    break;
                case (MirBinaryOperator.GreaterEqual, true) or (MirBinaryOperator.Less, false):
                    LearnAtMost(right, left, 0, type);
                    break;
                case (MirBinaryOperator.Equal, true) or (MirBinaryOperator.NotEqual, false):
                    LearnAtMost(left, right, 0, type);
                    LearnAtMost(right, left, 0, type);
                    break;
                default:
                    if (IsAtMost(Read(left, type), Read(right, type), 0))
                        LearnAtMost(left, right, -1, type);
                    else if (IsAtMost(Read(right, type), Read(left, type), 0))
                        LearnAtMost(right, left, -1, type);
                    break;
            }
        }

        /// <summary>Learns that the first value, if both are read as this type, is at most the second one plus the distance.</summary>
        private void LearnAtMost(int left, int right, Int128 distance, ScalarType type)
        {
            var (number, other) = (Read(left, type), Read(right, type));
            var range = number.Range.Intersect(new Range(number.Range.Minimum, other.Range.Maximum + distance));
            var otherRange = other.Range.Intersect(new Range(number.Range.Minimum - distance, other.Range.Maximum));
            if (range.IsEmpty || otherRange.IsEmpty)
                return;
            number = LearnRange(left, number, range, type);
            other = LearnRange(right, other, otherRange, type);
            if (number.Root is int root && other.Root is int otherRoot)
                AddBound(root, otherRoot, distance + other.Offset - number.Offset);
        }

        /// <summary>Learns that what an instruction read is in this range, and returns the number that this makes it.</summary>
        private Number LearnRange(int value, Number number, Range range, ScalarType type)
        {
            // If a value could be negative, reading it as unsigned gives another number. But one that turns out to be
            // small enough for both types is the same in both.
            if (number.Root is null && HasSize(value, type) && RangeOf(types[value]!.Value).Contains(range))
                number = NumberOf(value);
            Limit(number, range);
            return number;
        }

        /// <summary>Finds what the instruction gives. Returns whether its check always passes, or its sign is always zero.</summary>
        private bool Visit(MirInstruction instruction)
        {
            switch (instruction)
            {
                case MirConstant { Type: var type } constant when HoldsInteger(type):
                {
                    var bits = ConstantEvaluator.Normalize(constant.Value, type);
                    Int128 value = type.IsUnsigned() ? bits : unchecked((long)bits);
                    Define(constant.Destination, new Number(new Range(value, value)));
                    return false;
                }
                case MirUnary { Operator: MirUnaryOperator.Negate, OperandType: var type } unary when type.IsInteger() && !type.IsUnsigned():
                {
                    var (minimum, maximum) = Read(unary.Operand, type).Range;
                    return DefineResult(unary.Destination, new Number(new Range(-maximum, -minimum)), type, unary.IsUnchecked);
                }
                case MirBinary binary when HoldsInteger(binary.OperandType) && !MirValues.IsComparison(binary.Operator):
                    return VisitArithmetic(binary);
                case MirConversion conversion when conversion.SourceType.IsInteger() && conversion.TargetType.IsInteger():
                    return VisitConversion(conversion);
                case MirLoad load when sameLoads.TryGetValue(load.Destination, out var first):
                    numbers[load.Destination] = (first, 0);
                    return false;
                case MirLoad load when AllocationOf(load) is { } allocation:
                    Define(load.Destination, Fit(Read(allocation.Length, ScalarType.Long), ScalarType.Int) ?? new Number(new Range(0, int.MaxValue)));
                    return false;
                case MirLoad load:
                    Define(load.Destination, new Number(RangeInMemory(load.Type)));
                    return false;
                case MirBoundsCheck check:
                    return VisitBoundsCheck(check);
            }

            foreach (var (value, type) in MirValues.Definitions(instruction))
            {
                Define(value, instruction switch
                {
                    MirBinary => new Number(new Range(0, 1)),
                    MirOverlay => new Number(RangeInMemory(type)),
                    _ => Unknown(type),
                });
            }

            // The runtime accepts no other lengths.
            if (instruction is MirAllocateArray created)
                Limit(Read(created.Length, ScalarType.Long), new Range(0, int.MaxValue));
            return false;
        }

        /// <summary>Defines a value as a number of any size, of which the type's bits are left if there is no check.</summary>
        private bool DefineResult(int value, Number number, ScalarType type, bool isUnchecked)
        {
            if (isUnchecked)
            {
                Define(value, Fit(number, type) ?? Unknown(type));
                return false;
            }
            if (RangeOf(type).Contains(number.Range))
            {
                Define(value, number);
                return true;
            }
            DefineChecked(value, number, RangeOf(type), type);
            return false;
        }

        /// <summary>Defines a value that is only in use if a check found it to be in the range.</summary>
        private void DefineChecked(int value, Number number, Range range, ScalarType type)
        {
            range = range.Intersect(number.Range);
            if (range.IsEmpty)
            {
                Define(value, Unknown(type));
                return;
            }
            Limit(number, range);
            Define(value, Fit(number with { Range = range }, type) ?? Unknown(type));
        }

        private bool VisitArithmetic(MirBinary binary)
        {
            var (operation, type, result) = (binary.Operator, binary.OperandType, binary.Destination);
            var left = Read(binary.Left, type);
            var right = Read(binary.Right, IsShift(binary) ? ScalarType.Int : type);
            var (minimum, maximum) = left.Range;
            var (otherMinimum, otherMaximum) = right.Range;
            switch (operation)
            {
                case MirBinaryOperator.Add:
                {
                    var sum = right.IsConstant ? left.Add(otherMinimum)
                        : left.IsConstant ? right.Add(minimum)
                        : new Number(new Range(minimum + otherMinimum, maximum + otherMaximum));
                    var passes = DefineResult(result, sum, type, binary.IsUnchecked);
                    if (sum.Root is null && (!binary.IsUnchecked || RangeOf(type).Contains(sum.Range)))
                    {
                        if (otherMinimum >= 0)
                            Compare(left, NumberOf(result), -otherMinimum);
                        if (minimum >= 0)
                            Compare(right, NumberOf(result), -minimum);
                    }
                    return passes;
                }
                case MirBinaryOperator.Subtract:
                {
                    var difference = right.IsConstant ? left.Add(-otherMinimum) : new Number(DifferenceOf(left, right));
                    var passes = DefineResult(result, difference, type, binary.IsUnchecked);
                    if (difference.Root is null && otherMinimum >= 0 && (!binary.IsUnchecked || RangeOf(type).Contains(difference.Range)))
                        Compare(NumberOf(result), left, -otherMinimum);
                    return passes;
                }
                case MirBinaryOperator.Multiply:
                    return DefineResult(result, new Number(Corners(left.Range, right.Range, Multiply)), type, binary.IsUnchecked);
                case MirBinaryOperator.Divide:
                {
                    // Dividing by zero gives zero.
                    var quotient = otherMinimum > 0 ? Corners(left.Range, right.Range, (value, divisor) => value / divisor)
                        : new Range(Int128.Min(minimum, -maximum), Int128.Max(maximum, -minimum)).Unite(new Range(0, 0));
                    DefineChecked(result, new Number(quotient), RangeOf(type), type);
                    if (minimum >= 0 && otherMinimum >= 0)
                        Compare(NumberOf(result), left, 0);
                    return IsCheck(binary) && otherMinimum > 0;
                }
                case MirBinaryOperator.Remainder:
                {
                    // The result has the sign of the left side.
                    var limit = Int128.Max(0, Int128.Max(otherMaximum, -otherMinimum) - 1);
                    Define(result, new Number(new Range(
                        minimum >= 0 ? 0 : Int128.Max(minimum, -limit),
                        maximum <= 0 ? 0 : Int128.Min(maximum, limit))));
                    if (otherMinimum >= 0)
                    {
                        Limit(right, new Range(1, otherMaximum));
                        Compare(NumberOf(result), right, -1);
                    }
                    if (minimum >= 0)
                        Compare(NumberOf(result), left, 0);
                    return IsCheck(binary) && otherMinimum > 0;
                }
                case MirBinaryOperator.And when minimum >= 0 || otherMinimum >= 0:
                    Define(result, new Number(new Range(0, minimum < 0 ? otherMaximum : otherMinimum < 0 ? maximum : Int128.Min(maximum, otherMaximum))));
                    if (minimum >= 0)
                        Compare(NumberOf(result), left, 0);
                    if (otherMinimum >= 0)
                        Compare(NumberOf(result), right, 0);
                    return false;
                case MirBinaryOperator.Or or MirBinaryOperator.Xor when minimum >= 0 && otherMinimum >= 0:
                {
                    var bits = 128 - (int)Int128.LeadingZeroCount(Int128.Max(maximum, otherMaximum));
                    Define(result, new Number(new Range(0, (Int128.One << bits) - 1)));
                    return false;
                }
                case MirBinaryOperator.ShiftLeft or MirBinaryOperator.ShiftRight:
                {
                    // The processor ignores the upper bits of a count.
                    var counts = new Range(0, type.Is64Bit() ? 63 : 31);
                    if (counts.Contains(right.Range))
                        counts = right.Range;
                    if (operation == MirBinaryOperator.ShiftLeft)
                        return DefineResult(result, new Number(Corners(left.Range, counts, (value, count) => value << (int)count)), type, isUnchecked: true);
                    Define(result, new Number(Corners(left.Range, counts, (value, count) => value >> (int)count)));
                    if (minimum >= 0)
                        Compare(NumberOf(result), left, 0);
                    return false;
                }
                default:
                    Define(result, Unknown(type));
                    return false;
            }
        }

        /// <summary>Says that the first number is at most the second one plus the distance, if both have a name.</summary>
        private void Compare(Number number, Number other, Int128 distance)
        {
            if (number.Root is int root && other.Root is int otherRoot)
                AddBound(root, otherRoot, distance + other.Offset - number.Offset);
        }

        private Range DifferenceOf(Number left, Number right)
        {
            var range = new Range(left.Range.Minimum - right.Range.Maximum, left.Range.Maximum - right.Range.Minimum);
            if (left.Root is not int root || right.Root is not int other)
                return range;
            var offset = left.Offset - right.Offset;
            if (FindDistance(root, other) is { } most)
                range = range with { Maximum = Int128.Min(range.Maximum, most + offset) };
            if (FindDistance(other, root) is { } least)
                range = range with { Minimum = Int128.Max(range.Minimum, offset - least) };

            // What contradicts itself is never reached.
            return range.IsEmpty ? new Range(range.Maximum, range.Minimum) : range;
        }

        /// <summary>The range of an operation whose largest and smallest results are at the ends of its operands' ranges.</summary>
        private static Range Corners(Range left, Range right, Func<Int128, Int128, Int128> calculate)
        {
            var (first, second) = (calculate(left.Minimum, right.Minimum), calculate(left.Minimum, right.Maximum));
            var (third, fourth) = (calculate(left.Maximum, right.Minimum), calculate(left.Maximum, right.Maximum));
            return new Range(Int128.Min(Int128.Min(first, second), Int128.Min(third, fourth)), Int128.Max(Int128.Max(first, second), Int128.Max(third, fourth)));
        }

        /// <summary>Only the product of two large ulongs does not fit in 128 bits with a sign.</summary>
        private static Int128 Multiply(Int128 left, Int128 right) =>
            left > long.MaxValue && right > long.MaxValue ? Int128.MaxValue : left * right;

        private bool VisitConversion(MirConversion conversion)
        {
            var target = conversion.TargetType;
            var number = Read(conversion.Operand, conversion.SourceType);
            var (sourceRange, targetRange) = (RangeInType(conversion.SourceType), RangeInType(target));
            if (conversion.IsUnchecked)
            {
                var keepsNumber = target.Size() >= 4 || targetRange.Contains(number.Range);
                Define(conversion.Destination, keepsNumber ? Fit(number, target) ?? Unknown(target) : new Number(targetRange));
                return IsSignExtension(conversion) && number.Range.Minimum >= 0;
            }

            // The generated code only compares with the limits that the source type does not already have.
            var passing = new Range(
                sourceRange.Minimum < targetRange.Minimum ? targetRange.Minimum : number.Range.Minimum,
                sourceRange.Maximum > targetRange.Maximum ? targetRange.Maximum : number.Range.Maximum);
            DefineChecked(conversion.Destination, number, passing, target);
            return IsSignExtension(conversion) ? number.Range.Minimum >= 0 : IsCheck(conversion) && targetRange.Contains(number.Range);
        }

        private bool VisitBoundsCheck(MirBoundsCheck check)
        {
            var distance = check.IsInclusive ? 0 : -1;
            var type = check.Type.Is64Bit() ? ScalarType.ULong : ScalarType.UInt;

            // Lengths are never negative.
            if (check.Kind == PanicKind.IndexOutOfRange && HasSize(check.Limit, type))
                Limit(NumberOf(check.Limit), new Range(0, long.MaxValue));
            var passes = Passes(check, distance, type);
            LearnAtMost(check.Index, check.Limit, distance, type);
            return passes;
        }

        private bool Passes(MirBoundsCheck check, Int128 distance, ScalarType type)
        {
            if (!HasSize(check.Index, type) || !HasSize(check.Limit, type))
                return false;

            // If the index is not negative and the limit is not below it, reading both without signs changes neither.
            var (index, limit) = (NumberOf(check.Index), NumberOf(check.Limit));
            return index.Range.Minimum >= 0 && IsAtMost(index, limit, distance) ||
                IsAtMost(Read(check.Index, type), Read(check.Limit, type), distance);
        }
    }
}
