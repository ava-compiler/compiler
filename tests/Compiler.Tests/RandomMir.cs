using static Ava.Compiler.Tests.OptimizerTests;

namespace Ava.Compiler.Tests;

/// <summary>
/// Makes random functions and runs them, to find mistakes of <see cref="RangeChecks"/> or of all passes. Their blocks
/// go anywhere, so loops can have several entries and compare anything, but most values are small or almost too large.
/// </summary>
internal sealed class RandomMir
{
    private const int MaximumSteps = 60;

    private static readonly ScalarType[] Types = [ScalarType.Int, ScalarType.Int, ScalarType.Int, ScalarType.UInt, ScalarType.Long, ScalarType.ULong];
    private static readonly ScalarType[] SmallTypes = [ScalarType.SByte, ScalarType.Byte, ScalarType.Short, ScalarType.UShort, ScalarType.Char];
    private static readonly MirBinaryOperator[] Comparisons =
        [MirBinaryOperator.Less, MirBinaryOperator.LessEqual, MirBinaryOperator.Greater, MirBinaryOperator.GreaterEqual, MirBinaryOperator.Equal, MirBinaryOperator.NotEqual];
    private static readonly MirBinaryOperator[] Operators =
    [
        MirBinaryOperator.Add, MirBinaryOperator.Add, MirBinaryOperator.Add, MirBinaryOperator.Subtract, MirBinaryOperator.Subtract,
        MirBinaryOperator.Multiply, MirBinaryOperator.Divide, MirBinaryOperator.Remainder, MirBinaryOperator.And, MirBinaryOperator.Or,
        MirBinaryOperator.Xor, MirBinaryOperator.ShiftLeft, MirBinaryOperator.ShiftRight,
    ];

    // Value 0 is an array, and the others are the inputs.
    private static readonly ScalarType[] Parameters = [ScalarType.Reference, ScalarType.Int, ScalarType.Int, ScalarType.UInt, ScalarType.Long];
    private static readonly Optimizer.Context Context = new(new HashSet<int>(), Parameters.Length);

    private readonly Random random;
    private readonly List<ScalarType> types = [.. Parameters];
    private readonly HashSet<int> lengths = [];

    // Half of the functions only use int and have few blocks and instructions, so that these have more to do with each other.
    private readonly bool isSimple;

    // Whether there are also loads, stores, and calls.
    private readonly bool usesMemory;

    // Whether many blocks do nothing but find out where to go.
    private readonly bool hasTests;

    // Whether to create objects, which most of the memory accesses then use.
    private readonly bool usesObjects;
    private readonly HashSet<int> objects = [];

    private RandomMir(int seed, bool usesMemory = false, bool hasTests = false, bool usesObjects = false)
    {
        this.usesObjects = usesObjects;
        this.usesMemory = usesMemory;
        this.hasTests = hasTests;
        random = new Random(seed);
        isSimple = seed % 2 == 0;
    }

    /// <summary>Requires that functions do the same after all passes, which run twice as they do after inlining.</summary>
    /// <returns>How many runs came to an end.</returns>
    public static int CompareOptimized(int firstSeed, int count, bool hasTests = false, bool usesObjects = false) =>
        CompareRuns(firstSeed, count, blocks => Optimizer.Optimize(Optimizer.Optimize(blocks, Context), Context), hasTests, usesObjects);

    /// <summary>Requires that functions do the same after <see cref="ObjectSplitting"/>.</summary>
    /// <returns>How many functions it changed.</returns>
    public static int CompareSplit(int firstSeed, int count)
    {
        var changed = 0;
        CompareRuns(firstSeed, count, blocks =>
        {
            var result = ObjectSplitting.Run(blocks, Context);
            changed += ReferenceEquals(result, blocks) ? 0 : 1;
            return result;
        }, usesObjects: true);
        return changed;
    }

    /// <summary>Requires that functions do the same after <see cref="JumpThreading"/>.</summary>
    /// <returns>How many functions it changed.</returns>
    public static int CompareThreaded(int firstSeed, int count)
    {
        var changed = 0;
        CompareRuns(firstSeed, count, blocks =>
        {
            var result = JumpThreading.Run(blocks, Context);
            changed += ReferenceEquals(result, blocks) ? 0 : 1;
            return result;
        }, hasTests: true);
        return changed;
    }

    /// <summary>Requires that functions do the same after <see cref="LoopInversion"/>.</summary>
    /// <returns>How many functions it changed.</returns>
    public static int CompareInverted(int firstSeed, int count) => CompareChanged(firstSeed, count, blocks => LoopInversion.Run(blocks, Context, isForced: true));

