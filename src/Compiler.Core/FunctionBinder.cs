namespace Ava.Compiler;

/// <summary>What a function does with its variables, which are identified by position.</summary>
internal sealed class VariableUses
{
    public HashSet<int> Captured { get; } = new();

    /// <summary>Variables that are assigned other than by their declaration.</summary>
    public HashSet<int> Reassigned { get; } = new();

    /// <summary>Variables that a lambda assigns although they are not its own.</summary>
    public HashSet<int> ReassignedByLambda { get; } = new();

    /// <summary>Adds what another binding has found, and returns whether any of it is new.</summary>
    public bool Add(VariableUses other)
    {
        var count = Captured.Count + Reassigned.Count + ReassignedByLambda.Count;
        Captured.UnionWith(other.Captured);
        Reassigned.UnionWith(other.Reassigned);
        ReassignedByLambda.UnionWith(other.ReassignedByLambda);
        return Captured.Count + Reassigned.Count + ReassignedByLambda.Count != count;
    }
}

/// <summary>Type-checks one function or constructor body and lowers it to HIR.</summary>
/// <param name="known">What binding the same function before has found out about its variables.</param>
internal sealed class FunctionBinder(ProgramSymbols symbols, TypeMembers owner, CallableSymbol callable, VariableUses known)
{
    /// <summary>A lambda whose body is being bound.</summary>
    private sealed class LambdaScope(IReadOnlyList<AvaType> parameterTypes)
    {
        public IReadOnlyList<AvaType> ParameterTypes { get; } = parameterTypes;
        public List<VariableSymbol> Captures { get; } = new();
    }

    // The lambdas around the code being bound, outermost first, and how many there are around each variable.
    private readonly List<LambdaScope> lambdas = new();
    private readonly Dictionary<int, int> variableDepths = new();
    private readonly Dictionary<int, VariableSymbol> variables = new();

    // What lambdas return, by the types of their parameters and of those of the lambdas around them. Each lambda is bound
    // to find this out and then again, so without this, the time would double with every lambda that is in another.
    private readonly Dictionary<LambdaExpression, List<(AvaType[] ParameterTypes, AvaType ReturnType)>> lambdaReturns = new(ReferenceEqualityComparer.Instance);

    // How many statements, expressions, and patterns are around what is being bound.
    private int depth;

    // What the lambda being bound returns, while that is still to be found out.
    private List<HirExpression>? inferredReturns;

    public VariableUses Uses { get; } = new();

