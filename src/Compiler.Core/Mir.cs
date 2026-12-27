namespace Ava.Compiler;

internal sealed record MirProgram(
    IReadOnlyList<MirFunction> Functions,
    ObjectTypeTable ObjectTypes,
    string EntryPointSymbol,
    bool EntryPointReturnsValue);

/// <summary>
/// Values are scalars, identified by number. A struct, tuple, or slice is one value per
/// <see cref="Leaf"/>, so only arrays need memory operations. The parameters' leaves are
/// values 0 and up, in order.
/// </summary>
internal sealed record MirFunction(
    string Symbol,
    IReadOnlyList<AvaType> ParameterTypes,
    AvaType ReturnType,
    IReadOnlyList<MirBasicBlock> Blocks,
    int SourceOffset);

internal sealed record MirBasicBlock(
    int Id,
    IReadOnlyList<MirPhi> Phis,
    IReadOnlyList<LocatedMirInstruction> Instructions,
    IReadOnlyList<int> Predecessors,
    MirTerminator Terminator,
    int TerminatorOffset);

internal sealed record LocatedMirInstruction(MirInstruction Instruction, int SourceOffset);

internal abstract record MirInstruction;

internal sealed record MirPanic : MirInstruction;

internal sealed record MirPhi(int Destination, ScalarType Type, Dictionary<int, int> Sources);

internal sealed record MirConstant(int Destination, ulong Value, ScalarType Type) : MirInstruction;

internal enum MirUnaryOperator
{
    Negate,
    Not,
}

internal sealed record MirUnary(
    int Destination,
    MirUnaryOperator Operator,
    int Operand,
    ScalarType OperandType) : MirInstruction;

internal sealed record MirConversion(
    int Destination,
    int Operand,
    ScalarType SourceType,
    ScalarType TargetType) : MirInstruction;

internal enum MirBinaryOperator
{
    Add,
    Subtract,
    Multiply,
    Divide,
    Remainder,
    Equal,
    NotEqual,
    Less,
    LessEqual,
    Greater,
    GreaterEqual,

    /// <summary>Logical and of two bools that are both already evaluated.</summary>
    And,
}

internal sealed record MirBinary(
    int Destination,
    MirBinaryOperator Operator,
    int Left,
    int Right,
    ScalarType OperandType) : MirInstruction;

/// <summary>Panics unless Index is below Limit, or at most Limit if inclusive. Negative indexes fail.</summary>
internal sealed record MirBoundsCheck(int Index, int Limit, ScalarType Type, bool IsInclusive) : MirInstruction;

/// <summary>Multiplies a checked element index by the element size, which cannot overflow.</summary>
internal sealed record MirScale(int Destination, int Index, int Factor) : MirInstruction;

/// <summary>
/// Base + Index * Scale + Displacement. Base is always the start of a managed object, so no
/// interior pointer outlives the instruction that uses the address.
/// </summary>
internal sealed record MirAddress(int Base, int? Index, int Scale, int Displacement);

internal sealed record MirLoad(int Destination, MirAddress Address, ScalarType Type) : MirInstruction;

internal sealed record MirStore(MirAddress Address, int Value, ScalarType Type) : MirInstruction;

/// <summary>Creates a zeroed object. May collect garbage, and so may move every object.</summary>
internal sealed record MirAllocateObject(int Destination, ClassType Type, int TypeIndex) : MirInstruction;

/// <summary>Creates a zeroed array. May collect garbage, and so may move every object.</summary>
/// <param name="Length">A long. The runtime panics if it is not a valid length.</param>
internal sealed record MirAllocateArray(int Destination, int Length, int TypeIndex) : MirInstruction;

/// <summary>A point where other threads can stop this one to collect garbage.</summary>
internal sealed record MirSafepoint : MirInstruction;

internal sealed record MirArgument(AvaType Type, IReadOnlyList<int> Values);

internal sealed record MirCall(
    IReadOnlyList<int> Destinations,
    string Symbol,
    IReadOnlyList<MirArgument> Arguments,
    AvaType ReturnType) : MirInstruction
{
    /// <summary>The symbols of Ava functions start with a capital.</summary>
    public bool IsRuntimeCall => Symbol.StartsWith("ava_", StringComparison.Ordinal);
}

internal abstract record MirTerminator;

internal sealed record MirUnreachable : MirTerminator;

internal sealed record MirGoto(int Target) : MirTerminator;

internal sealed record MirBranch(int Condition, int TrueTarget, int FalseTarget) : MirTerminator;

internal sealed record MirReturn(IReadOnlyList<int> Values) : MirTerminator;