    /// <summary>Requires that functions do the same after <see cref="DeadStores"/>.</summary>
    /// <returns>How many functions it changed.</returns>
    public static int CompareWithoutDeadStores(int firstSeed, int count) => CompareChanged(firstSeed, count, blocks => DeadStores.Run(blocks, Context));

    private static int CompareChanged(int firstSeed, int count, Func<IReadOnlyList<MirBasicBlock>, IReadOnlyList<MirBasicBlock>> pass)
    {
        var changed = 0;
        CompareRuns(firstSeed, count, blocks =>
        {
            var result = pass(blocks);
            changed += ReferenceEquals(result, blocks) ? 0 : 1;
            return result;
        });
        return changed;
    }

    private static int CompareRuns(int firstSeed, int count, Func<IReadOnlyList<MirBasicBlock>, IReadOnlyList<MirBasicBlock>> optimize, bool hasTests = false, bool usesObjects = false)
    {
        var finished = 0;
        for (var seed = firstSeed; seed < firstSeed + count; seed++)
        {
            var function = new RandomMir(seed, usesMemory: true, hasTests, usesObjects);
            var blocks = function.Create();
            Assert.Equal("", MirVerifier.FindProblem(blocks, Context) ?? "");
            var result = optimize(blocks);
            Assert.Equal("", MirVerifier.FindProblem(result, Context) ?? "");
            for (var run = 0; run < 8; run++)
            {
                var inputs = function.CreateInputs();
                var (expected, expectedEnd) = Observe(blocks, inputs);
                var (actual, end) = Observe(result, inputs);

                // If one was cut off, the other can have come further.
                var isCut = expectedEnd is null || end is null;
                var length = isCut ? Math.Min(expected.Count, actual.Count) : Math.Max(expected.Count, actual.Count);
                if (!expected.Take(length).SequenceEqual(actual.Take(length)) || (!isCut && expectedEnd != end) ||
                    (expectedEnd is not null && actual.Count > expected.Count) || (end is not null && expected.Count > actual.Count))
                {
                    throw new InvalidOperationException(
                        $"Seed {seed}: expected {string.Join(' ', expected)} {expectedEnd ?? "..."}, got {string.Join(' ', actual)} {end ?? "..."}.");
                }
                finished += isCut ? 0 : 1;
            }
        }
        return finished;
    }

