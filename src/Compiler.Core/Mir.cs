namespace Ava.Compiler;

/// <param name="StaticInitializers">What to call before Main, with the dictionary to pass, if any.</param>
/// <param name="DisplayNames">What debuggers call the function of each symbol.</param>
internal sealed record MirProgram(
    IReadOnlyList<MirFunction> Functions,
    IReadOnlyList<MirThunk> Thunks,
    IReadOnlyList<(string Symbol, string? Dictionary)> StaticInitializers,
    ObjectTypeTable ObjectTypes,
    RuntimeTables Tables,
    InlinedLocations Locations,
    IReadOnlyDictionary<string, string> DisplayNames,
    string EntryPointSymbol,
    bool EntryPointReturnsValue);

/// <summary>Passes a dictionary to shared code on behalf of a caller that does not know it.</summary>
internal sealed record MirThunk(string Symbol, string Target, string Dictionary);

/// <summary>A function's code and what it uses, in which placeholders stand for shared reference types.</summary>
/// <param name="DictionarySlots">What the code expects in its dictionary, in order.</param>
/// <param name="Entities">Everything used, whether or not it comes from the dictionary.</param>
/// <param name="Lowering">The last step for an async function, after which its values have several definitions.</param>
internal sealed record FunctionCode(
    MirFunction Function,
    IReadOnlyList<RuntimeEntity> DictionarySlots,
    IReadOnlyCollection<RuntimeEntity> Entities,
    IReadOnlyCollection<MethodReference> Methods,
    IReadOnlyCollection<StaticEntity> StaticReads,
    Func<MirFunction, MirFunction>? Lowering);

/// <summary>
/// Values are scalars, identified by number. A struct, tuple, or slice is one value per
/// <see cref="Leaf"/>, so only arrays need memory operations. The parameters' leaves are
/// values 0 and up, in order.
/// </summary>
/// <param name="Dictionary">The value that holds the address of the dictionary, if the code is shared.</param>
internal sealed record MirFunction(
    string Symbol,
    IReadOnlyList<AvaType> ParameterTypes,
    int? Dictionary,
    AvaType ReturnType,
    IReadOnlyList<MirBasicBlock> Blocks,
    int SourceOffset)
{
    /// <summary>Whether C code calls the function, which may leave garbage above parameters smaller than an int.</summary>
    public bool IsCallback { get; init; }

    /// <summary>
    /// Whether to keep all calls of the function. Without them, the results of a benchmark could turn out to be useless,
    /// and a debugger would not find Main and the tests.
    /// </summary>
    public bool IsKept { get; init; }

    /// <summary>The blocks where an async function pauses.</summary>
    public IReadOnlySet<int> Pauses { get; init; } = new HashSet<int>();

    public VariableArea Variables { get; init; } = VariableArea.None;

    /// <summary>The leaves of the parameters and the dictionary.</summary>
    public int ParameterCount => ParameterTypes.Sum(type => type.Leaves.Count) + (Dictionary is null ? 0 : 1);

    /// <summary>A number that no value has, and neither has any above it.</summary>
    public int NextValue => Blocks
        .SelectMany(block => block.Phis.Select(phi => phi.Destination)
            .Concat(block.Instructions.SelectMany(located => MirValues.Definitions(located.Instruction).Select(definition => definition.Value))))
        .Append(ParameterCount - 1)
        .Max() + 1;
}

internal sealed record MirBasicBlock(
    int Id,
    IReadOnlyList<MirPhi> Phis,
    IReadOnlyList<LocatedMirInstruction> Instructions,
    IReadOnlyList<int> Predecessors,
    MirTerminator Terminator,
    int TerminatorOffset);

internal sealed record LocatedMirInstruction(MirInstruction Instruction, int SourceOffset);

internal abstract record MirInstruction;

internal sealed record MirPanic(PanicKind Kind = PanicKind.Explicit) : MirInstruction;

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
    ScalarType OperandType,
    bool IsUnchecked = false) : MirInstruction;

internal sealed record MirConversion(
    int Destination,
    int Operand,
    ScalarType SourceType,
    ScalarType TargetType,
    bool IsUnchecked = false) : MirInstruction;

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

    /// <summary>These work on the bits of integers, and on two bools that are both already evaluated.</summary>
    And,
    Or,
    Xor,

    /// <summary>The right side of a shift is an int, whatever the type of the left one.</summary>
    ShiftLeft,
    ShiftRight,
}

/// <param name="IsUnchecked">Whether a result that is too large wraps around. For a quotient or remainder, whether the divisor is certainly positive.</param>
internal sealed record MirBinary(
    int Destination,
    MirBinaryOperator Operator,
    int Left,
    int Right,
    ScalarType OperandType,
    bool IsUnchecked = false) : MirInstruction;

/// <summary>
/// Panics unless Index is below Limit, or at most Limit if inclusive. Negative indexes fail. The limit of an
/// <see cref="PanicKind.IndexOutOfRange"/> is the length of an array or slice, or an end inside one, so it is never negative.
/// </summary>
internal sealed record MirBoundsCheck(
    int Index, int Limit, ScalarType Type, bool IsInclusive, PanicKind Kind = PanicKind.IndexOutOfRange) : MirInstruction;

/// <summary>Multiplies an element index by the element size. It is either checked, so this cannot overflow, or may wrap around.</summary>
internal sealed record MirScale(int Destination, int Index, int Factor) : MirInstruction;

/// <summary>The address of static data.</summary>
/// <param name="Type">Reference if the data is an object, such as a string.</param>
internal sealed record MirSymbolAddress(int Destination, string Symbol, ScalarType Type) : MirInstruction;

/// <summary>
/// Base + Index * Scale + Displacement. Base is the start of a managed object or of static data, or a
/// raw pointer, so no managed interior pointer outlives the instruction that uses the address.
/// </summary>
internal sealed record MirAddress(int Base, int? Index, int Scale, int Displacement);

/// <summary>What can happen to memory between two accesses.</summary>
internal enum MirMemory
{
    /// <summary>Only this thread changes it, until something like a lock passes it to another (D18).</summary>
    Ordinary,

    /// <summary>It never changes once it can be read: array lengths, object headers, tables, and static fields.</summary>
    Fixed,

    /// <summary>
    /// Other threads or C code may use it at any time: raw pointers, and the fields of unsafe classes. These
    /// accesses are not merged or moved, and no access to ordinary memory may move from one side of it to the other, because it may be what
    /// passes that memory between threads.
    /// </summary>
    Shared,
}

/// <param name="Owner">The class that declares the field, or null if this is not the field of a class.</param>
/// <param name="IsArray">Whether the result is certainly an array, and not null.</param>
internal sealed record MirLoad(
    int Destination,
    MirAddress Address,
    ScalarType Type,
    MirMemory Memory = MirMemory.Ordinary,
    TypeDefinition? Owner = null,
    bool IsArray = false) : MirInstruction;

/// <param name="IsStatic">Whether the address is outside the managed heap.</param>
/// <param name="Owner">The class that declares the field, or null if this is not the field of a class.</param>
internal sealed record MirStore(
    MirAddress Address,
    int Value,
    ScalarType Type,
    bool IsStatic = false,
    MirMemory Memory = MirMemory.Ordinary,
    TypeDefinition? Owner = null) : MirInstruction;

/// <summary>Creates a zeroed object. May collect garbage, and so may move every object.</summary>
/// <param name="TypeIndex">The value that holds the type index.</param>
internal sealed record MirAllocateObject(int Destination, ObjectType Type, int TypeIndex) : MirInstruction;

/// <summary>Creates a zeroed array. May collect garbage, and so may move every object.</summary>
/// <param name="Length">A long. The runtime panics if it is not a valid length.</param>
/// <param name="TypeIndex">The value that holds the type index.</param>
internal sealed record MirAllocateArray(int Destination, int Length, int TypeIndex) : MirInstruction;

/// <summary>A point where other threads can stop this one to collect garbage.</summary>
internal sealed record MirSafepoint : MirInstruction;

/// <summary>
/// Stores scalars in temporary memory and then loads others from it. That is how part of a struct whose
/// fields share bytes is read or changed.
/// </summary>
internal sealed record MirOverlay(
    IReadOnlyList<(Leaf Leaf, int Value)> Stores,
    IReadOnlyList<(Leaf Leaf, int Destination)> Loads,
    int Size) : MirInstruction;

