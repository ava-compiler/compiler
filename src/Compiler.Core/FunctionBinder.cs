namespace Ava.Compiler;

/// <summary>Type-checks one function or constructor body and lowers it to HIR.</summary>
internal sealed class FunctionBinder(ProgramSymbols symbols, TypeMembers owner)
{
    private enum ThisAccess
    {
        /// <summary>A static function.</summary>
        None,

        /// <summary>A field initializer or a ': this(...)' argument, which run before 'this' may be used.</summary>
        TooEarly,

        Allowed,
    }

    private sealed class LoopState
    {
        public List<FlowState> BreakStates { get; } = new();
    }

    // Stands for the fields of the object under construction in a class constructor's flow state.
    private const int ConstructedFieldsId = -1;

    private readonly TypeResolver types = symbols.Types;
    private readonly List<Dictionary<string, VariableSymbol>> scopes = new();
    private readonly Stack<LoopState> loops = new();
    private readonly List<VariableSymbol> parameters = new();
    private AvaType returnType = AvaType.Unit;
    private VariableSymbol? thisSymbol;
    private ThisAccess thisAccess;
    private bool isConstructor;
    private int nextVariableId;

    /// <summary>The constructor that the bound constructor calls through ': this(...)'.</summary>
    public ConstructorSymbol? ChainedConstructor { get; private set; }

    public HirFunction BindFunction(FunctionSymbol function)
    {
        returnType = function.ReturnType;
        var flow = new FlowState();
        if (!function.Syntax.IsStatic)
        {
            thisAccess = ThisAccess.Allowed;
            thisSymbol = AddParameter("this", owner.Type, flow);
        }
        scopes.Add(DeclareParameters(function.Syntax.Parameters, function.ParameterTypes, flow));

        var body = BindStatements(function.Syntax.Body, flow);
        if (flow.CanContinue && returnType != AvaType.Unit)
            throw new CompilationException($"Function '{function.Name}' does not return on every path.", function.Syntax.Position);
        return new HirFunction(function.AssemblySymbol, returnType, parameters, body, function.Syntax.Position);
    }

    /// <summary>
    /// A class constructor takes the zeroed object as 'this' and fills it in. A struct constructor
    /// builds 'this' in a local and returns it.
    /// </summary>
    public HirFunction BindConstructor(ConstructorSymbol constructor)
    {
        isConstructor = true;
        var flow = new FlowState();
        var body = new List<HirStatement>();
        var isClass = owner.Type is ClassType;
        if (isClass)
            thisSymbol = AddParameter("this", owner.Type, flow);
        var parameterScope = DeclareParameters(constructor.Parameters, constructor.ParameterTypes, flow);
        if (!isClass)
        {
            thisSymbol = new VariableSymbol(nextVariableId++, "this", owner.Type);
            body.Add(new HirLocalDeclaration(thisSymbol, null, constructor.Position));
        }

        thisAccess = ThisAccess.TooEarly;
        if (constructor.Syntax?.ChainedArguments is { } chainedArguments)
        {
            scopes.Add(parameterScope);
            BindChainedCall(constructor, chainedArguments, flow, body);
        }
        else
        {
            // Primary parameters are visible only to initializers (D43); other parameters only to the body.
            scopes.Add(constructor.Syntax is null ? parameterScope : new Dictionary<string, VariableSymbol>(StringComparer.Ordinal));
            BindInitializers(constructor.Position, flow, body);
            scopes[0] = parameterScope;
        }

        thisAccess = ThisAccess.Allowed;
        if (constructor.Syntax is not null && flow.CanContinue)
            body.AddRange(BindStatements(constructor.Syntax.Body, flow));
        if (flow.CanContinue)
            body.Add(BindConstructorReturn(flow, constructor.Position));
        return new HirFunction(
            constructor.AssemblySymbol, isClass ? AvaType.Unit : owner.Type, parameters, body, constructor.Position);
    }

    private void BindChainedCall(
        ConstructorSymbol constructor,
        IReadOnlyList<ExpressionSyntax> argumentSyntax,
        FlowState flow,
        List<HirStatement> body)
    {
        var position = constructor.Position;
        var arguments = argumentSyntax.Select(argument => BindValue(argument, flow)).ToArray();
        var target = ResolveConstructor(owner, arguments, argumentSyntax, position);
        ChainedConstructor = target;
        arguments = ConvertArguments(arguments, target.ParameterTypes, argumentSyntax);
        if (arguments.Any(Diverges))
            flow.CanContinue = false;

        var self = new HirVariable(thisSymbol!);
        if (owner.Type is ClassType classType)
        {
            body.Add(new HirExpressionStatement(
                new HirCall(
                    target.AssemblySymbol,
                    arguments.Prepend(self).ToArray(),
                    target.ParameterTypes.Prepend(owner.Type).ToArray(),
                    AvaType.Unit),
                position));
            foreach (var field in classType.Fields)
                flow.Assign(ConstructedFieldsId, field.FirstLeaf, field.Type);
        }
        else
        {
            var call = new HirCall(target.AssemblySymbol, arguments, target.ParameterTypes, owner.Type);
            body.Add(new HirAssignment([new HirAssignmentTarget(self, 0)], call, position));
            flow.Assign(thisSymbol!.Id, 0, owner.Type);
        }
    }

    /// <summary>
    /// Fields start at zero if zero is valid for them, then initializers run in declaration order.
    /// Fields that cannot be zero stay unassigned until an initializer or the body assigns them.
    /// </summary>
    private void BindInitializers(int position, FlowState flow, List<HirStatement> body)
    {
        foreach (var field in ((IFieldContainer)owner.Type).Fields.Where(field => field.Type.HasZeroValue))
        {
            var place = ThisField(field);
            if (owner.Type is StructType)
                body.Add(new HirAssignment([new HirAssignmentTarget(place, 0)], new HirZeroValue(field.Type), position));
            MarkAssigned(place, flow);
        }

        foreach (var (syntax, field) in owner.Syntax.Fields.Zip(((IFieldContainer)owner.Type).Fields))
        {
            if (syntax.Initializer is null || !flow.CanContinue)
                continue;
            var value = BindExpression(syntax.Initializer, flow);
            BindPatternAssignment(new PlaceTarget(ThisField(field)), value, syntax.Initializer.Position, flow, body);
        }
    }

    private HirReturn BindConstructorReturn(FlowState flow, int position)
    {
        var unassigned = FindUnassignedField(flow);
        if (unassigned is not null)
            throw new CompilationException($"Field '{unassigned.Name}' must be assigned before the constructor returns.", position);
        return new HirReturn(owner.Type is ClassType ? null : new HirVariable(thisSymbol!), position);
    }