internal static class MirBuilder
{
    public static MirProgram Build(HirProgram program)
    {
        var objectTypes = new ObjectTypeTable();
        return new MirProgram(
            program.Functions.Select(function => new FunctionBuilder(function, objectTypes).Build()).ToArray(),
            objectTypes,
            program.EntryPoint.Symbol,
            program.EntryPoint.ReturnType != AvaType.Unit);
    }

    private sealed class LoopBlocks(int header, int exit)
    {
        public int Header { get; } = header;
        public int Exit { get; } = exit;
    }

    private sealed class Block(int id)
    {
        public int Id { get; } = id;
        public List<MirPhi> Phis { get; } = new();
        public List<LocatedMirInstruction> Instructions { get; } = new();
        public List<int> Predecessors { get; } = new();
        public List<(int Slot, MirPhi Phi)> IncompletePhis { get; } = new();
        public MirTerminator? Terminator { get; set; }
        public int TerminatorOffset { get; set; }
        public bool IsSealed { get; set; }
    }

    private sealed class FunctionBuilder
    {
        private readonly HirFunction function;
        private readonly ObjectTypeTable objectTypes;
        private readonly List<Block> blocks = new();

        // Each scalar of each local has its own slot, numbered consecutively from the local's first.
        private readonly Dictionary<int, int> firstSlots = new();
        private readonly List<ScalarType> slotTypes = new();
        private readonly Dictionary<(int Slot, int BlockId), int> definitions = new();
        private readonly Stack<LoopBlocks> loops = new();
        private Block? current;
        private int registerCount;
        private int sourceOffset;

        public FunctionBuilder(HirFunction function, ObjectTypeTable objectTypes)
        {
            this.function = function;
            this.objectTypes = objectTypes;
            sourceOffset = function.Position;
            foreach (var parameter in function.Parameters)
                DeclareVariable(parameter);
            registerCount = slotTypes.Count;
        }

        public MirFunction Build()
        {
            current = CreateBlock();
            for (var slot = 0; slot < slotTypes.Count; slot++)
                WriteSlot(slot, current, slot);
            SealBlock(current);
            BuildStatements(function.Body);

            if (current is not null)
            {
                if (function.ReturnType != AvaType.Unit)
                    throw new InvalidOperationException($"Function '{function.Symbol}' has an unterminated reachable block.");
                SetTerminator(current, new MirReturn([]));
                current = null;
            }

            // Loops stop for collections at their headers. Recursion can also run for a long time.
            if (blocks.SelectMany(block => block.Instructions).Any(MayRecurse))
                blocks[0].Instructions.Insert(0, new LocatedMirInstruction(new MirSafepoint(), function.Position));

            var reachable = blocks
                .Where(block => block.Id == 0 || block.Predecessors.Count != 0)
                .Select(block => new MirBasicBlock(
                    block.Id,
                    block.Phis,
                    block.Instructions,
                    block.Predecessors,
                    block.Terminator ?? throw new InvalidOperationException($"Block {block.Id} has no terminator."),
                    block.TerminatorOffset))
                .ToArray();
            return new MirFunction(
                function.Symbol,
                function.Parameters.Select(parameter => parameter.Type).ToArray(),
                function.ReturnType,
                reachable,
                function.Position);
        }

        private static bool MayRecurse(LocatedMirInstruction located) =>
            located.Instruction is MirCall { IsRuntimeCall: false };

        private void BuildStatements(IEnumerable<HirStatement> statements)
        {
            foreach (var statement in statements)
            {
                if (current is null)
                    return;
                sourceOffset = statement.Position;
                BuildStatement(statement);
                if (current?.Terminator is MirUnreachable)
                    current = null;
            }
        }

        private void BuildStatement(HirStatement statement)
        {
            switch (statement)
            {
                case HirLocalDeclaration declaration:
                    DeclareVariable(declaration.Variable);
                    if (declaration.Initializer is not null)
                    {
                        var values = BuildExpression(declaration.Initializer, declaration.Variable.Type);
                        WriteSlots(firstSlots[declaration.Variable.Id], values);
                    }
                    break;
                case HirAssignment assignment:
                {
                    var places = assignment.Targets.Select(target => BuildPlace(target.Place)).ToArray();
                    var values = BuildExpression(assignment.Value, assignment.Value.Type);
                    for (var index = 0; index < places.Length; index++)
                    {
                        var (place, firstLeaf) = assignment.Targets[index];
                        var count = place.Type.Leaves.Count;
                        if (current!.Terminator is null)
                            Store(places[index], place.Type, values.Skip(firstLeaf).Take(count).ToArray());
                    }
                    break;
                }
                case HirExpressionStatement expressionStatement:
                    BuildExpression(expressionStatement.Expression, expressionStatement.Expression.Type);
                    break;
                case HirReturn returnStatement:
                {
                    var values = returnStatement.Value is null
                        ? []
                        : BuildExpression(returnStatement.Value, function.ReturnType);
                    SetTerminator(current!, new MirReturn(values));
                    current = null;
                    break;
                }
                case HirIf ifStatement:
                    BuildIf(ifStatement);
                    break;
                case HirWhile whileStatement:
                    BuildWhile(whileStatement);
                    break;
                case HirBreak:
                    EmitGoto(current!, blocks[loops.Peek().Exit]);
                    current = null;
                    break;
                case HirContinue:
                    EmitGoto(current!, blocks[loops.Peek().Header]);
                    current = null;
                    break;
                default:
                    throw new InvalidOperationException($"Unknown HIR statement {statement.GetType().Name}.");
            }
        }