    /// <summary>
    /// Runs until the end, a panic, or for long enough. Returns what others can see: what calls get, the memory that
    /// they find, and how the function ends, or null if it was cut off.
    /// </summary>
    private static (List<ulong> Seen, string? End) Observe(IReadOnlyList<MirBasicBlock> blocks, ulong[] inputs)
    {
        var count = blocks
            .SelectMany(block => block.Phis.Select(phi => phi.Destination).Concat(block.Instructions.SelectMany(located => MirValues.Definitions(located.Instruction)).Select(definition => definition.Value)))
            .Append(inputs.Length).Max() + 1;
        var values = new ulong[count];
        inputs.CopyTo(values, 0);
        var byId = blocks.ToDictionary(block => block.Id);
        var seen = new List<ulong>();
        var memory = new SortedDictionary<(ulong Target, uint Place), byte>();
        var current = blocks[0];

        // Objects have numbers above all arrays that are parameters, whose number is their length. These can end up in arrays,
        // so they do not depend on how many other objects there are. New arrays have their place among these above the
        // length, because no pass removes them.
        var created = new Dictionary<int, ulong>();
        var arrayCount = 0UL;
        for (var step = 0; step < MaximumSteps; step++)
        {
            foreach (var (instruction, _) in current.Instructions)
            {
                switch (instruction)
                {
                    case MirAllocateObject allocation:
                        created[allocation.Destination] = created.GetValueOrDefault(allocation.Destination) + 1;
                        values[allocation.Destination] = (1UL << 31) + (ulong)allocation.Destination * 256 + created[allocation.Destination];
                        for (var index = 0; index < 8; index++)
                            memory[(values[allocation.Destination], (uint)index)] = (byte)(values[allocation.TypeIndex] >> index * 8);
                        break;
                    case MirSafepoint:
                        break;
                    case MirLoad load when load.Memory != MirMemory.Fixed || load.Address.Displacement == 0:
                    {
                        var bytes = Enumerable.Range(0, load.Type.Size()).Select(index => memory.GetValueOrDefault(AddressOf(load.Address, index)));
                        values[load.Destination] = ConstantEvaluator.Normalize(bytes.Index().Aggregate(0UL, (bits, item) => bits | (ulong)item.Item << item.Index * 8), load.Type);
                        break;
                    }
                    case MirStore store:
                        for (var index = 0; index < store.Type.Size(); index++)
                            memory[AddressOf(store.Address, index)] = (byte)(values[store.Value] >> index * 8);
                        if (store.Memory == MirMemory.Shared)
                            LetOthersRun();
                        break;
                    case MirCall call:
                        seen.AddRange(call.Arguments.Select(argument => ConstantEvaluator.Normalize(values[argument.Values[0]], ScalarType.Int)));
                        LetOthersRun();
                        break;
                    case MirAllocateArray allocation when values[allocation.Length] <= int.MaxValue:
                        values[allocation.Destination] = values[allocation.Length] + (++arrayCount << 32);
                        break;
                    default:
                        if (Execute(instruction, values))
                            break;

                        // The evaluator leaves some results to the generated code. Those are not known, and are no panic.
                        var hasEffect = instruction is MirBoundsCheck or MirAllocateArray || DeadCode.HasEffect(instruction, _ => null);
                        return (seen, hasEffect ? instruction is MirBoundsCheck check ? check.Kind.ToString() : "panic" : null);
                }
            }
            var next = Next(current, values);
            if (next < 0)
                return (seen, "return");
            Move(current, byId[next], values);
            current = byId[next];
        }
        return (seen, null);

        (ulong Target, uint Place) AddressOf(MirAddress address, int offset) =>
            (values[address.Base], unchecked((uint)((address.Index is int index ? values[index] * (ulong)address.Scale : 0) + (ulong)(address.Displacement + offset))));

        // Sees all memory but that of the objects, and changes some of it. Whether zero was stored makes no difference.
        void LetOthersRun()
        {
            seen.Add(memory.Where(item => item.Value != 0 && IsArray(item.Key.Target)).Aggregate(17UL, (sum, item) => unchecked(((sum * 31 + item.Key.Target) * 31 + item.Key.Place) * 31 + item.Value)));
            foreach (var (place, _) in memory.Where(item => item.Value != 0 && item.Key.Place % 8 == 0 && IsArray(item.Key.Target)).ToArray())
                memory[place] = (byte)(memory[place] + seen.Count);
        }

        static bool IsArray(ulong target) => target is <= int.MaxValue or > uint.MaxValue;
    }

    /// <summary>Creates a function for <see cref="NativeMirTests"/>, and describes runs of it that come to an end there too.</summary>
    public static (IReadOnlyList<MirBasicBlock> Blocks, List<(ulong[] Inputs, string Output)> Runs) CreateNative(int seed)
    {
        var function = new RandomMir(seed, usesMemory: true, hasTests: seed % 3 == 0);
        var blocks = function.Create();
        if (seed % 4 < 2)
            blocks = Optimizer.Optimize(blocks, Context);
        var runs = new List<(ulong[], string)>();
        for (var run = 0; run < 8; run++)
        {
            var inputs = function.CreateInputs();
            if (DescribeNative(blocks, inputs) is { } output)
                runs.Add((inputs, output));
        }
        return (blocks, runs);
    }