    private Field? FindUnassignedField(FlowState flow)
    {
        var id = owner.Type is ClassType ? ConstructedFieldsId : thisSymbol!.Id;
        return ((IFieldContainer)owner.Type).Fields.FirstOrDefault(field => !flow.IsAssigned(id, field.FirstLeaf, field.Type));
    }

    private HirExpression ThisField(Field field)
    {
        var self = new HirVariable(thisSymbol!);
        return owner.Type is ClassType ? new HirObjectField(self, field) : new HirFieldAccess(self, field);
    }

    private VariableSymbol AddParameter(string name, AvaType type, FlowState flow)
    {
        var symbol = new VariableSymbol(nextVariableId++, name, type);
        parameters.Add(symbol);
        flow.Assign(symbol.Id, 0, type);
        return symbol;
    }

    private Dictionary<string, VariableSymbol> DeclareParameters(
        IReadOnlyList<ParameterSyntax> syntax,
        IReadOnlyList<AvaType> parameterTypes,
        FlowState flow)
    {
        var scope = new Dictionary<string, VariableSymbol>(StringComparer.Ordinal);
        foreach (var (parameter, type) in syntax.Zip(parameterTypes))
            scope.Add(parameter.Name, AddParameter(parameter.Name, type, flow));
        return scope;
    }

    private IReadOnlyList<HirStatement> BindStatements(
        IReadOnlyList<StatementSyntax> statements,
        FlowState flow)
    {
        var result = new List<HirStatement>();
        foreach (var statement in statements)
        {
            if (!flow.CanContinue)
                break;
            BindStatement(statement, flow, result);
        }
        return result;
    }

    private void BindStatement(StatementSyntax statement, FlowState flow, List<HirStatement> output)
    {
        switch (statement)
        {
            case LocalDeclarationStatement declaration:
            {
                var isInferred = declaration.DeclaredType is VarTypeSyntax;
                if (isInferred && declaration.Initializer is null)
                    throw new CompilationException("A 'var' declaration requires an initializer.", declaration.Position);

                var initializer = declaration.Initializer is null
                    ? null
                    : BindExpression(declaration.Initializer, flow);
                if (isInferred && initializer!.Type == AvaType.Unit)
                    throw new CompilationException("Cannot infer a local type from a void call.", declaration.Position);

                // 'var' keeps the declared nullability, so the local can later hold null; that it
                // does not now is recorded in the flow state instead.
                var type = !isInferred ? types.Resolve(declaration.DeclaredType)
                    : initializer is HirNonNull narrowed ? narrowed.Operand.Type
                    : initializer!.Type;
                var symbol = DeclareVariable(declaration.Name, type, declaration.Position);
                if (initializer is not null)
                {
                    var valueType = initializer.Type;
                    initializer = ConvertTo(initializer, type, declaration.Initializer!.Position);
                    MarkAssigned(new HirVariable(symbol), flow);
                    RecordNullState(new HirVariable(symbol), valueType, flow);
                    if (Diverges(initializer))
                        flow.CanContinue = false;
                }
                output.Add(new HirLocalDeclaration(symbol, initializer, declaration.Position));
                break;
            }
            case DestructuringDeclarationStatement destructuring:
            {
                var value = BindExpression(destructuring.Value, flow);
                var pattern = DeclarePattern(destructuring.Pattern, value.Type, output);
                BindPatternAssignment(pattern, value, destructuring.Position, flow, output);
                break;
            }
            case AssignmentStatement assignment:
            {
                var pattern = BindTarget(assignment.Target, flow);
                var value = BindExpression(assignment.Value, flow);
                BindPatternAssignment(pattern, value, assignment.Position, flow, output);
                break;
            }
            case ExpressionStatement expressionStatement:
            {
                var expression = BindExpression(expressionStatement.Expression, flow);
                if (Diverges(expression))
                    flow.CanContinue = false;
                output.Add(new HirExpressionStatement(expression, expressionStatement.Position));
                break;
            }
            case ReturnStatement returnStatement:
            {
                if (isConstructor)
                {
                    if (returnStatement.Value is not null)
                        throw new CompilationException("A constructor cannot return a value.", returnStatement.Position);
                    output.Add(BindConstructorReturn(flow, returnStatement.Position));
                    flow.CanContinue = false;
                    break;
                }
                HirExpression? value = null;
                if (returnStatement.Value is not null)
                {
                    value = BindExpression(returnStatement.Value, flow);
                    if (returnType != AvaType.Unit)
                        value = ConvertTo(value, returnType, returnStatement.Position);
                    else if (value.Type != AvaType.Never)
                        throw new CompilationException("A void function cannot return a value.", returnStatement.Position);
                }
                else if (returnType != AvaType.Unit)
                {
                    throw new CompilationException("A non-void function must return a value.", returnStatement.Position);
                }
                flow.CanContinue = false;
                output.Add(new HirReturn(value, returnStatement.Position));
                break;
            }
            case IfStatement ifStatement:
            {
                var condition = BindExpression(ifStatement.Condition, flow);
                RequireType(condition.Type, AvaType.Bool, ifStatement.Condition.Position);
                if (Diverges(condition))
                    flow.CanContinue = false;

                var (whenTrue, whenFalse) = NullFacts(condition, flow);
                var thenFlow = flow.Clone();
                thenFlow.AddNonNull(whenTrue);
                var thenBody = BindScopedStatements(ifStatement.ThenBody, thenFlow);
                var elseFlow = flow.Clone();
                elseFlow.AddNonNull(whenFalse);
                var elseBody = ifStatement.ElseBody is null
                    ? Array.Empty<HirStatement>()
                    : BindScopedStatements(ifStatement.ElseBody, elseFlow);

                flow.ReplaceWithMerged([thenFlow, elseFlow]);
                output.Add(new HirIf(condition, thenBody, elseBody, ifStatement.Position));
                break;
            }
            case WhileStatement whileStatement:
            {
                // The condition and body also run after earlier iterations, which may have
                // reassigned locals, so nothing known about those survives into the loop.
                foreach (var name in AssignedNames(whileStatement.Body))
                {
                    if (Resolve(name) is { } reassigned)
                        flow.ForgetNullState(reassigned.Id);
                }

                var condition = BindExpression(whileStatement.Condition, flow);
                RequireType(condition.Type, AvaType.Bool, whileStatement.Condition.Position);
                if (Diverges(condition))
                    flow.CanContinue = false;

                var (whenTrue, whenFalse) = NullFacts(condition, flow);
                var bodyFlow = flow.Clone();
                bodyFlow.AddNonNull(whenTrue);
                var exitFlow = flow.Clone();
                exitFlow.AddNonNull(whenFalse);
                if (IsTrue(condition))
                    exitFlow.CanContinue = false;

                var loop = new LoopState();
                loops.Push(loop);
                var body = BindScopedStatements(whileStatement.Body, bodyFlow);
                loops.Pop();

                flow.ReplaceWithMerged(loop.BreakStates.Prepend(exitFlow));
                output.Add(new HirWhile(condition, body, whileStatement.Position));
                break;
            }
            case BreakStatement breakStatement:
                if (loops.Count == 0)
                    throw new CompilationException("'break' must be inside a loop.", breakStatement.Position);
                loops.Peek().BreakStates.Add(flow.Clone());
                flow.CanContinue = false;
                output.Add(new HirBreak(breakStatement.Position));
                break;
            case ContinueStatement continueStatement:
                if (loops.Count == 0)
                    throw new CompilationException("'continue' must be inside a loop.", continueStatement.Position);
                flow.CanContinue = false;
                output.Add(new HirContinue(continueStatement.Position));
                break;
            default:
                throw new InvalidOperationException($"Unknown statement {statement.GetType().Name}.");
        }
    }