        private void BuildIf(HirIf statement)
        {
            var condition = BuildScalar(statement.Condition);
            if (current!.Terminator is MirUnreachable)
                return;
            var origin = current;
            var thenBlock = CreateBlock();
            var elseBlock = CreateBlock();
            var mergeBlock = CreateBlock();

            SetTerminator(origin, new MirBranch(condition, thenBlock.Id, elseBlock.Id));
            AddEdge(origin, thenBlock);
            AddEdge(origin, elseBlock);
            SealBlock(thenBlock);
            SealBlock(elseBlock);

            current = thenBlock;
            BuildStatements(statement.ThenBody);
            if (current is not null)
                EmitGoto(current, mergeBlock);

            current = elseBlock;
            // Otherwise an empty else would be attributed to the last line of the then body.
            sourceOffset = statement.Position;
            BuildStatements(statement.ElseBody);
            if (current is not null)
                EmitGoto(current, mergeBlock);

            SealBlock(mergeBlock);
            current = mergeBlock.Predecessors.Count == 0 ? null : mergeBlock;
        }

        private void BuildWhile(HirWhile statement)
        {
            var origin = current!;
            var header = CreateBlock();
            var body = CreateBlock();
            var exit = CreateBlock();
            EmitGoto(origin, header);

            current = header;
            Emit(new MirSafepoint());
            var condition = BuildScalar(statement.Condition);
            if (current!.Terminator is MirUnreachable)
            {
                SealBlock(header);
                return;
            }
            var conditionOrigin = current;
            if (statement.Condition is HirLiteral { Scalar: ScalarType.Bool, Value: 1 })
            {
                SetTerminator(conditionOrigin, new MirGoto(body.Id));
                AddEdge(conditionOrigin, body);
            }
            else
            {
                SetTerminator(conditionOrigin, new MirBranch(condition, body.Id, exit.Id));
                AddEdge(conditionOrigin, body);
                AddEdge(conditionOrigin, exit);
            }
            SealBlock(body);

            loops.Push(new LoopBlocks(header.Id, exit.Id));
            current = body;
            BuildStatements(statement.Body);
            if (current is not null)
                EmitGoto(current, header);
            loops.Pop();

            SealBlock(header);
            SealBlock(exit);
            current = exit.Predecessors.Count == 0 ? null : exit;
        }

        private int BuildScalar(HirExpression expression) => BuildExpression(expression, AvaType.Int)[0];

        /// <summary>
        /// Returns one value per scalar of the expected type. A diverging expression has no
        /// values of its own, so unused ones stand in for them in the unreachable code after it.
        /// </summary>
        private IReadOnlyList<int> BuildExpression(HirExpression expression, AvaType expectedType)
        {
            var values = BuildValues(expression);
            if (values.Count == expectedType.Leaves.Count)
                return values;
            if (current!.Terminator is not MirUnreachable)
                throw new InvalidOperationException($"Expected a value of type '{expectedType}', not '{expression.Type}'.");
            return expectedType.Leaves.Select(_ => NextRegister()).ToArray();
        }