/// <summary>Sets the memory of a variable in a debug build, which only debuggers read.</summary>
/// <param name="Offset">Where the value is in the <see cref="VariableArea"/>.</param>
internal sealed record MirSetVariable(int Offset, int Value, ScalarType Type) : MirInstruction;

internal enum ForeignCall
{
    /// <summary>A call of Ava code or of the runtime.</summary>
    None,

    /// <summary>A call of a C function, which collections of other threads wait for.</summary>
    Ordinary,

    /// <summary>A call of a C function during which other threads can collect garbage.</summary>
    Blocking,
}

internal sealed record MirArgument(AvaType Type, IReadOnlyList<int> Values);

/// <param name="Symbol">The function, or null to call the address in <paramref name="Hidden"/>.</param>
/// <param name="Hidden">Passed in r10: the dictionary, if the function needs one, or the address to call.</param>
internal sealed record MirCall(
    IReadOnlyList<int> Destinations,
    string? Symbol,
    IReadOnlyList<MirArgument> Arguments,
    AvaType ReturnType,
    int? Hidden = null) : MirInstruction
{
    public ForeignCall Foreign { get; init; }

    /// <summary>The symbols of Ava functions start with a capital.</summary>
    public bool IsRuntimeCall => Foreign == ForeignCall.None && Symbol?.StartsWith("ava_", StringComparison.Ordinal) == true;
}

internal abstract record MirTerminator;

internal sealed record MirUnreachable : MirTerminator;

internal sealed record MirGoto(int Target) : MirTerminator;

internal sealed record MirBranch(int Condition, int TrueTarget, int FalseTarget) : MirTerminator;

internal sealed record MirReturn(IReadOnlyList<int> Values) : MirTerminator;

internal static class MirBuilder
{
    /// <param name="needsDictionary">Whether the code is shared by instantiations with different reference types.</param>
    public static FunctionCode Build(HirFunction function, string symbol, bool needsDictionary, Instantiator program) =>
        new FunctionBuilder(function, symbol, needsDictionary, program).Build();

    /// <param name="cleanupCount">How many cleanups there were outside the loop.</param>
    private sealed class LoopBlocks(int next, int exit, int cleanupCount)
    {
        /// <summary>How many cleanups were pending when the loop started, which leaving it does not run.</summary>
        public int CleanupCount { get; } = cleanupCount;

        /// <summary>Where 'continue' goes.</summary>
        public int Next { get; } = next;
        public int Exit { get; } = exit;
    }

    private sealed class Block(int id)
    {
        public int Id { get; } = id;
        public List<MirPhi> Phis { get; } = [];
        public List<LocatedMirInstruction> Instructions { get; } = [];
        public List<int> Predecessors { get; } = [];
        public List<(int Slot, MirPhi Phi)> IncompletePhis { get; } = [];
        public MirTerminator? Terminator { get; set; }
        public int TerminatorOffset { get; set; }
        public bool IsSealed { get; set; }
    }

    private sealed class FunctionBuilder
    {
        private readonly HirFunction function;
        private readonly string symbol;
        private readonly Instantiator program;
        private readonly int? dictionary;
        private readonly List<RuntimeEntity> dictionarySlots = new();
        private readonly HashSet<RuntimeEntity> entities = new();
        private readonly HashSet<MethodReference> methods = new();
        private readonly HashSet<StaticEntity> staticReads = new();
        private readonly List<Block> blocks = new();

        // Each scalar of each local has its own slot, numbered consecutively from the local's first.
        private readonly Dictionary<int, int> firstSlots = new();
        private readonly List<VariableSymbol> hoistedPatternVariables = [];
        private readonly List<ScalarType> slotTypes = new();
        private readonly Dictionary<(int Slot, int BlockId), int> definitions = new();
        private readonly Stack<LoopBlocks> loops = new();

        // Emit what must run on every way out of the statements being built, innermost last.
        private readonly List<Action> cleanups = new();

        // The blocks where an async function pauses, each on the way to where it goes on.
        private readonly List<int> pauses = new();
        private Block? current;
        private int registerCount;
        private int sourceOffset;

        // For a debug build: the scope of the last variable that can be used, and where the slots of variables are kept.
        private DebugScope? scope;
        private readonly Dictionary<int, (int Offset, ScalarType Type)> kept = new();
        private readonly List<int> keptReferences = [];
        private int keptSize;
        private readonly Dictionary<DebugVariable, (int FirstSlot, AvaType Type)> scopeSlots = new(ReferenceEqualityComparer.Instance);

        public FunctionBuilder(HirFunction function, string symbol, bool needsDictionary, Instantiator program)
        {
            this.function = function;
            this.symbol = symbol;
            this.program = program;
            sourceOffset = function.Position;
            foreach (var parameter in function.Parameters)
                firstSlots.Add(parameter.Id, AddSlots(parameter.Type));
            registerCount = slotTypes.Count;
            if (needsDictionary)
                dictionary = NextRegister();
        }

        public FunctionCode Build()
        {
            current = CreateBlock();
            for (var slot = 0; slot < slotTypes.Count; slot++)
                WriteSlot(slot, current, slot);
            SealBlock(current);
            foreach (var parameter in function.Parameters.Where(parameter => !parameter.IsHoisted))
            {
                Keep(parameter, isParameter: true);
                WriteSlots(firstSlots[parameter.Id], ReadSlots(firstSlots[parameter.Id], parameter.Type));
            }
            foreach (var parameter in function.Parameters.Where(parameter => parameter.IsHoisted))
            {
                var values = ReadSlots(firstSlots[parameter.Id], parameter.Type);
                firstSlots.Remove(parameter.Id);
                DeclareVariable(parameter, isParameter: true);
                Assign(parameter, values);
            }
            LoadCaptures();
            BuildStatements(function.Body);

            if (current is not null)
            {
                if (ResultType != AvaType.Unit)
                    throw new InvalidOperationException($"Function '{symbol}' has an unterminated reachable block.");
                BuildReturn([]);
                current = null;
            }

            // Loops stop for collections at their headers. Recursion can also run for a long time.
            var isCallback = function.Symbol is CallbackSymbol;
            if (!isCallback && blocks.SelectMany(block => block.Instructions).Any(located => MirValues.MayRecurse(located.Instruction)))
                blocks[0].Instructions.Insert(0, new LocatedMirInstruction(new MirSafepoint(), function.Position));

            IReadOnlyList<MirBasicBlock> reachable = blocks
                .Where(block => block.Id == 0 || block.Predecessors.Count != 0)
                .Select(block => new MirBasicBlock(
                    block.Id,
                    block.Phis,
                    block.Instructions,
                    block.Predecessors,
                    block.Terminator ?? throw new InvalidOperationException($"Block {block.Id} has no terminator."),
                    block.TerminatorOffset))
                .ToArray();
            Func<MirFunction, MirFunction>? lowering = null;
            if (pauses.Count != 0)
            {
                var frame = program.FrameOf(symbol);
                entities.Add(new TypeIndexEntity(frame));
                var parameters = Enumerable.Range(0, dictionary is null ? 1 : 2).ToHashSet();
                var frameIndex = (ulong)program.ObjectTypes.IndexOf(frame);
                lowering = code => code with
                {
                    Blocks = new AsyncLowering((ClosureType)code.ParameterTypes[0], frame, frameIndex, parameters, code.NextValue).Lower(code.Blocks, pauses),
                };
            }
            var code = new MirFunction(
                symbol,
                function.Parameters.Select(parameter => parameter.Type).ToArray(),
                dictionary,
                function.ReturnType,
                reachable,
                function.Position) { IsCallback = isCallback, Variables = new VariableArea(keptSize, keptReferences), Pauses = pauses.ToHashSet(), IsKept = function.Symbol is FunctionSymbol { Syntax: { IsBenchmark: true } or { IsTest: true } or { IsStatic: true, Name: "Main" } } };
            Phases.Ended?.Invoke("instantiation");
            return new FunctionCode(program.IsDebug ? Optimizer.Check(code) : Optimizer.Optimize(code), dictionarySlots, entities, methods, staticReads, lowering);
        }