    /// <summary>
    /// What the driver of the native test prints, or null if the run does not end soon, uses memory outside of the first
    /// elements of an array, or leaves a result to the generated code.
    /// </summary>
    private static string? DescribeNative(IReadOnlyList<MirBasicBlock> blocks, ulong[] inputs)
    {
        const int CheckedSize = 16;
        var values = new ulong[blocks.SelectMany(block => block.Phis.Select(phi => phi.Destination)
            .Concat(block.Instructions.SelectMany(located => MirValues.Definitions(located.Instruction)).Select(definition => definition.Value))).Append(inputs.Length).Max() + 1];
        inputs.CopyTo(values, 0);
        var byId = blocks.ToDictionary(block => block.Id);
        var arrays = Enumerable.Range(0, 12).Select(_ => new byte[CheckedSize]).ToArray();
        var output = "";
        var seen = 0;
        var current = blocks[0];
        for (var step = 0; step < MaximumSteps; step++)
        {
            foreach (var (instruction, _) in current.Instructions)
            {
                switch (instruction)
                {
                    case MirSafepoint:
                        break;
                    case MirLoad { Memory: not MirMemory.Fixed } load:
                    {
                        if (Find(load.Address, load.Type) is not var (array, offset))
                            return null;
                        var bits = 0UL;
                        for (var index = load.Type.Size() - 1; index >= 0; index--)
                            bits = bits << 8 | arrays[array][offset + index];
                        values[load.Destination] = ConstantEvaluator.Normalize(bits, load.Type);
                        break;
                    }
                    case MirStore store:
                    {
                        if (Find(store.Address, store.Type) is not var (array, offset))
                            return null;
                        for (var index = 0; index < store.Type.Size(); index++)
                            arrays[array][offset + index] = (byte)(values[store.Value] >> index * 8);
                        break;
                    }
                    case MirCall call:
                        output += $"{(int)values[call.Arguments[0].Values[0]]},{(int)values[call.Arguments[1].Values[0]]} ";
                        seen++;
                        foreach (var array in arrays)
                            array[0] += (byte)seen;
                        break;
                    case MirAllocateArray allocation when values[allocation.Length] >= (ulong)arrays.Length:
                    case MirBinary { IsUnchecked: true } division when !HasPositiveDivisor(division, values):
                        return null;
                    default:
                        if (Execute(instruction, values))
                            break;
                        return instruction is MirBoundsCheck || DeadCode.HasEffect(instruction, _ => null) ? $"{output}panic {Sum()}" : null;
                }
            }
            var next = Next(current, values);
            if (next < 0)
                return $"{output}return {Sum()}";
            Move(current, byId[next], values);
            current = byId[next];
        }
        return null;

        (int Array, int Offset)? Find(MirAddress address, ScalarType type)
        {
            var offset = unchecked((address.Index is int index ? values[index] * (ulong)address.Scale : 0) + (ulong)address.Displacement - ArrayType.ElementsOffset);
            return offset <= (ulong)(CheckedSize - type.Size()) ? ((int)values[address.Base], (int)offset) : null;
        }

        uint Sum() => arrays.SelectMany(array => array).Aggregate(17U, (sum, value) => unchecked(sum * 31 + value));
    }

    /// <returns>How many checks that were removed ran.</returns>
    public static int Compare(int firstSeed, int count)
    {
        var passed = 0;
        for (var seed = firstSeed; seed < firstSeed + count; seed++)
        {
            var function = new RandomMir(seed);
            var blocks = function.Create();
            Assert.Equal("", MirVerifier.FindProblem(blocks, Context) ?? "", $"Seed {seed}: {MirVerifier.FindProblem(blocks, Context)}");
            var result = RangeChecks.Run(blocks, Context);
            Assert.Equal("", MirVerifier.FindProblem(result, Context) ?? "");
            var removed = FindRemoved(blocks, result);
            for (var run = 0; run < 8 && removed.Count != 0; run++)
            {
                if (function.Run(blocks, removed, ref passed) is { } wrong)
                    throw new InvalidOperationException($"Seed {seed}: the check of {wrong} panics.");
            }
        }
        Assert.True(passed > count, $"Only {passed} removed checks ran.");
        return passed;
    }

    private static HashSet<MirInstruction> FindRemoved(IReadOnlyList<MirBasicBlock> blocks, IReadOnlyList<MirBasicBlock> result)
    {
        var kept = result.SelectMany(block => block.Instructions).Select(located => located.Instruction).ToHashSet<MirInstruction>(ReferenceEqualityComparer.Instance);
        return blocks.SelectMany(block => block.Instructions).Select(located => located.Instruction)
            .Where(instruction => !kept.Contains(instruction)).ToHashSet<MirInstruction>(ReferenceEqualityComparer.Instance);
    }