        private IReadOnlyList<int> BuildValues(HirExpression expression)
        {
            switch (expression)
            {
                case HirPanic:
                    if (current!.Terminator is null)
                        current.Instructions.Add(new LocatedMirInstruction(new MirPanic(), sourceOffset));
                    SetTerminator(current, new MirUnreachable());
                    return [];
                case HirLiteral literal:
                    return [EmitConstant(literal.Value, literal.Scalar)];
                case HirZeroValue zero:
                    return zero.ValueType.Leaves.Select(leaf => EmitConstant(0, leaf.Type)).ToArray();
                case HirVariable or HirFieldAccess or HirElementAccess or HirObjectField:
                    return Load(BuildPlace(expression), expression.Type);
                case HirNull:
                    return [EmitConstant(0, ScalarType.Reference)];
                case HirNonNull nonNull:
                    return BuildExpression(nonNull.Operand, nonNull.Type);
                case HirNullCheck check:
                {
                    var operand = BuildExpression(check.Operand, check.Operand.Type)[0];
                    var operation = check.IsNull ? MirBinaryOperator.Equal : MirBinaryOperator.NotEqual;
                    return [EmitBinary(operation, operand, EmitConstant(0, ScalarType.Reference), ScalarType.Reference)];
                }
                case HirNewObject creation:
                    return [BuildNewObject(creation)];
                case HirTuple tuple:
                {
                    var values = new List<int>();
                    for (var index = 0; index < tuple.Elements.Count; index++)
                        values.AddRange(BuildExpression(tuple.Elements[index], tuple.TupleType.Elements[index]));
                    return values;
                }
                case HirConversion conversion:
                {
                    var operands = BuildExpression(conversion.Operand, conversion.Operand.Type);
                    return conversion.Operand.Type.Leaves
                        .Zip(conversion.TargetType.Leaves)
                        .Select((leaf, index) => Convert(operands[index], leaf.First.Type, leaf.Second.Type))
                        .ToArray();
                }
                case HirUnary unary:
                {
                    var operand = BuildScalar(unary.Operand);
                    var operation = unary.Operator == HirUnaryOperator.Negate
                        ? MirUnaryOperator.Negate
                        : MirUnaryOperator.Not;
                    return [Emit(new MirUnary(NextRegister(), operation, operand, ScalarOf(unary.Operand.Type))).Destination];
                }
                case HirBinary { Operator: HirBinaryOperator.And or HirBinaryOperator.Or } logical:
                    return [BuildLogical(logical)];
                case HirBinary { Operator: HirBinaryOperator.Equal or HirBinaryOperator.NotEqual } equality:
                    return [BuildEquality(equality)];
                case HirBinary binary:
                {
                    var type = ScalarOf(binary.Left.Type == AvaType.Never ? binary.Right.Type : binary.Left.Type);
                    var left = BuildScalar(binary.Left);
                    var right = BuildScalar(binary.Right);
                    return [EmitBinary(ConvertOperator(binary.Operator), left, right, type)];
                }
                case HirCall call:
                    return BuildCall(call);
                case HirLength length:
                    return [BuildLength(BuildExpression(length.Target, length.Target.Type), length.Target.Type)];
                case HirSlice slice:
                    return BuildSlice(slice);
                case HirNewArray creation:
                    return [BuildNewArray(creation)];
                case HirArrayLiteral literal:
                    return [BuildArrayLiteral(literal)];
                case HirHashCode hash:
                    return [BuildHashCode(hash)];
                default:
                    throw new InvalidOperationException($"Unknown HIR expression {expression.GetType().Name}.");
            }
        }

        /// <summary>Where a value lives: the slots of a local, or part of an array element or object.</summary>
        private abstract record Place;

        private sealed record SlotPlace(int FirstSlot) : Place;

        /// <param name="Offset">Byte offset from the start of the object, past its header.</param>
        private sealed record ObjectPlace(int Object, int Offset) : Place;

        /// <param name="Container">The scalars of the array or slice.</param>
        /// <param name="FirstLeaf">The first scalar designated within the element.</param>
        private sealed record ElementPlace(
            AvaType ContainerType,
            IReadOnlyList<int> Container,
            int Index,
            ScalarType IndexType,
            AvaType ElementType,
            int FirstLeaf) : Place;

        /// <summary>
        /// Evaluates everything the place depends on. Bounds are checked by the load or store itself,
        /// so in an assignment the value is evaluated before the check.
        /// </summary>
        private Place BuildPlace(HirExpression expression)
        {
            switch (expression)
            {
                case HirVariable variable:
                    return new SlotPlace(firstSlots[variable.Variable.Id]);
                case HirFieldAccess access:
                    return BuildPlace(access.Target) switch
                    {
                        SlotPlace slots => new SlotPlace(slots.FirstSlot + access.Field.FirstLeaf),
                        ObjectPlace place => place with { Offset = place.Offset + access.Field.Offset },
                        ElementPlace element => element with { FirstLeaf = element.FirstLeaf + access.Field.FirstLeaf },
                        var place => throw new InvalidOperationException($"Unknown place {place.GetType().Name}."),
                    };
                case HirObjectField access:
                    return new ObjectPlace(
                        BuildExpression(access.Target, access.Target.Type)[0],
                        ClassType.FieldsOffset + access.Field.Offset);
                case HirElementAccess element:
                    return new ElementPlace(
                        element.Target.Type,
                        BuildExpression(element.Target, element.Target.Type),
                        BuildScalar(element.Index),
                        IndexTypeOf(element.Index),
                        element.ElementType,
                        FirstLeaf: 0);
                default:
                {
                    // A temporary, such as a call result, gets slots so that its fields can be read.
                    var values = BuildExpression(expression, expression.Type);
                    var firstSlot = AddSlots(expression.Type);
                    WriteSlots(firstSlot, values);
                    return new SlotPlace(firstSlot);
                }
            }
        }