        /// <summary>What 'return' takes, which for an async function is the result of its task.</summary>
        private AvaType ResultType => function.AsyncTask is null ? function.ReturnType : TaskRules.ResultOf(function.AsyncTask.Type);

        /// <summary>Makes the variables that a lambda captured available under their own names.</summary>
        private void LoadCaptures()
        {
            if (function.Captures.Count == 0)
                return;
            var closure = function.Parameters[0];
            var self = ReadSlots(firstSlots[closure.Id], closure.Type)[0];
            foreach (var (variable, field) in function.Captures.Zip(((ClosureType)closure.Type).Fields))
            {
                var firstSlot = AddSlots(field.Type);
                firstSlots.Add(variable.Id, firstSlot);
                Keep(variable);
                WriteSlots(firstSlot, Load(new ObjectPlace(self, ObjectType.FieldsOffset + field.Offset), field.Type));
            }
        }

        /// <summary>Creates a closure, which shares the variables that change and copies the others.</summary>
        private int BuildLambda(HirLambda lambda)
        {
            var type = new ClosureType((LambdaSymbol)lambda.Method.Symbol, lambda.Method.Arguments);
            var created = AllocateObject(type);
            foreach (var (variable, field) in lambda.Captures.Zip(type.Fields))
            {
                var values = ReadSlots(firstSlots[variable.Id], field.Type);
                Store(new ObjectPlace(created, ObjectType.FieldsOffset + field.Offset), field.Type, values);
            }
            return created;
        }

        private void BuildStatements(IEnumerable<HirStatement> statements)
        {
            var outer = scope;
            foreach (var statement in statements)
            {
                if (current is null)
                    break;
                sourceOffset = statement.Position;
                BuildStatement(statement);
                if (current?.Terminator is MirUnreachable)
                    current = null;
            }
            scope = outer;
        }