    private IReadOnlyList<MirBasicBlock> Create()
    {
        var blocks = CreateBlocks();
        var dominators = new Dominators(blocks);
        var values = new Dictionary<int, List<int>>();
        var created = new Dictionary<int, MirBasicBlock>();
        foreach (var id in dominators.Order)
        {
            var block = blocks.Single(block => block.Id == id);
            List<int> known = dominators.ParentOf(id) is int parent ? [.. values[parent]] : [.. Enumerable.Range(0, Parameters.Length)];
            values.Add(id, known);
            var phis = new List<MirPhi>();
            for (var count = block.Predecessors.Count < 2 ? 0 : random.Next(1, 4); count > 0; count--)
            {
                var type = random.Next(5) == 0 ? ScalarType.Bool : usesObjects && random.Next(6) == 0 ? ScalarType.Reference : PickType();
                if (type == ScalarType.Reference)
                    objects.Add(types.Count);
                phis.Add(new MirPhi(Define(type, known), type, []));
            }
            var instructions = new List<MirInstruction>();
            if (hasTests && phis.Count != 0 && block.Terminator is MirBranch test && random.Next(3) != 0)
            {
                phis.Add(new MirPhi(Define(ScalarType.Bool, known), ScalarType.Bool, []));
                var condition = phis[^1].Destination;
                if (random.Next(2) == 0)
                {
                    var limit = Constant(ScalarType.Int, (ulong)random.Next(11), known);
                    phis.Add(new MirPhi(Define(ScalarType.Int, known), ScalarType.Int, []));
                    condition = Define(ScalarType.Bool, known);
                    instructions.AddRange([limit, new MirBinary(condition, Pick(Comparisons), phis[^1].Destination, limit.Destination, ScalarType.Int)]);
                }
                created.Add(id, Block(id, [.. block.Predecessors], test with { Condition = condition }, [.. instructions]) with { Phis = phis });
                continue;
            }
            if (id == 0)
            {
                instructions.AddRange([Constant(ScalarType.Bool, 0, known), Constant(ScalarType.Bool, 1, known), Constant(ScalarType.Int, 0, known), Constant(ScalarType.Int, 10, known)]);
                AddLength(instructions, known);

                // For phis, which must not mix objects with arrays, because these have different types.
                if (usesObjects)
                    AddObject(instructions, known);
            }
            foreach (var phi in phis.Where(phi => phi.Type is not (ScalarType.Bool or ScalarType.Reference) && random.Next(3) != 0))
            {
                var step = Constant(phi.Type, (ulong)random.Next(1, 3), known);
                instructions.Add(step);
                instructions.Add(new MirBinary(Define(phi.Type, known), random.Next(3) == 0 ? MirBinaryOperator.Subtract : MirBinaryOperator.Add,
                    phi.Destination, step.Destination, phi.Type, random.Next(4) == 0));
            }
            for (var count = isSimple ? random.Next(4) : random.Next(2, 9); count > 0; count--)
                AddInstruction(instructions, known);
            var terminator = block.Terminator;
            if (usesMemory && terminator is MirReturn)
                AddCall(instructions, known);
            if (terminator is MirBranch branch)
            {
                if (random.Next(4) != 0)
                    AddComparison(instructions, known);
                terminator = branch with { Condition = Find(ScalarType.Bool, instructions, known) };
            }
            created.Add(id, Block(id, [.. block.Predecessors], terminator, [.. instructions]) with { Phis = phis });
        }

        foreach (var block in created.Values)
        {
            foreach (var phi in block.Phis)
            {
                foreach (var predecessor in block.Predecessors)
                {
                    var known = values[predecessor].Where(value => IsSimilar(types[value], phi.Type) && (phi.Type != ScalarType.Reference || objects.Contains(value))).ToArray();
                    if (hasTests && random.Next(2) == 0)
                    {
                        var constants = created.Values.SelectMany(other => other.Instructions).Select(located => located.Instruction).OfType<MirConstant>()
                            .Select(constant => constant.Destination).Intersect(known).ToArray();
                        known = constants.Length != 0 ? constants : known;
                    }

                    // A value that comes after the phi is often its next one.
                    var later = known.Where(value => value > phi.Destination).Take(6).ToArray();
                    if (known.Length != 0)
                        phi.Sources.Add(predecessor, later.Length != 0 && random.Next(4) != 0 ? Pick(later) : random.Next(2) == 0 ? Pick(known.Take(6)) : Pick(known));
                }
            }
        }

        // A block has no value of the type if its phi has no source.
        return created.Values.Any(block => block.Phis.Any(phi => phi.Sources.Count != block.Predecessors.Count))
            ? Restart() : [.. dominators.Order.Select(id => created[id])];
    }

    private IReadOnlyList<MirBasicBlock> Restart()
    {
        types.RemoveRange(Parameters.Length, types.Count - Parameters.Length);
        lengths.Clear();
        objects.Clear();
        return Create();
    }