    private IReadOnlyList<HirStatement> BindScopedStatements(
        IReadOnlyList<StatementSyntax> statements,
        FlowState flow)
    {
        scopes.Add(new Dictionary<string, VariableSymbol>(StringComparer.Ordinal));
        try
        {
            return BindStatements(statements, flow);
        }
        finally
        {
            scopes.RemoveAt(scopes.Count - 1);
        }
    }

    /// <summary>The names assigned anywhere in a loop body, including by nested statements.</summary>
    private static IEnumerable<string> AssignedNames(IEnumerable<StatementSyntax> statements) =>
        statements.SelectMany(statement => statement switch
        {
            AssignmentStatement assignment => TargetNames(assignment.Target),
            IfStatement branch => AssignedNames(branch.ThenBody.Concat(branch.ElseBody ?? [])),
            WhileStatement loop => AssignedNames(loop.Body),
            _ => [],
        });

    private static IEnumerable<string> TargetNames(ExpressionSyntax target) => target switch
    {
        NameExpression name => [name.Name],
        TupleExpression tuple => tuple.Elements.SelectMany(TargetNames),
        _ => [],
    };

    /// <summary>The paths that a condition proves are not null when it is true and when it is false.</summary>
    private (IReadOnlyCollection<StablePath> WhenTrue, IReadOnlyCollection<StablePath> WhenFalse) NullFacts(
        HirExpression condition,
        FlowState flow)
    {
        switch (condition)
        {
            case HirNullCheck check when FindStablePath(check.Operand) is { } path:
                return check.IsNull ? ([], [path]) : ([path], []);
            case HirUnary { Operator: HirUnaryOperator.Not } not:
            {
                var (whenTrue, whenFalse) = NullFacts(not.Operand, flow);
                return (whenFalse, whenTrue);
            }
            case HirBinary { Operator: HirBinaryOperator.And } and:
            {
                var left = NullFacts(and.Left, flow);
                var right = NullFacts(and.Right, flow);
                return (left.WhenTrue.Union(right.WhenTrue).ToArray(), left.WhenFalse.Intersect(right.WhenFalse).ToArray());
            }
            case HirBinary { Operator: HirBinaryOperator.Or } or:
            {
                var left = NullFacts(or.Left, flow);
                var right = NullFacts(or.Right, flow);
                return (left.WhenTrue.Intersect(right.WhenTrue).ToArray(), left.WhenFalse.Union(right.WhenFalse).ToArray());
            }
            default:
                return ([], []);
        }
    }

    /// <summary>
    /// The path whose null state can be tracked, or null (D74). Only locals and readonly fields
    /// qualify, and a constructor can still change its type's readonly fields, even through an alias.
    /// </summary>
    private StablePath? FindStablePath(HirExpression expression)
    {
        switch (expression)
        {
            case HirNonNull nonNull:
                return FindStablePath(nonNull.Operand);
            case HirVariable variable:
                return new StablePath(variable.Variable.Id, string.Empty);
            case HirFieldAccess { Field.Declaration.IsReadonly: true } access:
                return Extend(access.Target, access.Field);
            case HirObjectField { Field.Declaration.IsReadonly: true } access:
                return Extend(access.Target, access.Field);
            default:
                return null;
        }

        StablePath? Extend(HirExpression target, Field field)
        {
            if (isConstructor && target.Type == owner.Type)
                return null;
            return FindStablePath(target) is { } path ? path with { Fields = $"{path.Fields}.{field.Name}" } : null;
        }
    }

    /// <summary>Updates what is known about a local after assigning a value of the given type to it.</summary>
    private static void RecordNullState(HirExpression place, AvaType valueType, FlowState flow)
    {
        if (place is not HirVariable variable)
            return;
        flow.ForgetNullState(variable.Variable.Id);
        if (place.Type is NullableType && valueType is ClassType or ArrayType)
            flow.AddNonNull([new StablePath(variable.Variable.Id, string.Empty)]);
    }

    private static bool Diverges(HirExpression expression) => expression switch
    {
        HirPanic => true,
        HirConversion conversion => Diverges(conversion.Operand),
        HirUnary unary => Diverges(unary.Operand),
        HirBinary { Operator: HirBinaryOperator.And } binary =>
            Diverges(binary.Left) || (IsTrue(binary.Left) && Diverges(binary.Right)),
        HirBinary { Operator: HirBinaryOperator.Or } binary =>
            Diverges(binary.Left) || (IsFalse(binary.Left) && Diverges(binary.Right)),
        HirBinary binary => Diverges(binary.Left) || Diverges(binary.Right),
        HirCall call => call.Arguments.Any(Diverges),
        HirTuple tuple => tuple.Elements.Any(Diverges),
        HirFieldAccess field => Diverges(field.Target),
        HirElementAccess element => Diverges(element.Target) || Diverges(element.Index),
        HirSlice slice => Diverges(slice.Target) ||
            (slice.Start is not null && Diverges(slice.Start)) ||
            (slice.End is not null && Diverges(slice.End)),
        HirLength length => Diverges(length.Target),
        HirNewArray array => Diverges(array.Length) || (array.Fill is not null && Diverges(array.Fill)),
        HirArrayLiteral literal => literal.Elements.Any(Diverges),
        HirHashCode hash => Diverges(hash.Operand),
        HirNonNull nonNull => Diverges(nonNull.Operand),
        HirNullCheck check => Diverges(check.Operand),
        HirNewObject creation => creation.Arguments.Any(Diverges),
        HirObjectField field => Diverges(field.Target),
        _ => false,
    };