        private void BuildStatement(HirStatement statement)
        {
            switch (statement)
            {
                case HirLocalDeclaration declaration:
                {
                    // While it gets its value, debuggers do not know it yet.
                    var outer = scope;
                    DeclareVariable(declaration.Variable);
                    var inner = scope;
                    if (declaration.Initializer is not null)
                    {
                        scope = outer;
                        var values = BuildExpression(declaration.Initializer, declaration.Variable.Type);
                        Assign(declaration.Variable, values);
                        scope = inner == outer ? scope : scope == outer ? inner : new DebugScope(scope, inner!.Variable);
                    }
                    else if (program.IsDebug && !declaration.Variable.IsHoisted)
                    {
                        WriteSlots(firstSlots[declaration.Variable.Id], [.. declaration.Variable.Type.Leaves.Select(leaf => EmitConstant(0, leaf.Type))]);
                    }
                    break;
                }
                case HirAssignment assignment:
                {
                    var places = assignment.Targets.Select(target => BuildPlace(target.Place)).ToArray();
                    var values = BuildExpression(assignment.Value, assignment.Value.Type);
                    for (var index = 0; index < places.Length; index++)
                    {
                        var (place, path) = assignment.Targets[index];
                        var (type, element) = (assignment.Value.Type, values);
                        foreach (var step in path)
                            (type, element) = SelectField(((TupleType)type).Fields[step], element);
                        if (current!.Terminator is null)
                            Store(places[index], place.Type, element);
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
                        : BuildExpression(returnStatement.Value, ResultType);
                    BuildReturn(values);
                    current = null;
                    break;
                }
                case HirScope block:
                    BuildStatements(block.Body);
                    break;
                case HirIf ifStatement:
                    BuildIf(ifStatement);
                    break;
                case HirWhile whileStatement:
                {
                    var outer = scope;
                    BuildWhile(whileStatement);
                    scope = outer;
                    break;
                }
                case HirUsing use:
                    BuildUsing(use);
                    break;
                case HirFixed pin:
                {
                    var outer = scope;
                    BuildFixed(pin);
                    scope = outer;
                    break;
                }
                case HirBreak:
                    EmitCleanups(loops.Peek().CleanupCount);
                    EmitGoto(current!, blocks[loops.Peek().Exit]);
                    current = null;
                    break;
                case HirContinue:
                    EmitCleanups(loops.Peek().CleanupCount);
                    EmitGoto(current!, blocks[loops.Peek().Next]);
                    current = null;
                    break;
                default:
                    throw new InvalidOperationException($"Unknown HIR statement {statement.GetType().Name}.");
            }
        }

        private void BuildUsing(HirUsing statement)
        {
            cleanups.Add(() => BuildExpression(statement.Cleanup, statement.Cleanup.Type));
            BuildStatements(statement.Body);
            sourceOffset = statement.Position;
            if (current is not null)
                EmitCleanups(cleanups.Count - 1);
            cleanups.RemoveAt(cleanups.Count - 1);
        }

        /// <summary>Leaves the function with values that are already evaluated.</summary>
        private void BuildReturn(IReadOnlyList<int> values)
        {
            EmitCleanups(0);
            if (function.AsyncTask is not null && current!.Terminator is null)
            {
                CallTask(OwnTask, "Complete", values);
                values = [];
            }
            SetTerminator(current!, new MirReturn(values));
        }

        private (AvaType Type, IReadOnlyList<int> Values) OwnTask =>
            (function.AsyncTask!.Type, ReadSlots(firstSlots[function.AsyncTask.Id], function.AsyncTask.Type));

        private IReadOnlyList<int> CallTask((AvaType Type, IReadOnlyList<int> Values) task, string name, params IReadOnlyList<int>[] arguments)
        {
            var call = program.Symbols.CallLibrary(task.Type, name);
            return EmitCall(call, call.ParameterTypes.Zip(arguments.Prepend(task.Values), (type, values) => new MirArgument(type, values)).ToArray());
        }

        /// <summary>
        /// Pauses unless the task has already ended. <see cref="AsyncLowering"/> later makes the function return
        /// there. After that, the function may turn out to be canceled, which leaves it like 'return' does. If
        /// the result can hold something to dispose of, the function gets it all the same, or nobody would.
        /// </summary>
        private IReadOnlyList<int> BuildAwait(HirAwait expression)
        {
            var type = expression.Operand.Type;
            var awaited = BuildExpression(expression.Operand, type);
            if (current!.Terminator is MirUnreachable)
                return expression.ResultType.Leaves.Select(_ => NextRegister()).ToArray();

            var hasToPause = CallTask(OwnTask, "Pause", awaited)[0];
            var origin = current;
            var pause = CreateBlock();
            var next = CreateBlock();
            SetTerminator(origin, new MirBranch(hasToPause, pause.Id, next.Id));
            AddEdge(origin, pause);
            AddEdge(origin, next);
            SealBlock(pause);
            EmitGoto(pause, next);
            pauses.Add(pause.Id);
            SealBlock(next);
            current = next;

            var disposable = program.Symbols.Types.Names.FindMarkedOrNull(LanguageTypes.Disposable)?.Instantiate([]);
            var holdsResource = EmitBinary(
                MirBinaryOperator.NotEqual, BuildEntity(new ResourceEntity(expression.ResultType, disposable)), EmitConstant(0, ScalarType.Long), ScalarType.Long);
            var isStopped = CallTask(OwnTask, "IsStopped", awaited, [holdsResource])[0];
            var stop = CreateBlock();
            BranchUnless(isStopped, false, stop);
            SealBlock(stop);
            next = current;
            current = stop;
            EmitCleanups(0);
            CallTask(OwnTask, "Stop");
            SetTerminator(current, new MirReturn([]));
            current = next;
            KeepAgain();
            return CallTask((type, awaited), LanguageTypes.TaskResult);
        }

        /// <summary>Runs the cleanups after the first ones, innermost first, before control leaves them.</summary>
        private void EmitCleanups(int firstCount)
        {
            for (var index = cleanups.Count - 1; index >= firstCount; index--)
                cleanups[index]();
        }

        private void BuildFixed(HirFixed pin)
        {
            var container = BuildExpression(pin.Target, pin.Target.Type);
            var array = container[0];
            var handle = EmitRuntimeCall(
                "ava_handle_create", ScalarType.ULong, (array, ScalarType.Reference), (EmitConstant(1, ScalarType.Bool), ScalarType.Bool));
            var address = EmitRuntimeCall("ava_object_contents", ScalarType.ULong, (array, ScalarType.Reference));
            if (pin.Target.Type is SliceType)
            {
                var start = Convert(container[1], ScalarType.Int, ScalarType.ULong, isUnchecked: true);
                var offset = Emit(new MirScale(NextRegister(), start, ((PointerType)pin.Pointer.Type).Element.Size)).Destination;
                address = EmitBinary(MirBinaryOperator.Add, address, offset, ScalarType.ULong, isUnchecked: true);
            }
            DeclareVariable(pin.Pointer);
            Assign(pin.Pointer, [address]);

            cleanups.Add(() => Emit(new MirCall([], "ava_handle_free", [new MirArgument(AvaType.ULong, [handle])], AvaType.Unit)));
            BuildStatements(pin.Body);
            if (current is not null)
                EmitCleanups(cleanups.Count - 1);
            cleanups.RemoveAt(cleanups.Count - 1);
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

            var next = statement.Steps.Count == 0 ? header : CreateBlock();
            loops.Push(new LoopBlocks(next.Id, exit.Id, cleanups.Count));
            current = body;
            BuildStatements(statement.Body);
            if (current is not null)
                EmitGoto(current, next);
            loops.Pop();
            if (next != header)
            {
                SealBlock(next);
                current = next.Predecessors.Count == 0 ? null : next;
                BuildStatements(statement.Steps);
                if (current is not null)
                    EmitGoto(current, header);
            }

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
                case HirPanic panic:
                    if (current!.Terminator is null)
                        current.Instructions.Add(new LocatedMirInstruction(new MirPanic(panic.Kind), Location));
                    SetTerminator(current, new MirUnreachable());
                    return [];
                case HirLiteral literal:
                    return [EmitConstant(literal.Value, literal.Scalar)];
                case HirZeroValue zero:
                    return zero.ValueType.Leaves.Select(leaf => EmitConstant(0, leaf.Type)).ToArray();
                case HirUnit:
                    return [];
                case HirString text:
                    return [EmitSymbolAddress(program.Tables.LabelOf(text.Text), ScalarType.Reference)];
                case HirVariable or HirFieldAccess or HirElementAccess or HirObjectField or HirStaticField or HirDereference:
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
                        .Select((leaf, index) => Convert(operands[index], leaf.First.Type, leaf.Second.Type, conversion.IsUnchecked))
                        .ToArray();
                }
                case HirUnary unary:
                {
                    var operand = BuildScalar(unary.Operand);
                    var operation = unary.Operator == HirUnaryOperator.Negate
                        ? MirUnaryOperator.Negate
                        : MirUnaryOperator.Not;
                    return [Emit(new MirUnary(NextRegister(), operation, operand, ScalarOf(unary.Operand.Type), unary.IsUnchecked)).Destination];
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
                    if (type.IsFloat() && binary.Operator == HirBinaryOperator.Remainder)
                        return [EmitRuntimeCall(type == ScalarType.Double ? "ava_double_remainder" : "ava_float_remainder", type, (left, type), (right, type))];
                    if (binary.Operator is HirBinaryOperator.ShiftLeft or HirBinaryOperator.ShiftRight && !binary.IsUnchecked &&
                        !(binary.Right is HirLiteral { Value: var count } && count < (ulong)type.Size() * 8))
                    {
                        var limit = EmitConstant((ulong)type.Size() * 8, ScalarType.Int);
                        Emit(new MirBoundsCheck(right, limit, ScalarType.Int, IsInclusive: false, PanicKind.ShiftCount));
                    }
                    var isUnchecked = binary.IsUnchecked && binary.Operator is not (HirBinaryOperator.Divide or HirBinaryOperator.Remainder);
                    return [EmitBinary(ConvertOperator(binary.Operator), left, right, type, isUnchecked)];
                }
                case HirCall or HirDispatchedCall:
                    return EmitCall(expression, BuildArguments(expression));
                case HirRuntimeCall call:
                    return Emit(new MirCall(
                        call.ReturnType.Leaves.Select(_ => NextRegister()).ToArray(),
                        call.Symbol,
                        call.Arguments.Select(argument => new MirArgument(argument.Type, BuildExpression(argument, argument.Type))).ToArray(),
                        call.ReturnType)).Destinations;
                case HirFieldOffset offset:
                    return [EmitConstant((ulong)(ObjectType.FieldsOffset + offset.Field.Offset), ScalarType.Int)];
                case HirForeignCall call:
                    return Emit(new MirCall(
                        call.ReturnType.Leaves.Select(_ => NextRegister()).ToArray(),
                        call.Symbol,
                        call.Arguments.Select(argument => new MirArgument(argument.Type, BuildExpression(argument, argument.Type))).ToArray(),
                        call.ReturnType) { Foreign = call.IsBlocking ? ForeignCall.Blocking : ForeignCall.Ordinary }).Destinations;
                case HirCallback callback:
                {
                    var method = new MethodReference(callback.Function.Callback, []);
                    methods.Add(method);
                    return [EmitSymbolAddress(program.SymbolOf(method), ScalarOf(callback.Type))];
                }
                case HirBox box:
                    return [BuildBox(box)];
                case HirVariant variant:
                    return BuildVariant(variant);
                case HirPropagate propagate:
                    return BuildPropagate(propagate);
                case HirIs test:
                    return [BuildIs(test)];
                case HirAwait wait:
                    return BuildAwait(wait);
                case HirLambda lambda:
                    return [BuildLambda(lambda)];
                case HirSwitch choice:
                    return BuildSwitch(choice);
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

        /// <summary>Some bytes of a struct in slots whose fields share bytes, so that they have no slots of their own.</summary>
        private sealed record OverlapPlace(int FirstSlot, AggregateType Container, int Offset) : Place;

        /// <param name="Offset">Byte offset from the start of the object, past its header.</param>
        private sealed record ObjectPlace(int Object, int Offset, TypeDefinition? Owner = null) : Place;

        /// <param name="Index">A long, or null.</param>
        /// <param name="Offset">Byte offset within the element.</param>
        private sealed record PointerPlace(int Pointer, int? Index, int ElementSize, int Offset) : Place;

        /// <param name="Address">The value that holds the field's address.</param>
        private sealed record StaticPlace(StaticEntity Entity, int Address, int Offset) : Place;

        /// <param name="Receiver">The arguments for the setter that are already evaluated.</param>
        private sealed record PropertyPlace(HirExpression Call, IReadOnlyList<MirArgument> Receiver) : Place;

        /// <param name="Container">The scalars of the array or slice.</param>
        /// <param name="Offset">Byte offset from the start of the element.</param>
        private sealed record ElementPlace(
            AvaType ContainerType,
            IReadOnlyList<int> Container,
            int Index,
            ScalarType IndexType,
            AvaType ElementType,
            int Offset) : Place;

        /// <summary>
        /// Evaluates everything the place depends on. Bounds are checked by the load or store itself,
        /// so in an assignment the value is evaluated before the check.
        /// </summary>
        private Place BuildPlace(HirExpression expression)
        {
            switch (expression)
            {
                case HirVariable variable:
                    return PlaceOf(variable.Variable);
                case HirFieldAccess access:
                    return BuildPlace(access.Target) switch
                    {
                        SlotPlace slots when access.Target.Type is AggregateType { HasOverlap: true } container =>
                            new OverlapPlace(slots.FirstSlot, container, access.Field.Offset),
                        OverlapPlace place => place with { Offset = place.Offset + access.Field.Offset },
                        SlotPlace slots => new SlotPlace(slots.FirstSlot + access.Field.FirstLeaf),
                        ObjectPlace place => place with { Offset = place.Offset + access.Field.Offset },
                        StaticPlace place => place with { Offset = place.Offset + access.Field.Offset },
                        PointerPlace place => place with { Offset = place.Offset + access.Field.Offset },
                        ElementPlace place => place with { Offset = place.Offset + access.Field.Offset },
                        var place => throw new InvalidOperationException($"Unknown place {place.GetType().Name}."),
                    };
                case HirObjectField access:
                    return new ObjectPlace(
                        BuildExpression(access.Target, access.Target.Type)[0],
                        ObjectType.FieldsOffset + access.Field.Offset,
                        access.Field.Declaration.Owner);
                case HirProperty property:
                    return new PropertyPlace(property.Call, BuildArguments(property.Call));
                case HirStaticField field:
                {
                    var entity = new StaticEntity(field.Owner, field.Index);
                    return new StaticPlace(entity, BuildEntity(entity), Offset: 0);
                }
                case HirDereference access:
                    return new PointerPlace(
                        BuildScalar(access.Pointer),
                        access.Index is null ? null : BuildScalar(access.Index),
                        access.ElementType.Size,
                        Offset: 0);
                case HirElementAccess element:
                    return new ElementPlace(
                        element.Target.Type,
                        BuildExpression(element.Target, element.Target.Type),
                        BuildScalar(element.Index),
                        IndexTypeOf(element.Index),
                        element.ElementType,
                        Offset: 0);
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

        private int[] ReadSlots(int firstSlot, AvaType type) => Enumerable.Range(firstSlot, type.Leaves.Count)
            .Select(slot => current!.Terminator is null ? ReadSlot(slot, current) : NextRegister())
            .ToArray();

        private Place PlaceOf(VariableSymbol variable)
        {
            var slot = firstSlots[variable.Id];
            if (!variable.IsHoisted)
                return new SlotPlace(slot);
            var cell = new CellType(variable.Type);
            return new ObjectPlace(ReadSlots(slot, cell)[0], ObjectType.FieldsOffset + cell.ValueField.Offset);
        }

        private IReadOnlyList<int> Load(Place place, AvaType type)
        {
            if (place is SlotPlace slots)
            {
                return ReadSlots(slots.FirstSlot, type);
            }
            if (place is OverlapPlace overlap)
                return EmitOverlay(ReadContainer(overlap), overlap.Container.Size, LeavesAt(overlap, type));
            if (place is StaticPlace { Entity: var entity })
                staticReads.Add(entity);
            return LocateLeaves(place, type)
                .Select(leaf => Emit(new MirLoad(NextRegister(), leaf.Address, leaf.Type, MemoryOf(place), OwnerOf(place), type is ArrayType)).Destination)
                .ToArray();
        }

        private void Store(Place place, AvaType type, IReadOnlyList<int> values)
        {
            if (place is SlotPlace slots)
            {
                WriteSlots(slots.FirstSlot, values);
                return;
            }
            if (place is OverlapPlace overlap)
            {
                var stores = ReadContainer(overlap).Concat(LeavesAt(overlap, type).Zip(values));
                WriteSlots(overlap.FirstSlot, EmitOverlay(stores, overlap.Container.Size, overlap.Container.Leaves));
                return;
            }
            if (place is PropertyPlace property)
            {
                EmitCall(property.Call, [.. property.Receiver, new MirArgument(type, values)]);
                return;
            }
            foreach (var ((address, leafType), value) in LocateLeaves(place, type).Zip(values))
                Emit(new MirStore(address, value, leafType, IsStatic: place is StaticPlace, MemoryOf(place), OwnerOf(place)));
        }

        private static TypeDefinition? OwnerOf(Place place) => (place as ObjectPlace)?.Owner;

        /// <summary>Initializers run before anything that reads their fields, so what is read has its final value.</summary>
        private static MirMemory MemoryOf(Place place) => place switch
        {
            StaticPlace => MirMemory.Fixed,
            PointerPlace or ObjectPlace { Owner.Syntax.IsUnsafe: true } => MirMemory.Shared,
            _ => MirMemory.Ordinary,
        };

        private IEnumerable<(Leaf Leaf, int Value)> ReadContainer(OverlapPlace place) =>
            place.Container.Leaves.Zip(ReadSlots(place.FirstSlot, place.Container));

        private static IEnumerable<Leaf> LeavesAt(OverlapPlace place, AvaType type) =>
            type.Leaves.Select(leaf => leaf with { Offset = place.Offset + leaf.Offset });

        private int[] EmitOverlay(IEnumerable<(Leaf, int)> stores, int size, IEnumerable<Leaf> loads)
        {
            var overlay = Emit(new MirOverlay(stores.ToArray(), loads.Select(leaf => (leaf, NextRegister())).ToArray(), size));
            return overlay.Loads.Select(load => load.Destination).ToArray();
        }

        /// <summary>Returns the address of each scalar in memory.</summary>
        private IReadOnlyList<(MirAddress Address, ScalarType Type)> LocateLeaves(Place place, AvaType type)
        {
            return place switch
            {
                ObjectPlace field => LocateFrom(field.Object, field.Offset, type),
                StaticPlace field => LocateFrom(field.Address, field.Offset, type),
                PointerPlace { Index: null } target => LocateFrom(target.Pointer, target.Offset, type),
                PointerPlace { Index: int index } target => type.Leaves
                    .Select(leaf => (IndexedAddress(target.Pointer, index, target.ElementSize, target.Offset + leaf.Offset), leaf.Type))
                    .ToArray(),
                _ => LocateElementLeaves((ElementPlace)place, type),
            };
        }

        private static (MirAddress Address, ScalarType Type)[] LocateFrom(int start, int offset, AvaType type) =>
            type.Leaves.Select(leaf => (new MirAddress(start, null, 1, offset + leaf.Offset), leaf.Type)).ToArray();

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
            return type.Leaves
                .Select(leaf => (element with { Displacement = element.Displacement + place.Offset + leaf.Offset }, leaf.Type))
                .ToArray();
        }

        private MirAddress ElementAddress(int array, int index, int elementSize) =>
            IndexedAddress(array, index, elementSize, ArrayType.ElementsOffset);

        private MirAddress IndexedAddress(int start, int index, int elementSize, int displacement)
        {
            if (elementSize is 1 or 2 or 4 or 8)
                return new MirAddress(start, index, elementSize, displacement);
            var offset = Emit(new MirScale(NextRegister(), index, elementSize)).Destination;
            return new MirAddress(start, offset, 1, displacement);
        }

        private int BuildLength(IReadOnlyList<int> container, AvaType type) => type is SliceType
            ? container[2]
            : Emit(new MirLoad(
                NextRegister(),
                new MirAddress(container[0], null, 1, ArrayType.LengthOffset),
                ScalarType.Int,
                MirMemory.Fixed)).Destination;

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
            var created = AllocateObject(type);
            EmitCall(creation.Constructor, arguments.Prepend(new MirArgument(type, [created])).ToArray(), AvaType.Unit);
            return created;
        }

        private int AllocateObject(ObjectType type)
        {
            var typeIndex = BuildEntity(new TypeIndexEntity(type));
            return Emit(new MirAllocateObject(NextRegister(), type, typeIndex)).Destination;
        }

        /// <summary>
        /// Returns the number or address that stands for the entity. Shared code reads it from its
        /// dictionary if it depends on what the reference types actually are.
        /// </summary>
        private int BuildEntity(RuntimeEntity entity)
        {
            entities.Add(entity);
            if (DependsOnSharing(entity))
            {
                var slot = dictionarySlots.IndexOf(entity);
                if (slot < 0)
                {
                    slot = dictionarySlots.Count;
                    dictionarySlots.Add(entity);
                }
                var address = new MirAddress(dictionary!.Value, null, 1, slot * 8);
                return Emit(new MirLoad(NextRegister(), address, ScalarType.Long, MirMemory.Fixed)).Destination;
            }
            return entity switch
            {
                TypeIndexEntity type => EmitConstant((ulong)program.ObjectTypes.IndexOf(type.Type), ScalarType.Long),
                ResourceEntity resource => EmitConstant((ulong)resource.Value, ScalarType.Long),
                _ => EmitSymbolAddress(program.Tables.LabelOf(entity), ScalarType.Long),
            };
        }

        private static bool DependsOnSharing(RuntimeEntity entity)
        {
            var found = false;
            entity.Rewrite(type =>
            {
                found |= type is SharedReferenceType;
                return null;
            });
            return found;
        }

        private int EmitSymbolAddress(string target, ScalarType type) =>
            Emit(new MirSymbolAddress(NextRegister(), target, type)).Destination;

        private IReadOnlyList<int> EmitCall(MethodReference method, IReadOnlyList<MirArgument> arguments, AvaType returnType)
        {
            methods.Add(method);
            int? hidden = program.NeedsDictionary(method) ? BuildEntity(new DictionaryEntity(method)) : null;
            return Emit(new MirCall(
                returnType.Leaves.Select(_ => NextRegister()).ToArray(),
                program.SymbolOf(method),
                arguments,
                returnType,
                hidden)).Destinations;
        }

        private MirArgument[] BuildArguments(HirExpression call)
        {
            var (arguments, parameterTypes) = call is HirCall direct
                ? (direct.Arguments, direct.ParameterTypes)
                : (((HirDispatchedCall)call).Arguments, ((HirDispatchedCall)call).ParameterTypes);
            return arguments.Zip(parameterTypes, (argument, type) => new MirArgument(type, BuildExpression(argument, type))).ToArray();
        }

        private IReadOnlyList<int> EmitCall(HirExpression call, IReadOnlyList<MirArgument> arguments) => call is HirCall direct
            ? EmitCall(direct.Method, arguments, direct.ReturnType)
            : EmitDispatchedCall((HirDispatchedCall)call, arguments);

        private IReadOnlyList<int> EmitDispatchedCall(HirDispatchedCall call, IReadOnlyList<MirArgument> arguments)
        {
            var row = BuildEntity(new DispatchEntity(call.Owner, call.Method));
            var typeIndex = LoadTypeIndex(arguments[0].Values[0]);
            var target = Emit(new MirLoad(NextRegister(), new MirAddress(row, typeIndex, 8, 0), ScalarType.Long, MirMemory.Fixed)).Destination;
            return Emit(new MirCall(
                call.ReturnType.Leaves.Select(_ => NextRegister()).ToArray(),
                null,
                arguments,
                call.ReturnType,
                target)).Destinations;
        }

        /// <summary>While Ava code runs, the header of an object is nothing but its type index.</summary>
        private int LoadTypeIndex(int reference) =>
            Emit(new MirLoad(NextRegister(), new MirAddress(reference, null, 1, 0), ScalarType.Long, MirMemory.Fixed)).Destination;

        private int BuildBox(HirBox box)
        {
            var type = box.Operand.Type;
            var values = BuildExpression(box.Operand, type);
            if (type.IsReference)
                return values[0];
            var boxType = new BoxType(type);
            var created = AllocateObject(boxType);
            Store(PlaceInBox(boxType, created), type, values);
            return created;
        }

        private static ObjectPlace PlaceInBox(BoxType type, int box) =>
            new(box, ObjectType.FieldsOffset + type.ValueField.Offset);

        private IReadOnlyList<int> BuildVariant(HirVariant variant)
        {
            if (variant.ValueType is not UnionType type)
            {
                // Nothing needed to know the whole type, so the value is never used.
                if (variant.Payload is not null)
                    BuildExpression(variant.Payload, variant.Payload.Type);
                return [];
            }
            var payloadField = type.PayloadOf(variant.Case);
            var payload = payloadField is null ? [] : BuildExpression(variant.Payload!, payloadField.Type);
            return CreateVariant(type, variant.Case, payload);
        }

        private int[] CreateVariant(UnionType type, UnionCase variantCase, IReadOnlyList<int> payload)
        {
            var used = type.PayloadOf(variantCase);
            var values = new List<int> { EmitConstant((ulong)variantCase.Tag, type.Leaves[0].Type) };
            foreach (var field in type.Fields.Skip(1))
                values.AddRange(field == used ? payload : field.Type.Leaves.Select(leaf => EmitConstant(0, leaf.Type)));
            return values.ToArray();
        }

        private static (AvaType Type, IReadOnlyList<int> Values) SelectField(Field field, IReadOnlyList<int> values) =>
            (field.Type, values.Skip(field.FirstLeaf).Take(field.Type.Leaves.Count).ToArray());

        private IReadOnlyList<int> BuildPropagate(HirPropagate propagate)
        {
            var source = (UnionType)propagate.Operand.Type;
            var values = BuildExpression(propagate.Operand, source);
            var successCase = source.FindCase(source.IsOption ? "Some" : "Ok");
            var success = SelectField(source.PayloadOf(successCase)!, values).Values;
            if (current!.Terminator is MirUnreachable)
                return success;

            var failure = CreateBlock();
            BranchUnless(values[0], successCase.Tag != 0, failure);
            SealBlock(failure);
            var next = current;
            current = failure;
            var result = source.IsOption
                ? CreateVariant(propagate.ReturnType, propagate.ReturnType.FindCase("None"), [])
                : CreateVariant(propagate.ReturnType, propagate.ReturnType.FindCase("Err"), SelectField(source.PayloadOf(source.FindCase("Err"))!, values).Values);
            BuildReturn(result);
            current = next;
            return success;
        }

        /// <summary>Leaves for another block unless the condition has the expected value, and continues in a new one.</summary>
        private void BranchUnless(int condition, bool expected, Block other)
        {
            var origin = current!;
            var next = CreateBlock();
            SetTerminator(origin, expected
                ? new MirBranch(condition, next.Id, other.Id)
                : new MirBranch(condition, other.Id, next.Id));
            AddEdge(origin, next);
            AddEdge(origin, other);
            SealBlock(next);
            current = next;
        }

        private int BuildIs(HirIs test)
        {
            DeclarePatternVariables(test.Pattern);
            var values = BuildExpression(test.Operand, test.Operand.Type);
            if (current!.Terminator is MirUnreachable)
                return NextRegister();

            var failure = CreateBlock();
            var origin = current;
            BuildMatch(test.Pattern, test.Operand.Type, values, failure);
            var isMatch = EmitConstant(1, ScalarType.Bool);
            if (current == origin)
                return isMatch;

            SealBlock(failure);
            var success = current;
            var merge = CreateBlock();
            EmitGoto(success, merge);
            current = failure;
            var isNoMatch = EmitConstant(0, ScalarType.Bool);
            EmitGoto(failure, merge);
            var result = NextRegister();
            merge.Phis.Add(new MirPhi(result, ScalarType.Bool, new Dictionary<int, int>
            {
                [success.Id] = isMatch,
                [failure.Id] = isNoMatch,
            }));
            SealBlock(merge);
            current = merge;
            return result;
        }

        private IReadOnlyList<int> BuildSwitch(HirSwitch choice)
        {
            var operand = BuildExpression(choice.Operand, choice.Operand.Type);
            var results = new List<(Block Block, IReadOnlyList<int> Values)>();
            foreach (var arm in choice.Arms)
            {
                if (current!.Terminator is MirUnreachable)
                    break;
                var outer = scope;
                DeclarePatternVariables(arm.Pattern);
                var next = CreateBlock();
                BuildMatch(arm.Pattern, choice.Operand.Type, operand, next);
                if (arm.Guard is not null)
                {
                    var condition = BuildScalar(arm.Guard);
                    if (current.Terminator is not MirUnreachable)
                        BranchUnless(condition, true, next);
                }
                if (current.Terminator is not MirUnreachable)
                {
                    var values = BuildExpression(arm.Value, choice.ResultType);
                    if (current.Terminator is not MirUnreachable)
                        results.Add((current, values));
                }
                scope = outer;
                SealBlock(next);
                current = next;
                if (next.Predecessors.Count == 0)
                    SetTerminator(next, new MirUnreachable());
            }

            // The patterns cover every value, so what follows the last arm never runs.
            Emit(new MirPanic());
            SetTerminator(current!, new MirUnreachable());
            if (results.Count == 0)
                return choice.ResultType.Leaves.Select(_ => NextRegister()).ToArray();

            var merge = CreateBlock();
            foreach (var (block, _) in results)
                EmitGoto(block, merge);
            var merged = new List<int>();
            for (var index = 0; index < choice.ResultType.Leaves.Count; index++)
            {
                merged.Add(NextRegister());
                merge.Phis.Add(new MirPhi(
                    merged[index], choice.ResultType.Leaves[index].Type, results.ToDictionary(result => result.Block.Id, result => result.Values[index])));
            }
            SealBlock(merge);
            current = merge;
            return merged;
        }

        /// <summary>Goes to the failure block unless the value matches. Otherwise assigns the pattern's variables.</summary>
        private void BuildMatch(HirPattern pattern, AvaType type, IReadOnlyList<int> values, Block failure)
        {
            switch (pattern)
            {
                case HirAnyPattern any:
                    Assign(any.Variable, values);
                    break;
                case HirTuplePattern tuple:
                    foreach (var (field, element) in tuple.TupleType.Fields.Zip(tuple.Elements))
                        BuildMatch(element, field.Type, SelectField(field, values).Values, failure);
                    break;
                case HirCasePattern variant:
                {
                    var tag = variant.UnionType.Leaves[0].Type;
                    if (tag == ScalarType.Bool)
                        BranchUnless(values[0], variant.Case.Tag != 0, failure);
                    else
                        BranchUnless(EmitBinary(MirBinaryOperator.Equal, values[0], EmitConstant((ulong)variant.Case.Tag, tag), tag), true, failure);
                    if (variant.Payload is not null)
                    {
                        var (payloadType, payload) = SelectField(variant.UnionType.PayloadOf(variant.Case)!, values);
                        BuildMatch(variant.Payload, payloadType, payload, failure);
                    }
                    break;
                }
                case HirTypePattern test:
                    BuildTypeTest(test, values[0], failure);
                    break;
                case HirNullPattern test:
                {
                    var isNull = EmitBinary(MirBinaryOperator.Equal, values[0], EmitConstant(0, ScalarType.Reference), ScalarType.Reference);
                    BranchUnless(isNull, test.IsNull, failure);
                    break;
                }
                case HirComparePattern test:
                {
                    var constant = BuildScalar(test.Constant);
                    var isMatch = test.Operator == HirBinaryOperator.Equal
                        ? EmitLeafEquality(test.Type.Leaves[0], values[0], constant)
                        : EmitBinary(ConvertOperator(test.Operator), values[0], constant, test.Type.Leaves[0].Type);
                    BranchUnless(isMatch, true, failure);
                    break;
                }
                case HirMembersPattern members:
                    BuildMatch(members.Head, type, values, failure);
                    foreach (var (value, member) in members.Members)
                        BuildMatch(member, value.Type, BuildExpression(value, value.Type), failure);
                    break;
                default:
                    throw new InvalidOperationException($"Unknown HIR pattern {pattern.GetType().Name}.");
            }
        }

        private void BuildTypeTest(HirTypePattern test, int reference, Block failure)
        {
            var source = test.SourceType;
            var target = test.TargetType;
            if (source is NullableType nullable)
            {
                var isNull = EmitBinary(MirBinaryOperator.Equal, reference, EmitConstant(0, ScalarType.Reference), ScalarType.Reference);
                BranchUnless(isNull, false, failure);
                source = nullable.Element;
            }
            if (source == target)
            {
                Assign(test.Variable, [reference]);
                return;
            }

            // A class that nothing derives from, or a boxed struct, has one index. Anything else needs a table.
            // An abstract class has no objects, so it must not count as allocated.
            var objectType = target is ClassType { Definition: { HasDerived: false, Syntax.IsAbstract: false } } ? target
                : target.IsReference ? null : new BoxType(target);
            var typeIndex = LoadTypeIndex(reference);
            var isMatch = objectType is null
                ? Emit(new MirLoad(
                    NextRegister(),
                    new MirAddress(BuildEntity(new TypeTestEntity(target)), typeIndex, 1, 0),
                    ScalarType.Bool,
                    MirMemory.Fixed)).Destination
                : EmitBinary(MirBinaryOperator.Equal, typeIndex, BuildEntity(new TypeIndexEntity(objectType)), ScalarType.Long);
            BranchUnless(isMatch, true, failure);
            Assign(test.Variable, objectType is BoxType box ? Load(PlaceInBox(box, reference), target) : [reference]);
        }

        private void Assign(VariableSymbol? variable, IReadOnlyList<int> values)
        {
            if (variable is not null)
                Store(PlaceOf(variable), variable.Type, values);
        }

        /// <summary>
        /// Declares a pattern's variables with a value that is never read. The code after a failed match
        /// is reached without assigning them, as is the code after a condition that skips the match.
        /// </summary>
        private void DeclarePatternVariables(HirPattern pattern)
        {
            switch (pattern)
            {
                case HirAnyPattern { Variable: { } variable }:
                    Declare(variable);
                    break;
                case HirTypePattern { Variable: { } variable }:
                    Declare(variable);
                    break;
                case HirMembersPattern members:
                    DeclarePatternVariables(members.Head);
                    foreach (var (_, member) in members.Members)
                        DeclarePatternVariables(member);
                    break;
                case HirCasePattern { Payload: { } payload }:
                    DeclarePatternVariables(payload);
                    break;
                case HirTuplePattern tuple:
                    foreach (var element in tuple.Elements)
                        DeclarePatternVariables(element);
                    break;
            }

            void Declare(VariableSymbol variable)
            {
                AvaType type = variable.IsHoisted ? new CellType(variable.Type) : variable.Type;
                firstSlots.Add(variable.Id, AddSlots(type));
                Keep(variable);
                var count = 0;
                foreach (var leaf in type.Leaves)
                {
                    var zero = new MirConstant(NextRegister(), 0, leaf.Type);
                    blocks[0].Instructions.Add(new LocatedMirInstruction(zero, sourceOffset));
                    var slot = firstSlots[variable.Id] + count++;
                    WriteSlot(slot, blocks[0], zero.Destination);
                    WriteSlots(slot, [zero.Destination]);
                }
                if (!variable.IsHoisted)
                    return;
                hoistedPatternVariables.Add(variable);
                CreateCell(variable);
            }
        }

        private void CreateCell(VariableSymbol variable) =>
            WriteSlots(firstSlots[variable.Id], [AllocateObject(new CellType(variable.Type))]);

        private int BuildNewArray(HirNewArray creation)
        {
            var element = creation.ArrayType.Element;
            var length = Convert(BuildScalar(creation.Length), IndexTypeOf(creation.Length), ScalarType.Long);
            if (creation.Fill is null)
                return AllocateArray(length, creation.ArrayType);
            var values = BuildExpression(creation.Fill, creation.Fill.Type == AvaType.Never ? element : creation.Fill.Type);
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
            if (creation.CallsFill)
            {
                var call = new HirDispatchedCall(creation.Fill.Type, BuiltIn.Invoke, [], [], element);
                var index = Convert(phi.Destination, ScalarType.Long, ScalarType.Int);
                values = EmitDispatchedCall(call, [new MirArgument(creation.Fill.Type, values), new MirArgument(AvaType.Int, [index])]);
            }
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

        private int AllocateArray(int length, ArrayType type)
        {
            var typeIndex = BuildEntity(new TypeIndexEntity(type));
            return Emit(new MirAllocateArray(NextRegister(), length, typeIndex)).Destination;
        }

        /// <summary>Compares scalar by scalar, which is field-wise equality for structs and tuples (D54).</summary>
        private int EmitLeafEquality(Leaf leaf, int left, int right) => leaf.MayBeString
            ? EmitRuntimeCall("ava_reference_equal", ScalarType.Bool, (left, leaf.Type), (right, leaf.Type))
            : EmitBinary(MirBinaryOperator.Equal, left, right, leaf.Type);

        private int BuildEquality(HirBinary equality)
        {
            var type = equality.Left.Type == AvaType.Never ? equality.Right.Type : equality.Left.Type;
            var left = BuildExpression(equality.Left, type);
            var right = BuildExpression(equality.Right, type);
            var isEqual = equality.Operator == HirBinaryOperator.Equal;
            if (type.Leaves.Count == 1 && !type.Leaves[0].MayBeString)
            {
                var operation = isEqual ? MirBinaryOperator.Equal : MirBinaryOperator.NotEqual;
                return EmitBinary(operation, left[0], right[0], type.Leaves[0].Type);
            }

            int? result = null;
            for (var index = 0; index < type.Leaves.Count; index++)
            {
                var leaf = type.Leaves[index];
                var same = EmitLeafEquality(leaf, left[index], right[index]);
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
                if (type.IsFloat())
                {
                    // Equal numbers must have equal hashes, although 0 and -0 have different bits.
                    part = EmitRuntimeCall("ava_double_bits", ScalarType.ULong, (Convert(value, type, ScalarType.Double), ScalarType.Double));
                    type = ScalarType.ULong;
                }
                if (type == ScalarType.Reference)
                {
                    part = EmitRuntimeCall(
                        leaf.MayBeString ? "ava_reference_hash" : "ava_identity_hash", ScalarType.UInt, (value, ScalarType.Reference));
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

        private static ScalarType ScalarOf(AvaType type) => type.Primitive ?? ScalarType.Int;

        private static ScalarType IndexTypeOf(HirExpression index) =>
            index.Type.Primitive == ScalarType.Long ? ScalarType.Long : ScalarType.Int;

        private int Convert(int value, ScalarType source, ScalarType target, bool isUnchecked = false)
        {
            if (source == target)
                return value;
            if (source.IsFloat() || target.IsFloat())
                return ConvertFloat(value, source, target, isUnchecked);
            var result = Emit(new MirConversion(NextRegister(), value, source, target, isUnchecked)).Destination;
            if (target == ScalarType.Char && !isUnchecked)
            {
                // Without the 0x800 surrogates, the numbers are those below this limit after moving them
                // so that the surrogates come last.
                var moved = EmitBinary(MirBinaryOperator.Subtract, result, EmitConstant(0xE000, ScalarType.UInt), ScalarType.UInt, isUnchecked: true);
                Emit(new MirBoundsCheck(moved, EmitConstant(uint.MaxValue - 0x7FF, ScalarType.UInt), ScalarType.UInt, IsInclusive: false, PanicKind.Overflow));
            }
            return result;
        }

        /// <summary>
        /// Converts by way of long, because the processor has no other conversions between integers and
        /// floating-point numbers, except that ulong needs the runtime.
        /// </summary>
        private int ConvertFloat(int value, ScalarType source, ScalarType target, bool isUnchecked)
        {
            if (source.IsFloat() && target.IsFloat())
                return Emit(new MirConversion(NextRegister(), value, source, target)).Destination;
            if (source == ScalarType.ULong)
                return EmitRuntimeCall(target == ScalarType.Double ? "ava_ulong_to_double" : "ava_ulong_to_float", target, (value, source));
            if (target.IsFloat())
                return Emit(new MirConversion(NextRegister(), Convert(value, source, ScalarType.Long), ScalarType.Long, target)).Destination;

            var number = Convert(value, source, ScalarType.Double);
            if (!isUnchecked)
            {
                // What comes after the point is dropped, so numbers fit if they are less than 1 outside the range.
                // The limits of long and ulong are exact, because these numbers have no digits after the point.
                var (minimum, maximum) = target.IntegerRange();
                var isAbove = target == ScalarType.Long
                    ? EmitBinary(MirBinaryOperator.GreaterEqual, number, EmitDouble((double)minimum), ScalarType.Double)
                    : EmitBinary(MirBinaryOperator.Greater, number, EmitDouble((double)(minimum - 1)), ScalarType.Double);
                var isBelow = EmitBinary(MirBinaryOperator.Less, number, EmitDouble((double)(maximum + 1)), ScalarType.Double);
                var fits = EmitBinary(MirBinaryOperator.And, isAbove, isBelow, ScalarType.Bool);
                var isOutside = Emit(new MirUnary(NextRegister(), MirUnaryOperator.Not, fits, ScalarType.Bool)).Destination;
                Emit(new MirBoundsCheck(isOutside, EmitConstant(1, ScalarType.Bool), ScalarType.Bool, IsInclusive: false, PanicKind.Overflow));
            }
            if (target == ScalarType.ULong)
                return EmitRuntimeCall("ava_double_to_ulong", target, (number, ScalarType.Double));
            var whole = Emit(new MirConversion(NextRegister(), number, ScalarType.Double, ScalarType.Long)).Destination;
            return Convert(whole, ScalarType.Long, target, isUnchecked);
        }

        private int EmitDouble(double value) => EmitConstant(BitConverter.DoubleToUInt64Bits(value), ScalarType.Double);

        private int EmitConstant(ulong value, ScalarType type) =>
            Emit(new MirConstant(NextRegister(), value, type)).Destination;

        private int EmitBinary(MirBinaryOperator operation, int left, int right, ScalarType type, bool isUnchecked = false) =>
            Emit(new MirBinary(NextRegister(), operation, left, right, type, isUnchecked)).Destination;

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

            current = rightBlock;
            var declaredBefore = hoistedPatternVariables.Count;
            var rightValue = BuildScalar(logical.Right);
            var rightPredecessor = current;

            // The code after this may assign variables of patterns on the right, so skipping them must create them too.
            current = shortBlock;
            foreach (var variable in hoistedPatternVariables.Skip(declaredBefore).ToArray())
                CreateCell(variable);
            var shortValue = EmitConstant(isAnd ? 0UL : 1UL, ScalarType.Bool);
            EmitGoto(current, mergeBlock);
            var shortPredecessor = current;

            current = rightPredecessor;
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
                current.Instructions.Add(new LocatedMirInstruction(instruction, Location));
            return instruction;
        }

        /// <summary>Gives a variable slots, or an object if it is shared with lambdas. Each run of the declaration makes a new one.</summary>
        private void DeclareVariable(VariableSymbol variable, bool isParameter = false)
        {
            firstSlots.Add(variable.Id, AddSlots(variable.IsHoisted ? new CellType(variable.Type) : variable.Type));
            Keep(variable, isParameter);
            if (variable.IsHoisted)
                CreateCell(variable);
        }

        /// <summary>The place that code comes from, and in a debug build also the variables that it can use.</summary>
        private int Location => scope is null ? sourceOffset : program.Locations.Add(sourceOffset, scope);

        /// <summary>
        /// Gives a variable memory in a debug build, which <see cref="WriteSlots"/> keeps up to date. The code from here
        /// on is in its scope. This leaves out variables that only the compiler knows.
        /// </summary>
        private void Keep(VariableSymbol variable, bool isParameter = false)
        {
            if (!program.IsDebug || variable.Name.StartsWith('$') || variable.Position < 0 && variable.Name != "this")
                return;
            AvaType type = variable.IsHoisted ? new CellType(variable.Type) : variable.Type;
            var start = (keptSize + type.Alignment - 1) / type.Alignment * type.Alignment;
            keptSize = start + type.Size;
            foreach (var (index, leaf) in type.Leaves.Index())
            {
                kept.Add(firstSlots[variable.Id] + index, (start + leaf.Offset, leaf.Type));
                if (leaf.Type == ScalarType.Reference)
                    keptReferences.Add(start + leaf.Offset);
            }
            scope = new DebugScope(scope, new DebugVariable(variable.Name, variable.Type, start, isParameter, variable.IsHoisted));
            scopeSlots.Add(scope.Variable, (firstSlots[variable.Id], type));
        }

        /// <summary>An async function that goes on has a new stack frame, so all variables that can be used must be set again.</summary>
        private void KeepAgain()
        {
            for (var inner = scope; inner is not null; inner = inner.Outer)
            {
                var (firstSlot, type) = scopeSlots[inner.Variable];
                WriteSlots(firstSlot, ReadSlots(firstSlot, type));
            }
        }

        private int AddSlots(AvaType type)
        {
            var first = slotTypes.Count;
            slotTypes.AddRange(type.Leaves.Select(leaf => leaf.Type));
            return first;
        }

        private void WriteSlots(int firstSlot, IReadOnlyList<int> values)
        {
            for (var index = 0; index < values.Count; index++)
            {
                WriteSlot(firstSlot + index, current!, values[index]);
                if (kept.TryGetValue(firstSlot + index, out var memory))
                    Emit(new MirSetVariable(memory.Offset, values[index], memory.Type));
            }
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
            block.TerminatorOffset = Location;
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
            HirBinaryOperator.BitwiseAnd => MirBinaryOperator.And,
            HirBinaryOperator.BitwiseOr => MirBinaryOperator.Or,
            HirBinaryOperator.BitwiseXor => MirBinaryOperator.Xor,
            HirBinaryOperator.ShiftLeft => MirBinaryOperator.ShiftLeft,
            HirBinaryOperator.ShiftRight => MirBinaryOperator.ShiftRight,
            _ => throw new InvalidOperationException("Logical operators require branch lowering."),
        };
    }
}