    /// <summary>Creates blocks without instructions that can all be reached.</summary>
    private IReadOnlyList<MirBasicBlock> CreateBlocks()
    {
        var count = random.Next(2, isSimple ? 5 : 9);
        var terminators = Enumerable.Range(0, count).Select<int, MirTerminator>(id => random.Next(8) switch
        {
            // Goes back, so that there are many loops, or to the next block.
            > 3 when isSimple && id != 0 => random.Next(2) == 0
                ? new MirBranch(0, random.Next(1, id + 1), Math.Min(id + 1, count - 1)) : new MirBranch(0, Math.Min(id + 1, count - 1), random.Next(1, id + 1)),
            0 when id != 0 => new MirReturn([]),
            < 3 => new MirGoto(random.Next(1, count)),
            _ => new MirBranch(0, random.Next(2) == 0 ? Math.Min(id + 1, count - 1) : random.Next(1, count), random.Next(1, count)),
        }).ToArray();
        var reached = new HashSet<int> { 0 };
        var pending = new Stack<int>([0]);
        while (pending.TryPop(out var id))
        {
            foreach (var next in MirValues.Successors(terminators[id]).Where(reached.Add))
                pending.Push(next);
        }
        return [.. reached.Order().Select(id => Block(
            id, [.. reached.Where(other => MirValues.Successors(terminators[other]).Contains(id)).Order()], terminators[id]))];
    }

    private void AddInstruction(List<MirInstruction> instructions, List<int> known)
    {
        if (usesObjects && random.Next(3) == 0)
        {
            AddObjectAccess(instructions, known);
            return;
        }
        if (usesMemory && random.Next(2) == 0)
        {
            AddAccess(instructions, known);
            return;
        }
        var type = PickType();
        switch (random.Next(16))
        {
            case 0 or 1:
                instructions.Add(Constant(type, RandomBits(), known));
                break;
            case 2:
                AddLength(instructions, known);
                break;
            case 3 or 4 when known.Any(lengths.Contains):
                instructions.Add(new MirBoundsCheck(Find(ScalarType.Int, instructions, known), Pick(known.Where(lengths.Contains)), ScalarType.Int, random.Next(4) == 0));
                break;
            case 3 or 4 or 5 or 6:
                instructions.Add(new MirBoundsCheck(Find(type, instructions, known), Find(type, instructions, known), type, random.Next(3) == 0, PanicKind.Overflow));
                break;
            case 7:
                AddComparison(instructions, known);
                break;
            case 8:
            {
                var target = random.Next(3) == 0 ? Pick(SmallTypes) : Pick(Types);
                var operand = Pick(known.Where(value => types[value].IsInteger()));
                instructions.Add(new MirConversion(Define(target, known), operand, types[operand], target, random.Next(3) == 0));
                break;
            }
            case 9 when random.Next(2) == 0:
            {
                var length = Find(ScalarType.Long, instructions, known, isNew: random.Next(2) == 0);
                instructions.Add(new MirAllocateArray(Define(ScalarType.Reference, known), length, 0));
                break;
            }
            case 9:
            {
                var (operand, other) = (Find(ScalarType.Bool, instructions, known), Find(ScalarType.Bool, instructions, known));
                instructions.Add(random.Next(2) == 0
                    ? new MirUnary(Define(ScalarType.Bool, known), MirUnaryOperator.Not, operand, ScalarType.Bool)
                    : new MirBinary(Define(ScalarType.Bool, known), random.Next(2) == 0 ? MirBinaryOperator.And : MirBinaryOperator.Or, operand, other, ScalarType.Bool));
                break;
            }
            case 10:
            {
                var signed = type.Is64Bit() ? ScalarType.Long : ScalarType.Int;
                var operand = Find(signed, instructions, known);
                instructions.Add(new MirUnary(Define(signed, known), MirUnaryOperator.Negate, operand, signed, random.Next(3) == 0));
                break;
            }
            default:
            {
                var operation = isSimple && random.Next(4) != 0 ? Pick(Operators.Take(5)) : Pick(Operators);
                var left = Find(type, instructions, known);
                var right = Find(operation is MirBinaryOperator.ShiftLeft or MirBinaryOperator.ShiftRight ? ScalarType.Int : type, instructions, known);
                instructions.Add(new MirBinary(Define(type, known), operation, left, right, type, random.Next(3) == 0));
                break;
            }
        }
    }