        private IReadOnlyList<int> Load(Place place, AvaType type)
        {
            if (place is SlotPlace slots)
            {
                return Enumerable.Range(slots.FirstSlot, type.Leaves.Count)
                    .Select(slot => current!.Terminator is null ? ReadSlot(slot, current) : NextRegister())
                    .ToArray();
            }
            return LocateLeaves(place, type)
                .Select(leaf => Emit(new MirLoad(NextRegister(), leaf.Address, leaf.Type)).Destination)
                .ToArray();
        }

        private void Store(Place place, AvaType type, IReadOnlyList<int> values)
        {
            if (place is SlotPlace slots)
            {
                WriteSlots(slots.FirstSlot, values);
                return;
            }
            foreach (var ((address, leafType), value) in LocateLeaves(place, type).Zip(values))
                Emit(new MirStore(address, value, leafType));
        }

        /// <summary>Returns the address of each scalar in memory.</summary>
        private IReadOnlyList<(MirAddress Address, ScalarType Type)> LocateLeaves(Place place, AvaType type)
        {
            if (place is ObjectPlace field)
            {
                return type.Leaves
                    .Select(leaf => (new MirAddress(field.Object, null, 1, field.Offset + leaf.Offset), leaf.Type))
                    .ToArray();
            }
            return LocateElementLeaves((ElementPlace)place, type);
        }

        /// <summary>Checks the index and returns the address of each designated scalar.</summary>
        private IReadOnlyList<(MirAddress Address, ScalarType Type)> LocateElementLeaves(ElementPlace place, AvaType type)
        {
            var index = place.Index;
            var indexType = place.IndexType;
            var length = Convert(BuildLength(place.Container, place.ContainerType), ScalarType.Int, indexType);
            Emit(new MirBoundsCheck(index, length, indexType, IsInclusive: false));
            if (place.ContainerType is SliceType)
            {
                index = Convert(index, indexType, ScalarType.Int);
                index = EmitBinary(MirBinaryOperator.Add, place.Container[1], index, ScalarType.Int);
                indexType = ScalarType.Int;
            }
            index = Convert(index, indexType, ScalarType.Long);
            var element = ElementAddress(place.Container[0], index, place.ElementType.Size);
            return place.ElementType.Leaves
                .Skip(place.FirstLeaf)
                .Take(type.Leaves.Count)
                .Select(leaf => (element with { Displacement = element.Displacement + leaf.Offset }, leaf.Type))
                .ToArray();
        }

        private MirAddress ElementAddress(int array, int index, int elementSize)
        {
            if (elementSize is 1 or 2 or 4 or 8)
                return new MirAddress(array, index, elementSize, ArrayType.ElementsOffset);
            var offset = Emit(new MirScale(NextRegister(), index, elementSize)).Destination;
            return new MirAddress(array, offset, 1, ArrayType.ElementsOffset);
        }

        private int BuildLength(IReadOnlyList<int> container, AvaType type) => type is SliceType
            ? container[2]
            : Emit(new MirLoad(
                NextRegister(),
                new MirAddress(container[0], null, 1, ArrayType.LengthOffset),
                ScalarType.Int)).Destination;