    private static bool IsTrue(HirExpression expression) =>
        expression is HirLiteral { Scalar: ScalarType.Bool, Value: 1 };

    private static bool IsFalse(HirExpression expression) =>
        expression is HirLiteral { Scalar: ScalarType.Bool, Value: 0 };

    private HirExpression BindExpression(ExpressionSyntax expression, FlowState flow)
    {
        switch (expression)
        {
            case PanicExpression:
                return new HirPanic();
            case LiteralExpression literal:
                return new HirLiteral(literal.Value, literal.Type);
            case NullExpression:
                return new HirNull();
            case NameExpression or MemberExpression or ThisExpression:
            {
                var value = BindUnchecked(expression, flow);
                RequireAssigned(value, expression, flow);
                return value;
            }
            case TupleExpression tuple:
            {
                var elements = tuple.Elements.Select(element => BindValue(element, flow)).ToArray();
                return new HirTuple(elements, new TupleType(elements.Select(element => element.Type).ToArray()));
            }
            case IndexExpression index:
            {
                var target = BindExpression(index.Target, flow);
                if (target.Type == AvaType.Never)
                    return target;
                RequireNonNull(target, index.Target);
                var elementType = ElementType(target.Type) ?? throw new CompilationException(
                    $"Type '{target.Type}' cannot be indexed.", index.Position);
                return new HirElementAccess(target, BindIndex(index.Index, flow), elementType);
            }
            case SliceExpression slice:
            {
                var target = BindExpression(slice.Target, flow);
                if (target.Type == AvaType.Never)
                    return target;
                RequireNonNull(target, slice.Target);
                var elementType = ElementType(target.Type) ?? throw new CompilationException(
                    $"Type '{target.Type}' cannot be sliced.", slice.Position);
                var start = slice.Start is null ? null : BindIndex(slice.Start, flow);
                var end = slice.End is null ? null : BindIndex(slice.End, flow);
                return new HirSlice(target, start, end, new SliceType(elementType));
            }
            case NewObjectExpression creation:
                return BindNewObject(creation, flow);
            case NewArrayExpression creation:
            {
                var elementType = types.Resolve(creation.Element);
                var length = BindIndex(creation.Length, flow);
                HirExpression? fill = null;
                if (creation.Fill is null)
                    RequireZeroValue(elementType, creation.Position);
                else
                    fill = ConvertTo(BindExpression(creation.Fill, flow), elementType, creation.Fill.Position);
                return new HirNewArray(new ArrayType(elementType), length, fill);
            }
            case ArrayLiteralExpression literal:
            {
                var elementType = types.Resolve(literal.Element);
                var elements = literal.Elements
                    .Select(element => ConvertTo(BindExpression(element, flow), elementType, element.Position))
                    .ToArray();
                return new HirArrayLiteral(new ArrayType(elementType), elements);
            }
            case MethodCallExpression call:
                return BindMethodCall(call, flow);
            case UnaryExpression unary:
            {
                var operand = BindExpression(unary.Operand, flow);
                if (unary.Operator == UnaryOperator.Negate)
                {
                    RequireNumeric(operand.Type, unary.Position);
                    if (operand.Type == AvaType.ULong)
                        throw new CompilationException("Unary negation is not defined for 'ulong'.", unary.Position);
                    var resultType = operand.Type.Primitive switch
                    {
                        null or ScalarType.Long => operand.Type,
                        ScalarType.UInt => AvaType.Long,
                        _ => AvaType.Int,
                    };
                    operand = ConvertTo(operand, resultType, unary.Position);
                }
                else
                {
                    RequireType(operand.Type, AvaType.Bool, unary.Position);
                }
                return new HirUnary(
                    unary.Operator == UnaryOperator.Negate ? HirUnaryOperator.Negate : HirUnaryOperator.Not,
                    operand);
            }
            case CastExpression cast:
            {
                var operand = BindExpression(cast.Operand, flow);
                RequireNumeric(operand.Type, cast.Position);
                return operand.Type == cast.TargetType || operand.Type == AvaType.Never
                    ? operand
                    : new HirConversion(operand, cast.TargetType);
            }
            case BinaryExpression { Operator: BinaryOperator.Equal or BinaryOperator.NotEqual } equality
                when equality.Left is NullExpression || equality.Right is NullExpression:
            {
                var operandSyntax = equality.Left is NullExpression ? equality.Right : equality.Left;
                var operand = BindExpression(operandSyntax, flow);
                if (operand.Type == AvaType.Never)
                    return operand;
                if (operand is HirNonNull narrowed)
                    operand = narrowed.Operand;
                if (operand.Type is not (NullableType or NullType))
                    throw new CompilationException($"A value of type '{operand.Type}' is never null.", equality.Position);
                return new HirNullCheck(operand, equality.Operator == BinaryOperator.Equal);
            }
            case BinaryExpression binary:
            {
                var left = BindExpression(binary.Left, flow);

                // The right side of && and || runs only after the left side was true or false.
                var rightFlow = flow;
                if (binary.Operator is BinaryOperator.And or BinaryOperator.Or)
                {
                    var (whenTrue, whenFalse) = NullFacts(left, flow);
                    rightFlow = flow.Clone();
                    rightFlow.AddNonNull(binary.Operator == BinaryOperator.And ? whenTrue : whenFalse);
                }
                return BindBinary(binary, left, BindExpression(binary.Right, rightFlow));
            }
            case CallExpression call:
            {
                if (!owner.Functions.TryGetValue(call.Name, out var target))
                    throw new CompilationException($"Unknown function '{call.Name}'.", call.Position);
                var self = target.Syntax.IsStatic ? null : BindThis(call.Position, flow, $"Function '{call.Name}'");
                return BindCall(target, self, call.Arguments, call.Position, flow);
            }
            default:
                throw new InvalidOperationException($"Unknown expression {expression.GetType().Name}.");
        }
    }