    /// <summary>The first error in a statement. Binding goes on after it, to find out more about the variables.</summary>
    public CompilationException? Error { get; private set; }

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
        public List<FlowState> ContinueStates { get; } = new();
    }

    // Stands for the fields of the object under construction in a class constructor's flow state.
    private const int ConstructedFieldsId = -1;

    // Stands for all static fields in paths, which name the field itself.
    private const int StaticFieldsId = -2;

    // Variables of irrefutable patterns that were matched against a value known not to be null.
    private readonly HashSet<int> nonNullPatternVariables = [];

    // Variables that a 'using' declares. They must still refer to the same resource when it is cleaned up.
    private readonly HashSet<int> resourceVariables = [];

    // Where the variables of 'foreach' loops are declared.
    private readonly HashSet<int> elementVariables = [];

    // Hold values that the compiler needs more than once. Their names cannot be written in a program.
    private readonly HashSet<int> temporaries = [];

    private readonly IReadOnlyDictionary<string, TypeParameterType> typeScope =
        TypeResolver.CreateScope(callable.OwnParameters, owner.Scope);
    private List<Dictionary<string, VariableSymbol>> scopes = new();
    private Stack<LoopState> loops = new();
    private readonly List<VariableSymbol> parameters = new();
    private AvaType returnType = AvaType.Unit;
    private VariableSymbol? thisSymbol;
    private ThisAccess thisAccess;
    private bool isConstructor;

    // Whether the code being bound is in an 'unsafe' block.
    private bool isUnsafe = owner.Definition.Syntax.IsUnsafe;
    private int nextVariableId;

    // Whether the code being bound is in an async function or lambda, and in a 'fixed' block.
    private bool isAsync;
    private bool isFixed;

    // The operand of the 'await' being bound.
    private ExpressionSyntax? awaitedOperand;

    // Whether the code being bound is in an unsafe function or block, and in an 'unchecked' expression.
    private bool isUnchecked;

    // Pointers that 'fixed' declared, which are valid only while their arrays are pinned.
    private readonly HashSet<int> fixedPointers = [];

    /// <summary>The constructor that the bound constructor calls through ': this(...)'.</summary>
    public ConstructorSymbol? ChainedConstructor { get; private set; }

    /// <summary>The base class's constructor that the bound constructor calls.</summary>
    public ConstructorSymbol? BaseConstructor { get; private set; }

    /// <summary>A field that is not assigned yet when the base class's constructor runs, if any.</summary>
    public Field? UnassignedAtBaseCall { get; private set; }

    /// <summary>Whether the bound constructor uses 'this' other than to access its fields.</summary>
    public bool UsesWholeThis { get; private set; }

    private bool IsClass => owner.Type is ClassType;

    /// <summary>How many of the type's fields come from its base class. They come first.</summary>
    private int InheritedFieldCount => (owner.Type as ClassType)?.BaseType?.Fields.Count ?? 0;

    private AvaType ResolveType(TypeSyntax syntax)
    {
        var type = symbols.Types.Resolve(syntax, typeScope);
        RequireSafeType(type, syntax.Position);
        return type;
    }

    private void RequireUnsafe(string user, int position)
    {
        if (!isUnsafe)
            throw new CompilationException($"{user} can only be used in unsafe code, which is an 'unsafe' block, function, class, or struct.", position);
    }

    private void RequireSafeType(AvaType type, int position)
    {
        if (!isUnsafe && type.Contains(part => part is PointerType))
            RequireUnsafe("Pointers", position);
    }

    private void RequireSafeCall(CallableSymbol target, int position)
    {
        if (target.IsUnsafe)
        {
            RequireUnsafe(
                target is not FunctionSymbol function ? $"This constructor of '{target.OwnerType}'"
                    : function.Property is null ? $"Function '{function.Name}'"
                    : $"Property '{function.Property}'",
                position);
        }
    }

    /// <summary>The type a name refers to where a value could also be meant, or null.</summary>
    private AvaType? FindType(ExpressionSyntax syntax) => syntax switch
    {
        TypeExpression type => ResolveType(type.Type),
        _ when syntax.FindQualifiedName() is { } name && !IsValue(name.Name) && FindDefinition(name) is not null =>
            ResolveType(new NamedTypeSyntax(name.Name, [], name.Position)),
        _ => null,
    };

    /// <summary>Whether a name, or its part before the first dot, stands for a variable, field, or property.</summary>
    private bool IsValue(string name) => name.Split('.')[0] is var first && (Resolve(first) is not null || HasField(first));

    /// <summary>The declared type that a name stands for, or null. A type before a dot hides namespaces of the same name.</summary>
    private TypeDefinition? FindDefinition(NameExpression name) =>
        name.Name.IndexOf('.') is var dot and > 0 && symbols.Types.Names.Find(name.Name[..dot], name.Position) is not null
            ? null
            : symbols.Types.Names.Find(name.Name, name.Position);

    private EnumType? FindEnum(ExpressionSyntax syntax) =>
        FindValueType(syntax) is { Syntax.Kind: DeclarationKind.Enum } definition ? (EnumType)definition.Instantiate([]) : null;

    /// <summary>
    /// The enum or union that an expression before a dot stands for, or null. Their values have no members,
    /// so a variable, field, or property hides such a type of the same name only if it has another type.
    /// </summary>
    private TypeDefinition? FindValueType(ExpressionSyntax syntax)
    {
        if (syntax.FindQualifiedName() is not { Name: var name } qualified || typeScope.ContainsKey(name) ||
            FindDefinition(qualified) is not { Syntax.Kind: DeclarationKind.Enum or DeclarationKind.Union } definition)
            return null;
        if (syntax is MemberExpression)
            return IsValue(name) ? null : definition;
        var hiding = Resolve(name)?.Type
            ?? FindField(owner.Type, name)?.Type
            ?? FindStaticField(owner.Type, name)?.FieldType
            ?? FindProperty(owner.Type, name, syntax.Position).Getter?.Method.ReturnType;
        return hiding is null || (hiding is IDeclaredType declared && declared.Definition == definition) ? definition : null;
    }

    private static EnumMember FindMember(EnumType type, string name, int position) =>
        type.Members.FirstOrDefault(member => member.Name == name)
            ?? throw new CompilationException($"Enum '{type}' has no member '{name}'.", position);

    private static HirLiteral CreateNumber(Int128 number, ScalarType type) => new(unchecked((ulong)number), type);

    /// <summary>Whether a name alone refers to a field or property of this type.</summary>
    private bool HasField(string name) =>
        HasOwnField(name) || (FindProperty(owner.Type, name, 0) is var (getter, setter) && (IsAccessible(getter) || IsAccessible(setter)));

    private bool IsAccessible((FunctionSymbol Method, AvaType Owner)? accessor) =>
        accessor is var (method, _) && CanAccess(method.Owner, method.Syntax.Access, null);

    private bool HasOwnField(string name) =>
        (FindField(owner.Type, name) is { } field && CanAccess(field.Declaration.Owner, field.Declaration.Access, null)) ||
        (FindStaticField(owner.Type, name) is { } staticField && CanAccess(staticField));

    /// <summary>Whether code in this type may use a member of another.</summary>
    /// <param name="receiver">The type of the object whose member it is, or null if static or 'this'.</param>
    private bool CanAccess(TypeDefinition? declaring, Access access, AvaType? receiver) => access switch
    {
        Access.Private => declaring == owner.Definition,

        // As in C#, a derived class may use protected members only of its own kind of objects.
        Access.Protected => Derives(owner.Type, declaring!) && (receiver is null || Derives(receiver, owner.Definition)),
        Access.Internal => declaring!.Syntax.Package == owner.Definition.Syntax.Package,
        _ => true,
    };

    private bool CanAccess(HirStaticField field)
    {
        var declaring = ((IDeclaredType)field.Owner).Definition;
        return CanAccess(declaring, declaring.StaticFields[field.Index].Access, null);
    }

    private static bool Derives(AvaType type, TypeDefinition definition) =>
        type.SelfAndBases().Any(candidate => ((IDeclaredType)candidate).Definition == definition);

    private void RequireAccess(string member, TypeDefinition? declaring, Access access, AvaType? receiver, AvaType shown, int position)
    {
        if (!CanAccess(declaring, access, receiver))
            throw new CompilationException($"{member} of '{shown}' is {access.ToString().ToLowerInvariant()}.", position);
    }

    public HirFunction BindFunction(FunctionSymbol function)
    {
        isAsync = function.IsAsync;
        returnType = isAsync ? TaskRules.ResultOf(function.ReturnType) : function.ReturnType;
        isUnsafe = function.IsUnsafe || owner.Definition.Syntax.IsUnsafe;
        var flow = new FlowState();
        if (!function.Syntax.IsStatic)
        {
            thisAccess = ThisAccess.Allowed;
            thisSymbol = AddParameter("this", owner.Type, flow);
        }
        scopes.Add(DeclareParameters(function.Syntax.Parameters, function.ParameterTypes, flow));

        var body = BindStatements(function.Syntax.Body, flow);
        if (flow.CanContinue && returnType != AvaType.Unit)
            throw new CompilationException($"Function '{function.Description}' does not return on every path.", function.Syntax.Position);
        var result = new HirFunction(function, returnType, parameters, body, function.Syntax.Position);
        return isAsync ? CreateAsync(result, function.ReturnType, parameters) : result;
    }

    /// <summary>
    /// The author of an unsafe class answers for the tasks that it starts, but callers are told what it might share.
    /// </summary>
    private bool AnswersForTasks => owner.Definition.Syntax.IsUnsafe;

    /// <summary>
    /// Splits an async function in two. The function itself creates the task, starts its body, and returns the
    /// task. The body is a closure that captures the parameters, and is called again whenever it can go on.
    /// </summary>
    /// <param name="ownParameters">The parameters that the body needs, which the closure of a lambda is not.</param>
    private HirFunction CreateAsync(HirFunction function, AvaType taskType, IEnumerable<VariableSymbol> ownParameters)
    {
        var position = function.Position;
        var task = new VariableSymbol(nextVariableId++, "task", taskType);
        VariableSymbol[] captures = [.. ownParameters, .. function.Captures, task];
        var type = new FunctionType([], AvaType.Unit);
        var symbol = new LambdaSymbol(function.Symbol, type, position, isAsyncBody: true);
        var self = new VariableSymbol(nextVariableId++, "closure", new ClosureType(symbol, symbol.AllParameters));
        symbol.Function = new HirFunction(symbol, AvaType.Unit, [self], function.Body, position) { Captures = captures, AsyncTask = task };
        var body = new HirLambda(new MethodReference(symbol, symbol.AllParameters), captures, type);
        return function with
        {
            ReturnType = taskType,
            Body =
            [
                new HirLocalDeclaration(task, symbols.CallLibrary(taskType, "Create"), position),
                new HirExpressionStatement(symbols.CallLibrary(taskType, "Start", new HirVariable(task), body), position),
                new HirReturn(new HirVariable(task), position),
            ],
        };
    }

    private HirExpression BindAwait(AwaitExpression syntax, FlowState flow)
    {
        if (!isAsync)
            throw new CompilationException("'await' can only be used in an async function or lambda.", syntax.Position);
        if (isFixed)
            throw new CompilationException("'await' cannot be used in a 'fixed' block, because the array would stay in place for too long.", syntax.Position);
        awaitedOperand = syntax.Operand;
        var operand = BindExpression(syntax.Operand, flow);
        if (operand.Type == AvaType.Never)
            return operand;
        RequireNonNull(operand, syntax.Operand);
        if (!TaskRules.IsTask(operand.Type))
            throw new CompilationException($"'await' needs a task, not '{operand.Type}'.", syntax.Operand.Position);
        return new HirAwait(operand, TaskRules.ResultOf(operand.Type));
    }

    /// <summary>
    /// Requires that an async call that is not awaited at once shares only sendable values, because it goes on
    /// while its caller does (D152). Any call that might be async counts as one.
    /// </summary>
    private void RequireSendableCall(HirExpression call, int position)
    {
        // What an unsafe class returns may also hold a task that shares the arguments.
        var isUnsafeCall = call is HirCall { Method.Symbol: FunctionSymbol { Owner.Syntax.IsUnsafe: true } };
        if (AnswersForTasks || !(isUnsafeCall ? call.Type.Contains(TaskRules.IsTask) : TaskRules.IsTask(call.Type)))
            return;
        IReadOnlyList<HirExpression> arguments;
        IReadOnlyList<AvaType> parameterTypes;
        switch (call)
        {
            case HirCall { Method.Symbol: FunctionSymbol function } direct
                when function.IsAsync || isUnsafeCall:
                (arguments, parameterTypes) = (direct.Arguments, direct.ParameterTypes);
                break;
            case HirDispatchedCall dispatched when dispatched.Method == BuiltIn.Invoke || TaskRules.IsTask(dispatched.Method.ReturnType):
                (arguments, parameterTypes) = (dispatched.Arguments, dispatched.ParameterTypes);
                break;
            default:
                return;
        }
        const string Advice = "Await the call at once, or use only sendable values.";
        foreach (var (argument, parameterType) in arguments.Zip(parameterTypes))
        {
            // Converting to the parameter's type may have hidden that a function is sendable.
            var value = argument is HirConversion { TargetType: FunctionType } conversion ? conversion.Operand : argument;
            if (parameterType.IsSendable || value.Type.IsSendable || value.Type == AvaType.Never)
                continue;
            if (value is HirLambda lambda)
            {
                if (FindUnsendableCapture(lambda) is var (variable, problem))
                {
                    throw new CompilationException(
                        $"This call starts a task that shares '{variable.Name}' with the code here, {problem}. {Advice}", position);
                }
                continue;
            }
            throw new CompilationException(
                $"This call starts a task that shares a '{value.Type}' with the code here, which is not sendable: {Sendability.Explain(value.Type)}. {Advice}", position);
        }
        if (!TaskRules.IsTask(call.Type))
            return;
        var result = TaskRules.ResultOf(call.Type);
        if (!result.IsSendable)
        {
            throw new CompilationException(
                $"The result of this task has type '{result}', which is not sendable: {Sendability.Explain(result)}. Await the call at once.", position);
        }
    }

    /// <summary>Requires that generic code does not get functions that start tasks without its knowledge.</summary>
    /// <param name="substitution">The type arguments that the types of the parameters are declared without.</param>
    private void CheckHiddenTasks(
        IReadOnlyList<AvaType> declared, Substitution substitution, IReadOnlyList<HirExpression> arguments, IReadOnlyList<ExpressionSyntax> syntax)
    {
        for (var index = 0; index < arguments.Count; index++)
        {
            var position = syntax[index].Position;
            if (syntax[index] is LambdaExpression lambdaSyntax && declared[index].WithoutNull() is FunctionType function)
            {
                // The calls in a lambda are checked where it is, but an async one is itself what is called.
                if (function.Parameters.FirstOrDefault(type => TaskRules.HidesTask(type, substitution)) is { } parameter)
                    throw TaskRules.CreateHiddenError(parameter, substitution, position);
                if (!lambdaSyntax.IsAsync || !TaskRules.HidesTask(function, substitution))
                    continue;
                var actual = (FunctionType)substitution.Apply(function);
                var value = arguments[index];
                while (value is HirConversion conversion)
                    value = conversion.Operand;
                if (FindUnsendableCapture((HirLambda)value) is null && actual.Parameters.Append(TaskRules.ResultOf(actual.ReturnType)).All(type => type.IsSendable))
                    continue;
            }
            if (!TaskRules.HidesTask(declared[index], substitution))
                continue;

            // Converting to the parameter's type hides that a function is sendable.
            if (arguments[index] is HirConversion { Operand.Type: FunctionType source } && TaskRules.SharesOnlySendable(source))
                continue;
            throw TaskRules.CreateHiddenError(declared[index], substitution, position);
        }
    }

    private void CheckHiddenField(Field field, AvaType target, int position)
    {
        foreach (var type in target.SelfAndBases().OfType<IDeclaredType>().Where(type => type.Definition == field.Declaration.Owner))
        {
            var declared = type.Definition.Fields.First(candidate => candidate.Name == field.Name).Type;
            if (TaskRules.HidesTask(declared, type.Substitution()))
                throw TaskRules.CreateHiddenError(declared, type.Substitution(), position);
        }
    }

    public HirFunction BindStaticInitializer(StaticInitializerSymbol initializer)
    {
        var flow = new FlowState();
        scopes.Add(new Dictionary<string, VariableSymbol>(StringComparer.Ordinal));
        var body = new List<HirStatement>();
        var syntax = initializer.Syntax;
        var field = new HirStaticField(owner.Type, initializer.Index, owner.Definition.StaticFields[initializer.Index].Type);
        HirExpression value;
        if (syntax.Initializer is null)
        {
            RequireZeroValue(field.FieldType, syntax.Position);
            value = new HirZeroValue(field.FieldType);
        }
        else
        {
            value = ConvertTo(BindExpression(syntax.Initializer, flow), field.FieldType, syntax.Initializer.Position);
        }
        body.Add(new HirAssignment([new HirAssignmentTarget(field, [])], value, syntax.Position));
        return new HirFunction(initializer, AvaType.Unit, [], body, syntax.Position);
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
            thisSymbol = CreateVariable("this", owner.Type, -1);
            body.Add(new HirLocalDeclaration(thisSymbol, null, constructor.Position));
        }

        thisAccess = ThisAccess.TooEarly;
        if (constructor.Syntax is { CallsBase: false, ChainedArguments: { } chainedArguments })
        {
            scopes.Add(parameterScope);
            isUnsafe = constructor.IsUnsafe || owner.Definition.Syntax.IsUnsafe;
            ChainedConstructor = BindChainedCall(owner.Type, constructor, chainedArguments, flow, body);
        }
        else
        {
            // Primary parameters are visible only to initializers (D43); other parameters only to the body.
            scopes.Add(constructor.Syntax is null ? parameterScope : new Dictionary<string, VariableSymbol>(StringComparer.Ordinal));
            BindInitializers(constructor.Position, flow, body);
            scopes[0] = parameterScope;
            isUnsafe = constructor.IsUnsafe || owner.Definition.Syntax.IsUnsafe;
            if (flow.CanContinue)
                BindBaseCall(constructor, flow, body);
        }

        thisAccess = ThisAccess.Allowed;
        if (constructor.Syntax is not null && flow.CanContinue)
            body.AddRange(BindStatements(constructor.Syntax.Body, flow));
        if (flow.CanContinue)
            body.Add(BindConstructorReturn(flow, constructor.Position));
        return new HirFunction(
            constructor, isClass ? AvaType.Unit : owner.Type, parameters, body, constructor.Position);
    }

    private void BindBaseCall(ConstructorSymbol constructor, FlowState flow, List<HirStatement> body)
    {
        if ((owner.Type as ClassType)?.BaseType is not { } baseType)
        {
            if (constructor.Syntax?.CallsBase == true)
                throw new CompilationException($"'{owner.Type}' has no base class.", constructor.Position);
            return;
        }
        var arguments = constructor.Syntax is null ? owner.Definition.Syntax.BaseArguments : constructor.Syntax.ChainedArguments;
        if (arguments is null && symbols.Find(baseType)!.Constructors.All(candidate => candidate.ParameterTypes.Count != 0))
        {
            throw new CompilationException(
                $"Base class '{baseType}' has no constructor without parameters, so this must pass arguments to one.", constructor.Position);
        }
        UnassignedAtBaseCall = ((ClassType)owner.Type).Fields
            .Skip(InheritedFieldCount)
            .FirstOrDefault(field => !flow.IsAssigned(ConstructedFieldsId, field.FirstLeaf, field.Type));
        BaseConstructor = BindChainedCall(baseType, constructor, arguments ?? [], flow, body);
    }

    /// <summary>Calls another constructor of this type or its base class for the object under construction.</summary>
    private ConstructorSymbol BindChainedCall(
        AvaType type,
        ConstructorSymbol constructor,
        IReadOnlyList<ExpressionSyntax> argumentSyntax,
        FlowState flow,
        List<HirStatement> body)
    {
        var position = constructor.Position;
        var arguments = argumentSyntax.Select(argument => BindValue(argument, flow)).ToArray();
        var target = ResolveConstructor(type, arguments, argumentSyntax, position, isChained: true);
        RequireSafeCall(target, position);
        var parameterTypes = ((IDeclaredType)type).Substitution().Apply(target.ParameterTypes);
        arguments = ConvertArguments(arguments, parameterTypes, argumentSyntax);
        CheckHiddenTasks(target.ParameterTypes, ((IDeclaredType)type).Substitution(), arguments, argumentSyntax);
        var method = new MethodReference(target, ((IDeclaredType)type).Arguments);
        if (arguments.Any(Diverges))
            flow.CanContinue = false;

        var self = new HirVariable(thisSymbol!);
        if (type is ClassType classType)
        {
            body.Add(new HirExpressionStatement(
                new HirCall(
                    method,
                    arguments.Prepend(self).ToArray(),
                    parameterTypes.Prepend(owner.Type).ToArray(),
                    AvaType.Unit),
                position));
            foreach (var field in classType.Fields)
                flow.Assign(ConstructedFieldsId, field.FirstLeaf, field.Type);
        }
        else
        {
            var call = new HirCall(method, arguments, parameterTypes, owner.Type);
            body.Add(new HirAssignment([new HirAssignmentTarget(self, [])], call, position));
            flow.Assign(thisSymbol!.Id, 0, owner.Type);
        }
        return target;
    }

    /// <summary>
    /// Fields start at zero if zero is valid for them, then initializers run in declaration order.
    /// Fields that cannot be zero stay unassigned until an initializer or the body assigns them.
    /// </summary>
    private void BindInitializers(int position, FlowState flow, List<HirStatement> body)
    {
        var fields = ((IFieldContainer)owner.Type).Fields.Skip(InheritedFieldCount).ToArray();
        var sharesBytes = owner.Type is AggregateType { HasOverlap: true };
        if (sharesBytes)
        {
            // Fields that share bytes cannot be set to zero one by one.
            var self = new HirVariable(thisSymbol!);
            body.Add(new HirAssignment([new HirAssignmentTarget(self, [])], new HirZeroValue(owner.Type), position));
            MarkAssigned(self, flow);
        }
        foreach (var field in fields.Where(field => field.Type.HasZeroValue && !sharesBytes))
        {
            var place = ThisField(field);
            if (owner.Type is StructType)
                body.Add(new HirAssignment([new HirAssignmentTarget(place, [])], new HirZeroValue(field.Type), position));
            MarkAssigned(place, flow);
        }

        foreach (var (syntax, field) in owner.Definition.Syntax.Fields.Where(field => !field.IsStatic).Zip(fields))
        {
            if (syntax.Initializer is null || !flow.CanContinue)
                continue;

            // Variables in an initializer's patterns belong to that initializer.
            scopes.Add(new Dictionary<string, VariableSymbol>(StringComparer.Ordinal));
            var value = BindExpression(syntax.Initializer, flow);
            scopes.RemoveAt(scopes.Count - 1);
            BindPatternAssignment(new PlaceTarget(ThisField(field)), value, syntax.Initializer.Position, flow, body);
        }
    }

    private HirReturn BindConstructorReturn(FlowState flow, int position)
    {
        var unassigned = FindUnassignedField(flow);
        if (unassigned is not null)
            throw new CompilationException($"Field '{unassigned.Declaration.Description}' must be assigned before the constructor returns.", position);
        return new HirReturn(owner.Type is ClassType ? null : new HirVariable(thisSymbol!), position);
    }

    private Field? FindUnassignedField(FlowState flow)
    {
        // If fields share bytes, all of them start at zero, and what the body assigns is not known for each one.
        if (owner.Type is AggregateType { HasOverlap: true })
        {
            var (syntax, type) = owner.Definition.Syntax.Fields.Where(field => !field.IsStatic)
                .Zip(owner.Definition.Fields, (field, declaration) => (field, declaration.Type))
                .FirstOrDefault(item => item.field.Initializer is null && !item.Type.HasZeroValue);
            return syntax is null ? null : throw new CompilationException(
                $"Field '{syntax.Name}' needs an initializer, because '{type}' has no zero value and other fields of the struct share bytes.", syntax.Position);
        }
        var id = owner.Type is ClassType ? ConstructedFieldsId : thisSymbol!.Id;
        return ((IFieldContainer)owner.Type).Fields.FirstOrDefault(field => !flow.IsAssigned(id, field.FirstLeaf, field.Type));
    }

    private HirExpression ThisField(Field field)
    {
        var self = UseVariable(thisSymbol!);
        return owner.Type is ClassType ? new HirObjectField(self, field) : new HirFieldAccess(self, field);
    }

    private VariableSymbol CreateVariable(string name, AvaType type, int position)
    {
        var isHoisted = known.Captured.Contains(position) && known.Reassigned.Contains(position);
        var variable = new VariableSymbol(nextVariableId++, name, type, position, isHoisted);
        variables.Add(variable.Id, variable);
        variableDepths.Add(variable.Id, lambdas.Count);
        return variable;
    }

    /// <summary>Refers to a variable, which every lambda between here and its declaration captures.</summary>
    private HirVariable UseVariable(VariableSymbol variable)
    {
        for (var depth = variableDepths[variable.Id]; depth < lambdas.Count; depth++)
        {
            Uses.Captured.Add(variable.Position);
            if (!lambdas[depth].Captures.Contains(variable))
                lambdas[depth].Captures.Add(variable);
        }
        return new HirVariable(variable);
    }

    private VariableSymbol AddParameter(string name, AvaType type, FlowState flow, int position = -1)
    {
        var symbol = CreateVariable(name, type, position);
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
            scope.Add(parameter.Name, AddParameter(parameter.Name, type, flow, parameter.Position));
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
            var saved = (scopes, scopes.Count, lambdas.Count, loops, loops.Count, returnType, isConstructor, inferredReturns, (isUnsafe, isUnchecked, isAsync, isFixed), depth);
            try
            {
                BindStatement(statement, flow, result);
            }
            catch (CompilationException exception)
            {
                Error ??= exception;
                (scopes, var scopeCount, var lambdaCount, loops, var loopCount, returnType, isConstructor, inferredReturns, (isUnsafe, isUnchecked, isAsync, isFixed), depth) = saved;
                scopes.RemoveRange(scopeCount, scopes.Count - scopeCount);
                lambdas.RemoveRange(lambdaCount, lambdas.Count - lambdaCount);
                while (loops.Count > loopCount)
                    loops.Pop();
            }
        }
        return result;
    }

    private void BindStatement(StatementSyntax statement, FlowState flow, List<HirStatement> output)
    {
        Nesting.Check(++depth, statement.Position);
        try
        {
            BindStatementInside(statement, flow, output);
        }
        catch (ValueTooLargeException exception)
        {
            throw exception.At(statement.Position);
        }
        depth--;
    }

    private void BindStatementInside(StatementSyntax statement, FlowState flow, List<HirStatement> output)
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
                if (isInferred && IsVoidCall(initializer!))
                    throw new CompilationException("Cannot infer a local type from a void call.", declaration.Position);

                // 'var' keeps the declared nullability, so the local can later hold null; that it
                // does not now is recorded in the flow state instead.
                var type = !isInferred ? ResolveType(declaration.DeclaredType)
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
            case AssignmentStatement { Target: NameExpression { Name: "_" }, Operator: null } discard when Resolve("_") is null && !HasField("_"):
            {
                var value = BindValue(discard.Value, flow);
                if (ContainsUnresolved(value.Type))
                    throw new CompilationException($"Cannot tell the type of '{value.Type}' here.", discard.Value.Position);
                if (Diverges(value))
                    flow.CanContinue = false;
                output.Add(new HirExpressionStatement(value, discard.Position));
                break;
            }
            case AssignmentStatement { Operator: { } operation } assignment:
                scopes.Add(new Dictionary<string, VariableSymbol>(StringComparer.Ordinal));
                BindCompoundAssignment(assignment, operation, flow, output);
                scopes.RemoveAt(scopes.Count - 1);
                break;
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
                if (TaskRules.IsTask(expression.Type) && !AnswersForTasks)
                {
                    throw new CompilationException(
                        "Nothing uses this task. Write 'await' before the call, or '_ =' if only its group should wait for it.", expressionStatement.Position);
                }
                if (expression is HirVariant)
                    throw new CompilationException("Nothing uses this value. Is a 'return' missing before it?", expressionStatement.Position);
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
                    if (inferredReturns is not null)
                        inferredReturns.Add(value);
                    else if (returnType != AvaType.Unit || (value.Type == AvaType.Unit && !IsVoidCall(value)))
                        value = ConvertTo(value, returnType, returnStatement.Position);
                    else if (value.Type != AvaType.Never)
                        throw new CompilationException("A void function cannot return a value.", returnStatement.Position);
                }
                else if (inferredReturns is not null)
                {
                    inferredReturns.Add(new HirUnit());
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

                var (whenTrue, whenFalse) = FindFacts(condition);
                var thenFlow = flow.Clone();
                thenFlow.Add(whenTrue);
                var thenBody = BindScopedStatements(ifStatement.ThenBody, thenFlow);
                var elseFlow = flow.Clone();
                elseFlow.Add(whenFalse);
                var elseBody = ifStatement.ElseBody is null
                    ? Array.Empty<HirStatement>()
                    : BindScopedStatements(ifStatement.ElseBody, elseFlow);

                flow.ReplaceWithMerged([thenFlow, elseFlow]);
                output.Add(new HirIf(condition, thenBody, elseBody, ifStatement.Position));
                break;
            }
            case WhileStatement loop:
                BindLoop(loop.Condition, loop.Body, [], loop.Position, flow, output);
                break;
            case ForStatement loop:
            {
                scopes.Add(new Dictionary<string, VariableSymbol>(StringComparer.Ordinal));
                var body = BindStatements(loop.Initializers, flow).ToList();
                if (flow.CanContinue)
                    BindLoop(loop.Condition ?? new LiteralExpression(1, ScalarType.Bool, loop.Position), loop.Body, loop.Steps, loop.Position, flow, body);
                scopes.RemoveAt(scopes.Count - 1);
                output.Add(new HirScope(body, loop.Position));
                break;
            }
            case ForeachStatement loop:
            {
                scopes.Add(new Dictionary<string, VariableSymbol>(StringComparer.Ordinal));
                var body = new List<HirStatement>();
                BindForeach(loop, flow, body);
                scopes.RemoveAt(scopes.Count - 1);
                output.Add(new HirScope(body, loop.Position));
                break;
            }
            case UsingStatement usingStatement:
            {
                var body = new List<HirStatement>();
                BindUsing(usingStatement, flow, body);
                output.Add(new HirScope(body, usingStatement.Position));
                break;
            }
            case UnsafeStatement unsafeStatement:
            {
                var wasUnsafe = isUnsafe;
                isUnsafe = true;
                output.AddRange(BindScopedStatements(unsafeStatement.Body, flow));
                isUnsafe = wasUnsafe;
                break;
            }
            case FixedStatement fixedStatement:
                output.Add(BindFixed(fixedStatement, flow));
                break;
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
                loops.Peek().ContinueStates.Add(flow.Clone());
                flow.CanContinue = false;
                output.Add(new HirContinue(continueStatement.Position));
                break;
            default:
                throw new InvalidOperationException($"Unknown statement {statement.GetType().Name}.");
        }
    }

    /// <summary>Binds a loop that runs the body and then the steps while the condition is true.</summary>
    private void BindLoop(
        ExpressionSyntax conditionSyntax,
        IReadOnlyList<StatementSyntax> bodySyntax,
        IReadOnlyList<StatementSyntax> stepSyntax,
        int position,
        FlowState flow,
        List<HirStatement> output)
    {
        // The condition and body also run after earlier iterations, which may have
        // reassigned locals, so nothing known about those survives into the loop.
        foreach (var name in AssignedNames([.. bodySyntax, .. stepSyntax]))
        {
            if (Resolve(name) is { } reassigned)
                flow.ForgetNullState(reassigned.Id);
        }

        // Unlike those of an 'if', variables in the condition's patterns belong to the loop.
        scopes.Add(new Dictionary<string, VariableSymbol>(StringComparer.Ordinal));
        var condition = BindExpression(conditionSyntax, flow);
        RequireType(condition.Type, AvaType.Bool, conditionSyntax.Position);
        if (Diverges(condition))
            flow.CanContinue = false;

        var (whenTrue, whenFalse) = FindFacts(condition);
        var bodyFlow = flow.Clone();
        bodyFlow.Add(whenTrue);
        var exitFlow = flow.Clone();
        exitFlow.Add(whenFalse);
        if (IsTrue(condition))
            exitFlow.CanContinue = false;

        var loop = new LoopState();
        loops.Push(loop);
        var body = BindScopedStatements(bodySyntax, bodyFlow);
        loops.Pop();
        if (stepSyntax.Count != 0)
            bodyFlow.ReplaceWithMerged([bodyFlow.Clone(), .. loop.ContinueStates]);
        var steps = BindStatements(stepSyntax, bodyFlow);
        scopes.RemoveAt(scopes.Count - 1);

        flow.ReplaceWithMerged(loop.BreakStates.Prepend(exitFlow));
        output.Add(new HirWhile(condition, body, steps, position));
    }

    /// <summary>
    /// Goes through an array or slice by index. Anything else needs GetEnumerator(), whose result has
    /// MoveNext() and Current, as in C#.
    /// </summary>
    private void BindForeach(ForeachStatement syntax, FlowState flow, List<HirStatement> output)
    {
        var position = syntax.Collection.Position;
        var collection = BindValue(syntax.Collection, flow);
        if (Diverges(collection))
        {
            flow.CanContinue = false;
            output.Add(new HirExpressionStatement(collection, syntax.Position));
            return;
        }
        RequireNonNull(collection, syntax.Collection);
        var items = StoreTemporary(collection, position, flow, output);
        foreach (var name in FindNames(syntax.Pattern))
            elementVariables.Add(name.Position);

        if (ElementType(collection.Type) is not null)
        {
            var index = StoreTemporary(new HirLiteral(0, ScalarType.Int), syntax.Position, flow, output);
            BindLoop(
                new BinaryExpression(BinaryOperator.Less, index, new MemberExpression(items, "Length", position), position),
                [Declare(new IndexExpression(items, [index], position)), .. syntax.Body],
                [new AssignmentStatement(index, new LiteralExpression(1, ScalarType.Int, position), position) { Operator = BinaryOperator.Add }],
                syntax.Position, flow, output);
            return;
        }

        if (collection.Type == AvaType.String)
        {
            var next = StoreTemporary(new HirLiteral(0, ScalarType.Int), syntax.Position, flow, output);
            var character = StoreTemporary(new HirLiteral(0, ScalarType.Char), syntax.Position, flow, output);
            BindLoop(
                new BinaryExpression(BinaryOperator.Less, next, new MemberExpression(items, "Length", position), position),
                [
                    new AssignmentStatement(new TupleExpression([character, next], position), new NextCharacterExpression(items, next, position), position),
                    Declare(character),
                    .. syntax.Body,
                ],
                [], syntax.Position, flow, output);
            return;
        }

        if (collection.Type.Primitive is not null || collection.Type is TupleType or EnumType or PointerType or FunctionType)
            throw new CompilationException($"'foreach' cannot go through a value of type '{collection.Type}'.", position);
        var enumerator = StoreTemporary(
            BindValue(new MethodCallExpression(items, "GetEnumerator", [], [], position), flow), syntax.Position, flow, output);
        var loop = new WhileStatement(
            new MethodCallExpression(enumerator, "MoveNext", [], [], position),
            [Declare(new MemberExpression(enumerator, "Current", position)), .. syntax.Body],
            syntax.Position);
        var disposable = symbols.Types.Names.FindMarked(LanguageTypes.Disposable, syntax.Position).Instantiate([]);
        if (Resolve(enumerator.Name)!.Type.FindInterfaces().Contains(disposable))
        {
            var resource = new LocalDeclarationStatement("$resource", new VarTypeSyntax(syntax.Position), enumerator, syntax.Position);
            BindUsing(new UsingStatement(resource, [loop], syntax.Position), flow, output);
        }
        else
        {
            BindStatement(loop, flow, output);
        }

        StatementSyntax Declare(ExpressionSyntax value) => syntax.Pattern switch
        {
            TuplePatternSyntax tuple => new DestructuringDeclarationStatement(tuple, value, tuple.Position),
            NamePatternSyntax { Name: "_", Type: VarTypeSyntax } name =>
                new AssignmentStatement(new NameExpression("_", name.Position), value, name.Position),
            NamePatternSyntax name => new LocalDeclarationStatement(name.Name, name.Type, value, name.Position),
            _ => throw new InvalidOperationException("Unknown pattern of a loop."),
        };

        static IEnumerable<NamePatternSyntax> FindNames(PatternSyntax pattern) => pattern switch
        {
            NamePatternSyntax name => [name],
            TuplePatternSyntax tuple => tuple.Elements.SelectMany(FindNames),
            _ => [],
        };
    }

    /// <summary>Declares a variable that a program cannot name, and returns an expression for it.</summary>
    private NameExpression StoreTemporary(HirExpression value, int position, FlowState flow, List<HirStatement> output)
    {
        var type = value is HirNonNull narrowed ? narrowed.Operand.Type : value.Type;
        if (ContainsUnresolved(type))
            throw new CompilationException($"Cannot tell the type of '{type}' here.", position);
        var name = $"${temporaries.Count}";
        var symbol = DeclareVariable(name, type, position);
        temporaries.Add(symbol.Id);
        MarkAssigned(new HirVariable(symbol), flow);
        RecordNullState(new HirVariable(symbol), value.Type, flow);
        if (Diverges(value))
            flow.CanContinue = false;
        output.Add(new HirLocalDeclaration(symbol, value is HirNonNull known ? known.Operand : value, position));
        return new NameExpression(name, position);
    }

    /// <summary>
    /// Binds <c>target op= value</c> as <c>target = target op value</c>, after storing what the target
    /// consists of, so that each part is evaluated once.
    /// </summary>
    private void BindCompoundAssignment(AssignmentStatement syntax, BinaryOperator operation, FlowState flow, List<HirStatement> output)
    {
        if (syntax.Target is TupleExpression)
            throw new CompilationException("Only '=' can assign several targets.", syntax.Position);
        var targetSyntax = syntax.Target switch
        {
            MemberExpression { Target: not BaseExpression } member => member with { Target = StoreParts(member.Target, flow, output) },
            IndexExpression index => StoreIndexParts(index, flow, output),
            UnaryExpression { Operator: UnaryOperator.Dereference } pointer => pointer with { Operand = StoreParts(pointer.Operand, flow, output) },
            var other => other,
        };
        if (!flow.CanContinue)
            return;
        var target = BindTarget(targetSyntax, flow);
        var left = BindExpression(targetSyntax, flow);
        var right = BindExpression(syntax.Value, flow);
        var isShift = operation is BinaryOperator.ShiftLeft or BinaryOperator.ShiftRight;
        var isNumeric = left.Type.IsNumeric && right.Type.IsNumeric;
        if (isNumeric && !isShift)
            RequireConvertible(right, left.Type == AvaType.Char ? AvaType.Int : left.Type, syntax.Value.Position);
        var result = BindBinary(new BinaryExpression(operation, syntax.Target, syntax.Value, syntax.Position), left, right, flow);
        if (isNumeric && result.Type != left.Type)
            result = new HirConversion(result, left.Type, isUnchecked);
        BindPatternAssignment(target, result, syntax.Position, flow, output);
    }

    private static void RequireConvertible(HirExpression value, AvaType type, int position)
    {
        if (!CanConvert(value, type))
            throw new CompilationException($"Expected '{type}', found '{value.Type}'.", position);
    }

    /// <summary>Stores everything in an expression that could do or give something else if evaluated again.</summary>
    private ExpressionSyntax StoreParts(ExpressionSyntax syntax, FlowState flow, List<HirStatement> output)
    {
        switch (syntax)
        {
            case ThisExpression or LiteralExpression or StringExpression or NullExpression or LambdaExpression or TypeExpression or BaseExpression:
                return syntax;
            case NameExpression name when Resolve(name.Name) is not null || HasOwnField(name.Name) || FindType(name) is not null ||
                FindProperty(owner.Type, name.Name, name.Position) is (null, null):
                return syntax;
            case MemberExpression { Target: not BaseExpression } member when FindType(member) is null:
                if (FindType(member.Target) is null)
                    syntax = member with { Target = StoreParts(member.Target, flow, output) };
                break;
            case MemberExpression { Target: not BaseExpression }:
                return syntax;
            case IndexExpression index:
                syntax = StoreIndexParts(index, flow, output);
                break;
            case UnaryExpression { Operator: UnaryOperator.Dereference } pointer:
                syntax = pointer with { Operand = StoreParts(pointer.Operand, flow, output) };
                break;
        }
        if (!flow.CanContinue)
            return syntax;

        var value = BindUnchecked(syntax, flow);
        var place = value is HirNonNull narrowed ? narrowed.Operand : value;
        return place is HirVariable or HirFieldAccess or HirObjectField or HirElementAccess or HirDereference or HirStaticField ||
            ContainsUnresolved(value.Type)
            ? syntax
            : StoreTemporary(value, syntax.Position, flow, output);
    }

    private IndexExpression StoreIndexParts(IndexExpression syntax, FlowState flow, List<HirStatement> output)
    {
        var target = syntax.Target is BaseExpression ? syntax.Target : StoreParts(syntax.Target, flow, output);
        return syntax with { Target = target, Indexes = syntax.Indexes.Select(index => StoreParts(index, flow, output)).ToArray() };
    }

    private void BindUsing(UsingStatement syntax, FlowState flow, List<HirStatement> output)
    {
        scopes.Add(new Dictionary<string, VariableSymbol>(StringComparer.Ordinal));
        var declaration = syntax.Resource;
        BindStatement(declaration, flow, output);
        if (flow.CanContinue)
        {
            var name = new NameExpression(declaration.Name, declaration.Initializer!.Position);
            var resource = BindExpression(name, flow);
            RequireNonNull(resource, name);
            var disposable = symbols.Types.Names.FindMarked(LanguageTypes.Disposable, syntax.Position).Instantiate([]);
            if (!resource.Type.FindInterfaces().Contains(disposable))
                throw new CompilationException($"'using' needs a type that implements '{disposable}', which '{resource.Type}' does not.", name.Position);
            resourceVariables.Add(Resolve(declaration.Name)!.Id);
            var dispose = symbols.Find(disposable)!.Functions.Values.Single();
            var cleanup = new HirDispatchedCall(disposable, dispose, [resource], [resource.Type], AvaType.Unit);
            output.Add(new HirUsing(BindStatements(syntax.Body, flow), cleanup, syntax.Position));
        }
        scopes.RemoveAt(scopes.Count - 1);
    }

    private HirStatement BindFixed(FixedStatement syntax, FlowState flow)
    {
        RequireUnsafe("'fixed'", syntax.Position);
        var type = ResolveType(syntax.Type);
        var target = BindExpression(syntax.Target, flow);
        if (Diverges(target))
        {
            flow.CanContinue = false;
            return new HirExpressionStatement(target, syntax.Position);
        }
        RequireNonNull(target, syntax.Target);
        if (ElementType(target.Type) is not { } elementType)
            throw new CompilationException($"'fixed' needs an array or a slice, not '{target.Type}'.", syntax.Target.Position);
        if (type is not PointerType pointer || pointer.Element != elementType)
            throw new CompilationException($"A fixed '{target.Type}' needs a pointer of type '{elementType}*', not '{type}'.", syntax.Type.Position);

        scopes.Add(new Dictionary<string, VariableSymbol>(StringComparer.Ordinal));
        var variable = DeclareVariable(syntax.Name, type, syntax.NamePosition);
        fixedPointers.Add(variable.Id);
        MarkAssigned(new HirVariable(variable), flow);
        var wasFixed = isFixed;
        isFixed = true;
        var body = BindScopedStatements(syntax.Body, flow);
        isFixed = wasFixed;
        scopes.RemoveAt(scopes.Count - 1);
        return new HirFixed(variable, target, body, syntax.Position);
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
            ForStatement loop => AssignedNames([.. loop.Initializers, .. loop.Steps, .. loop.Body]),
            ForeachStatement loop => AssignedNames(loop.Body),
            UsingStatement use => AssignedNames(use.Body),
            UnsafeStatement block => AssignedNames(block.Body),
            FixedStatement pin => AssignedNames(pin.Body),
            _ => [],
        });

    private static IEnumerable<string> TargetNames(ExpressionSyntax target) => target switch
    {
        NameExpression name => [name.Name],
        TupleExpression tuple => tuple.Elements.SelectMany(TargetNames),
        _ => [],
    };

    /// <summary>What a condition proves when it is true and when it is false.</summary>
    private (FlowFacts WhenTrue, FlowFacts WhenFalse) FindFacts(HirExpression condition)
    {
        switch (condition)
        {
            case HirNullCheck check when FindStablePath(check.Operand) is { } path:
            {
                var isNotNull = new FlowFacts([path], []);
                return check.IsNull ? (FlowFacts.Nothing, isNotNull) : (isNotNull, FlowFacts.Nothing);
            }
            case HirIs test:
            {
                var whenFalse = test.Pattern is HirNullPattern { IsNull: true } && FindStablePath(test.Operand) is { } path
                    ? new FlowFacts([path], [])
                    : FlowFacts.Nothing;
                return (FindFacts(test.Pattern, test.Operand), whenFalse);
            }
            case HirUnary { Operator: HirUnaryOperator.Not } not:
            {
                var (whenTrue, whenFalse) = FindFacts(not.Operand);
                return (whenFalse, whenTrue);
            }
            case HirBinary { Operator: HirBinaryOperator.And } and:
            {
                var left = FindFacts(and.Left);
                var right = FindFacts(and.Right);
                return (left.WhenTrue.And(right.WhenTrue), left.WhenFalse.Or(right.WhenFalse));
            }
            case HirBinary { Operator: HirBinaryOperator.Or } or:
            {
                var left = FindFacts(or.Left);
                var right = FindFacts(or.Right);
                return (left.WhenTrue.Or(right.WhenTrue), left.WhenFalse.And(right.WhenFalse));
            }
            default:
                return (FlowFacts.Nothing, FlowFacts.Nothing);
        }
    }

    /// <summary>What a pattern proves when it matches.</summary>
    private FlowFacts FindFacts(HirPattern pattern, HirExpression operand)
    {
        var isNotNull = operand.Type is NullableType && ExcludesNull(pattern) && FindStablePath(operand) is { } path
            ? new[] { path }
            : [];
        var variables = FindVariables(pattern).ToArray();
        var isNotNullEither = variables
            .Where(variable => nonNullPatternVariables.Contains(variable.Id))
            .Select(variable => new StablePath(variable.Id, string.Empty));
        return new FlowFacts([.. isNotNull, .. isNotNullEither], variables);
    }

    private static bool ExcludesNull(HirPattern pattern) => pattern switch
    {
        HirTypePattern or HirComparePattern or HirNullPattern { IsNull: false } => true,
        HirMembersPattern members => ExcludesNull(members.Head),
        _ => false,
    };

    private static IEnumerable<VariableSymbol> FindVariables(HirPattern pattern) => pattern switch
    {
        HirAnyPattern { Variable: { } variable } => [variable],
        HirTypePattern { Variable: { } variable } => [variable],
        HirCasePattern { Payload: { } payload } => FindVariables(payload),
        HirMembersPattern members => FindVariables(members.Head).Concat(members.Members.SelectMany(member => FindVariables(member.Pattern))),
        HirTuplePattern tuple => tuple.Elements.SelectMany(FindVariables),
        _ => [],
    };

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
            case HirStaticField field:
                return new StablePath(StaticFieldsId, $"{field.Owner}.{field.Index}");
            case HirFieldAccess { Field.Declaration.IsReadonly: true } access:
                return Extend(access.Target, access.Field);
            case HirObjectField { Field.Declaration.IsReadonly: true } access:
                return Extend(access.Target, access.Field);
            default:
                return null;
        }

        StablePath? Extend(HirExpression target, Field field)
        {
            if (isConstructor && field.Declaration.Owner == owner.Definition)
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
        if (place.Type is NullableType && valueType.IsReference && valueType is not NullableType)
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
        HirDispatchedCall call => call.Arguments.Any(Diverges),
        HirProperty property => Diverges(property.Call),
        HirForeignCall call => call.Arguments.Any(Diverges),
        HirRuntimeCall call => call.Arguments.Any(Diverges),
        HirBox box => Diverges(box.Operand),
        HirVariant { Payload: { } payload } => Diverges(payload),
        HirPropagate propagate => Diverges(propagate.Operand),
        HirAwait wait => Diverges(wait.Operand),
        HirIs test => Diverges(test.Operand),
        HirSwitch choice => Diverges(choice.Operand) || choice.Arms.All(arm => Diverges(arm.Value)),
        HirTuple tuple => tuple.Elements.Any(Diverges),
        HirFieldAccess field => Diverges(field.Target),
        HirElementAccess element => Diverges(element.Target) || Diverges(element.Index),
        HirDereference access => Diverges(access.Pointer) || (access.Index is not null && Diverges(access.Index)),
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
        var isAwaited = ReferenceEquals(expression, awaitedOperand);
        var value = BindAnyExpression(expression, flow);
        RequireSafeType(value.Type, expression.Position);
        if (!isAwaited)
            RequireSendableCall(value, expression.Position);
        return value;
    }

    /// <summary>Binds an expression that might need unsafe code because of its type.</summary>
    private HirExpression BindAnyExpression(ExpressionSyntax expression, FlowState flow)
    {
        Nesting.Check(++depth, expression.Position);
        var bound = BindAnyExpressionInside(expression, flow);
        depth--;

        // Before it becomes part of an even larger one.
        _ = (bound.Type as AggregateType)?.Size;
        return bound;
    }

    private HirExpression BindAnyExpressionInside(ExpressionSyntax expression, FlowState flow)
    {
        switch (expression)
        {
            case PanicExpression:
                return new HirPanic();
            case LiteralExpression literal:
                return new HirLiteral(literal.Value, literal.Type);
            case StringExpression text:
                return new HirString(text.Text);
            case UnitExpression:
                return new HirUnit();
            case NullExpression:
                return new HirNull();
            case BaseExpression:
                throw new CompilationException("'base' can only be used to call a method or use a property.", expression.Position);
            case TypeExpression type:
                throw new CompilationException("Expected '.' and a static member after the type.", type.Position);
            case PropagateExpression propagate:
                return BindPropagate(propagate, flow);
            case AwaitExpression wait:
                return BindAwait(wait, flow);
            case IsExpression test:
                return BindIs(test, flow);
            case LambdaExpression lambda:
                return new HirUnboundLambda(
                    lambda,
                    lambda.Parameters.Select(parameter => parameter.Type is null ? null : ResolveType(parameter.Type)).ToArray(),
                    flow.Clone(),
                    scopes.ToArray());
            case UncheckedExpression unchecking:
            {
                RequireUnsafe("'unchecked'", unchecking.Position);
                var wasUnchecked = isUnchecked;
                isUnchecked = true;
                var value = BindValue(unchecking.Operand, flow);
                isUnchecked = wasUnchecked;
                return value;
            }
            case SizeOfExpression size:
            {
                RequireUnsafe("'sizeof'", size.Position);
                var type = ResolveType(size.Type);
                TypeResolver.RequireUnmanaged(type, "'sizeof' cannot measure", size.Type.Position);
                return new HirLiteral((ulong)type.Size, ScalarType.Int);
            }
            case InvokeExpression invoke:
                return BindInvoke(BindExpression(invoke.Target, flow), invoke.Target, invoke.Arguments, invoke.Position, flow);
            case SwitchExpression choice:
                return BindSwitch(choice, flow);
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
                return BindIndexAccess(index, flow, isTarget: false);
            }
            case SliceExpression slice:
            {
                var target = BindExpression(slice.Target, flow);
                if (target.Type == AvaType.Never)
                    return target;
                RequireNonNull(target, slice.Target);
                if (target.Type == AvaType.String)
                {
                    var first = slice.Start is null ? new HirLiteral(0, ScalarType.Int) : BindTextIndex(slice.Start, flow);
                    return slice.End is null
                        ? CallText("SliceFrom", slice.Position, target, first)
                        : CallText("Slice", slice.Position, target, first, BindTextIndex(slice.End, flow));
                }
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
                var elementType = ResolveType(creation.Element);
                var length = BindIndex(creation.Length, flow);
                HirExpression? fill = null;
                if (creation.Fill is null)
                {
                    RequireZeroValue(elementType, creation.Position);
                }
                else if (creation.Fill is LambdaExpression)
                {
                    // Called with each index, rather than being the value of every element.
                    fill = ConvertTo(BindExpression(creation.Fill, flow), new FunctionType([AvaType.Int], elementType), creation.Fill.Position);
                    return new HirNewArray(new ArrayType(elementType), length, fill, CallsFill: true);
                }
                else
                    fill = ConvertTo(BindExpression(creation.Fill, flow), elementType, creation.Fill.Position);
                return new HirNewArray(new ArrayType(elementType), length, fill);
            }
            case ArrayLiteralExpression literal:
            {
                var elementType = ResolveType(literal.Element);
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
                if (unary.Operator == UnaryOperator.Dereference)
                {
                    if (operand.Type == AvaType.Never)
                        return operand;
                    if (operand.Type is not PointerType pointer)
                        throw new CompilationException($"Only a pointer can be dereferenced, not a value of type '{operand.Type}'.", unary.Position);
                    RequirePointee(pointer, unary.Position);
                    return new HirDereference(operand, null, pointer.Element);
                }
                if (unary.Operator == UnaryOperator.Negate)
                {
                    RequireNumeric(operand.Type, unary.Position);
                    if (operand.Type == AvaType.ULong)
                        throw new CompilationException("Unary negation is not defined for 'ulong'.", unary.Position);
                    var resultType = operand.Type.Primitive switch
                    {
                        null or ScalarType.Long or ScalarType.Float or ScalarType.Double => operand.Type,
                        ScalarType.UInt => AvaType.Long,
                        _ => AvaType.Int,
                    };
                    operand = ConvertTo(operand, resultType, unary.Position);
                }
                else if (unary.Operator == UnaryOperator.Complement)
                {
                    RequireInteger(operand.Type, unary.Position);
                    if (operand.Type == AvaType.Never)
                        return operand;
                    var type = PromotedType(operand.Type.Primitive, operand.Type.Primitive);
                    return new HirBinary(HirBinaryOperator.BitwiseXor, ConvertTo(operand, type, unary.Position), new HirLiteral(ulong.MaxValue, type.Primitive!.Value), type);
                }
                else
                {
                    RequireType(operand.Type, AvaType.Bool, unary.Position);
                }
                return new HirUnary(
                    unary.Operator == UnaryOperator.Negate ? HirUnaryOperator.Negate : HirUnaryOperator.Not,
                    operand,
                    isUnchecked);
            }
            case CastExpression cast:
                return BindCast(cast, flow);
            case NextCharacterExpression next:
                return CallText("Next", next.Position, BindExpression(next.Text, flow), BindExpression(next.Index, flow));
            case BinaryExpression { Operator: BinaryOperator.Equal or BinaryOperator.NotEqual } equality
                when equality.Left is NullExpression || equality.Right is NullExpression:
            {
                var operandSyntax = equality.Left is NullExpression ? equality.Right : equality.Left;
                var operand = BindExpression(operandSyntax, flow);
                if (operand.Type == AvaType.Never)
                    return operand;
                if (operand is HirNonNull narrowed)
                    operand = narrowed.Operand;
                if (operand.Type is PointerType)
                    return new HirBinary(ConvertOperator(equality.Operator), operand, new HirZeroValue(operand.Type), AvaType.Bool);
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
                    var (whenTrue, whenFalse) = FindFacts(left);
                    rightFlow = flow.Clone();
                    rightFlow.Add(binary.Operator == BinaryOperator.And ? whenTrue : whenFalse);
                }
                return BindBinary(binary, left, BindExpression(binary.Right, rightFlow), rightFlow);
            }
            case CallExpression call:
            {
                if (Resolve(call.Name) is not null || (call.TypeArguments.Count == 0 && HasField(call.Name)))
                {
                    var name = new NameExpression(call.Name, call.Position);
                    return BindInvoke(BindExpression(name, flow), name, call.Arguments, call.Position, flow);
                }
                if (symbols.FindFunction(owner.Type, call.Name, owner.Definition) is not var (target, targetOwner))
                {
                    if (call.TypeArguments.Count == 0 && FindUnionOfCase(call.Name, call.Position) is { } union)
                        return BindCase(union, null, call.Name, call.Arguments, call.Position, flow);
                    throw new CompilationException($"Unknown function '{call.Name}'.", call.Position);
                }
                var self = target.Syntax.IsStatic ? null : BindThis(call.Position, flow, $"Function '{call.Name}'");
                return BindCall(target, targetOwner, self, call.TypeArguments, call.Arguments, call.Position, flow);
            }
            default:
                throw new InvalidOperationException($"Unknown expression {expression.GetType().Name}.");
        }
    }

    private HirExpression BindCast(CastExpression cast, FlowState flow)
    {
        var target = ResolveType(cast.TargetType);
        var operand = BindValue(cast.Operand, flow);
        if (operand.Type == target || operand.Type == AvaType.Never)
            return operand;
        if (target is EnumType targetEnum)
            return BindEnumCast(operand, targetEnum, cast.Position);
        if (target is InterfaceType targetInterface)
        {
            RequireNonNull(operand, cast.Operand);
            if (!operand.Type.FindInterfaces().Contains(target))
                throw new CompilationException($"Type '{operand.Type}' does not implement '{target}'.", cast.Position);
            return new HirBox(operand, targetInterface);
        }
        if (operand.Type is EnumType operandEnum && target.IsInteger)
            operand = new HirConversion(operand, AvaType.FromScalar(operandEnum.Underlying));
        if (target is PointerType || operand.Type is PointerType)
            return BindPointerCast(operand, target, cast.Position);
        if (!target.IsNumeric)
        {
            if (CanConvert(operand, target))
                return ConvertTo(operand, target, cast.Position);
            throw new CompilationException($"Cannot cast to '{target}'. Use 'is' to test for a type.", cast.Position);
        }
        RequireNumeric(operand.Type, cast.Position);
        return new HirConversion(operand, target, isUnchecked);
    }

    /// <summary>Between pointer types, or between a pointer and its address as an integer.</summary>
    private static HirExpression BindPointerCast(HirExpression operand, AvaType target, int position)
    {
        if (CanConvert(operand, target))
            return ConvertPointer(operand, target);
        if (target is PointerType && operand.Type.IsInteger)
            return new HirConversion(ConvertToOffset(operand, position), target, IsUnchecked: true);
        if (operand.Type is PointerType && (target is PointerType || target == AvaType.Long || target == AvaType.ULong))
            return new HirConversion(operand, target, IsUnchecked: true);
        throw new CompilationException(
            $"Cannot cast '{operand.Type}' to '{target}'. A pointer converts only to other pointers, 'long', and 'ulong'.", position);
    }

    private static HirExpression ConvertPointer(HirExpression operand, AvaType target) =>
        operand.Type == AvaType.Null ? new HirZeroValue(target) : new HirConversion(operand, target);

    private static void RequirePointee(PointerType pointer, int position)
    {
        if (pointer.Element == AvaType.Unit)
            throw new CompilationException("A 'void*' does not say what it points to. Cast it to another pointer type first.", position);
    }

    /// <summary>Converts a number to a long, keeping the bits of a ulong.</summary>
    private static HirExpression ConvertToOffset(HirExpression number, int position)
    {
        RequireInteger(number.Type, position);
        return number.Type == AvaType.Long || number.Type == AvaType.Never ? number : new HirConversion(number, AvaType.Long, IsUnchecked: true);
    }

    /// <summary>
    /// Pointer plus or minus integer, the distance between two pointers in elements, or which of two
    /// comes first. The arithmetic is that of the machine, without overflow checks.
    /// </summary>
    private static HirExpression BindPointerArithmetic(BinaryOperator operation, HirExpression left, HirExpression right, int position)
    {
        var pointer = (PointerType)(left.Type is PointerType ? left.Type : right.Type);
        var isPair = !left.Type.IsNumeric && !right.Type.IsNumeric;
        if (operation is BinaryOperator.Less or BinaryOperator.LessEqual or BinaryOperator.Greater or BinaryOperator.GreaterEqual &&
            isPair && (CanConvert(left, right.Type) || CanConvert(right, left.Type)))
            return new HirBinary(ConvertOperator(operation), Address(Typed(left), AvaType.ULong), Address(Typed(right), AvaType.ULong), AvaType.Bool);

        var isDistance = operation == BinaryOperator.Subtract && isPair && left.Type != AvaType.Null && CanConvert(left, right.Type);
        var isOffset = (operation == BinaryOperator.Add && (IsNumericOrNever(left.Type) || IsNumericOrNever(right.Type))) ||
            (operation == BinaryOperator.Subtract && left.Type is PointerType && IsNumericOrNever(right.Type));
        if (!isDistance && !isOffset)
        {
            throw new CompilationException(
                $"This operator is not defined for '{left.Type}' and '{right.Type}'. Pointers allow '+' and '-' with an integer, and '-' and comparisons with a pointer of the same type.",
                position);
        }
        RequirePointee(pointer, position);
        var size = new HirLiteral((ulong)pointer.Element.Size, ScalarType.Long);
        if (isDistance)
        {
            var bytes = new HirBinary(
                HirBinaryOperator.Subtract, Address(left, AvaType.Long), Address(right, AvaType.Long), AvaType.Long, IsUnchecked: true);
            return new HirBinary(HirBinaryOperator.Divide, bytes, size, AvaType.Long);
        }
        var sum = new HirBinary(ConvertOperator(operation), Operand(left), Operand(right), AvaType.Long, IsUnchecked: true);
        return new HirConversion(sum, pointer, IsUnchecked: true);

        HirExpression Typed(HirExpression value) => value.Type == AvaType.Null ? ConvertPointer(value, pointer) : value;

        HirExpression Operand(HirExpression value) => value.Type is PointerType
            ? Address(value, AvaType.Long)
            : new HirBinary(HirBinaryOperator.Multiply, ConvertToOffset(value, position), size, AvaType.Long, IsUnchecked: true);

        static HirExpression Address(HirExpression value, AvaType type) =>
            value.Type == AvaType.Never ? value : new HirConversion(value, type, IsUnchecked: true);
    }

    /// <summary>Converts a number to the member with that value, and panics if there is none.</summary>
    private HirSwitch BindEnumCast(HirExpression operand, EnumType type, int position)
    {
        RequireInteger(operand.Type, position);
        return ConvertToEnum(operand, type, CreateVariable("number", AvaType.FromScalar(type.Underlying), position));
    }

    /// <param name="number">A variable that nothing else uses.</param>
    public static HirSwitch ConvertToEnum(HirExpression operand, EnumType type, VariableSymbol number)
    {
        var underlying = number.Type;
        var tests = new List<HirExpression>();
        var values = type.Members.Select(member => member.Value).Order().ToArray();
        for (int start = 0, end; start < values.Length; start = end)
        {
            for (end = start + 1; end < values.Length && values[end] == values[end - 1] + 1;)
                end++;
            tests.Add(new HirBinary(
                HirBinaryOperator.And,
                Compare(HirBinaryOperator.GreaterEqual, values[start]),
                Compare(HirBinaryOperator.LessEqual, values[end - 1]),
                AvaType.Bool));
        }
        return new HirSwitch(
            new HirConversion(operand, underlying),
            [
                new HirSwitchArm(new HirAnyPattern(number), tests.Count == 0 ? null : AnyOf(0, tests.Count), new HirConversion(new HirVariable(number), type)),
                new HirSwitchArm(new HirAnyPattern(null), null, new HirPanic(PanicKind.NoEnumMember)),
            ],
            type);

        // As a tree, so that an enum with thousands of gaps does not become an expression of that depth.
        HirExpression AnyOf(int start, int count) => count == 1
            ? tests[start]
            : new HirBinary(HirBinaryOperator.Or, AnyOf(start, count / 2), AnyOf(start + count / 2, count - count / 2), AvaType.Bool);

        HirBinary Compare(HirBinaryOperator operation, Int128 value) =>
            new(operation, new HirVariable(number), CreateNumber(value, type.Underlying), AvaType.Bool);
    }

    /// <summary>The union that a case written without one belongs to, or null if there is no such case.</summary>
    private TypeDefinition? FindUnionOfCase(string name, int position)
    {
        var unions = symbols.Types.Names.FindUnionsWithCase(name, position);
        if (unions.Count > 1)
        {
            throw new CompilationException(
                $"'{name}' could be '{unions[0].Description}.{name}' or '{unions[1].Description}.{name}'. Write one of them.", position);
        }
        return unions.FirstOrDefault();
    }

    /// <summary>
    /// The union before a dot and its type arguments, or null. The arguments are null if they are left out,
    /// as in 'Option.Some(1)'.
    /// </summary>
    private (TypeDefinition Definition, IReadOnlyList<AvaType>? Arguments)? FindUnion(ExpressionSyntax syntax)
    {
        if (syntax is TypeExpression written)
            return ResolveType(written.Type) is UnionType type ? (type.Definition, type.Arguments) : null;
        return FindValueType(syntax) is { Syntax.Kind: DeclarationKind.Union } definition
            ? (definition, definition.Parameters.Count == 0 ? [] : null)
            : null;
    }

    /// <param name="typeArguments">Null if they are not known yet.</param>
    /// <param name="syntax">The values, or null if there are no parentheses.</param>
    private HirVariant BindCase(
        TypeDefinition definition,
        IReadOnlyList<AvaType>? typeArguments,
        string name,
        IReadOnlyList<ExpressionSyntax>? syntax,
        int position,
        FlowState flow)
    {
        var item = definition.Cases.FirstOrDefault(item => item.Name == name)
            ?? throw new CompilationException($"Union '{definition.Description}' has no case '{name}'.", position);
        RequireValueCount(item, syntax?.Count, position);
        var arguments = (syntax ?? []).Select(argument => BindArgument(argument, flow)).ToArray();
        if (definition.Parameters.Count == 0)
            typeArguments = [];
        if (typeArguments is null)
        {
            var inferred = new Dictionary<TypeParameterType, AvaType>(ReferenceEqualityComparer.Instance);
            foreach (var (parameterType, argument) in item.ParameterTypes.Zip(arguments))
                MatchTypes(parameterType, argument.Type, inferred);

            // The type that is expected decides if the values do not, or if they need different types.
            var isKnown = inferred.Count == definition.Parameters.Count && !arguments.Any(argument => ContainsUnresolved(argument.Type));
            if (isKnown && arguments.Length > 1)
            {
                var substitution = new Substitution(definition.Parameters, definition.Parameters.Select(parameter => inferred[parameter]).ToArray());
                isKnown = arguments.Zip(substitution.Apply(item.ParameterTypes)).All(pair => CanConvert(pair.First, pair.Second));
            }
            if (!isKnown)
            {
                var types = arguments.Select(argument => argument.Type).ToArray();
                return new HirVariant(new UnresolvedUnionType(item, types), item, Combine(arguments, types));
            }
            typeArguments = definition.Parameters.Select(parameter => inferred[parameter]).ToArray();
            symbols.Types.CheckArguments(definition.Parameters, typeArguments, position);
        }
        var union = (UnionType)definition.Instantiate(typeArguments);
        var parameterTypes = union.Substitution().Apply(item.ParameterTypes);
        arguments = ConvertArguments(arguments, parameterTypes, syntax ?? []);
        CheckHiddenTasks(item.ParameterTypes, union.Substitution(), arguments, syntax ?? []);
        return new HirVariant(union, item, Combine(arguments, parameterTypes));

        static HirExpression? Combine(HirExpression[] values, AvaType[] types) => values.Length switch
        {
            0 => null,
            1 => values[0],
            _ => new HirTuple(values, new TupleType(types)),
        };
    }

    /// <param name="count">How many values are written, or null if there are no parentheses.</param>
    private static void RequireValueCount(UnionCase item, int? count, int position)
    {
        var expected = item.ParameterTypes.Count;
        if (count is null ? expected == 0 : count == expected && expected != 0)
            return;
        throw new CompilationException(
            expected == 0 ? $"'{item.Name}' has no values, so leave out the parentheses."
                : $"'{item.Name}' takes {expected} value{(expected == 1 ? "" : "s")}, as in '{item.Describe(item.ParameterTypes)}'{(count is null ? "" : $", not {count}")}.",
            position);
    }

    private HirCasePattern BindCasePattern(
        TypeSyntax? place, string name, IReadOnlyList<PatternSyntax>? values, int position, AvaType valueType, FlowState flow)
    {
        if (valueType is not UnionType union)
            throw new CompilationException($"A value of type '{valueType}' is never '{name}'.", position);

        // As in 'Option.Some(1)', the type arguments may be left out.
        var definition = place is NamedTypeSyntax { Arguments.Count: 0 } named && !typeScope.ContainsKey(named.Name)
            ? symbols.Types.Names.Find(named.Name, named.Position)
            : null;
        var type = place is null || definition is not null ? null : ResolveType(place);
        if ((definition ?? union.Definition) != union.Definition || (type ?? union) != union)
            throw new CompilationException($"A value of type '{union}' is never '{definition?.Description ?? $"{type}"}.{name}'.", position);
        var item = union.Definition.Cases.FirstOrDefault(item => item.Name == name)
            ?? throw new CompilationException($"A value of type '{union}' is never '{name}'.", position);

        // The value of Ok() is '()', which the pattern can leave out.
        if (values is { Count: 0 } && item.ParameterTypes.Count == 1)
            values = [new TypePatternSyntax(new KeywordTypeSyntax(AvaType.Unit, position), position)];
        RequireValueCount(item, values?.Count, position);
        var payloadType = union.PayloadOf(item)?.Type;
        return new HirCasePattern(union, item, values switch
        {
            null or [] => null,
            [var value] => BindPattern(value, payloadType!, flow),
            _ => BindPattern(new TuplePatternSyntax(values, position), payloadType!, flow),
        });
    }

    private HirExpression BindPropagate(PropagateExpression syntax, FlowState flow)
    {
        var operand = BindExpression(syntax.Operand, flow);
        if (operand.Type == AvaType.Never)
            return operand;
        if (operand.Type is not UnionType source || !(source.IsOption || source.IsResult))
            throw new CompilationException($"'?' needs an Option or a Result, not '{operand.Type}'.", syntax.Position);
        if (lambdas.Count != 0 && inferredReturns is not null)
            return new HirPropagate(operand, source.Arguments[0], source);
        if (callable is not FunctionSymbol && lambdas.Count == 0)
            throw new CompilationException("'?' can only be used in a function, because it may return from it.", syntax.Position);
        if (returnType is not UnionType target || target.Definition != source.Definition)
        {
            throw new CompilationException(
                $"'?' on '{source}' needs a function that returns {(source.IsOption ? "an Option" : "a Result")}, not '{returnType}'.",
                syntax.Position);
        }
        if (!source.IsOption && source.Arguments[1] != target.Arguments[1])
        {
            throw new CompilationException(
                $"'?' cannot return an error of type '{source.Arguments[1]}' from a function whose error type is '{target.Arguments[1]}'.",
                syntax.Position);
        }
        return new HirPropagate(operand, source.Arguments[0], target);
    }

    private HirExpression BindIs(IsExpression test, FlowState flow)
    {
        var operand = BindValue(test.Operand, flow);
        if (operand.Type == AvaType.Never)
            return operand;
        RequireComputable(operand.Type, test.Operand.Position);

        // Testing a narrowed value again is allowed, and binds it as what it was declared to be.
        // As with 'var' declarations, the flow state remembers that it is not null.
        var isNarrowed = operand is HirNonNull;
        if (operand is HirNonNull narrowed)
            operand = narrowed.Operand;
        var pattern = BindPattern(test.Pattern, operand.Type, flow);
        if (isNarrowed && pattern is HirAnyPattern { Variable: { } variable })
            nonNullPatternVariables.Add(variable.Id);
        return new HirIs(operand, pattern);
    }

    private HirExpression BindSwitch(SwitchExpression syntax, FlowState flow)
    {
        var operand = BindValue(syntax.Operand, flow);
        if (operand.Type == AvaType.Never)
            return operand;
        if (ContainsUnresolved(operand.Type))
            throw new CompilationException($"Cannot tell the type of '{operand.Type}' here.", syntax.Operand.Position);

        // Cases after an unconditional 'null' case are about the value without null.
        var remainingFlow = flow.Clone();
        var valueType = operand.Type;
        var unconditional = new List<HirPattern>();
        var arms = new List<HirSwitchArm>();
        foreach (var arm in syntax.Arms)
        {
            var armFlow = remainingFlow.Clone();
            scopes.Add(new Dictionary<string, VariableSymbol>(StringComparer.Ordinal));
            var pattern = BindPattern(arm.Pattern, valueType, armFlow);
            if (SwitchCoverage.IsRedundant(unconditional, pattern, operand.Type))
                throw new CompilationException("This case can never be reached, because earlier ones match everything that it does.", arm.Position);
            armFlow.Add(FindFacts(pattern, operand));
            HirExpression? guard = null;
            if (arm.Guard is not null)
            {
                guard = BindExpression(arm.Guard, armFlow);
                RequireType(guard.Type, AvaType.Bool, arm.Guard.Position);
                armFlow.Add(FindFacts(guard).WhenTrue);
            }
            arms.Add(new HirSwitchArm(pattern, guard, BindArgument(arm.Value, armFlow)));
            scopes.RemoveAt(scopes.Count - 1);

            if (guard is not null)
                continue;
            unconditional.Add(pattern);
            if (pattern is HirNullPattern { IsNull: true })
            {
                valueType = ((NullableType)operand.Type).Element;
                if (FindStablePath(operand) is { } path)
                    remainingFlow.AddNonNull([path]);
            }
        }
        if (SwitchCoverage.FindMissing(unconditional, operand.Type) is { } missing)
        {
            throw new CompilationException(missing == "_"
                ? $"This does not cover every '{operand.Type}'. Add a case for '_'."
                : $"This does not cover every '{operand.Type}'. For example, '{missing}' is missing.", syntax.Position);
        }

        var values = arms.Select(arm => arm.Value).ToArray();
        var common = FindCommonType(values);
        return common == AvaType.Never
            ? new HirSwitch(operand, arms, AvaType.Never)
            : ConvertSwitch(new HirSwitch(operand, arms, new UnresolvedSwitchType(values.Select(value => value.Type).ToArray())), common, syntax.Position);
    }

    /// <summary>The type of one of the values that the others convert to, or null if there is none.</summary>
    private static AvaType? FindCommonType(IReadOnlyList<HirExpression> values)
    {
        var types = values.Select(value => value.Type).Where(type => type != AvaType.Never).Distinct().ToArray();
        return types.Length == 0
            ? AvaType.Never
            : types.FirstOrDefault(type => !ContainsUnresolved(type) && values.All(value => CanConvert(value, type)));
    }

    private HirExpression BindInvoke(
        HirExpression target, ExpressionSyntax targetSyntax, IReadOnlyList<ExpressionSyntax> argumentSyntax, int position, FlowState flow)
    {
        if (target.Type == AvaType.Never)
            return target;
        RequireNonNull(target, targetSyntax);
        if (target.Type is not FunctionType function)
            throw new CompilationException($"A value of type '{target.Type}' cannot be called.", position);
        if (argumentSyntax.Count != function.Parameters.Count)
        {
            throw new CompilationException(
                $"A function of type '{function}' expects {function.Parameters.Count} arguments, not {argumentSyntax.Count}.", position);
        }
        var arguments = ConvertArguments(
            argumentSyntax.Select(argument => BindArgument(argument, flow)).ToArray(), function.Parameters, argumentSyntax);
        var plain = function.Plain;
        return new HirDispatchedCall(
            plain, BuiltIn.Invoke, [ConvertTo(target, plain, position), .. arguments], [plain, .. function.Parameters], function.ReturnType);
    }

    private AvaType FindLambdaReturn(HirUnboundLambda lambda, IReadOnlyList<AvaType> parameterTypes)
    {
        AvaType[] types = [.. lambdas.SelectMany(scope => scope.ParameterTypes), .. parameterTypes];
        if (!lambdaReturns.TryGetValue(lambda.Syntax, out var known))
            lambdaReturns.Add(lambda.Syntax, known = []);
        if (known.Find(entry => entry.ParameterTypes.SequenceEqual(types)).ReturnType is { } found)
            return found;
        var type = BindLambda(lambda, parameterTypes, null).ReturnType;
        known.Add((types, type));
        return type;
    }

    /// <summary>Binds the body of a lambda for certain parameter types.</summary>
    /// <param name="wantedReturn">What it must return, or null to find that out, which returns only the type.</param>
    private (HirLambda? Lambda, AvaType ReturnType) BindLambda(
        HirUnboundLambda lambda, IReadOnlyList<AvaType> parameterTypes, AvaType? wantedReturn)
    {
        var syntax = lambda.Syntax;
        var (savedReturnType, savedIsConstructor, savedLoops, savedReturns, savedScopes) = (returnType, isConstructor, loops, inferredReturns, scopes);
        var (savedIsAsync, savedIsFixed) = (isAsync, isFixed);
        var taskType = wantedReturn;
        if (syntax.IsAsync && wantedReturn is not null)
        {
            if (!TaskRules.IsTask(wantedReturn))
                throw new CompilationException($"An async lambda returns a task, but this one must return '{wantedReturn}'.", syntax.Position);
            wantedReturn = TaskRules.ResultOf(wantedReturn);
        }
        (isAsync, isFixed) = (syntax.IsAsync, false);
        // Whether arithmetic is checked in a lambda does not depend on the expression that it is part of.
        var wasUnchecked = isUnchecked;
        isUnchecked = false;
        returnType = wantedReturn ?? AvaType.Unit;
        isConstructor = false;
        loops = new Stack<LoopState>();
        inferredReturns = wantedReturn is null ? [] : null;
        var scope = new LambdaScope(parameterTypes);
        lambdas.Add(scope);
        scopes = [.. lambda.Scopes, new Dictionary<string, VariableSymbol>(StringComparer.Ordinal)];

        // By the time it runs, the variables around it may have changed.
        var flow = lambda.Flow.Clone();
        flow.CanContinue = true;
        foreach (var variable in variables.Values.Where(variable => known.Reassigned.Contains(variable.Position)))
            flow.ForgetNullState(variable.Id);

        // Even a readonly field may, if the constructor of its object is still running.
        flow.ForgetFields();

        var ownParameters = new List<VariableSymbol>();
        foreach (var (parameter, type) in syntax.Parameters.Zip(parameterTypes))
        {
            var variable = parameter.Name == "_"
                ? CreateVariable("_", type, parameter.Position)
                : DeclareVariable(parameter.Name, type, parameter.Position);
            ownParameters.Add(variable);
            flow.Assign(variable.Id, 0, type);
        }

        IReadOnlyList<HirStatement> body;
        if (syntax.Value is not null && wantedReturn == AvaType.Unit && Parser.CanBeStatement(syntax.Value))
            body = BindStatements([new ExpressionStatement(syntax.Value, syntax.Value.Position)], flow);
        else if (syntax.Value is not null)
            body = BindStatements([new ReturnStatement(syntax.Value, syntax.Value.Position)], flow);
        else
            body = BindStatements(syntax.Body!, flow);
        var canFinish = flow.CanContinue;
        var returns = inferredReturns;

        lambdas.RemoveAt(lambdas.Count - 1);
        isUnchecked = wasUnchecked;
        (isAsync, isFixed) = (savedIsAsync, savedIsFixed);
        (returnType, isConstructor, loops, inferredReturns, scopes) = (savedReturnType, savedIsConstructor, savedLoops, savedReturns, savedScopes);

        if (wantedReturn is null)
        {
            if (canFinish)
                returns!.Add(new HirUnit());
            var result = FindCommonType(returns!) ?? throw new CompilationException(
                "Cannot tell what this lambda returns. Give the call its type arguments.", syntax.Position);
            return (null, syntax.IsAsync && result != AvaType.Never ? symbols.Types.Names.FindMarked(LanguageTypes.Task, syntax.Position).Instantiate([result]) : result);
        }
        if (canFinish && wantedReturn != AvaType.Unit)
            throw new CompilationException($"This lambda must return '{wantedReturn}' on every path.", syntax.Position);
        if (isConstructor && scope.Captures.Contains(thisSymbol!))
        {
            if (!IsClass)
                throw new CompilationException("A lambda in the constructor of a struct cannot use 'this' or its members.", syntax.Position);
            RequireAssigned(new HirVariable(thisSymbol!), new ThisExpression(syntax.Position), lambda.Flow);
        }

        var functionType = new FunctionType(parameterTypes, taskType!);
        var symbol = new LambdaSymbol(callable, functionType, syntax.Position);
        var self = new VariableSymbol(nextVariableId++, "closure", new ClosureType(symbol, symbol.AllParameters));
        var bound = new HirFunction(symbol, wantedReturn, [self, .. ownParameters], body, syntax.Position) { Captures = scope.Captures };
        symbol.Function = syntax.IsAsync ? CreateAsync(bound, taskType!, ownParameters) : bound;
        return (new HirLambda(new MethodReference(symbol, symbol.AllParameters), scope.Captures, functionType), taskType!);
    }

    /// <summary>Converts the value of each arm. Without a type, the switch stays unresolved.</summary>
    private HirSwitch ConvertSwitch(HirSwitch choice, AvaType? type, int position) => type is null
        ? choice
        : new HirSwitch(
            choice.Operand,
            choice.OriginalArms.Select(arm => arm with { Value = ConvertTo(arm.Value, type, position) }).ToArray(),
            type) { OriginalArms = choice.OriginalArms };

    private static HirPattern BindComparePattern(ComparePatternSyntax syntax, AvaType valueType)
    {
        if (valueType is PointerType)
            throw new CompilationException("Patterns cannot test a pointer. Compare it with '==' instead.", syntax.Position);
        if (syntax.Literal is NullExpression)
        {
            if (valueType is not NullableType)
                throw new CompilationException($"A value of type '{valueType}' is never null.", syntax.Position);
            return new HirNullPattern(syntax.Operator == BinaryOperator.Equal);
        }
        if (syntax.Literal is StringExpression text)
        {
            if (valueType != AvaType.String && valueType is not NullableType { Element: StringType })
                throw new CompilationException($"A value of type '{valueType}' is never a string.", syntax.Position);
            return new HirComparePattern(valueType, HirBinaryOperator.Equal, new HirString(text.Text), null);
        }

        var literal = (LiteralExpression)syntax.Literal;
        Int128 number = literal.Value;
        if (syntax.IsNegative)
            number = -number;
        if (valueType.IsFloat)
            throw new CompilationException("Patterns cannot test for a floating-point number. Use 'when' and a comparison.", syntax.Position);
        var isMatch = literal.Type == ScalarType.Bool
            ? valueType == AvaType.Bool
            : valueType.IsNumeric && ((literal.Type == ScalarType.Int && valueType != AvaType.Char) || CanConvert(AvaType.FromScalar(literal.Type), valueType));
        if (!isMatch)
        {
            var found = literal.Type == ScalarType.Bool ? "'bool'" : literal.Type == ScalarType.Char ? "a character" : "a number";
            throw new CompilationException(
                valueType.IsNumeric && literal.Type != ScalarType.Bool
                    ? $"Expected '{valueType}', found '{AvaType.FromScalar(literal.Type)}'."
                    : $"A value of type '{valueType}' is never {found}.", syntax.Position);
        }
        if (valueType.IsNumeric)
        {
            var (minimum, maximum) = valueType.Primitive!.Value.IntegerRange();
            if (number < minimum || number > maximum)
                throw new CompilationException($"'{number}' does not fit in '{valueType}'.", syntax.Position);
        }
        var constant = CreateNumber(number, valueType.Primitive!.Value);
        return new HirComparePattern(valueType, ConvertOperator(syntax.Operator), constant, number);
    }

    private HirMembersPattern BindMembersPattern(MembersPatternSyntax syntax, AvaType valueType, FlowState flow)
    {
        var type = syntax.Type is not null ? ResolveType(syntax.Type)
            : valueType is NullableType nullable ? nullable.Element
            : valueType;
        if (valueType != type && syntax.Type is not null)
            CheckTypeTest(valueType, type, syntax.Position);

        // The members are read from a variable, which has a name that programs cannot use if they give none.
        var name = syntax.Name is null or "_" ? $"value {nextVariableId}" : syntax.Name;
        var variable = DeclareVariable(name, type, syntax.Position);
        HirPattern head = valueType == type ? new HirAnyPattern(variable) : new HirTypePattern(valueType, type, variable);
        var memberFlow = flow.Clone();
        memberFlow.Assign(variable.Id, 0, type);
        var members = new List<(HirExpression, HirPattern)>();
        foreach (var (memberName, pattern, position) in syntax.Members)
        {
            var value = BindExpression(new MemberExpression(new NameExpression(name, position), memberName, position), memberFlow);
            members.Add((value, BindPattern(pattern, value.Type, memberFlow)));
        }
        return new HirMembersPattern(head, variable, members);
    }

    private HirPattern BindPattern(PatternSyntax syntax, AvaType valueType, FlowState flow)
    {
        switch (syntax)
        {
            case CasePatternSyntax pattern:
                return BindCasePattern(pattern.Union, pattern.Name, pattern.Values, pattern.Position, valueType, flow);
            case TypePatternSyntax { Type: NamedTypeSyntax { Arguments.Count: 0 } named } when IsCase(named.Name, named.Position):
                return BindCasePattern(null, named.Name, null, named.Position, valueType, flow);
            case TuplePatternSyntax pattern:
            {
                var types = MatchTuple(pattern.Elements.Count, valueType, pattern.Position);
                return new HirTuplePattern(
                    (TupleType)valueType,
                    pattern.Elements.Select((element, index) => BindPattern(element, types[index], flow)).ToArray());
            }
            case ComparePatternSyntax pattern:
                return BindComparePattern(pattern, valueType);
            case MembersPatternSyntax pattern:
                return BindMembersPattern(pattern, valueType, flow);
            case EnumPatternSyntax { Type: NamedTypeSyntax place } pattern when
                !typeScope.ContainsKey(place.Name) && symbols.Types.Names.Find(place.Name, place.Position) is null &&
                symbols.Types.Names.Find($"{place.Name}.{pattern.Name}", place.Position) is not null:
                return BindPattern(new TypePatternSyntax(place with { Name = $"{place.Name}.{pattern.Name}" }, place.Position), valueType, flow);
            case EnumPatternSyntax pattern when valueType is UnionType:
                return BindCasePattern(pattern.Type, pattern.Name, null, pattern.Position, valueType, flow);
            case EnumPatternSyntax pattern:
            {
                var type = ResolveType(pattern.Type);
                if (type is not EnumType enumType)
                    throw new CompilationException($"'{type}' is not an enum, so '{type}.{pattern.Name}' is not a pattern.", pattern.Type.Position);
                var member = FindMember(enumType, pattern.Name, pattern.Position);
                if (valueType != type)
                    throw new CompilationException($"A value of type '{valueType}' is never '{type}.{pattern.Name}'.", pattern.Type.Position);
                return new HirComparePattern(type, HirBinaryOperator.Equal, CreateNumber(member.Value, enumType.Underlying), member.Value);
            }
            case NamePatternSyntax { Type: VarTypeSyntax } pattern:
                return new HirAnyPattern(pattern.Name == "_" ? null : DeclareVariable(pattern.Name, valueType, pattern.Position));
            case NamePatternSyntax pattern:
            {
                var type = ResolveType(pattern.Type);
                CheckTypeTest(valueType, type, pattern.Type.Position);
                var variable = pattern.Name == "_" ? null : DeclareVariable(pattern.Name, type, pattern.Position);
                return valueType == type ? new HirAnyPattern(variable) : new HirTypePattern(valueType, type, variable);
            }
            case TypePatternSyntax pattern:
            {
                var type = ResolveType(pattern.Type);
                CheckTypeTest(valueType, type, pattern.Position);
                return valueType == type ? new HirAnyPattern(null) : new HirTypePattern(valueType, type, null);
            }
            default:
                throw new InvalidOperationException($"Unknown pattern {syntax.GetType().Name}.");
        }

        // The cases of the value's own union come first. Others are never right, but the error should say why.
        bool IsCase(string name, int position) => valueType is UnionType union
            ? union.Definition.Cases.Any(item => item.Name == name)
            : !typeScope.ContainsKey(name) && symbols.Types.Names.Find(name, position) is null &&
                symbols.Types.Names.FindUnionsWithCase(name, position).Count != 0;
    }

    /// <summary>Rejects tests whose result is known, except that anything of the type itself matches.</summary>
    private static void CheckTypeTest(AvaType valueType, AvaType target, int position)
    {
        if (target is NullableType)
            throw new CompilationException($"Test for '{((NullableType)target).Element}' instead; a type test never matches null.", position);
        var source = valueType is NullableType nullable ? nullable.Element : valueType;
        var isKnown = source != target && (source.SelfAndBases().Contains(target) || source.FindInterfaces().Contains(target));
        var isPossible = source == target || (!isKnown && (source, target) switch
        {
            // An object of some class could implement both, and a type parameter could stand for anything.
            (InterfaceType, InterfaceType or TypeParameterType) => true,

            // A class derived from the one that is known could implement the interface.
            (InterfaceType, ClassType { Definition.Syntax.IsSealed: false }) => true,
            (ClassType { Definition.Syntax.IsSealed: false }, InterfaceType or TypeParameterType) => true,
            (InterfaceType, ClassType or StructType) => target.FindInterfaces().Any(candidate => CouldBeSame(candidate, source)),
            (ClassType, ClassType) => target.SelfAndBases().Any(candidate => CouldBeSame(candidate, source)),
            _ => false,
        });
        if (isKnown && target is ClassType)
        {
            throw new CompilationException(
                $"Class '{source}' always derives from '{target}', so there is nothing to test. Convert the value instead.", position);
        }
        if (isKnown)
        {
            throw new CompilationException(
                $"Type '{source}' always implements '{target}', so there is nothing to test. Convert the value instead.", position);
        }
        if (!isPossible && source is TypeParameterType)
            throw new CompilationException($"'is' cannot test a value of type parameter '{source}', only one of an interface type.", position);
        if (!isPossible)
            throw new CompilationException($"A value of type '{valueType}' is never '{target}'.", position);

        // Type arguments that differ here may turn out the same once type parameters are known.
        static bool CouldBeSame(AvaType left, AvaType right) => left == right ||
            (((IDeclaredType)left).Definition == ((IDeclaredType)right).Definition && (IsOpen(left) || IsOpen(right)));

        static bool IsOpen(AvaType type) => type.Contains(part => part is TypeParameterType);
    }

    private HirExpression BindMethodCall(MethodCallExpression call, FlowState flow)
    {
        if (FindUnion(call.Target) is var (definition, unionArguments))
            return BindCase(definition, unionArguments, call.Name, call.Arguments, call.Position, flow);

        // A type before the dot selects a static function, unless a variable or field hides it.
        if (FindType(call.Target) is { } type)
        {
            if (symbols.FindFunction(type, call.Name, owner.Definition) is not var (function, functionOwner))
            {
                if (FindStaticField(type, call.Name) is not null || FindProperty(type, call.Name, call.Position) is not (null, null))
                {
                    var member = new MemberExpression(call.Target, call.Name, call.Position);
                    return BindInvoke(BindExpression(member, flow), member, call.Arguments, call.Position, flow);
                }
                throw new CompilationException($"Type '{type}' has no function '{call.Name}'.", call.Position);
            }
            if (!function.Syntax.IsStatic)
                throw new CompilationException($"Function '{call.Name}' needs an instance of '{type}'.", call.Position);
            return BindCall(function, functionOwner, null, call.TypeArguments, call.Arguments, call.Position, flow);
        }

        if (call.Target is NameExpression { Name: BuiltIn.Atomic } && !IsValue(BuiltIn.Atomic))
            return BindAtomic(call, flow);
        if (call.Target is BaseExpression)
            return BindBaseMethodCall(call, flow);
        var target = BindExpression(call.Target, flow);
        if (target.Type == AvaType.Never)
            return target;
        if (call.Name == "ToString" && (target.Type.Primitive is not null || target.Type.WithoutNull() == AvaType.String))
        {
            if (call.Arguments.Count != 0)
                throw new CompilationException("ToString() does not take arguments.", call.Position);
            return ConvertToText(target, call.Target, flow);
        }
        if (call.Name == "GetHashCode")
        {
            if (call.Arguments.Count != 0)
                throw new CompilationException("GetHashCode() does not take arguments.", call.Position);
            if (!target.Type.IsEquatable)
                throw new CompilationException($"Type '{target.Type}' cannot be hashed because it has no equality.", call.Position);
            return new HirHashCode(target);
        }

        // Members of the type itself come first, whatever the value might be.
        var own = TryFindMethod(target.Type.WithoutNull(), call.Name, call.Position);
        var hasOwn = (own is var (found, _) && !found.Syntax.IsStatic && CanAccess(found.Owner, found.Syntax.Access, target.Type.WithoutNull())) || HasMember(target.Type, call.Name, call.Position);
        if (!hasOwn && FindExtension(call.Name, target.Type, call.Arguments.Count + 1, call.Position) is { } extension)
        {
            return BindCall(
                extension, extension.Owner.Instantiate([]), null, call.TypeArguments, [call.Target, .. call.Arguments], call.Position, flow, extended: target);
        }
        if (!hasOwn && FindExtension(PropertyNames.Getter(call.Name), target.Type, 1, call.Position) is not null)
        {
            var member = new MemberExpression(call.Target, call.Name, call.Position);
            return BindInvoke(BindMember(target, member, flow), member, call.Arguments, call.Position, flow);
        }
        RequireNonNull(target, call.Target);
        if (own is null && (FindField(target.Type, call.Name) is not null || FindProperty(target.Type, call.Name, call.Position) is not (null, null)))
        {
            var member = new MemberExpression(call.Target, call.Name, call.Position);
            return BindInvoke(BindMember(target, member, flow), member, call.Arguments, call.Position, flow);
        }
        var (method, methodOwner) = FindMethod(target.Type, call.Name, call.Position);
        if (method.Syntax.IsStatic)
        {
            throw new CompilationException(
                $"Function '{call.Name}' is static; call it as '{target.Type}.{call.Name}'.", call.Position);
        }
        return BindCall(method, methodOwner, target, call.TypeArguments, call.Arguments, call.Position, flow);
    }

    /// <summary>Binds an operation on a field that no other thread can interrupt (D198).</summary>
    private HirRuntimeCall BindAtomic(MethodCallExpression call, FlowState flow)
    {
        RequireUnsafe($"'{BuiltIn.Atomic}'", call.Position);
        var (count, usage) = call.Name switch
        {
            "Exchange" => (2, "Exchange(field, value)"),
            "CompareExchange" => (3, "CompareExchange(field, expected, value)"),
            _ => throw new CompilationException($"'{BuiltIn.Atomic}' has only the functions 'Exchange' and 'CompareExchange', not '{call.Name}'.", call.Position),
        };
        if (call.Arguments.Count != count || call.TypeArguments.Count != 0)
            throw new CompilationException($"This must be '{BuiltIn.Atomic}.{usage}'.", call.Position);
        if (BindExpression(call.Arguments[0], flow) is not HirObjectField { Field.Declaration.IsReadonly: false } access ||
            access.Type != AvaType.Int && access.Type != AvaType.Long)
        {
            throw new CompilationException(
                $"The first argument of '{BuiltIn.Atomic}.{call.Name}' must be a field of an object that has type 'int' or 'long' and is not readonly.", call.Arguments[0].Position);
        }
        var syntax = call.Arguments.Skip(1).ToArray();
        var values = ConvertArguments(
            syntax.Select(value => BindValue(value, flow)).ToArray(), Enumerable.Repeat(access.Type, count - 1).ToArray(), syntax);
        return new HirRuntimeCall(
            (count == 2 ? "ava_atomic_exchange" : "ava_atomic_compare_exchange") + (access.Type == AvaType.Long ? "_long" : ""),
            [access.Target, new HirFieldOffset(access.Target.Type, access.Field), .. values],
            count == 2 ? access.Type : AvaType.Bool);
    }

    /// <summary>Calls the version of a method that the base class has, whatever overrides it.</summary>
    private HirExpression BindBaseMethodCall(MethodCallExpression call, FlowState flow)
    {
        var self = BindThis(call.Position, flow, "'base'");
        if ((owner.Type as ClassType)?.BaseType is not { } baseType)
            throw new CompilationException($"'{owner.Type}' has no base class.", call.Position);
        if (symbols.FindFunction(baseType, call.Name, owner.Definition) is not var (method, methodOwner))
            throw new CompilationException($"Type '{baseType}' has no method '{call.Name}'.", call.Position);
        if (method.Syntax.IsStatic)
            throw new CompilationException($"Function '{call.Name}' is static; call it as '{methodOwner}.{call.Name}'.", call.Position);
        if (method.IsAbstract)
            throw new CompilationException($"'{methodOwner}.{call.Name}' is abstract, so there is nothing to call.", call.Position);
        return BindCall(method, methodOwner, self, call.TypeArguments, call.Arguments, call.Position, flow, isBaseCall: true);
    }

    private (FunctionSymbol Method, AvaType Owner) FindMethod(AvaType type, string name, int position) =>
        TryFindMethod(type, name, position) ?? throw new CompilationException($"Type '{type}' has no method '{name}'.{SuggestExtension(name, type, position)}", position);

    private ((FunctionSymbol Method, AvaType Owner)? Getter, (FunctionSymbol Method, AvaType Owner)? Setter) FindProperty(
        AvaType type, string name, int position) =>
        (TryFindMethod(type, PropertyNames.Getter(name), position), TryFindMethod(type, PropertyNames.Setter(name), position));

    /// <summary>
    /// Binds a read of a property, or designates one to be assigned. Returns null if there is no such property.
    /// </summary>
    /// <param name="self">The object, or null for the current one or a static property.</param>
    private HirExpression? BindProperty(
        AvaType type, string name, HirExpression? self, bool isStatic, bool isTarget, int position, FlowState flow, bool isBaseCall = false,
        IReadOnlyList<ExpressionSyntax>? indexes = null)
    {
        indexes ??= [];
        var (getter, setter) = FindProperty(type, name, position);
        if ((getter ?? setter) is not var (any, _))
            return null;
        if (any.Syntax.IsStatic && self is not null)
            throw new CompilationException($"Property '{name}' is static; use it as '{type}.{name}'.", position);
        if (!any.Syntax.IsStatic && isStatic)
            throw new CompilationException($"Property '{name}' needs an instance of '{type}'.", position);

        // A constructor uses the field of an automatic property itself, so it can assign one that has no setter.
        var isThis = !any.Syntax.IsStatic && !isBaseCall && (self is null || (self is HirVariable variable && variable.Variable == thisSymbol));
        var isAutomatic = any.Owner.Syntax.Properties.Any(property => property.Name == name && property.IsAutomatic);
        if (isThis && isConstructor && isAutomatic && any.Owner == owner.Definition)
        {
            RequireThisAccess(position, $"Property '{name}'");
            return ThisField(FindField(owner.Type, PropertyNames.Field(name))!);
        }
        if ((isTarget ? setter : getter) is not var (accessor, accessorOwner))
        {
            throw new CompilationException(isTarget
                ? $"{PropertyNames.Describe(name)} of '{type}' has no setter{(isAutomatic ? ", so only its constructor can assign it" : "")}."
                : $"{PropertyNames.Describe(name)} of '{type}' has no getter.", position);
        }
        if (isThis)
            self = BindThis(position, flow, PropertyNames.Describe(name));
        if (!isTarget)
            return BindCall(accessor, accessorOwner, self, [], indexes, position, flow, isBaseCall);

        RequireAccess($"The setter of property '{name}'", accessor.Owner, accessor.Syntax.Access, self?.Type, accessorOwner, position);
        RequireSafeCall(accessor, position);
        var declared = (IDeclaredType)accessorOwner;
        var parameterTypes = declared.Substitution().Apply(accessor.ParameterTypes);
        var propertyType = parameterTypes[^1];
        if (indexes.Count != parameterTypes.Length - 1)
            throw new CompilationException($"The indexer takes {parameterTypes.Length - 1} values, not {indexes.Count}.", position);
        var values = ConvertArguments(indexes.Select(index => BindArgument(index, flow)).ToArray(), parameterTypes, indexes);
        CheckHiddenTasks(accessor.ParameterTypes, declared.Substitution(), values, indexes);
        if (TaskRules.HidesTask(accessor.ParameterTypes[^1], declared.Substitution()))
            throw TaskRules.CreateHiddenError(accessor.ParameterTypes[^1], declared.Substitution(), position);
        var call = CreateCall(
            new MethodReference(accessor, declared.Arguments),
            accessorOwner,
            self is null ? values : [self, .. values],
            self is null ? parameterTypes : [self.Type, .. parameterTypes],
            AvaType.Unit,
            isBaseCall);
        return new HirProperty(call, propertyType);
    }

    private HirExpression BindIndexAccess(IndexExpression syntax, FlowState flow, bool isTarget)
    {
        if (syntax.Target is BaseExpression)
            return BindBaseProperty(PropertyNames.Indexer, syntax.Indexes, syntax.Position, flow, isTarget);
        var target = BindExpression(syntax.Target, flow);
        if (target.Type == AvaType.Never)
            return target;
        if (target.Type is PointerType pointer && syntax.Indexes is [var offset])
        {
            RequirePointee(pointer, syntax.Position);
            return new HirDereference(target, ConvertToOffset(BindExpression(offset, flow), offset.Position), pointer.Element);
        }
        var elementType = target.Type.WithoutNull() == AvaType.String ? AvaType.Byte : ElementType(target.Type.WithoutNull());
        if (elementType is not null && syntax.Indexes is [var element])
        {
            RequireNonNull(target, syntax.Target);
            return new HirElementAccess(target, BindIndex(element, flow), elementType);
        }
        if (!HasMember(target.Type, PropertyNames.Indexer, syntax.Position) &&
            BindExtensionProperty(target, syntax.Target, PropertyNames.Indexer, syntax.Indexes, isTarget, syntax.Position, flow) is { } extension)
            return extension;
        RequireNonNull(target, syntax.Target);
        return BindProperty(target.Type, PropertyNames.Indexer, target, isStatic: false, isTarget, syntax.Position, flow, indexes: syntax.Indexes)
            ?? throw new CompilationException(
                $"Type '{target.Type}' cannot be indexed{(elementType is null ? "" : $" with {syntax.Indexes.Count} values")}.{SuggestExtension(PropertyNames.Getter(PropertyNames.Indexer), target.Type, syntax.Position)}",
                syntax.Position);
    }

    /// <summary>
    /// Whether a type has a member of its own that can be used here, so that no extension can take its place.
    /// </summary>
    private bool HasMember(AvaType type, string name, int position)
    {
        type = type.WithoutNull();
        return (FindField(type, name) is { } field && CanAccess(field.Declaration.Owner, field.Declaration.Access, type)) ||
            (FindProperty(type, name, position) is var (getter, setter) && (IsUsable(getter) || IsUsable(setter)));

        bool IsUsable((FunctionSymbol Method, AvaType Owner)? found) =>
            found is var (method, _) && !method.Syntax.IsStatic && CanAccess(method.Owner, method.Syntax.Access, type);
    }

    /// <summary>Uses the version of a property or indexer that the base class has, whatever overrides it.</summary>
    private HirExpression BindBaseProperty(string name, IReadOnlyList<ExpressionSyntax> indexes, int position, FlowState flow, bool isTarget)
    {
        var self = BindThis(position, flow, "'base'");
        var baseType = (owner.Type as ClassType)?.BaseType
            ?? throw new CompilationException($"'{owner.Type}' has no base class.", position);
        var (getter, setter) = FindProperty(baseType, name, position);
        if ((isTarget ? setter : getter) is { Method.IsAbstract: true })
        {
            throw new CompilationException(
                $"{(name == PropertyNames.Indexer ? $"The indexer of '{baseType}'" : $"'{baseType}.{name}'")} is abstract, so there is nothing to call.", position);
        }
        return BindProperty(baseType, name, self, isStatic: false, isTarget, position, flow, isBaseCall: true, indexes)
            ?? throw new CompilationException(
                name == PropertyNames.Indexer ? $"Type '{baseType}' cannot be indexed." : $"Type '{baseType}' has no property '{name}'.", position);
    }

    /// <summary>Reads an extension property or indexer, or designates one to be assigned. Returns null if there is none.</summary>
    private HirExpression? BindExtensionProperty(
        HirExpression target,
        ExpressionSyntax syntax,
        string name,
        IReadOnlyList<ExpressionSyntax> indexes,
        bool isTarget,
        int position,
        FlowState flow)
    {
        var getter = FindExtension(PropertyNames.Getter(name), target.Type, indexes.Count + 1, position);
        var setter = FindExtension(PropertyNames.Setter(name), target.Type, indexes.Count + 2, position);
        if (getter is null && setter is null)
            return null;
        if ((isTarget ? setter : getter) is not { } accessor)
            throw new CompilationException($"{PropertyNames.Describe(name)} of '{target.Type}' has no {(isTarget ? "setter" : "getter")}.", position);
        RequireAssigned(target, syntax, flow);
        if (!isTarget)
            return BindCall(accessor, accessor.Owner.Instantiate([]), null, [], [syntax, .. indexes], position, flow, extended: target);

        RequireSafeCall(accessor, position);
        if (accessor.ParameterTypes.Count != indexes.Count + 2)
            throw new CompilationException($"The indexer takes {accessor.ParameterTypes.Count - 2} values, not {indexes.Count}.", position);
        var typeArguments = InferTypeArguments(accessor, [], [target], position);
        symbols.Types.CheckArguments(accessor.OwnParameters, typeArguments, position);
        var substitution = new Substitution(accessor.OwnParameters, typeArguments);
        var parameterTypes = substitution.Apply(accessor.ParameterTypes);
        ExpressionSyntax[] valueSyntax = [syntax, .. indexes];
        var values = ConvertArguments([target, .. indexes.Select(index => BindArgument(index, flow))], parameterTypes, valueSyntax);
        CheckHiddenTasks(accessor.ParameterTypes, substitution, values, valueSyntax);
        if (TaskRules.HidesTask(accessor.ParameterTypes[^1], substitution))
            throw TaskRules.CreateHiddenError(accessor.ParameterTypes[^1], substitution, position);
        var call = CreateCall(
            new MethodReference(accessor, typeArguments), accessor.Owner.Instantiate([]), values, parameterTypes, AvaType.Unit, isBaseCall: false);
        return new HirProperty(call, parameterTypes[^1]);
    }

    /// <summary>
    /// Finds the extension to use for a value: the nearest that fits, and among those the one for the most
    /// specific type. Returns null if there is none.
    /// </summary>
    /// <param name="count">How many arguments there are, with the value itself. Others only count if none takes as many.</param>
    private FunctionSymbol? FindExtension(string name, AvaType type, int count, int position)
    {
        var usable = symbols.FindExtensions(name)
            .Where(function => CanAccess(function.Owner, function.Syntax.Access, null))
            .Select(function => (Function: function, Distance: symbols.Types.Names.FindDistance(function.Owner, position), Extended: FindExtendedType(function, type)))
            .Where(candidate => candidate.Distance is not null && candidate.Extended is not null)
            .ToArray();
        if (usable.Any(candidate => candidate.Function.ParameterTypes.Count == count))
            usable = usable.Where(candidate => candidate.Function.ParameterTypes.Count == count).ToArray();
        if (usable.Length == 0)
            return null;
        var nearest = usable.Where(candidate => candidate.Distance == usable.Min(other => other.Distance)).ToArray();
        foreach (var candidate in nearest)
        {
            if (nearest.All(other => other == candidate || IsBetter(candidate, other)))
                return candidate.Function;
        }
        var places = nearest.Select(candidate => $"'{candidate.Function.Owner.Description}'").Take(2).ToArray();
        throw new CompilationException(
            $"{(nearest[0].Function.Property is { } property ? PropertyNames.Describe(property) : $"Function '{name}'")} of '{type}' could be the extension in {places[0]} or in {places[1]}.",
            position);

        static bool IsBetter((FunctionSymbol Function, int? Distance, AvaType? Extended) left, (FunctionSymbol Function, int? Distance, AvaType? Extended) right) =>
            left.Extended == right.Extended
                ? !IsGeneric(left.Function) && IsGeneric(right.Function)
                : CanConvert(left.Extended!, right.Extended!);

        static bool IsGeneric(FunctionSymbol function) => function.ParameterTypes[0].Contains(part => part is TypeParameterType);
    }

    /// <summary>The type that an extension has for its value if it is used on this one, or null if it does not fit.</summary>
    private static AvaType? FindExtendedType(FunctionSymbol function, AvaType type)
    {
        if (ContainsUnresolved(type))
            return null;
        var inferred = new Dictionary<TypeParameterType, AvaType>(ReferenceEqualityComparer.Instance);
        MatchTypes(function.ParameterTypes[0], type, inferred);
        var known = function.OwnParameters.Where(inferred.ContainsKey).ToArray();
        var substitution = new Substitution(known, known.Select(parameter => inferred[parameter]).ToArray());
        var extended = substitution.Apply(function.ParameterTypes[0]);

        // A number is not extended by what is for a larger type, because it would become another value.
        if (extended != type && (type.IsNumeric || !CanConvert(type, extended)))
            return null;

        // Requirements that depend on other arguments are checked once those are known.
        var isMet = known.All(parameter =>
            parameter.Constraints.Any(constraint => constraint.Contains(part => part is TypeParameterType other && function.OwnParameters.Contains(other) && !inferred.ContainsKey(other))) ||
            TypeResolver.FindProblem(parameter, inferred[parameter], substitution) is null);
        return isMet ? extended : null;
    }

    /// <summary>What to add to a message about a missing member, if an extension in another namespace has its name.</summary>
    private string SuggestExtension(string name, AvaType type, int position) =>
        symbols.FindExtensions(name).FirstOrDefault(function => function.Owner.Syntax.Namespace.Length != 0 && symbols.Types.Names.CanUse(function.Owner, position) && FindExtendedType(function, type) is not null) is { } found
            ? $" To use the extension in '{found.Owner.FullName}', add 'using {found.Owner.Syntax.Namespace};'."
            : "";

    /// <summary>
    /// Finds a method on a declared type, or on the interfaces a value is known to implement. Returns
    /// null if there is none.
    /// </summary>
    private (FunctionSymbol Method, AvaType Owner)? TryFindMethod(AvaType type, string name, int position)
    {
        if (type is ClassType or StructType)
        {
            if (symbols.FindFunction(type, name, owner.Definition) is { } found && !found.Function.Syntax.IsExtension)
                return found;
        }
        else
        {
            var candidates = type.FindInterfaces()
                .Where(candidate => symbols.Find(candidate)!.Functions.ContainsKey(name))
                .ToArray();

            // A method hides those of the same name that its interface inherits.
            candidates = candidates
                .Where(candidate => !candidates.Any(other => other != candidate && other.FindInterfaces().Contains(candidate)))
                .ToArray();
            if (candidates.Length > 1)
            {
                throw new CompilationException(
                    $"'{PropertyNames.DescribeField(name)}' could be from '{candidates[0]}' or '{candidates[1]}'. Cast to one of them.", position);
            }
            if (candidates.Length == 1)
                return (symbols.Find(candidates[0])!.Functions[name], candidates[0]);
        }
        return null;
    }

    private HirExpression BindCall(
        FunctionSymbol function,
        AvaType functionOwner,
        HirExpression? self,
        IReadOnlyList<TypeSyntax> typeArgumentSyntax,
        IReadOnlyList<ExpressionSyntax> argumentSyntax,
        int position,
        FlowState flow,
        bool isBaseCall = false,
        HirExpression? extended = null)
    {
        RequireAccess(
            function.Property is null ? $"Function '{function.Name}'" : PropertyNames.Describe(function.Property),
            function.Owner, function.Syntax.Access, self?.Type, functionOwner, position);
        RequireSafeCall(function, position);
        if (argumentSyntax.Count != function.ParameterTypes.Count)
        {
            var uncounted = extended is null ? 0 : 1;
            throw new CompilationException(
                function.Property == PropertyNames.Indexer
                    ? $"The indexer takes {function.ParameterTypes.Count - uncounted} values, not {argumentSyntax.Count - uncounted}."
                    : $"Function '{function.Name}' expects {function.ParameterTypes.Count - uncounted} arguments, not {argumentSyntax.Count - uncounted}.",
                position);
        }
        var arguments = argumentSyntax
            .Select((argument, index) => index == 0 && extended is not null ? extended : function.IsForeign && ForeignFunctions.CallbackType(function.ParameterTypes[index]) is { } callback
                ? BindCallback(argument, callback, function.ParameterTypes[index] is NullableType)
                : BindArgument(argument, flow))
            .ToArray();
        var typeArguments = typeArgumentSyntax.Select(ResolveType).ToArray();
        if (typeArguments.Length != 0 && typeArguments.Length != function.OwnParameters.Count)
        {
            throw new CompilationException(
                $"Function '{function.Name}' takes {function.OwnParameters.Count} type arguments, not {typeArguments.Length}.",
                position);
        }
        var ownerArguments = ((IDeclaredType)functionOwner).Arguments;
        if (typeArguments.Length == 0)
            typeArguments = InferTypeArguments(function, ownerArguments, arguments, position);
        symbols.Types.CheckArguments(function.AllParameters, [.. ownerArguments, .. typeArguments], position);

        var method = new MethodReference(function, [.. ownerArguments, .. typeArguments]);
        var substitution = new Substitution(function.AllParameters, method.Arguments);
        IReadOnlyList<AvaType> parameterTypes = substitution.Apply(function.ParameterTypes);
        if (function.IsForeign)
            parameterTypes = ForeignFunctions.WrapperParameterTypes(function);
        arguments = ConvertArguments(arguments, parameterTypes, argumentSyntax);
        if (function.AllParameters.Count != 0)
        {
            CheckHiddenTasks(function.ParameterTypes, substitution, arguments, argumentSyntax);
            if (TaskRules.HidesTask(function.ReturnType, substitution))
                throw TaskRules.CreateHiddenError(function.ReturnType, substitution, position);
        }
        var type = substitution.Apply(function.ReturnType);
        if (self is not null)
        {
            arguments = [self, .. arguments];
            parameterTypes = [self.Type, .. parameterTypes];
        }
        if (function.Syntax.IsDirect)
            return new HirRuntimeCall(function.Syntax.Import!, arguments, type);
        return CreateCall(method, functionOwner, arguments, parameterTypes, type, isBaseCall);
    }


    /// <summary>Binds an argument that C will call. Only the name of a static function can stand for one.</summary>
    private HirExpression BindCallback(ExpressionSyntax syntax, FunctionType type, bool isNullable)
    {
        if (isNullable && syntax is NullExpression)
            return new HirLiteral(0, ForeignFunctions.AddressType.Primitive!.Value);
        var found = syntax switch
        {
            NameExpression name when Resolve(name.Name) is null && !HasField(name.Name) =>
                symbols.FindFunction(owner.Type, name.Name, owner.Definition),
            MemberExpression member when FindType(member.Target) is { } target => symbols.FindFunction(target, member.Name, owner.Definition),
            _ => null,
        };
        if (found is not var (function, functionOwner) || !function.Syntax.IsStatic || function.Property is not null)
            throw new CompilationException("C can only call a static function, so this must be the name of one.", syntax.Position);
        RequireAccess($"Function '{function.Name}'", function.Owner, function.Syntax.Access, null, functionOwner, syntax.Position);
        if (function.AllParameters.Count != 0)
            throw new CompilationException($"C cannot call '{function.Name}', because it is generic.", syntax.Position);
        var actual = new FunctionType(function.ParameterTypes, function.ReturnType);
        if (actual != type)
            throw new CompilationException($"C calls this as a '{type}', but '{function.Name}' is a '{actual}'.", syntax.Position);
        return new HirCallback(function);
    }

    /// <summary>Calls a method directly, or by the class of the object if that can make a difference.</summary>
    private static HirExpression CreateCall(
        MethodReference method,
        AvaType functionOwner,
        IReadOnlyList<HirExpression> arguments,
        IReadOnlyList<AvaType> parameterTypes,
        AvaType type,
        bool isBaseCall)
    {
        var function = (FunctionSymbol)method.Symbol;
        if (functionOwner is InterfaceType)
            return new HirDispatchedCall(functionOwner, function, arguments, parameterTypes, type);

        // Only a method that something overrides can turn out to be another one.
        if (!isBaseCall && (function.IsAbstract || function.IsOverridden))
        {
            var root = function.Root;
            var rootOwner = functionOwner.SelfAndBases().First(candidate => ((IDeclaredType)candidate).Definition == root.Owner);
            return new HirDispatchedCall(rootOwner, root, arguments, parameterTypes, type);
        }
        return new HirCall(method, arguments, parameterTypes, type);
    }

    /// <summary>Binds an argument, which may be '()' but not a void call.</summary>
    private HirExpression BindArgument(ExpressionSyntax syntax, FlowState flow) =>
        syntax is UnitExpression ? new HirUnit() : BindValue(syntax, flow);

    /// <summary>
    /// Matches parameter types against the arguments' types. The first argument that determines a
    /// type parameter decides it, and the others must then convert.
    /// </summary>
    private AvaType[] InferTypeArguments(
        FunctionSymbol function,
        IReadOnlyList<AvaType> ownerArguments,
        IReadOnlyList<HirExpression> arguments,
        int position)
    {
        if (function.OwnParameters.Count == 0)
            return [];
        var inferred = new Dictionary<TypeParameterType, AvaType>(ReferenceEqualityComparer.Instance);
        foreach (var (parameter, argument) in function.Owner.Parameters.Zip(ownerArguments))
            inferred.Add(parameter, argument);
        foreach (var (parameterType, argument) in function.ParameterTypes.Zip(arguments))
            MatchTypes(parameterType, argument.Type, inferred);

        // What a lambda returns can decide a type parameter once the types of its own parameters are known.
        foreach (var (parameterType, argument) in function.ParameterTypes.Zip(arguments))
        {
            if (argument is not HirUnboundLambda lambda || parameterType is not FunctionType wanted ||
                wanted.Parameters.Count != lambda.ParameterTypes.Count)
                continue;
            foreach (var (pattern, type) in wanted.Parameters.Zip(lambda.ParameterTypes))
            {
                if (type is not null)
                    MatchTypes(pattern, type, inferred);
            }
            var parameterTypes = wanted.Parameters.Select(Infer).ToArray();
            if (IsInferred(wanted.ReturnType) || !wanted.Parameters.All(IsInferred))
                continue;
            MatchTypes(wanted.ReturnType, FindLambdaReturn(lambda, parameterTypes), inferred);
        }
        return function.OwnParameters
            .Select(parameter => inferred.GetValueOrDefault(parameter) ?? throw new CompilationException(
                $"Cannot infer '{parameter}' from the arguments. Write '{function.Name}<...>(...)'.", position))
            .ToArray();

        AvaType Infer(AvaType type) => type.Rewrite(part => part is TypeParameterType parameter ? inferred.GetValueOrDefault(parameter) : null);

        bool IsInferred(AvaType type) => !type.Contains(part => part is TypeParameterType parameter &&
            function.OwnParameters.Contains(parameter) && !inferred.ContainsKey(parameter));
    }

    /// <summary>Finds what the type parameters in a pattern stand for if the type is to match it.</summary>
    private static void MatchTypes(AvaType wantedType, AvaType actualType, Dictionary<TypeParameterType, AvaType> inferred)
    {
        Match(wantedType, actualType);

        void Match(AvaType pattern, AvaType type)
        {
            switch (pattern)
            {
                case TypeParameterType parameter when type != AvaType.Never && !ContainsUnresolved(type):
                    inferred.TryAdd(parameter, type);
                    break;
                case ArrayType array when type is ArrayType other:
                    Match(array.Element, other.Element);
                    break;
                case SliceType slice when type is SliceType other:
                    Match(slice.Element, other.Element);
                    break;
                case NullableType nullable:
                    Match(nullable.Element, type is NullableType otherNullable ? otherNullable.Element : type);
                    break;
                case FunctionType wanted when type is FunctionType other && other.Parameters.Count == wanted.Parameters.Count:
                    MatchAll(wanted.Parameters, other.Parameters);
                    Match(wanted.ReturnType, other.ReturnType);
                    break;
                case TupleType tuple when type is TupleType other && other.Elements.Count == tuple.Elements.Count:
                    MatchAll(tuple.Elements, other.Elements);
                    break;
                case InterfaceType wanted:
                {
                    var candidates = type.FindInterfaces().Where(candidate => candidate.Definition == wanted.Definition).ToArray();
                    if (candidates.Length == 1)
                        MatchAll(wanted.Arguments, candidates[0].Arguments);
                    break;
                }
                case IDeclaredType declared:
                    foreach (var other in type.SelfAndBases().OfType<IDeclaredType>().Where(other => other.Definition == declared.Definition))
                        MatchAll(declared.Arguments, other.Arguments);
                    break;
            }
        }

        void MatchAll(IReadOnlyList<AvaType> patterns, IReadOnlyList<AvaType> types)
        {
            foreach (var (pattern, type) in patterns.Zip(types))
                Match(pattern, type);
        }
    }

    private HirExpression[] ConvertArguments(
        IReadOnlyList<HirExpression> arguments,
        IReadOnlyList<AvaType> parameterTypes,
        IReadOnlyList<ExpressionSyntax> syntax) => arguments
        .Select((argument, index) => ConvertTo(argument, parameterTypes[index], syntax[index].Position))
        .ToArray();

    private HirExpression BindNewObject(NewObjectExpression creation, FlowState flow)
    {
        var type = ResolveType(creation.Type);
        var members = symbols.Find(type);
        var hasParameterless = members?.Constructors.Any(constructor => constructor.ParameterTypes.Count == 0) == true;
        if (type is not (ClassType or InterfaceType) && creation.Arguments.Count == 0 && !hasParameterless)
        {
            RequireZeroValue(type, creation.Position);
            return new HirZeroValue(type);
        }
        if (type is UnionType)
            throw new CompilationException($"Union '{type}' has no constructors. Write one of its cases instead.", creation.Position);
        if (members is null || type is InterfaceType)
            throw new CompilationException($"Type '{type}' has no constructors.", creation.Position);
        if (members.Definition.Syntax.IsAbstract)
            throw new CompilationException($"Class '{type}' is abstract. Create an object of a class that derives from it.", creation.Position);

        var arguments = creation.Arguments.Select(argument => BindArgument(argument, flow)).ToArray();
        var target = ResolveConstructor(type, arguments, creation.Arguments, creation.Position);
        RequireSafeCall(target, creation.Position);
        var method = new MethodReference(target, ((IDeclaredType)type).Arguments);
        var parameterTypes = ((IDeclaredType)type).Substitution().Apply(target.ParameterTypes);
        arguments = ConvertArguments(arguments, parameterTypes, creation.Arguments);
        CheckHiddenTasks(target.ParameterTypes, ((IDeclaredType)type).Substitution(), arguments, creation.Arguments);
        return type is ClassType classType
            ? new HirNewObject(classType, method, arguments, parameterTypes)
            : new HirCall(method, arguments, parameterTypes, type);
    }

    /// <summary>
    /// Picks the applicable constructor that is at least as good as every other for each argument
    /// and better for some. An exact type match is best, then the narrower parameter type.
    /// </summary>
    private ConstructorSymbol ResolveConstructor(
        AvaType type,
        IReadOnlyList<HirExpression> arguments,
        IReadOnlyList<ExpressionSyntax> syntax,
        int position,
        bool isChained = false)
    {
        var members = symbols.Find(type)!;
        var substitution = ((IDeclaredType)type).Substitution();
        var accessible = members.Constructors
            .Where(constructor => members == owner || constructor.Access == Access.Public ||
                (constructor.Access == Access.Internal && CanAccess(constructor.Owner, constructor.Access, null)) ||
                (isChained && constructor.Access == Access.Protected))
            .Select(constructor => (Symbol: constructor, ParameterTypes: substitution.Apply(constructor.ParameterTypes)))
            .ToArray();
        if (accessible.Length == 0)
        {
            var access = members.Constructors.Any(constructor => constructor.Access == Access.Protected) ? "protected or private"
                : members.Constructors.Any(constructor => constructor.Access == Access.Internal) ? "internal or private" : "private";
            throw new CompilationException($"Every constructor of '{type}' is {access}.", position);
        }
        if (accessible.Length == 1 && accessible[0].ParameterTypes.Length == arguments.Count)
        {
            // With one candidate, converting reports exactly which argument is wrong.
            ConvertArguments(arguments, accessible[0].ParameterTypes, syntax);
            return accessible[0].Symbol;
        }

        var applicable = accessible
            .Where(constructor => constructor.ParameterTypes.Length == arguments.Count &&
                arguments.Zip(constructor.ParameterTypes).All(pair => CanConvert(pair.First, pair.Second)))
            .ToArray();
        if (applicable.Length == 0)
        {
            var argumentTypes = string.Join(", ", arguments.Select(argument => argument.Type));
            throw new CompilationException($"No constructor of '{type}' accepts ({argumentTypes}).", position);
        }
        return applicable
            .FirstOrDefault(candidate => applicable.All(other =>
                other.Symbol == candidate.Symbol || IsBetter(candidate.ParameterTypes, other.ParameterTypes)))
            .Symbol ?? throw new CompilationException($"The call matches several constructors of '{type}'.", position);

        bool IsBetter(AvaType[] candidate, AvaType[] other)
        {
            var comparisons = arguments
                .Select((argument, index) => Compare(argument.Type, candidate[index], other[index]))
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
        var self = UseVariable(thisSymbol!);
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

    /// <summary>Finds a static field of the type or its base classes, preferring one that may be used here.</summary>
    private HirStaticField? FindStaticField(AvaType type, string name)
    {
        var candidates = new List<HirStaticField>();
        foreach (var declaring in type.SelfAndBases().OfType<IDeclaredType>())
        {
            var index = declaring.Definition.StaticFields.FindIndex(field => field.Name == name);
            if (index >= 0)
            {
                var fieldType = declaring.Substitution().Apply(declaring.Definition.StaticFields[index].Type);
                candidates.Add(new HirStaticField((AvaType)declaring, index, fieldType));
            }
        }
        return candidates.FirstOrDefault(CanAccess) ?? candidates.FirstOrDefault();
    }

    /// <summary>Finds a field of the type or its base classes, preferring one that may be used here.</summary>
    private Field? FindField(AvaType type, string name)
    {
        if (type is UnionType or not IFieldContainer)
            return null;
        var candidates = ((IFieldContainer)type).Fields.Where(field => field.Name == name).Reverse().ToArray();
        return candidates.FirstOrDefault(field => CanAccess(field.Declaration.Owner, field.Declaration.Access, type))
            ?? candidates.FirstOrDefault();
    }

    private static void RequireNonNull(HirExpression value, ExpressionSyntax syntax)
    {
        if (value.Type is NullableType)
        {
            throw new CompilationException(
                $"{Describe(value, syntax)} of type '{value.Type}' might be null. Check it against null first.", syntax.Position);
        }
    }

    private HirExpression BindBinary(BinaryExpression syntax, HirExpression left, HirExpression right, FlowState flow)
    {
        var operation = syntax.Operator;
        if (operation == BinaryOperator.Add && (IsText(left.Type) || IsText(right.Type)))
            return CallText("Concat", syntax.Position, ConvertToText(left, syntax.Left, flow), ConvertToText(right, syntax.Right, flow));

        static bool IsText(AvaType type) => type.WithoutNull() == AvaType.String;

        if (operation is BinaryOperator.And or BinaryOperator.Or)
        {
            RequireType(left.Type, AvaType.Bool, syntax.Position);
            RequireType(right.Type, AvaType.Bool, syntax.Position);
            return new HirBinary(ConvertOperator(operation), left, right, AvaType.Bool);
        }

        if (operation is BinaryOperator.BitwiseAnd or BinaryOperator.BitwiseOr or BinaryOperator.BitwiseXor &&
            (left.Type == AvaType.Bool || right.Type == AvaType.Bool))
        {
            RequireType(left.Type, AvaType.Bool, syntax.Position);
            RequireType(right.Type, AvaType.Bool, syntax.Position);
            return new HirBinary(ConvertOperator(operation), left, right, AvaType.Bool);
        }

        if (operation is BinaryOperator.ShiftLeft or BinaryOperator.ShiftRight)
        {
            RequireInteger(left.Type, syntax.Position);
            RequireInteger(right.Type, syntax.Position);
            if (left.Type == AvaType.Never)
                return left;
            var shifted = PromotedType(left.Type.Primitive, left.Type.Primitive);
            return new HirBinary(
                ConvertOperator(operation), ConvertTo(left, shifted, syntax.Position), ConvertTo(right, AvaType.Int, syntax.Position), shifted, isUnchecked);
        }

        if (operation is BinaryOperator.Equal or BinaryOperator.NotEqual &&
            !(IsNumericOrNever(left.Type) && IsNumericOrNever(right.Type)))
        {
            if (ContainsUnresolved(left.Type) && ContainsUnresolved(right.Type))
                throw new CompilationException($"Operator '==' is not defined for '{left.Type}'.", syntax.Position);

            // Tuples of different widths compare after an implicit conversion, as numbers do.
            if (CanConvert(left, right.Type))
                left = ConvertTo(left, right.Type, syntax.Position);
            else
                right = ConvertTo(right, left.Type, syntax.Position);
            var type = left.Type == AvaType.Never ? right.Type : left.Type;
            if (!type.IsEquatable || ContainsUnresolved(type))
                throw new CompilationException($"Operator '==' is not defined for '{type}'.", syntax.Position);
            return new HirBinary(ConvertOperator(operation), left, right, AvaType.Bool);
        }

        // Members are ordered by their numbers.
        if (operation is BinaryOperator.Less or BinaryOperator.LessEqual or BinaryOperator.Greater or BinaryOperator.GreaterEqual &&
            (left.Type as EnumType ?? right.Type as EnumType) is { } enumType)
        {
            RequireType(left.Type, enumType, syntax.Position);
            RequireType(right.Type, enumType, syntax.Position);
            var underlying = AvaType.FromScalar(enumType.Underlying);
            return new HirBinary(
                ConvertOperator(operation), new HirConversion(left, underlying), new HirConversion(right, underlying), AvaType.Bool);
        }
        if (left.Type is PointerType || right.Type is PointerType)
            return BindPointerArithmetic(operation, left, right, syntax.Position);

        if (operation is BinaryOperator.BitwiseAnd or BinaryOperator.BitwiseOr or BinaryOperator.BitwiseXor)
        {
            RequireInteger(left.Type, syntax.Position);
            RequireInteger(right.Type, syntax.Position);
        }
        var numericType = PromoteNumeric(ref left, ref right, syntax.Position);
        var resultType = operation is BinaryOperator.Equal or BinaryOperator.NotEqual
            or BinaryOperator.Less or BinaryOperator.LessEqual
            or BinaryOperator.Greater or BinaryOperator.GreaterEqual
            ? AvaType.Bool
            : numericType;
        return new HirBinary(ConvertOperator(operation), left, right, resultType, isUnchecked);
    }

    /// <summary>Calls a function that the library has for strings.</summary>
    private HirCall CallText(string function, int position, params HirExpression[] arguments) =>
        symbols.CallLibrary(symbols.Types.Names.FindMarked(LanguageTypes.Text, position).Instantiate([]), function, arguments);

    /// <summary>Binds value.ToString(), which the language has for numbers, bool, char, and strings.</summary>
    private HirExpression ConvertToText(HirExpression value, ExpressionSyntax syntax, FlowState flow)
    {
        if (value.Type == AvaType.Never)
            return value;
        RequireNonNull(value, syntax);
        if (value.Type == AvaType.String)
            return value;
        if (value.Type.Primitive is { } scalar)
        {
            var (function, type) = scalar switch
            {
                ScalarType.Bool => ("FromBool", AvaType.Bool),
                ScalarType.Char => ("FromChar", AvaType.Char),
                ScalarType.ULong => ("FromULong", AvaType.ULong),
                ScalarType.Float => ("FromFloat", AvaType.Float),
                ScalarType.Double => ("FromDouble", AvaType.Double),
                _ => ("FromLong", AvaType.Long),
            };
            return CallText(function, syntax.Position, ConvertTo(value, type, syntax.Position));
        }
        if (TryFindMethod(value.Type, "ToString", syntax.Position) is var (method, methodOwner) && !method.Syntax.IsStatic &&
            method.ParameterTypes.Count == 0 && method.ReturnType == AvaType.String)
            return BindCall(method, methodOwner, value, [], [], syntax.Position, flow);
        throw new CompilationException($"A value of type '{value.Type}' cannot be added to a string, because it has no function 'string ToString()'.", syntax.Position);
    }

    private AvaType PromoteNumeric(
        ref HirExpression left,
        ref HirExpression right,
        int position)
    {
        RequireNumeric(left.Type, position);
        RequireNumeric(right.Type, position);
        var resultType = PromotedType(left.Type.Primitive, right.Type.Primitive);

        // As in C#, a literal does not make the other operand wider if it fits.
        if (resultType == AvaType.Long && ((left.Type == AvaType.UInt && right is HirLiteral { Scalar: ScalarType.Int } && CanConvert(right, AvaType.UInt)) ||
                (right.Type == AvaType.UInt && left is HirLiteral { Scalar: ScalarType.Int } && CanConvert(left, AvaType.UInt))))
            resultType = AvaType.UInt;
        left = ConvertTo(left, resultType, position);
        right = ConvertTo(right, resultType, position);
        return resultType;
    }

    /// <summary>C#-style binary promotion (D90). Null stands for a diverging operand.</summary>
    private static AvaType PromotedType(ScalarType? left, ScalarType? right)
    {
        left ??= right;
        right ??= left;
        if (left == ScalarType.Double || right == ScalarType.Double)
            return AvaType.Double;
        if (left == ScalarType.Float || right == ScalarType.Float)
            return AvaType.Float;
        if (left == ScalarType.ULong || right == ScalarType.ULong)
            return AvaType.ULong;
        if (left == ScalarType.Long || right == ScalarType.Long)
            return AvaType.Long;
        if (left != ScalarType.UInt && right != ScalarType.UInt)
            return AvaType.Int;
        return left!.Value.IsUnsigned() && right!.Value.IsUnsigned() ? AvaType.UInt : AvaType.Long;
    }

    private HirExpression ConvertTo(HirExpression expression, AvaType targetType, int position)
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
        if (expression is HirVariant variant && targetType is UnionType union)
        {
            var payload = variant.Payload is null
                ? null
                : ConvertTo(variant.Payload, union.PayloadOf(variant.Case)!.Type, position);
            if (variant.Case.ParameterTypes.FirstOrDefault(type => TaskRules.HidesTask(type, union.Substitution())) is { } hidden)
                throw TaskRules.CreateHiddenError(hidden, union.Substitution(), position);
            return new HirVariant(union, variant.Case, payload);
        }
        if (expression is HirUnboundLambda lambda)
        {
            var function = targetType as FunctionType ?? (FunctionType)((NullableType)targetType).Element;
            var bound = BindLambda(lambda, function.Parameters, function.ReturnType).Lambda!;
            if (function.IsSendable)
                RequireSendableCaptures(bound, lambda.Syntax.Position);
            return targetType == bound.Type ? bound : new HirConversion(bound, targetType);
        }
        if (expression is HirSwitch choice)
            return ConvertSwitch(choice, targetType, position);
        if (targetType is PointerType)
            return ConvertPointer(expression, targetType);
        return new HirConversion(expression, targetType);
    }

    /// <summary>
    /// Requires that everything a lambda captured is sendable. A variable that is assigned again is shared
    /// with the code around the lambda, whatever its type (D39).
    /// </summary>
    private void RequireSendableCaptures(HirLambda lambda, int position)
    {
        if (FindUnsendableCapture(lambda) is var (variable, problem))
            throw new CompilationException($"This lambda is not sendable, because it captures '{variable.Name}', {problem}.", position);
    }

    private (VariableSymbol Variable, string Problem)? FindUnsendableCapture(HirLambda lambda)
    {
        foreach (var variable in lambda.Captures)
        {
            var problem = known.Reassigned.Contains(variable.Position) ? "which is assigned after its declaration"
                : !variable.Type.IsSendable ? $"whose type '{variable.Type}' is not sendable: {Sendability.Explain(variable.Type)}"
                : null;
            if (problem is not null)
                return (variable, problem);
        }
        return null;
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
        if (expression is HirVariant variant && targetType is UnionType union)
        {
            return variant.Case.Definition == union.Definition &&
                (variant.Payload is null || CanConvert(variant.Payload, union.PayloadOf(variant.Case)!.Type));
        }
        if (expression is HirUnboundLambda lambda)
        {
            return (targetType is NullableType nullable ? nullable.Element : targetType) is FunctionType function &&
                function.Parameters.Count == lambda.ParameterTypes.Count &&
                function.Parameters.Zip(lambda.ParameterTypes).All(pair => pair.Second is null || pair.Second == pair.First);
        }
        if (expression is HirSwitch choice)
            return choice.OriginalArms.All(arm => CanConvert(arm.Value, targetType));
        return CanConvert(expression.Type, targetType) ||
            (FindLiteral(expression) is { } number && targetType.IsInteger && targetType != AvaType.Char &&
                targetType.Primitive!.Value.IntegerRange() is var (minimum, maximum) && number >= minimum && number <= maximum);

        // The value of an int literal, which may have a minus before it.
        static Int128? FindLiteral(HirExpression expression) => expression switch
        {
            HirLiteral { Scalar: ScalarType.Int } literal => unchecked((int)literal.Value),
            HirUnary { Operator: HirUnaryOperator.Negate, Operand: HirLiteral { Scalar: ScalarType.Int } literal } => -(Int128)unchecked((int)literal.Value),
            _ => null,
        };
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
        {
            return source == AvaType.Null ||
                CanConvert(source is NullableType sourceNullable ? sourceNullable.Element : source, nullable.Element);
        }

        if (target is PointerType pointer)
            return source == AvaType.Null || (source is PointerType && pointer.Element == AvaType.Unit);

        if (target is ClassType)
            return source.SelfAndBases().Contains(target);
        if (target is FunctionType)
            return source is FunctionType { IsSendable: true } function && function.Plain == target;

        // Converting a struct to an interface allocates, so that takes a cast.
        if (target is InterfaceType)
            return source is ClassType or InterfaceType && source.FindInterfaces().Contains(target);
        if (!source.IsNumeric || !target.IsNumeric || target == AvaType.Char)
            return false;
        if (target.IsFloat)
            return target == AvaType.Double || source != AvaType.Double;
        if (source.IsFloat)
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

    private static void RequireInteger(AvaType type, int position)
    {
        if (!type.IsInteger && type != AvaType.Never)
            throw new CompilationException($"Expected {(type.IsFloat ? "an integer" : "a numeric")} type, found '{type}'.", position);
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
            var reason = type is TypeParameterType ? "it could stand for a non-nullable reference"
                : type is EnumType ? "none of its members is 0"
                : type is UnionType ? "all of its cases have values"
                : FindEnumWithoutZero(type) is { } part ? $"no member of '{part}' is 0"
                : "it contains a non-nullable reference";
            throw new CompilationException($"Type '{type}' has no zero value because {reason}. Provide a value instead.", position);
        }
    }

    /// <summary>The enum that keeps a struct or tuple from having a zero value, or null if it is something else.</summary>
    private static EnumType? FindEnumWithoutZero(AvaType type) => type switch
    {
        EnumType enumType => enumType,
        AggregateType aggregate and not UnionType =>
            FindEnumWithoutZero(aggregate.Declarations.First(field => !field.Type.HasZeroValue).Type),
        _ => null,
    };

    private static bool HasLength(AvaType type) => ElementType(type) is not null || type == AvaType.String;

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
        if (IsVoidCall(expression))
            throw new CompilationException("A void call does not produce a value.", syntax.Position);
        return expression;
    }

    private HirExpression BindTextIndex(ExpressionSyntax syntax, FlowState flow)
    {
        var index = BindIndex(syntax, flow);
        return index.Type == AvaType.Long ? new HirConversion(index, AvaType.Int) : index;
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
    /// <param name="isTarget">Whether the result is to be assigned, which for a property means calling its setter.</param>
    private HirExpression BindUnchecked(ExpressionSyntax syntax, FlowState flow, bool isTarget = false)
    {
        switch (syntax)
        {
            case ThisExpression:
                RequireThisAccess(syntax.Position, "'this'");
                return UseVariable(thisSymbol!);
            case IndexExpression index when isTarget:
                return BindIndexAccess(index, flow, isTarget);
            case NameExpression name:
            {
                if (Resolve(name.Name) is { } variable)
                {
                    if (fixedPointers.Contains(variable.Id) && variableDepths[variable.Id] < lambdas.Count)
                        throw new CompilationException($"A lambda cannot use '{name.Name}', because it could run after the array is no longer fixed.", name.Position);
                    return Narrow(UseVariable(variable), flow);
                }
                if (!HasOwnField(name.Name) &&
                    BindProperty(owner.Type, name.Name, null, isStatic: false, isTarget, name.Position, flow) is { } property)
                    return property;
                if (FindStaticField(owner.Type, name.Name) is { } staticField)
                {
                    RequireStaticAccess(staticField, name.Name, name.Position);
                    return Narrow(staticField, flow);
                }
                if (FindField(owner.Type, name.Name) is not { } field)
                {
                    if (FindUnionOfCase(name.Name, name.Position) is { } union)
                        return BindCase(union, null, name.Name, null, name.Position, flow);
                    if (symbols.Types.Names.IsNamespace(name.Name, name.Position))
                        throw new CompilationException($"'{name.Name}' is a namespace, and it has no type with this name.", name.Position);
                    throw new CompilationException($"Unknown variable '{name.Name}'.{symbols.Types.Names.Suggest(name.Name, name.Position)}", name.Position);
                }
                RequireAccess($"Field '{name.Name}'", field.Declaration.Owner, field.Declaration.Access, null, owner.Type, name.Position);
                RequireThisAccess(name.Position, $"Field '{name.Name}'");
                RequireOverlapAccess(field, name.Position);
                CheckHiddenField(field, owner.Type, name.Position);
                return Narrow(ThisField(field), flow);
            }
            case MemberExpression { Target: BaseExpression } member:
                return BindBaseProperty(member.Name, [], member.Position, flow, isTarget);
            case MemberExpression member when FindUnion(member.Target) is var (definition, typeArguments):
                return BindCase(definition, typeArguments, member.Name, null, member.Position, flow);
            case MemberExpression member when FindEnum(member.Target) is { } type:
            {
                var value = FindMember(type, member.Name, member.Position).Value;
                return new HirConversion(CreateNumber(value, type.Underlying), type);
            }
            case MemberExpression member when FindType(member.Target) is { } type:
            {
                var staticField = FindStaticField(type, member.Name);
                if ((staticField is null || !CanAccess(staticField)) &&
                    BindProperty(type, member.Name, null, isStatic: true, isTarget, member.Position, flow) is { } property)
                    return property;
                if (staticField is null)
                    throw new CompilationException($"Type '{type}' has no static field or property '{member.Name}'.", member.Position);
                RequireStaticAccess(staticField, member.Name, member.Position);
                return Narrow(staticField, flow);
            }
            case MemberExpression member:
                return BindMember(BindUnchecked(member.Target, flow), member, flow, isTarget);
            default:
                return BindExpression(syntax, flow);
        }
    }

    /// <summary>Binds a field, property, or length of a value that is already bound.</summary>
    private HirExpression BindMember(HirExpression target, MemberExpression member, FlowState flow, bool isTarget = false)
    {
        if (target.Type == AvaType.Never)
            return target;
        var isThis = target is HirVariable self && self.Variable == thisSymbol;
        if (!isThis && target.Type is not AggregateType)
            RequireAssigned(target, member.Target, flow);
        if (!HasMember(target.Type, member.Name, member.Position) && !(member.Name == "Length" && HasLength(target.Type.WithoutNull())) &&
            BindExtensionProperty(target, member.Target, member.Name, [], isTarget, member.Position, flow) is { } extension)
            return extension;
        RequireNonNull(target, member.Target);
        if (member.Name == "Length" && HasLength(target.Type))
            return new HirLength(target);

        var field = FindField(target.Type, member.Name);
        if (field is null || !CanAccess(field.Declaration.Owner, field.Declaration.Access, target.Type))
        {
            if (target.Type is AggregateType && FindProperty(target.Type, member.Name, member.Position) is not (null, null) &&
                !(isThis && isConstructor))
                RequireAssigned(target, member.Target, flow);
            if (BindProperty(target.Type, member.Name, target, isStatic: false, isTarget, member.Position, flow) is { } property)
                return property;
        }
        if (field is null)
            throw new CompilationException($"Type '{target.Type}' has no field or property '{member.Name}'.{SuggestExtension(PropertyNames.Getter(member.Name), target.Type, member.Position)}", member.Position);
        RequireAccess(
            $"Field '{field.Name}'", field.Declaration.Owner, field.Declaration.Access, target.Type, target.Type, member.Position);
        RequireOverlapAccess(field, member.Position);
        CheckHiddenField(field, target.Type, member.Position);
        return Narrow(
            target.Type is ClassType ? new HirObjectField(target, field) : new HirFieldAccess(target, field),
            flow);
    }

    private void RequireOverlapAccess(Field field, int position)
    {
        if (field.Overlaps)
            RequireUnsafe($"Field '{field.Name}' shares its bytes with another field, so it", position);
    }

    private void RequireStaticAccess(HirStaticField field, string name, int position)
    {
        var declaring = ((IDeclaredType)field.Owner).Definition;
        RequireAccess($"Field '{name}'", declaring, declaring.StaticFields[field.Index].Access, null, field.Owner, position);
    }

    /// <summary>Gives a nullable value its non-null type where the flow state proves it.</summary>
    private HirExpression Narrow(HirExpression value, FlowState flow) =>
        value.Type is NullableType nullable && FindStablePath(value) is { } path && flow.IsNonNull(path) &&
        !(variables.TryGetValue(path.VariableId, out var variable) && known.ReassignedByLambda.Contains(variable.Position))
            ? new HirNonNull(value, nullable.Element)
            : value;

    private void RequireAssigned(HirExpression value, ExpressionSyntax syntax, FlowState flow)
    {
        if (value is HirNonNull nonNull)
            value = nonNull.Operand;
        if (isConstructor && value is HirVariable self && self.Variable == thisSymbol)
        {
            UsesWholeThis = true;
            if (IsClass && owner.Definition.Syntax.IsReadonly)
            {
                throw new CompilationException(
                    $"The constructor of readonly class '{owner.Type}' can use 'this' only to access its own fields, because the object can still change.",
                    syntax.Position);
            }
            if (FindUnassignedField(flow) is { } unassigned)
            {
                throw new CompilationException(
                    $"'this' cannot be used before field '{unassigned.Declaration.Description}' is assigned.", syntax.Position);
            }
            return;
        }
        if (FindTrackedStorage(value) is not var (id, firstLeaf, type) || flow.IsAssigned(id, firstLeaf, type))
            return;
        throw new CompilationException($"{Describe(value, syntax)} might not be assigned.", syntax.Position);
    }

    private void MarkAssigned(HirExpression place, FlowState flow)
    {
        if (FindTrackedStorage(place) is var (id, firstLeaf, type))
            flow.Assign(id, firstLeaf, type);
    }

    private static string Describe(HirExpression value, ExpressionSyntax syntax)
    {
        return syntax switch
        {
            NameExpression when value is HirVariable => $"Variable '{Path(syntax)}'",
            NameExpression or MemberExpression => $"{(value is HirCall or HirDispatchedCall ? "Property" : "Field")} '{Path(syntax)}'",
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
    /// the object under construction. Null for anything else, which is always assigned. A struct whose
    /// fields share bytes is tracked as a whole.
    /// </summary>
    private (int Id, int FirstLeaf, AvaType Type)? FindTrackedStorage(HirExpression place)
    {
        var firstLeaf = 0;
        var type = place.Type;
        while (place is HirFieldAccess access)
        {
            firstLeaf += access.Field.FirstLeaf;
            place = access.Target;
            if (place.Type is AggregateType { HasOverlap: true })
                (firstLeaf, type) = (0, place.Type);
        }
        return place switch
        {
            HirVariable variable => (variable.Variable.Id, firstLeaf, type),
            HirObjectField { Target: HirVariable self } field when isConstructor && self.Variable == thisSymbol =>
                (ConstructedFieldsId, firstLeaf + field.Field.FirstLeaf, type),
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
        var type = name.Type is VarTypeSyntax ? null : ResolveType(name.Type);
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

        var place = BindUnchecked(syntax, flow, isTarget: true);
        if (place is HirNonNull narrowed)
            place = narrowed.Operand;
        if (syntax is ThisExpression)
            throw new CompilationException("'this' cannot be assigned.", syntax.Position);
        RequireSafeType(place.Type, syntax.Position);
        if (place is HirVariable { Variable: var target } && fixedPointers.Contains(target.Id))
            throw new CompilationException($"'{target.Name}' belongs to a 'fixed' statement and cannot be assigned.", syntax.Position);
        RequireAssignable(place, syntax.Position);
        var container = place;
        while (container is HirFieldAccess access)
        {
            container = access.Target;
            if (container.Type is AggregateType { HasOverlap: true })
                RequireAssigned(container, syntax, flow);
        }
        if (container is HirVariable { Variable: var assigned })
        {
            if (elementVariables.Contains(assigned.Position))
                throw new CompilationException($"Variable '{assigned.Name}' belongs to a 'foreach', so it cannot be changed.", syntax.Position);
            if (temporaries.Contains(assigned.Id) && syntax is not NameExpression)
                throw new CompilationException("Only variables, fields, and elements can be assigned.", syntax.Position);
            if (resourceVariables.Contains(assigned.Id))
                throw new CompilationException($"Variable '{assigned.Name}' belongs to a 'using', so it cannot be changed.", syntax.Position);
            Uses.Reassigned.Add(assigned.Position);
            if (variableDepths[assigned.Id] < lambdas.Count)
                Uses.ReassignedByLambda.Add(assigned.Position);
        }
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
            var isOwnField = isConstructor && field?.Declaration.Owner == owner.Definition &&
                target is HirVariable self && self.Variable == thisSymbol;
            if (field?.Declaration.IsReadonly == true && !isOwnField)
            {
                throw new CompilationException(
                    $"Field '{field.Name}' is readonly and can only be assigned in its constructor.", position);
            }
            if (place is HirVariable { Variable: var root } && root == thisSymbol && !isConstructor && !IsClass)
                throw new CompilationException("A struct's methods cannot change it. Return a changed copy instead.", position);
            if (place is HirStaticField)
                throw new CompilationException("Static fields are readonly.", position);
            if (place is HirElementAccess { Target.Type: StringType })
                throw new CompilationException("Strings cannot be changed.", position);
            if (place is HirVariable or HirElementAccess or HirObjectField or HirProperty or HirDereference)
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
        Flatten(pattern, value.Type, [], targets);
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
                if (discard.Type is null)
                    RequireComputable(valueType, position);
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

    private static void Flatten(Target pattern, AvaType type, IReadOnlyList<int> path, List<HirAssignmentTarget> targets)
    {
        switch (pattern)
        {
            case PlaceTarget place:
                targets.Add(new HirAssignmentTarget(place.Place, path));
                break;
            case TupleTarget tuple when type is TupleType tupleType:
                for (var index = 0; index < tuple.Elements.Count; index++)
                    Flatten(tuple.Elements[index], tupleType.Elements[index], [.. path, index], targets);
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
        if (ContainsUnresolved(type))
            throw new CompilationException($"Cannot infer a type for '{name}' from '{type}'.", position);
        var symbol = CreateVariable(name, type, position);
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
        BinaryOperator.BitwiseAnd => HirBinaryOperator.BitwiseAnd,
        BinaryOperator.BitwiseOr => HirBinaryOperator.BitwiseOr,
        BinaryOperator.BitwiseXor => HirBinaryOperator.BitwiseXor,
        BinaryOperator.ShiftLeft => HirBinaryOperator.ShiftLeft,
        BinaryOperator.ShiftRight => HirBinaryOperator.ShiftRight,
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

    /// <summary>A call that returns '()' only because of its type arguments does produce a value.</summary>
    private static bool IsVoidCall(HirExpression expression) =>
        expression.Type == AvaType.Unit && expression switch
        {
            HirCall call => call.Method.Symbol.ReturnType == AvaType.Unit,
            HirDispatchedCall call => call.Method.ReturnType == AvaType.Unit,
            _ => false,
        };

    /// <summary>
    /// Rejects a value that cannot be computed without knowing its type, even if nothing uses it. Unlike
    /// 'null' and 'None', that is so for lambdas and for switches whose cases have no type in common.
    /// </summary>
    private static void RequireComputable(AvaType type, int position)
    {
        if (NeedsType(type))
            throw new CompilationException($"Cannot tell the type of '{type}' here.", position);

        static bool NeedsType(AvaType type) => type.Contains(part => part is UnresolvedSwitchType or UnresolvedLambdaType ||
            (part is UnresolvedUnionType union && union.ValueTypes.Any(NeedsType)));
    }

    /// <summary>Whether part of the type is that of 'null', 'None', or the like, which needs context.</summary>
    private static bool ContainsUnresolved(AvaType type) =>
        type.Contains(part => part is NullType or UnresolvedUnionType or UnresolvedSwitchType or UnresolvedLambdaType);
}