        private IReadOnlyList<int> BuildSlice(HirSlice slice)
        {
            var container = BuildExpression(slice.Target, slice.Target.Type);
            var startType = slice.Start is null ? ScalarType.Int : IndexTypeOf(slice.Start);
            var endType = slice.End is null ? ScalarType.Int : IndexTypeOf(slice.End);
            var start = slice.Start is null ? EmitConstant(0, ScalarType.Int) : BuildScalar(slice.Start);
            var end = slice.End is null ? (int?)null : BuildScalar(slice.End);
            var length = BuildLength(container, slice.Target.Type);

            // Checking end against the length and start against end leaves both within int range.
            var type = startType == ScalarType.Long || endType == ScalarType.Long ? ScalarType.Long : ScalarType.Int;
            var checkedStart = Convert(start, startType, type);
            var limit = Convert(length, ScalarType.Int, type);
            var checkedEnd = end is null ? limit : Convert(end.Value, endType, type);
            if (end is not null)
                Emit(new MirBoundsCheck(checkedEnd, limit, type, IsInclusive: true));
            if (slice.Start is not null)
                Emit(new MirBoundsCheck(checkedStart, checkedEnd, type, IsInclusive: true));

            start = Convert(checkedStart, type, ScalarType.Int);
            var newLength = slice.Start is null
                ? Convert(checkedEnd, type, ScalarType.Int)
                : EmitBinary(MirBinaryOperator.Subtract, Convert(checkedEnd, type, ScalarType.Int), start, ScalarType.Int);
            if (slice.Target.Type is SliceType)
                start = EmitBinary(MirBinaryOperator.Add, container[1], start, ScalarType.Int);
            return [container[0], start, newLength];
        }

        private int BuildNewObject(HirNewObject creation)
        {
            var arguments = creation.Arguments
                .Zip(creation.ParameterTypes, (argument, type) => new MirArgument(type, BuildExpression(argument, type)))
                .ToArray();
            var type = creation.ClassType;
            var created = Emit(new MirAllocateObject(NextRegister(), type, objectTypes.IndexOf(type))).Destination;
            Emit(new MirCall(
                [],
                creation.ConstructorSymbol,
                arguments.Prepend(new MirArgument(creation.ClassType, [created])).ToArray(),
                AvaType.Unit));
            return created;
        }

        private int BuildNewArray(HirNewArray creation)
        {
            var element = creation.ArrayType.Element;
            var length = Convert(BuildScalar(creation.Length), IndexTypeOf(creation.Length), ScalarType.Long);
            if (creation.Fill is null)
                return AllocateArray(length, creation.ArrayType);
            var values = BuildExpression(creation.Fill, element);
            var array = AllocateArray(length, creation.ArrayType);
            if (current!.Terminator is MirUnreachable)
                return array;

            var origin = current;
            var first = EmitConstant(0, ScalarType.Long);
            var header = CreateBlock();
            var body = CreateBlock();
            var exit = CreateBlock();
            EmitGoto(origin, header);

            var phi = new MirPhi(NextRegister(), ScalarType.Long, new Dictionary<int, int> { [origin.Id] = first });
            header.Phis.Add(phi);
            current = header;
            Emit(new MirSafepoint());
            var hasMore = EmitBinary(MirBinaryOperator.Less, phi.Destination, length, ScalarType.Long);
            SetTerminator(header, new MirBranch(hasMore, body.Id, exit.Id));
            AddEdge(header, body);
            AddEdge(header, exit);

            current = body;
            StoreElement(ElementAddress(array, phi.Destination, element.Size), element, values);
            var one = EmitConstant(1, ScalarType.Long);
            phi.Sources.Add(body.Id, EmitBinary(MirBinaryOperator.Add, phi.Destination, one, ScalarType.Long));
            EmitGoto(body, header);

            SealBlock(header);
            SealBlock(body);
            SealBlock(exit);
            current = exit;
            return array;
        }

        private int BuildArrayLiteral(HirArrayLiteral literal)
        {
            var element = literal.ArrayType.Element;
            var elements = literal.Elements.Select(value => BuildExpression(value, element)).ToArray();
            var array = AllocateArray(EmitConstant((ulong)elements.Length, ScalarType.Long), literal.ArrayType);
            for (var index = 0; index < elements.Length; index++)
            {
                var address = new MirAddress(array, null, 1, checked(ArrayType.ElementsOffset + index * element.Size));
                StoreElement(address, element, elements[index]);
            }
            return array;
        }

        private void StoreElement(MirAddress address, AvaType element, IReadOnlyList<int> values)
        {
            foreach (var (leaf, value) in element.Leaves.Zip(values))
                Emit(new MirStore(address with { Displacement = address.Displacement + leaf.Offset }, value, leaf.Type));
        }

        private int AllocateArray(int length, ArrayType type) =>
            Emit(new MirAllocateArray(NextRegister(), length, objectTypes.IndexOf(type))).Destination;