    private void AddAccess(List<MirInstruction> instructions, List<int> known)
    {
        // The places are few and some overlap, so that many accesses are to the same one.
        var array = Pick(known.Where(value => types[value] == ScalarType.Reference && !objects.Contains(value)));
        var address = random.Next(3) == 0
            ? new MirAddress(array, Find(ScalarType.Long, instructions, known), 4, ArrayType.ElementsOffset)
            : new MirAddress(array, null, 1, ArrayType.ElementsOffset + random.Next(3) * 4);
        var type = random.Next(4) == 0 ? ScalarType.Long : ScalarType.Int;
        var memory = random.Next(8) == 0 ? MirMemory.Shared : MirMemory.Ordinary;
        switch (random.Next(8))
        {
            case 0:
                AddCall(instructions, known);
                break;
            case 1:
                instructions.Add(new MirSafepoint());
                break;
            case 2 or 3 or 4:
                instructions.Add(new MirStore(address, Find(type, instructions, known), type, Memory: memory));
                break;
            default:
                instructions.Add(new MirLoad(Define(type, known), address, type, memory));
                break;
        }
    }

    /// <summary>Creates an object or uses one, mostly in a way that does not let others see it.</summary>
    private void AddObjectAccess(List<MirInstruction> instructions, List<int> known)
    {
        var existing = known.Where(objects.Contains).ToArray();
        if (random.Next(6) == 0)
        {
            AddObject(instructions, known);
            return;
        }
        var target = Pick(existing);

        // The fields are an int, a long, and another object. Sometimes, two ints take the place of the long.
        var (offset, type) = random.Next(40) == 0 ? (ObjectType.FieldsOffset + 12, ScalarType.Int)
            : random.Next(2) == 0 ? (ObjectType.FieldsOffset, ScalarType.Int) : (ObjectType.FieldsOffset + 8, ScalarType.Long);
        var address = new MirAddress(target, null, 1, offset);
        switch (random.Next(12))
        {
            case 0:
                instructions.Add(new MirLoad(Define(ScalarType.Long, known), address with { Displacement = 0 }, ScalarType.Long, MirMemory.Fixed));
                break;
            case 1:
                instructions.Add(new MirBinary(Define(ScalarType.Bool, known), random.Next(2) == 0 ? MirBinaryOperator.Equal : MirBinaryOperator.NotEqual,
                    target, random.Next(2) == 0 ? target : Pick(known.Where(value => types[value] == ScalarType.Reference)), ScalarType.Reference));
                break;
            case 2:
                instructions.Add(new MirStore(address with { Displacement = ObjectType.FieldsOffset + 16 }, Pick(existing), ScalarType.Reference));
                break;
            case 3 or 4 or 5 or 6:
                instructions.Add(new MirStore(address, Find(type, instructions, known), type));
                break;
            default:
                instructions.Add(new MirLoad(Define(type, known), address, type));
                break;
        }
    }

    private void AddObject(List<MirInstruction> instructions, List<int> known)
    {
        var typeIndex = Constant(ScalarType.Long, (ulong)random.Next(20), known);
        objects.Add(types.Count);
        instructions.AddRange([typeIndex, new MirAllocateObject(Define(ScalarType.Reference, known), new FrameType("F"), typeIndex.Destination)]);
    }

    private void AddCall(List<MirInstruction> instructions, List<int> known) => instructions.Add(new MirCall(
        [], "F", [new MirArgument(AvaType.Int, [Find(ScalarType.Int, instructions, known)]), new MirArgument(AvaType.Int, [Find(ScalarType.Int, instructions, known)])], AvaType.Unit));

    private void AddLength(List<MirInstruction> instructions, List<int> known)
    {
        var address = new MirAddress(Pick(known.Where(value => types[value] == ScalarType.Reference && !objects.Contains(value))), null, 1, ArrayType.LengthOffset);
        lengths.Add(types.Count);
        instructions.Add(new MirLoad(Define(ScalarType.Int, known), address, ScalarType.Int, MirMemory.Fixed));
    }

    private void AddComparison(List<MirInstruction> instructions, List<int> known)
    {
        var type = PickType();
        var (left, right) = (Find(type, instructions, known), Find(type, instructions, known));
        instructions.Add(new MirBinary(Define(ScalarType.Bool, known), Pick(Comparisons), left, right, type));
    }

    /// <summary>A value that an instruction can use as this type, which may have another one of the same size.</summary>
    private int Find(ScalarType type, List<MirInstruction> instructions, List<int> known, bool isNew = false)
    {
        var fitting = known.Where(value => IsSimilar(types[value], type)).ToArray();
        if (fitting.Length != 0 && !isNew && random.Next(8) != 0)
            return random.Next(2) == 0 ? Pick(fitting) : Pick(fitting.TakeLast(5));
        instructions.Add(Constant(type, type == ScalarType.Bool ? (ulong)random.Next(2) : isNew ? (ulong)random.Next(20) : RandomBits(), known));
        return known[^1];
    }