    private HirExpression BindMethodCall(MethodCallExpression call, FlowState flow)
    {
        // A type name before the dot selects a static function, unless a variable or field hides it.
        if (call.Target is NameExpression name && Resolve(name.Name) is null &&
            FindField(owner.Type, name.Name) is null && types.Find(name.Name) is { } type)
        {
            if (!symbols.Find(type)!.Functions.TryGetValue(call.Name, out var function))
                throw new CompilationException($"Type '{type}' has no function '{call.Name}'.", call.Position);
            if (!function.Syntax.IsStatic)
                throw new CompilationException($"Function '{call.Name}' needs an instance of '{type}'.", call.Position);
            return BindCall(function, null, call.Arguments, call.Position, flow);
        }

        var target = BindExpression(call.Target, flow);
        if (target.Type == AvaType.Never)
            return target;
        if (call.Name == "GetHashCode")
        {
            if (call.Arguments.Count != 0)
                throw new CompilationException("GetHashCode() does not take arguments.", call.Position);
            if (!target.Type.IsEquatable)
                throw new CompilationException($"Type '{target.Type}' cannot be hashed because it has no equality.", call.Position);
            return new HirHashCode(target);
        }

        RequireNonNull(target, call.Target);
        if (symbols.Find(target.Type)?.Functions.TryGetValue(call.Name, out var method) != true)
            throw new CompilationException($"Type '{target.Type}' has no method '{call.Name}'.", call.Position);
        if (method!.Syntax.IsStatic)
        {
            throw new CompilationException(
                $"Function '{call.Name}' is static; call it as '{target.Type}.{call.Name}'.", call.Position);
        }
        return BindCall(method, target, call.Arguments, call.Position, flow);
    }

    private HirExpression BindCall(
        FunctionSymbol function,
        HirExpression? self,
        IReadOnlyList<ExpressionSyntax> argumentSyntax,
        int position,
        FlowState flow)
    {
        if (function.Syntax.IsPrivate && function.Owner != owner.Type)
            throw new CompilationException($"Function '{function.Name}' of '{function.Owner}' is private.", position);
        if (argumentSyntax.Count != function.ParameterTypes.Count)
        {
            throw new CompilationException(
                $"Function '{function.Name}' expects {function.ParameterTypes.Count} arguments, not {argumentSyntax.Count}.",
                position);
        }
        IEnumerable<HirExpression> arguments = ConvertArguments(
            argumentSyntax.Select(argument => BindExpression(argument, flow)).ToArray(),
            function.ParameterTypes,
            argumentSyntax);
        IEnumerable<AvaType> parameterTypes = function.ParameterTypes;
        if (self is not null)
        {
            arguments = arguments.Prepend(self);
            parameterTypes = parameterTypes.Prepend(function.Owner);
        }
        return new HirCall(function.AssemblySymbol, arguments.ToArray(), parameterTypes.ToArray(), function.ReturnType);
    }

    private static HirExpression[] ConvertArguments(
        IReadOnlyList<HirExpression> arguments,
        IReadOnlyList<AvaType> parameterTypes,
        IReadOnlyList<ExpressionSyntax> syntax) => arguments
        .Select((argument, index) => ConvertTo(argument, parameterTypes[index], syntax[index].Position))
        .ToArray();

    private HirExpression BindNewObject(NewObjectExpression creation, FlowState flow)
    {
        var type = types.Resolve(creation.Type);
        var members = symbols.Find(type);
        var hasParameterless = members?.Constructors.Any(constructor => constructor.ParameterTypes.Count == 0) == true;
        if (type is not ClassType && creation.Arguments.Count == 0 && !hasParameterless)
        {
            RequireZeroValue(type, creation.Position);
            return new HirZeroValue(type);
        }
        if (members is null)
            throw new CompilationException($"Type '{type}' has no constructors.", creation.Position);

        var arguments = creation.Arguments.Select(argument => BindValue(argument, flow)).ToArray();
        var target = ResolveConstructor(members, arguments, creation.Arguments, creation.Position);
        arguments = ConvertArguments(arguments, target.ParameterTypes, creation.Arguments);
        return type is ClassType classType
            ? new HirNewObject(classType, target.AssemblySymbol, arguments, target.ParameterTypes)
            : new HirCall(target.AssemblySymbol, arguments, target.ParameterTypes, type);
    }

    /// <summary>
    /// Picks the applicable constructor that is at least as good as every other for each argument
    /// and better for some. An exact type match is best, then the narrower parameter type.
    /// </summary>
    private ConstructorSymbol ResolveConstructor(
        TypeMembers members,
        IReadOnlyList<HirExpression> arguments,
        IReadOnlyList<ExpressionSyntax> syntax,
        int position)
    {
        var accessible = members.Constructors
            .Where(constructor => !constructor.IsPrivate || members.Type == owner.Type)
            .ToArray();
        if (accessible.Length == 0)
            throw new CompilationException($"Every constructor of '{members.Type}' is private.", position);
        if (accessible.Length == 1 && accessible[0].ParameterTypes.Count == arguments.Count)
        {
            // With one candidate, converting reports exactly which argument is wrong.
            ConvertArguments(arguments, accessible[0].ParameterTypes, syntax);
            return accessible[0];
        }

        var applicable = accessible
            .Where(constructor => constructor.ParameterTypes.Count == arguments.Count &&
                arguments.Zip(constructor.ParameterTypes).All(pair => CanConvert(pair.First, pair.Second)))
            .ToArray();
        if (applicable.Length == 0)
        {
            var argumentTypes = string.Join(", ", arguments.Select(argument => argument.Type));
            throw new CompilationException($"No constructor of '{members.Type}' accepts ({argumentTypes}).", position);
        }
        return applicable.FirstOrDefault(candidate => applicable.All(other => other == candidate || IsBetter(candidate, other)))
            ?? throw new CompilationException($"The call matches several constructors of '{members.Type}'.", position);

        bool IsBetter(ConstructorSymbol candidate, ConstructorSymbol other)
        {
            var comparisons = arguments
                .Select((argument, index) => Compare(argument.Type, candidate.ParameterTypes[index], other.ParameterTypes[index]))
                .ToArray();
            return comparisons.All(comparison => comparison >= 0) && comparisons.Any(comparison => comparison > 0);
        }

        static int Compare(AvaType argument, AvaType first, AvaType second)
        {
            if (first == second)
                return 0;
            if (argument == first || argument == second)
                return argument == first ? 1 : -1;
            var firstIsNarrower = CanConvert(first, second);
            var secondIsNarrower = CanConvert(second, first);
            return firstIsNarrower == secondIsNarrower ? 0 : firstIsNarrower ? 1 : -1;
        }
    }