        /// <summary>Compares scalar by scalar, which is field-wise equality for structs and tuples (D54).</summary>
        private int BuildEquality(HirBinary equality)
        {
            var type = equality.Left.Type == AvaType.Never ? equality.Right.Type : equality.Left.Type;
            var left = BuildExpression(equality.Left, type);
            var right = BuildExpression(equality.Right, type);
            var isEqual = equality.Operator == HirBinaryOperator.Equal;
            if (type.Leaves.Count == 1)
            {
                var operation = isEqual ? MirBinaryOperator.Equal : MirBinaryOperator.NotEqual;
                return EmitBinary(operation, left[0], right[0], type.Leaves[0].Type);
            }

            int? result = null;
            for (var index = 0; index < type.Leaves.Count; index++)
            {
                var same = EmitBinary(MirBinaryOperator.Equal, left[index], right[index], type.Leaves[index].Type);
                result = result is null ? same : EmitBinary(MirBinaryOperator.And, result.Value, same, ScalarType.Bool);
            }
            var allSame = result ?? EmitConstant(1, ScalarType.Bool);
            return isEqual
                ? allSame
                : Emit(new MirUnary(NextRegister(), MirUnaryOperator.Not, allSame, ScalarType.Bool)).Destination;
        }

        /// <summary>Combines the same scalars that equality compares. Arrays hash by identity (D80).</summary>
        private int BuildHashCode(HirHashCode hash)
        {
            var values = BuildExpression(hash.Operand, hash.Operand.Type);
            var state = EmitConstant(0, ScalarType.ULong);
            foreach (var (leaf, value) in hash.Operand.Type.Leaves.Zip(values))
            {
                var part = value;
                var type = leaf.Type;
                if (type == ScalarType.Reference)
                {
                    part = EmitRuntimeCall("ava_identity_hash", ScalarType.UInt, (value, ScalarType.Reference));
                    type = ScalarType.UInt;
                }
                state = EmitRuntimeCall(
                    type.Is64Bit() ? "ava_hash_64" : "ava_hash_32",
                    ScalarType.ULong,
                    (state, ScalarType.ULong),
                    (part, type));
            }
            return EmitRuntimeCall("ava_hash_finish", ScalarType.Int, (state, ScalarType.ULong));
        }

        private int EmitRuntimeCall(string symbol, ScalarType returnType, params (int Value, ScalarType Type)[] arguments) =>
            Emit(new MirCall(
                [NextRegister()],
                symbol,
                arguments.Select(argument => new MirArgument(AvaType.FromScalar(argument.Type), [argument.Value])).ToArray(),
                AvaType.FromScalar(returnType))).Destinations[0];

        private IReadOnlyList<int> BuildCall(HirCall call)
        {
            var arguments = call.Arguments
                .Zip(call.ParameterTypes, (argument, type) => new MirArgument(type, BuildExpression(argument, type)))
                .ToArray();
            return Emit(new MirCall(
                call.ReturnType.Leaves.Select(_ => NextRegister()).ToArray(),
                call.Symbol,
                arguments,
                call.ReturnType)).Destinations;
        }

        private static ScalarType ScalarOf(AvaType type) => type.Primitive ?? ScalarType.Int;

        private static ScalarType IndexTypeOf(HirExpression index) =>
            index.Type.Primitive == ScalarType.Long ? ScalarType.Long : ScalarType.Int;

        private int Convert(int value, ScalarType source, ScalarType target) => source == target
            ? value
            : Emit(new MirConversion(NextRegister(), value, source, target)).Destination;

        private int EmitConstant(ulong value, ScalarType type) =>
            Emit(new MirConstant(NextRegister(), value, type)).Destination;

        private int EmitBinary(MirBinaryOperator operation, int left, int right, ScalarType type) =>
            Emit(new MirBinary(NextRegister(), operation, left, right, type)).Destination;

        private int BuildLogical(HirBinary logical)
        {
            var isAnd = logical.Operator == HirBinaryOperator.And;
            var left = BuildScalar(logical.Left);
            if (logical.Left is HirLiteral { Scalar: ScalarType.Bool } literal)
            {
                var shortCircuits = isAnd ? literal.Value == 0 : literal.Value == 1;
                return shortCircuits ? left : BuildScalar(logical.Right);
            }
            if (current!.Terminator is MirUnreachable)
                return left;

            var origin = current;
            var rightBlock = CreateBlock();
            var shortBlock = CreateBlock();
            var mergeBlock = CreateBlock();
            SetTerminator(origin, isAnd
                ? new MirBranch(left, rightBlock.Id, shortBlock.Id)
                : new MirBranch(left, shortBlock.Id, rightBlock.Id));
            AddEdge(origin, rightBlock);
            AddEdge(origin, shortBlock);
            SealBlock(rightBlock);
            SealBlock(shortBlock);

            current = shortBlock;
            var shortValue = EmitConstant(isAnd ? 0UL : 1UL, ScalarType.Bool);
            EmitGoto(current, mergeBlock);
            var shortPredecessor = current;

            current = rightBlock;
            var rightValue = BuildScalar(logical.Right);
            var sources = new Dictionary<int, int> { [shortPredecessor.Id] = shortValue };
            if (current.Terminator is not MirUnreachable)
            {
                EmitGoto(current, mergeBlock);
                sources.Add(current.Id, rightValue);
            }

            var destination = NextRegister();
            mergeBlock.Phis.Add(new MirPhi(destination, ScalarType.Bool, sources));
            SealBlock(mergeBlock);
            current = mergeBlock;
            return destination;
        }