    private MirConstant Constant(ScalarType type, ulong value, List<int> known) => new(Define(type, known), ConstantEvaluator.Normalize(value, type), type);

    private static bool IsSimilar(ScalarType type, ScalarType other) =>
        type == other || type.IsInteger() && other.IsInteger() && type.Is64Bit() == other.Is64Bit();

    private int Define(ScalarType type, List<int> known)
    {
        known.Add(types.Count);
        types.Add(type);
        return types.Count - 1;
    }

    private ulong RandomBits() => random.Next(8) switch
    {
        0 => unchecked((ulong)-random.Next(4)),
        1 => unchecked((ulong)(int.MaxValue - random.Next(3))),
        2 => unchecked((ulong)(long)(int.MinValue + random.Next(3))),
        3 => Pick<ulong>([uint.MaxValue, long.MaxValue, 1UL << 63, ulong.MaxValue, 1UL << 32]),
        _ => (ulong)random.Next(20),
    };

    private ScalarType PickType() => isSimple ? ScalarType.Int : Pick(Types);

    private T Pick<T>(IEnumerable<T> choices)
    {
        var list = choices.ToArray();
        return list[random.Next(list.Length)];
    }

    /// <summary>Runs until the end, a panic, or for long enough. Returns the instruction that panics though its check was removed.</summary>
    private MirInstruction? Run(IReadOnlyList<MirBasicBlock> blocks, HashSet<MirInstruction> removed, ref int passed)
    {
        var values = new ulong[types.Count];
        CreateInputs().CopyTo(values, 0);
        var byId = blocks.ToDictionary(block => block.Id);
        var current = blocks[0];
        for (var step = 0; step < MaximumSteps; step++)
        {
            foreach (var (instruction, _) in current.Instructions)
            {
                if (!Execute(instruction, values) || removed.Contains(instruction) && instruction is MirBinary division && !HasPositiveDivisor(division, values))
                    return removed.Contains(instruction) ? instruction : null;
                if (removed.Contains(instruction))
                    passed++;
            }
            var next = Next(current, values);
            if (next < 0)
                return null;
            Move(current, byId[next], values);
            current = byId[next];
        }
        return null;
    }

    private static bool HasPositiveDivisor(MirBinary binary, ulong[] values) =>
        binary.Operator is not (MirBinaryOperator.Divide or MirBinaryOperator.Remainder) || binary.OperandType switch
        {
            ScalarType.Int => (int)values[binary.Right] > 0,
            ScalarType.UInt => (uint)values[binary.Right] > 0,
            ScalarType.Long => (long)values[binary.Right] > 0,
            _ => values[binary.Right] > 0,
        };

    /// <summary>An array is only its length, so all of the same length are the same one.</summary>
    private ulong[] CreateInputs() =>
        [.. Parameters.Select(type => type == ScalarType.Reference ? (ulong)random.Next(12) : ConstantEvaluator.Normalize(RandomBits(), type))];

    private static int Next(MirBasicBlock block, ulong[] values) => block.Terminator switch
    {
        MirGoto jump => jump.Target,
        MirBranch branch => values[branch.Condition] != 0 ? branch.TrueTarget : branch.FalseTarget,
        _ => -1,
    };

    private static void Move(MirBasicBlock from, MirBasicBlock to, ulong[] values)
    {
        var moves = to.Phis.Select(phi => (phi.Destination, Value: ConstantEvaluator.Normalize(values[phi.Sources[from.Id]], phi.Type))).ToArray();
        foreach (var (destination, value) in moves)
            values[destination] = value;
    }

    /// <summary>Returns whether the function goes on.</summary>
    private static bool Execute(MirInstruction instruction, ulong[] values)
    {
        switch (instruction)
        {
            case MirBoundsCheck check:
                return ConstantEvaluator.Succeeds(check, values[check.Index], values[check.Limit]);
            case MirLoad load:
                values[load.Destination] = values[load.Address.Base] & uint.MaxValue;
                return true;
            case MirAllocateArray allocation:
                values[allocation.Destination] = values[allocation.Length];
                return values[allocation.Length] <= int.MaxValue;
            case MirBinary { Operator: MirBinaryOperator.Divide } division when (division.OperandType.Is64Bit() ? values[division.Right] : (uint)values[division.Right]) == 0:
                values[division.Destination] = 0;
                return true;
        }
        if (ConstantEvaluator.Evaluate(instruction, value => values[value]) is not ulong result)
            return false;
        values[MirValues.Definitions(instruction).Single().Value] = result;
        return true;
    }
}