    /// <summary>Binds an implicit or explicit 'this' that is about to be used as a whole object.</summary>
    private HirExpression BindThis(int position, FlowState flow, string user)
    {
        RequireThisAccess(position, user);
        var self = new HirVariable(thisSymbol!);
        RequireAssigned(self, new ThisExpression(position), flow);
        return self;
    }

    private void RequireThisAccess(int position, string user)
    {
        if (thisAccess == ThisAccess.None)
            throw new CompilationException($"{user} needs an instance, which a static function does not have.", position);
        if (thisAccess == ThisAccess.TooEarly)
        {
            throw new CompilationException(
                $"{user} cannot be used in a field initializer or a constructor's 'this(...)' arguments.", position);
        }
    }

    private static Field? FindField(AvaType type, string name) =>
        (type as IFieldContainer)?.Fields.FirstOrDefault(field => field.Name == name);

    private static void RequireNonNull(HirExpression value, ExpressionSyntax syntax)
    {
        if (value.Type is NullableType)
        {
            throw new CompilationException(
                $"{Describe(value, syntax)} of type '{value.Type}' might be null. Check it against null first.", syntax.Position);
        }
    }

    private static HirBinary BindBinary(BinaryExpression syntax, HirExpression left, HirExpression right)
    {
        var operation = syntax.Operator;
        if (operation is BinaryOperator.And or BinaryOperator.Or)
        {
            RequireType(left.Type, AvaType.Bool, syntax.Position);
            RequireType(right.Type, AvaType.Bool, syntax.Position);
            return new HirBinary(ConvertOperator(operation), left, right, AvaType.Bool);
        }

        if (operation is BinaryOperator.Equal or BinaryOperator.NotEqual &&
            !(IsNumericOrNever(left.Type) && IsNumericOrNever(right.Type)))
        {
            // Tuples of different widths compare after an implicit conversion, as numbers do.
            if (CanConvert(left, right.Type))
                left = ConvertTo(left, right.Type, syntax.Position);
            else
                right = ConvertTo(right, left.Type, syntax.Position);
            var type = left.Type == AvaType.Never ? right.Type : left.Type;
            if (!type.IsEquatable)
                throw new CompilationException($"Operator '==' is not defined for '{type}'.", syntax.Position);
            return new HirBinary(ConvertOperator(operation), left, right, AvaType.Bool);
        }

        var numericType = PromoteNumeric(ref left, ref right, syntax.Position);
        var resultType = operation is BinaryOperator.Equal or BinaryOperator.NotEqual
            or BinaryOperator.Less or BinaryOperator.LessEqual
            or BinaryOperator.Greater or BinaryOperator.GreaterEqual
            ? AvaType.Bool
            : numericType;
        return new HirBinary(ConvertOperator(operation), left, right, resultType);
    }

    private static AvaType PromoteNumeric(
        ref HirExpression left,
        ref HirExpression right,
        int position)
    {
        RequireNumeric(left.Type, position);
        RequireNumeric(right.Type, position);
        var resultType = PromotedType(left.Type.Primitive, right.Type.Primitive);
        left = ConvertTo(left, resultType, position);
        right = ConvertTo(right, resultType, position);
        return resultType;
    }

    /// <summary>C#-style binary promotion (D90). Null stands for a diverging operand.</summary>
    private static AvaType PromotedType(ScalarType? left, ScalarType? right)
    {
        left ??= right;
        right ??= left;
        if (left == ScalarType.ULong || right == ScalarType.ULong)
            return AvaType.ULong;
        if (left == ScalarType.Long || right == ScalarType.Long)
            return AvaType.Long;
        if (left != ScalarType.UInt && right != ScalarType.UInt)
            return AvaType.Int;
        return left!.Value.IsUnsigned() && right!.Value.IsUnsigned() ? AvaType.UInt : AvaType.Long;
    }

    private static HirExpression ConvertTo(HirExpression expression, AvaType targetType, int position)
    {
        if (expression.Type == targetType || expression.Type == AvaType.Never)
            return expression;
        if (!CanConvert(expression, targetType))
            throw new CompilationException($"Expected '{targetType}', found '{expression.Type}'.", position);
        if (expression is HirTuple tuple && targetType is TupleType target)
        {
            return new HirTuple(
                tuple.Elements.Zip(target.Elements, (element, type) => ConvertTo(element, type, position)).ToArray(),
                target);
        }
        return new HirConversion(expression, targetType);
    }

    /// <summary>Whether an implicit conversion exists. Literals convert to any type that can hold them.</summary>
    private static bool CanConvert(HirExpression expression, AvaType targetType)
    {
        if (expression.Type == AvaType.Never)
            return true;
        if (expression is HirTuple tuple && targetType is TupleType target)
        {
            return tuple.Elements.Count == target.Elements.Count &&
                tuple.Elements.Zip(target.Elements).All(pair => CanConvert(pair.First, pair.Second));
        }
        return CanConvert(expression.Type, targetType) ||
            (expression is HirLiteral { Scalar: ScalarType.Int } literal && targetType.IsNumeric &&
                literal.Value <= targetType.Primitive!.Value.IntegerRange().Maximum);
    }

    private static bool CanConvert(AvaType source, AvaType target)
    {
        if (source == target)
            return true;
        if (source is TupleType sourceTuple && target is TupleType targetTuple)
        {
            return sourceTuple.Elements.Count == targetTuple.Elements.Count &&
                sourceTuple.Elements.Zip(targetTuple.Elements).All(pair => CanConvert(pair.First, pair.Second));
        }
        if (target is NullableType nullable)
            return source == AvaType.Null || source == nullable.Element;
        if (!source.IsNumeric || !target.IsNumeric)
            return false;
        var (sourceMinimum, sourceMaximum) = source.Primitive!.Value.IntegerRange();
        var (targetMinimum, targetMaximum) = target.Primitive!.Value.IntegerRange();
        return targetMinimum <= sourceMinimum && targetMaximum >= sourceMaximum;
    }

    private static bool IsNumericOrNever(AvaType type) => type.IsNumeric || type == AvaType.Never;

    private static void RequireNumeric(AvaType type, int position)
    {
        if (!IsNumericOrNever(type))
            throw new CompilationException($"Expected a numeric type, found '{type}'.", position);
    }

    private static void RequireType(AvaType actual, AvaType expected, int position)
    {
        if (actual != expected && actual != AvaType.Never)
            throw new CompilationException($"Expected '{expected}', found '{actual}'.", position);
    }