        private T Emit<T>(T instruction) where T : MirInstruction
        {
            if (current!.Terminator is null)
                current.Instructions.Add(new LocatedMirInstruction(instruction, sourceOffset));
            return instruction;
        }

        private void DeclareVariable(VariableSymbol variable) => firstSlots.Add(variable.Id, AddSlots(variable.Type));

        private int AddSlots(AvaType type)
        {
            var first = slotTypes.Count;
            slotTypes.AddRange(type.Leaves.Select(leaf => leaf.Type));
            return first;
        }

        private void WriteSlots(int firstSlot, IReadOnlyList<int> values)
        {
            for (var index = 0; index < values.Count; index++)
                WriteSlot(firstSlot + index, current!, values[index]);
        }

        private int ReadSlot(int slot, Block block)
        {
            if (definitions.TryGetValue((slot, block.Id), out var existing))
                return existing;

            int value;
            if (!block.IsSealed)
            {
                var phi = new MirPhi(NextRegister(), slotTypes[slot], new Dictionary<int, int>());
                block.Phis.Add(phi);
                block.IncompletePhis.Add((slot, phi));
                value = phi.Destination;
            }
            else if (block.Predecessors.Count == 1)
            {
                value = ReadSlot(slot, blocks[block.Predecessors[0]]);
            }
            else if (block.Predecessors.Count > 1)
            {
                var phi = new MirPhi(NextRegister(), slotTypes[slot], new Dictionary<int, int>());
                block.Phis.Add(phi);
                value = phi.Destination;
                WriteSlot(slot, block, value);
                AddPhiOperands(slot, block, phi);
                return value;
            }
            else
            {
                throw new InvalidOperationException($"Read of unassigned slot {slot} reached MIR.");
            }

            WriteSlot(slot, block, value);
            return value;
        }

        private void AddPhiOperands(int slot, Block block, MirPhi phi)
        {
            foreach (var predecessor in block.Predecessors)
            {
                var source = ReadSlot(slot, blocks[predecessor]);
                phi.Sources[predecessor] = source;
            }
        }

        private void WriteSlot(int slot, Block block, int value) =>
            definitions[(slot, block.Id)] = value;

        private void SealBlock(Block block)
        {
            if (block.IsSealed)
                return;
            block.IsSealed = true;
            foreach (var (slot, phi) in block.IncompletePhis)
                AddPhiOperands(slot, block, phi);
            block.IncompletePhis.Clear();
        }

        private Block CreateBlock()
        {
            var block = new Block(blocks.Count);
            blocks.Add(block);
            return block;
        }

        private static void AddEdge(Block from, Block to)
        {
            if (!to.Predecessors.Contains(from.Id))
                to.Predecessors.Add(from.Id);
        }

        private void EmitGoto(Block from, Block to)
        {
            SetTerminator(from, new MirGoto(to.Id));
            AddEdge(from, to);
        }

        private void SetTerminator(Block block, MirTerminator terminator)
        {
            if (block.Terminator is MirUnreachable)
                return;
            block.Terminator = terminator;
            block.TerminatorOffset = sourceOffset;
        }

        private int NextRegister() => registerCount++;

        private static MirBinaryOperator ConvertOperator(HirBinaryOperator operation) => operation switch
        {
            HirBinaryOperator.Add => MirBinaryOperator.Add,
            HirBinaryOperator.Subtract => MirBinaryOperator.Subtract,
            HirBinaryOperator.Multiply => MirBinaryOperator.Multiply,
            HirBinaryOperator.Divide => MirBinaryOperator.Divide,
            HirBinaryOperator.Remainder => MirBinaryOperator.Remainder,
            HirBinaryOperator.Equal => MirBinaryOperator.Equal,
            HirBinaryOperator.NotEqual => MirBinaryOperator.NotEqual,
            HirBinaryOperator.Less => MirBinaryOperator.Less,
            HirBinaryOperator.LessEqual => MirBinaryOperator.LessEqual,
            HirBinaryOperator.Greater => MirBinaryOperator.Greater,
            HirBinaryOperator.GreaterEqual => MirBinaryOperator.GreaterEqual,
            _ => throw new InvalidOperationException("Logical operators require branch lowering."),
        };
    }
}