    private static void RequireZeroValue(AvaType type, int position)
    {
        if (!type.HasZeroValue)
        {
            throw new CompilationException(
                $"Type '{type}' has no zero value because it contains a non-nullable reference. Provide a value instead.",
                position);
        }
    }

    private static AvaType? ElementType(AvaType type) => type switch
    {
        ArrayType array => array.Element,
        SliceType slice => slice.Element,
        _ => null,
    };

    /// <summary>Binds an expression that must produce a value, unlike a void call.</summary>
    private HirExpression BindValue(ExpressionSyntax syntax, FlowState flow)
    {
        var expression = BindExpression(syntax, flow);
        if (expression.Type == AvaType.Unit)
            throw new CompilationException("A void call does not produce a value.", syntax.Position);
        return expression;
    }

    /// <summary>Binds an index, slice bound, or array length as an int or, failing that, a long.</summary>
    private HirExpression BindIndex(ExpressionSyntax syntax, FlowState flow)
    {
        var index = BindExpression(syntax, flow);
        RequireNumeric(index.Type, syntax.Position);
        return ConvertTo(index, CanConvert(index, AvaType.Int) ? AvaType.Int : AvaType.Long, syntax.Position);
    }

    /// <summary>
    /// Binds a variable or a chain of fields without requiring it to be assigned. Everything the
    /// chain is read from, such as an array, is still checked.
    /// </summary>
    private HirExpression BindUnchecked(ExpressionSyntax syntax, FlowState flow)
    {
        switch (syntax)
        {
            case ThisExpression:
                RequireThisAccess(syntax.Position, "'this'");
                return new HirVariable(thisSymbol!);
            case NameExpression name:
            {
                if (Resolve(name.Name) is { } variable)
                    return Narrow(new HirVariable(variable), flow);
                if (FindField(owner.Type, name.Name) is not { } field)
                    throw new CompilationException($"Unknown variable '{name.Name}'.", name.Position);
                RequireThisAccess(name.Position, $"Field '{name.Name}'");
                return Narrow(ThisField(field), flow);
            }
            case MemberExpression member:
            {
                var target = BindUnchecked(member.Target, flow);
                if (target.Type == AvaType.Never)
                    return target;
                var isThis = target is HirVariable self && self.Variable == thisSymbol;
                if (!isThis && target.Type is not AggregateType)
                    RequireAssigned(target, member.Target, flow);
                RequireNonNull(target, member.Target);
                if (member.Name == "Length" && ElementType(target.Type) is not null)
                    return new HirLength(target);

                var field = FindField(target.Type, member.Name)
                    ?? throw new CompilationException($"Type '{target.Type}' has no field '{member.Name}'.", member.Position);
                if (field.Declaration.IsPrivate && target.Type != owner.Type)
                    throw new CompilationException($"Field '{field.Name}' of '{target.Type}' is private.", member.Position);
                return Narrow(
                    target.Type is ClassType ? new HirObjectField(target, field) : new HirFieldAccess(target, field),
                    flow);
            }
            default:
                return BindExpression(syntax, flow);
        }
    }

    /// <summary>Gives a nullable value its non-null type where the flow state proves it.</summary>
    private HirExpression Narrow(HirExpression value, FlowState flow) =>
        value.Type is NullableType nullable && FindStablePath(value) is { } path && flow.IsNonNull(path)
            ? new HirNonNull(value, nullable.Element)
            : value;

    private void RequireAssigned(HirExpression value, ExpressionSyntax syntax, FlowState flow)
    {
        if (value is HirNonNull nonNull)
            value = nonNull.Operand;
        if (isConstructor && value is HirVariable self && self.Variable == thisSymbol)
        {
            if (FindUnassignedField(flow) is { } unassigned)
            {
                throw new CompilationException(
                    $"'this' cannot be used before field '{unassigned.Name}' is assigned.", syntax.Position);
            }
            return;
        }
        if (FindTrackedStorage(value) is not var (id, firstLeaf) || flow.IsAssigned(id, firstLeaf, value.Type))
            return;
        throw new CompilationException($"{Describe(value, syntax)} might not be assigned.", syntax.Position);
    }

    private void MarkAssigned(HirExpression place, FlowState flow)
    {
        if (FindTrackedStorage(place) is var (id, firstLeaf))
            flow.Assign(id, firstLeaf, place.Type);
    }

    private static string Describe(HirExpression value, ExpressionSyntax syntax)
    {
        return syntax switch
        {
            NameExpression when value is HirVariable => $"Variable '{Path(syntax)}'",
            NameExpression or MemberExpression => $"Field '{Path(syntax)}'",
            _ => "Value",
        };

        static string Path(ExpressionSyntax syntax) => syntax switch
        {
            NameExpression name => name.Name,
            ThisExpression => "this",
            MemberExpression member => $"{Path(member.Target)}.{member.Name}",
            _ => "(...)",
        };
    }

    /// <summary>
    /// The storage whose definite assignment is tracked for a place: part of a local, or part of
    /// the object under construction. Null for anything else, which is always assigned.
    /// </summary>
    private (int Id, int FirstLeaf)? FindTrackedStorage(HirExpression place)
    {
        var firstLeaf = 0;
        while (place is HirFieldAccess access)
        {
            firstLeaf += access.Field.FirstLeaf;
            place = access.Target;
        }
        return place switch
        {
            HirVariable variable => (variable.Variable.Id, firstLeaf),
            HirObjectField { Target: HirVariable self } field when isConstructor && self.Variable == thisSymbol =>
                (ConstructedFieldsId, firstLeaf + field.Field.FirstLeaf),
            _ => null,
        };
    }

    /// <summary>What a destructuring stores to. Targets are matched to the value by position.</summary>
    private abstract record Target;

    private sealed record PlaceTarget(HirExpression Place) : Target;

    /// <param name="Type">The declared type, or null to accept anything.</param>
    private sealed record DiscardTarget(AvaType? Type) : Target;

    private sealed record TupleTarget(IReadOnlyList<Target> Elements) : Target;

    /// <summary>Declares the pattern's names, inferring 'var' types from the value.</summary>
    private Target DeclarePattern(PatternSyntax pattern, AvaType valueType, List<HirStatement> output)
    {
        if (pattern is TuplePatternSyntax tuple)
        {
            var elementTypes = MatchTuple(tuple.Elements.Count, valueType, pattern.Position);
            return new TupleTarget(tuple.Elements
                .Select((element, index) => DeclarePattern(element, elementTypes[index], output))
                .ToArray());
        }

        var name = (NamePatternSyntax)pattern;
        var type = name.Type is VarTypeSyntax ? null : types.Resolve(name.Type);
        if (name.Name == "_")
            return new DiscardTarget(type);
        var symbol = DeclareVariable(name.Name, type ?? valueType, name.Position);
        output.Add(new HirLocalDeclaration(symbol, null, name.Position));
        return new PlaceTarget(new HirVariable(symbol));
    }

    private Target BindTarget(ExpressionSyntax syntax, FlowState flow)
    {
        if (syntax is TupleExpression tuple)
        {
            return new TupleTarget(tuple.Elements
                .Select(element => element is NameExpression { Name: "_" }
                    ? new DiscardTarget(null)
                    : BindTarget(element, flow))
                .ToArray());
        }

        var place = BindUnchecked(syntax, flow);
        if (place is HirNonNull narrowed)
            place = narrowed.Operand;
        if (syntax is ThisExpression)
            throw new CompilationException("'this' cannot be assigned.", syntax.Position);
        RequireAssignable(place, syntax.Position);
        return new PlaceTarget(place);
    }

    private void RequireAssignable(HirExpression place, int position)
    {
        while (true)
        {
            var (target, field) = place switch
            {
                HirFieldAccess access => (access.Target, access.Field),
                HirObjectField access => (access.Target, access.Field),
                _ => (null, null),
            };
            var isOwnField = isConstructor && target is HirVariable self && self.Variable == thisSymbol;
            if (field?.Declaration.IsReadonly == true && !isOwnField)
            {
                throw new CompilationException(
                    $"Field '{field.Name}' is readonly and can only be assigned in its constructor.", position);
            }
            if (place is HirVariable or HirElementAccess or HirObjectField)
                return;
            place = target ?? throw new CompilationException(
                "Only variables, fields, and elements can be assigned.", position);
        }
    }

    private void BindPatternAssignment(
        Target pattern,
        HirExpression value,
        int position,
        FlowState flow,
        List<HirStatement> output)
    {
        var originalType = value.Type;
        value = ConvertTo(value, TargetType(pattern, value.Type, position), position);
        var targets = new List<HirAssignmentTarget>();
        Flatten(pattern, value.Type, 0, targets);
        RecordAssignment(pattern, originalType, flow);
        if (Diverges(value) || targets.Any(target => Diverges(target.Place)))
            flow.CanContinue = false;
        output.Add(new HirAssignment(targets, value, position));
    }

    /// <summary>Updates the flow state for each target, given the type of its value before conversion.</summary>
    private void RecordAssignment(Target pattern, AvaType valueType, FlowState flow)
    {
        switch (pattern)
        {
            case PlaceTarget { Place: var place }:
                MarkAssigned(place, flow);
                RecordNullState(place, valueType, flow);
                break;
            case TupleTarget tuple when valueType is TupleType tupleType:
                foreach (var (element, elementType) in tuple.Elements.Zip(tupleType.Elements))
                    RecordAssignment(element, elementType, flow);
                break;
        }
    }

    private static AvaType TargetType(Target pattern, AvaType valueType, int position)
    {
        switch (pattern)
        {
            case PlaceTarget place:
                return place.Place.Type;
            case DiscardTarget discard:
                return discard.Type ?? valueType;
            default:
            {
                var elements = ((TupleTarget)pattern).Elements;
                var elementTypes = MatchTuple(elements.Count, valueType, position);
                return new TupleType(elements
                    .Select((element, index) => TargetType(element, elementTypes[index], position))
                    .ToArray());
            }
        }
    }

    private static void Flatten(Target pattern, AvaType type, int firstLeaf, List<HirAssignmentTarget> targets)
    {
        switch (pattern)
        {
            case PlaceTarget place:
                targets.Add(new HirAssignmentTarget(place.Place, firstLeaf));
                break;
            case TupleTarget tuple when type is TupleType tupleType:
                for (var index = 0; index < tuple.Elements.Count; index++)
                {
                    var field = tupleType.Fields[index];
                    Flatten(tuple.Elements[index], field.Type, firstLeaf + field.FirstLeaf, targets);
                }
                break;
        }
    }

    private static IReadOnlyList<AvaType> MatchTuple(int count, AvaType type, int position)
    {
        if (type == AvaType.Never)
            return Enumerable.Repeat(AvaType.Never, count).ToArray();
        if (type is not TupleType tuple)
            throw new CompilationException($"Cannot destructure '{type}'; expected a tuple.", position);
        if (tuple.Elements.Count != count)
        {
            throw new CompilationException(
                $"Cannot destructure '{type}' into {count} parts.", position);
        }
        return tuple.Elements;
    }

    private VariableSymbol DeclareVariable(string name, AvaType type, int position)
    {
        if (Resolve(name) is not null)
            throw new CompilationException($"Variable '{name}' is already declared in this scope.", position);
        if (ContainsNull(type))
            throw new CompilationException($"Cannot infer a type for '{name}' from 'null'.", position);
        var symbol = new VariableSymbol(nextVariableId++, name, type);
        scopes[^1].Add(name, symbol);
        return symbol;
    }

    private static HirBinaryOperator ConvertOperator(BinaryOperator operation) => operation switch
    {
        BinaryOperator.Add => HirBinaryOperator.Add,
        BinaryOperator.Subtract => HirBinaryOperator.Subtract,
        BinaryOperator.Multiply => HirBinaryOperator.Multiply,
        BinaryOperator.Divide => HirBinaryOperator.Divide,
        BinaryOperator.Remainder => HirBinaryOperator.Remainder,
        BinaryOperator.Equal => HirBinaryOperator.Equal,
        BinaryOperator.NotEqual => HirBinaryOperator.NotEqual,
        BinaryOperator.Less => HirBinaryOperator.Less,
        BinaryOperator.LessEqual => HirBinaryOperator.LessEqual,
        BinaryOperator.Greater => HirBinaryOperator.Greater,
        BinaryOperator.GreaterEqual => HirBinaryOperator.GreaterEqual,
        BinaryOperator.And => HirBinaryOperator.And,
        BinaryOperator.Or => HirBinaryOperator.Or,
        _ => throw new InvalidOperationException("Unknown binary operator."),
    };

    private VariableSymbol? Resolve(string name)
    {
        for (var index = scopes.Count - 1; index >= 0; index--)
        {
            if (scopes[index].TryGetValue(name, out var variable))
                return variable;
        }
        return null;
    }

    private static bool ContainsNull(AvaType type) =>
        type == AvaType.Null || (type is TupleType tuple && tuple.Elements.Any(ContainsNull));
}
