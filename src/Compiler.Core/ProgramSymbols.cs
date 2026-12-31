namespace Ava.Compiler;

/// <summary>Something with code: a declared function or constructor, or one the compiler supplies.</summary>
internal abstract class CallableSymbol(
    TypeDefinition owner,
    IReadOnlyList<TypeParameterType> ownParameters,
    AvaType returnType,
    IReadOnlyList<AvaType> parameterTypes,
    int position)
{
    public TypeDefinition Owner => owner;
    public IReadOnlyList<TypeParameterType> OwnParameters => ownParameters;

    /// <summary>The owner's type parameters, then the symbol's own.</summary>
    public IReadOnlyList<TypeParameterType> AllParameters { get; } = [.. owner.Parameters, .. ownParameters];

    /// <summary>The owner as its own members see it, with its parameters as arguments.</summary>
    public AvaType OwnerType { get; } = owner.Instantiate(owner.Parameters);

    public AvaType ReturnType => returnType;

    /// <summary>The declared parameters, without 'this'.</summary>
    public IReadOnlyList<AvaType> ParameterTypes => parameterTypes;

    public int Position => position;

    /// <summary>Whether only unsafe code may call it.</summary>
    public virtual bool IsUnsafe => false;

    /// <summary>Unique among symbols. Instantiations of generic code add a number.</summary>
    public string AssemblySymbol => $"Ava_{(owner.PackageNumber == 0 ? "" : $"p{owner.PackageNumber}_")}{ManglePlace(owner.Syntax.Namespace)}{Mangle(owner.Name)}_{NamePart}";

    /// <summary>Starts with the number of names, so that it differs from any type's name.</summary>
    private static string ManglePlace(string place) =>
        place.Length == 0 ? "" : $"{place.Count(character => character == '.') + 1}_{string.Join('_', place.Split('.').Select(Mangle))}_";

    // Functions have one part here and everything else two, so they never collide.
    protected internal abstract string NamePart { get; }

    /// <summary>What debuggers call it, after the name of its type. Several can have the same.</summary>
    protected internal abstract string DisplayPart { get; }

    /// <summary>What debuggers call an instantiation, as in 'Geo.Box&lt;int>.Get'. Shared code has the names of type parameters.</summary>
    public string Describe(IReadOnlyList<AvaType> arguments)
    {
        var names = AllParameters.Zip(arguments, (parameter, argument) => argument is SharedReferenceType ? parameter.ToString() : argument.ToString()).ToArray();
        var shared = owner.Parameters.Count;
        return $"{owner.FullName}{List(names[..shared])}.{DisplayPart}{List(names[shared..])}";

        static string List(string?[] names) => names.Length == 0 ? "" : $"<{string.Join(", ", names)}>";
    }

    /// <summary>Keeps '_' free as the separator. Identifiers cannot contain '.', but symbols can.</summary>
    protected static string Mangle(string name) => name.Replace('_', '.').Replace("$", "..").Replace(' ', '_');
}

internal sealed class FunctionSymbol(
    TypeDefinition owner,
    FunctionSyntax syntax,
    IReadOnlyList<TypeParameterType> ownParameters,
    AvaType returnType,
    IReadOnlyList<AvaType> parameterTypes)
    : CallableSymbol(owner, ownParameters, returnType, parameterTypes, syntax.Position)
{
    public FunctionSyntax Syntax => syntax;
    public string Name => syntax.Name;

    /// <summary>The name of the property that this is an accessor of, or null.</summary>
    public string? Property { get; } = syntax.Name.Contains(' ') ? syntax.Name[4..] : null;

    /// <summary>The name to show in messages.</summary>
    public string Description => Property is null ? Name : $"{Property}.{Name[..3]}";

    /// <summary>The compiler cannot check what C code does either.</summary>
    public override bool IsUnsafe => IsForeign || syntax.Modifiers.HasFlag(MethodModifiers.Unsafe);

    /// <summary>Whether the code is a C function.</summary>
    public bool IsForeign => syntax.Import is not null;

    private CallbackSymbol? callback;

    /// <summary>What C calls to call this function.</summary>
    public CallbackSymbol Callback => callback ??= new CallbackSymbol(this);

    public bool IsAsync => syntax.Modifiers.HasFlag(MethodModifiers.Async);

    public bool IsAbstract => syntax.Modifiers.HasFlag(MethodModifiers.Abstract);

    /// <summary>Whether the method to run depends on the object's class.</summary>
    public bool IsVirtual =>
        (syntax.Modifiers & (MethodModifiers.Virtual | MethodModifiers.Abstract | MethodModifiers.Override)) != 0;

    /// <summary>The base class's method that this one overrides, or null.</summary>
    public FunctionSymbol? Overridden { get; set; }

    /// <summary>Whether a derived class overrides this method.</summary>
    public bool IsOverridden { get; set; }

    /// <summary>The method that first declared this one, by which calls are dispatched.</summary>
    public FunctionSymbol Root => Overridden?.Root ?? this;

    protected internal override string NamePart => Mangle(Name);
    protected internal override string DisplayPart => Description;
}

/// <param name="syntax">Null for a primary constructor or an implicit parameterless one.</param>
internal sealed class ConstructorSymbol(
    TypeDefinition owner,
    int index,
    ConstructorSyntax? syntax,
    IReadOnlyList<ParameterSyntax> parameters,
    IReadOnlyList<AvaType> parameterTypes,
    int position)
    : CallableSymbol(owner, [], AvaType.Unit, parameterTypes, position)
{
    public ConstructorSyntax? Syntax => syntax;

    /// <summary>Syntax of the parameters, matching <see cref="CallableSymbol.ParameterTypes"/>.</summary>
    public IReadOnlyList<ParameterSyntax> Parameters => parameters;

    public Access Access => syntax?.Access ?? Access.Public;
    public override bool IsUnsafe => syntax?.IsUnsafe == true;
    protected internal override string NamePart => $"new_{index}";
    protected internal override string DisplayPart => "new";
}

/// <summary>Computes a static field's initial value before Main runs.</summary>
internal sealed class StaticInitializerSymbol(TypeDefinition owner, int index, FieldSyntax syntax)
    : CallableSymbol(owner, [], AvaType.Unit, [], syntax.Position)
{
    public int Index => index;
    public FieldSyntax Syntax => syntax;
    protected internal override string NamePart => $"static_{index}";
    protected internal override string DisplayPart => syntax.Name;
}

/// <summary>Implements an interface method for a boxed struct by calling the struct's method.</summary>
internal sealed class UnboxingSymbol(FunctionSymbol target)
    : CallableSymbol(target.Owner, [], target.ReturnType, target.ParameterTypes, target.Position)
{
    public FunctionSymbol Target => target;
    protected internal override string NamePart => $"unbox_{Mangle(target.Name)}";
    protected internal override string DisplayPart => target.DisplayPart;
}

/// <summary>The code of a lambda. Its first parameter is the object that holds what it captured.</summary>
/// <param name="isAsyncBody">Whether this is instead the body of the enclosing async function, which stops at 'await' and is called again to go on.</param>
internal sealed class LambdaSymbol(CallableSymbol enclosing, FunctionType type, int position, bool isAsyncBody = false)
    : CallableSymbol(enclosing.Owner, enclosing.OwnParameters, type.ReturnType, type.Parameters, position)
{
    /// <summary>Set once the body is bound.</summary>
    public HirFunction? Function { get; set; }

    public bool IsAsyncBody => isAsyncBody;

    protected internal override string NamePart => enclosing.NamePart + (isAsyncBody ? "_async" : $"_lambda_{Position}");
    protected internal override string DisplayPart => $"{enclosing.DisplayPart}.{(isAsyncBody ? "async" : "lambda")}";
}

/// <summary>Lets C code call a static function.</summary>
internal sealed class CallbackSymbol(FunctionSymbol target)
    : CallableSymbol(target.Owner, [], ForeignFunctions.ForeignType(target.ReturnType),
        target.ParameterTypes.Select(ForeignFunctions.ForeignType).ToArray(), target.Position)
{
    public FunctionSymbol Target => target;
    protected internal override string NamePart => $"callback_{Mangle(target.Name)}";
    protected internal override string DisplayPart => target.DisplayPart;
}

/// <summary>The program's entry point if there is more to do than calling Main.</summary>
internal sealed class EntryPointSymbol(FunctionSymbol main)
    : CallableSymbol(main.Owner, [], AvaType.Int, [], main.Position)
{
    protected internal override string NamePart => "main_entry";
    protected internal override string DisplayPart => "Main.start";
}

/// <summary>What the scheduler does around the program's own code. It does nothing if the program cannot start tasks.</summary>
internal sealed class SchedulerHookSymbol(TypeDefinition scheduler, string name)
    : CallableSymbol(scheduler, [], AvaType.Unit, [], scheduler.Syntax.Position)
{
    protected internal override string NamePart => $"{name}_hook";
    protected internal override string DisplayPart => $"{name}.hook";
}

/// <param name="Run">Runs every task until it has ended.</param>
/// <param name="BeginBlocking">Lets another thread go on with the tasks while this one is in a C function.</param>
internal sealed record SchedulerHooks(StaticEntity Instance, HirFunction Run, HirFunction BeginBlocking, HirFunction EndBlocking)
{
    public static SchedulerHooks Create(ProgramSymbols symbols, TypeDefinition definition)
    {
        var scheduler = definition.Instantiate([]);
        var field = definition.StaticFields.FindIndex(field => field.Name == LanguageTypes.SchedulerInstance);
        return new SchedulerHooks(
            new StaticEntity(scheduler, field),
            CreateHook("run", symbols.CallLibrary(scheduler, "Run", new HirStaticField(scheduler, field, scheduler))),
            CreateHook("begin", symbols.CallLibrary(scheduler, "BeginBlocking")),
            CreateHook("end", new HirRuntimeCall("ava_pool_unblock", [], AvaType.Unit)));

        HirFunction CreateHook(string name, HirExpression call)
        {
            var symbol = new SchedulerHookSymbol(definition, name);
            return new HirFunction(symbol, AvaType.Unit, [], [new HirExpressionStatement(call, symbol.Position)], symbol.Position);
        }
    }

    public static HirCall Call(HirFunction hook) => new(new MethodReference(hook.Symbol, []), [], [], AvaType.Unit);
}

internal sealed record TypeMembers(
    TypeDefinition Definition,
    IReadOnlyDictionary<string, TypeParameterType> Scope,
    IReadOnlyDictionary<string, FunctionSymbol> Functions,
    IReadOnlyList<ConstructorSymbol> Constructors,
    IReadOnlyList<StaticInitializerSymbol> StaticInitializers)
{
    /// <summary>The type as its own members see it.</summary>
    public AvaType Type { get; } = Definition.Instantiate(Definition.Parameters);
}

/// <summary>The signatures of every declared member, collected before any body is bound.</summary>
internal sealed class ProgramSymbols
{
    private readonly Dictionary<TypeDefinition, TypeMembers> members = new();
    private readonly Dictionary<string, List<FunctionSymbol>> extensions = new(StringComparer.Ordinal);

    public ProgramSymbols(IReadOnlyList<SourceFile> files)
    {
        Types = new TypeResolver(files);
        foreach (var definition in Types.Definitions)
        {
            var scope = TypeResolver.CreateScope(definition.Parameters, null);
            members.Add(definition, new TypeMembers(
                definition,
                scope,
                CollectFunctions(definition, scope),
                CollectConstructors(definition, scope),
                definition.Syntax.Fields
                    .Where(field => field.IsStatic)
                    .Select((field, index) => new StaticInitializerSymbol(definition, index, field))
                    .ToArray()));
        }
        Types.FinishDeclarations();
        foreach (var type in members.Values.Where(type => type.Definition.Syntax.Language is not null))
            LanguageTypes.Check(type);
        foreach (var indexer in FindExtensions(PropertyNames.Getter(PropertyNames.Indexer)).Concat(FindExtensions(PropertyNames.Setter(PropertyNames.Indexer))))
            CheckExtensionIndexer(indexer);
        foreach (var type in members.Values.Where(type => type.Definition.Syntax.Kind != DeclarationKind.Interface))
        {
            CheckModifiers(type);
            CheckInheritedMembers(type);
        }
        foreach (var type in members.Values.Where(type => type.Definition.Syntax.Kind != DeclarationKind.Interface))
        {
            CheckImplementations(type);
            CheckAbstractMethods(type);
        }
    }

    public TypeResolver Types { get; }

    public IEnumerable<TypeMembers> Members => members.Values;

    /// <summary>Every extension with this name, whether or not it can be used somewhere.</summary>
    public IReadOnlyList<FunctionSymbol> FindExtensions(string name) => extensions.GetValueOrDefault(name) ?? [];

    /// <summary>The members of a declared type, or null for any other.</summary>
    public TypeMembers? Find(AvaType type) => type is IDeclaredType declared ? members[declared.Definition] : null;

    /// <summary>
    /// Finds a function that the type declares or inherits, with the type that declares it. Private
    /// ones of base classes are passed over, unless there is no other or the viewer may use them.
    /// </summary>
    public (FunctionSymbol Function, AvaType Owner)? FindFunction(AvaType type, string name, TypeDefinition? viewer = null)
    {
        (FunctionSymbol, AvaType)? inaccessible = null;
        foreach (var owner in type.SelfAndBases())
        {
            if (Find(owner)?.Functions.TryGetValue(name, out var function) != true)
                continue;
            if (function!.Syntax.Access != Access.Private || function.Owner == viewer || owner == type)
                return (function, owner);
            inaccessible ??= (function, owner);
        }
        return inaccessible;
    }

    /// <summary>Calls a function that a marked type has for the compiler, with an object unless it is static.</summary>
    public HirCall CallLibrary(AvaType type, string name, params HirExpression[] arguments)
    {
        var (function, owner) = FindFunction(type, name)!.Value;
        var parameterTypes = ((IDeclaredType)owner).Substitution().Apply(function.ParameterTypes);
        return new HirCall(
            new MethodReference(function, ((IDeclaredType)owner).Arguments),
            arguments,
            function.Syntax.IsStatic ? parameterTypes : [owner, .. parameterTypes],
            ((IDeclaredType)owner).Substitution().Apply(function.ReturnType));
    }

    /// <summary>The method that objects of a class or values of a struct run for an interface or virtual method.</summary>
    public MethodReference FindImplementation(AvaType type, FunctionSymbol method)
    {
        if (type is ClosureType closure)
            return closure.Method;
        var (function, owner) = FindFunction(type, method.Name)!.Value;
        return new MethodReference(function, ((IDeclaredType)owner).Arguments);
    }

    private Dictionary<string, FunctionSymbol> CollectFunctions(
        TypeDefinition definition,
        IReadOnlyDictionary<string, TypeParameterType> scope)
    {
        var functions = new Dictionary<string, FunctionSymbol>(StringComparer.Ordinal);
        foreach (var function in definition.Syntax.Functions)
        {
            if (BuiltIn.ReservedFunctionNames.Contains(function.Name))
                throw new CompilationException($"{function.Name} is built in and cannot be declared.", function.Position);
            if (definition.Syntax.Properties.Any(property => property.Name == function.Name))
                throw new CompilationException($"'{function.Name}' is already declared as a property.", function.Position);
            if (definition.Syntax.Fields.Any(field => field.Name == function.Name))
                throw new CompilationException($"'{function.Name}' is already declared as a field.", function.Position);
            var parameters = TypeResolver.CreateParameters(function.TypeParameters);
            var functionScope = TypeResolver.CreateScope(parameters, scope);
            Types.ResolveConstraints(function.TypeParameters, parameters, functionScope);
            var symbol = new FunctionSymbol(
                definition,
                function,
                parameters,
                Types.Resolve(function.ReturnType, functionScope),
                ResolveParameters(function.Parameters, functionScope));
            if (symbol.IsForeign)
                ForeignFunctions.Check(symbol);
            if (function.IsExtension)
            {
                CheckExtension(symbol);
                if (!extensions.TryGetValue(function.Name, out var others))
                    extensions.Add(function.Name, others = []);
                others.Add(symbol);
            }
            if (!functions.TryAdd(function.Name, symbol))
                throw new CompilationException($"Function '{function.Name}' is already declared.", function.Position);
        }
        return functions;
    }

    private static void CheckExtension(FunctionSymbol function)
    {
        if (function.Owner.Parameters.Count != 0)
            throw new CompilationException("A type with type parameters cannot contain extensions. Give them to the extension itself.", function.Position);
        if (function.Property is null)
            return;
        var extended = function.ParameterTypes[0];
        if (function.OwnParameters.FirstOrDefault(parameter => !extended.Contains(part => part == parameter)) is { } unknown)
        {
            throw new CompilationException(
                $"The extended type '{extended}' must contain '{unknown}', because there is no place to write type arguments.", function.Position);
        }
        if (function.ReturnType == AvaType.Unit && extended.WithoutNull() is not (ClassType or InterfaceType))
        {
            throw new CompilationException(
                $"Only an extension of a class or an interface can have a setter. This one would change a copy of the '{extended}'.", function.Position);
        }
    }

    /// <summary>Rejects an indexer for a type that has one, because that would always be chosen instead.</summary>
    private void CheckExtensionIndexer(FunctionSymbol function)
    {
        var extended = function.ParameterTypes[0].WithoutNull();
        var indexCount = function.ParameterTypes.Count - (function.ReturnType == AvaType.Unit ? 2 : 1);
        var hasOwn = extended is ArrayType or SliceType or PointerType
            ? indexCount == 1
            : extended.SelfAndBases().Concat(extended.FindInterfaces()).Any(type =>
                Find(type) is { } found && (IsPublic(found, PropertyNames.Getter(PropertyNames.Indexer)) || IsPublic(found, PropertyNames.Setter(PropertyNames.Indexer))));
        if (hasOwn)
            throw new CompilationException($"'{extended}' already has an indexer, which would always be used instead of this one.", function.Position);

        static bool IsPublic(TypeMembers type, string name) =>
            type.Functions.TryGetValue(name, out var accessor) && accessor.Syntax is { Access: Access.Public, IsExtension: false };
    }

    private List<ConstructorSymbol> CollectConstructors(
        TypeDefinition definition,
        IReadOnlyDictionary<string, TypeParameterType> scope)
    {
        var declaration = definition.Syntax;
        var constructors = new List<ConstructorSymbol>();
        if (declaration.PrimaryParameters is not null)
            Add(null, declaration.PrimaryParameters, declaration.Position);
        foreach (var constructor in declaration.Constructors)
            Add(constructor, constructor.Parameters, constructor.Position);

        // A struct without initializers needs no code: new S() is its zero value.
        var needsImplicit = declaration.Kind == DeclarationKind.Class ||
            declaration.Fields.Any(field => !field.IsStatic && field.Initializer is not null);
        if (constructors.Count == 0 && needsImplicit)
            Add(null, [], declaration.Position);
        return constructors;

        void Add(ConstructorSyntax? syntax, IReadOnlyList<ParameterSyntax> parameters, int position)
        {
            var parameterTypes = ResolveParameters(parameters, scope);
            if (constructors.Any(other => other.ParameterTypes.SequenceEqual(parameterTypes)))
                throw new CompilationException("A constructor with the same parameter types is already declared.", position);
            if (syntax is { ChainedArguments: null } or { CallsBase: true } && declaration.PrimaryParameters is not null)
            {
                throw new CompilationException(
                    "A constructor beside a primary constructor must call another one with ': this(...)'.", position);
            }
            constructors.Add(new ConstructorSymbol(definition, constructors.Count, syntax, parameters, parameterTypes, position));
        }
    }

    private AvaType[] ResolveParameters(
        IReadOnlyList<ParameterSyntax> parameters,
        IReadOnlyDictionary<string, TypeParameterType> scope)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var parameter in parameters)
        {
            if (!names.Add(parameter.Name))
                throw new CompilationException($"Parameter '{parameter.Name}' is already declared.", parameter.Position);
        }
        return parameters.Select(parameter => Types.Resolve(parameter.Type, scope)).ToArray();
    }

    private static void CheckModifiers(TypeMembers type)
    {
        var declaration = type.Definition.Syntax;
        if (declaration.Kind == DeclarationKind.Struct)
        {
            var position = declaration.Fields.Where(field => field.Access == Access.Protected).Select(field => (int?)field.Position)
                .Concat(declaration.Functions.Where(function => function.Access == Access.Protected).Select(function => (int?)function.Position))
                .Concat(declaration.Constructors.Where(constructor => constructor.Access == Access.Protected).Select(constructor => (int?)constructor.Position))
                .FirstOrDefault();
            if (position is not null)
                throw new CompilationException("Nothing can derive from a struct, so its members cannot be 'protected'.", position.Value);
        }
        foreach (var function in type.Functions.Values)
        {
            if (function.IsAsync && !TaskRules.IsTask(function.ReturnType))
                throw new CompilationException("An async function must return 'Task' or 'Task<T>'.", function.Position);
            if (declaration.Kind == DeclarationKind.Struct && function.Property is not null && function.ReturnType == AvaType.Unit && !function.Syntax.IsExtension)
            {
                throw new CompilationException(
                    $"A struct's members cannot change it, so {(function.Property == PropertyNames.Indexer ? "an indexer" : $"property '{function.Property}'")} cannot have a setter.", function.Position);
            }
            var modifiers = function.Syntax.Modifiers & ~(MethodModifiers.Unsafe | MethodModifiers.Async);
            if (modifiers == MethodModifiers.None)
                continue;
            var problem = declaration.Kind == DeclarationKind.Struct ? "The methods of a struct cannot be virtual, because nothing can derive from it."
                : function.Syntax.IsStatic ? "A static function cannot be virtual."
                : function.OwnParameters.Count != 0 ? "A virtual method cannot have type parameters of its own."
                : function.Syntax.Access == Access.Private ? "A virtual method cannot be private, because derived classes could not override it."
                : modifiers is not (MethodModifiers.Virtual or MethodModifiers.Abstract or MethodModifiers.Override
                    or (MethodModifiers.Override | MethodModifiers.Sealed))
                    ? "A method is 'virtual', 'abstract', 'override', or 'sealed override'."
                : function.IsAbstract && !declaration.IsAbstract ? $"Class '{type.Type}' must be 'abstract' to have an abstract method."
                : declaration.IsSealed && modifiers == MethodModifiers.Virtual ? $"Class '{type.Type}' is sealed, so nothing could override this."
                : null;
            if (problem is not null)
                throw new CompilationException(problem, function.Position);
        }
    }

    /// <summary>Links overrides to what they override. No other member may reuse an inherited name.</summary>
    private void CheckInheritedMembers(TypeMembers type)
    {
        var baseType = (type.Type as ClassType)?.BaseType;
        foreach (var field in type.Definition.Syntax.Fields)
        {
            CheckNotInherited(baseType, field.Name, field.Position);
            CheckNotInherited(baseType, PropertyNames.Getter(field.Name), field.Position);
            CheckNotInherited(baseType, PropertyNames.Setter(field.Name), field.Position);
        }
        foreach (var function in type.Functions.Values)
        {
            var isOverride = function.Syntax.Modifiers.HasFlag(MethodModifiers.Override);
            var inherited = baseType is null ? null : FindFunction(baseType, function.Name);
            if (inherited is not var (overridden, owner) || overridden.Syntax.Access == Access.Private)
            {
                CheckNotInherited(baseType, function.Name, function.Position);
                CheckNotInherited(baseType, PropertyNames.Getter(function.Name), function.Position);
                CheckNotInherited(baseType, PropertyNames.Setter(function.Name), function.Position);
                if (isOverride)
                    throw new CompilationException($"No base class has '{function.Description}' to override.", function.Position);
                continue;
            }
            if (!overridden.IsVirtual)
            {
                throw new CompilationException(isOverride
                    ? $"'{owner}.{function.Description}' is not virtual, so it cannot be overridden."
                    : $"'{function.Description}' is already declared in base class '{owner}'.", function.Position);
            }
            if (!isOverride)
                throw new CompilationException($"This must be marked 'override', because '{owner}.{function.Description}' is virtual.", function.Position);
            if (overridden.Syntax.Modifiers.HasFlag(MethodModifiers.Sealed))
                throw new CompilationException($"'{owner}.{function.Description}' is sealed, so it cannot be overridden.", function.Position);

            var substitution = ((IDeclaredType)owner).Substitution();
            if (function.Syntax.Access != overridden.Syntax.Access ||
                function.ReturnType != substitution.Apply(overridden.ReturnType) ||
                !function.ParameterTypes.SequenceEqual(substitution.Apply(overridden.ParameterTypes)))
            {
                var access = overridden.Syntax.Access.ToString().ToLowerInvariant();
                throw new CompilationException(
                    $"To override '{owner}.{function.Description}', this must be '{access} override {DescribeSignature(overridden, substitution)}'.",
                    function.Position);
            }
            if (function.IsUnsafe && !overridden.IsUnsafe)
                throw new CompilationException($"This cannot be 'unsafe', because safe code can call it as '{owner}.{function.Description}'.", function.Position);
            TaskRules.CheckImplementation(function, overridden, substitution);
            function.Overridden = overridden;
            overridden.IsOverridden = true;
        }
        foreach (var property in type.Definition.Syntax.Properties)
        {
            CheckNotInherited(baseType, property.Name, property.Position);
            foreach (var accessor in new[] { PropertyNames.Getter(property.Name), PropertyNames.Setter(property.Name) })
            {
                // Overriding one accessor and inheriting the other is fine. Declaring an unrelated one is not.
                var isOverride = type.Functions.Values.Any(function => function.Property == property.Name && function.Overridden is not null);
                if (!isOverride)
                    CheckNotInherited(baseType, accessor, property.Position);
            }
        }
    }

    private void CheckNotInherited(ClassType? baseType, string name, int position)
    {
        if (baseType is null)
            return;
        foreach (var owner in baseType.SelfAndBases())
        {
            var members = Find(owner)!;
            if (members.Definition.Syntax.Fields.Any(field => field.Name == name && field.Access != Access.Private) ||
                (members.Functions.TryGetValue(name, out var function) && function.Syntax.Access != Access.Private))
                throw new CompilationException($"'{PropertyNames.DescribeField(name)}' is already declared in base class '{owner}'.", position);
        }
    }

    private void CheckAbstractMethods(TypeMembers type)
    {
        if (type.Definition.Syntax.IsAbstract)
            return;
        foreach (var owner in type.Type.SelfAndBases().Skip(1))
        {
            foreach (var method in Find(owner)!.Functions.Values.Where(method => method.IsAbstract))
            {
                if (FindFunction(type.Type, method.Name)!.Value.Function.IsAbstract)
                {
                    throw new CompilationException(
                        $"'{type.Type}' must override '{owner}.{method.Description}' or be abstract.", type.Definition.Syntax.Position);
                }
            }
        }
    }

    private static string DescribeSignature(FunctionSymbol method, Substitution substitution)
    {
        var parameters = substitution.Apply(method.ParameterTypes)
            .Zip(method.Syntax.Parameters, (parameterType, parameter) => $"{parameterType} {parameter.Name}")
            .ToArray();
        if (method.Property is null)
            return $"{substitution.Apply(method.ReturnType)} {method.Name}({string.Join(", ", parameters)})";
        var isSetter = method.ReturnType == AvaType.Unit;
        var indexes = string.Join(", ", parameters.Take(method.ParameterTypes.Count - (isSetter ? 1 : 0)));
        var name = method.Property == PropertyNames.Indexer ? $"this[{indexes}]" : method.Property;
        return isSetter
            ? $"{substitution.Apply(method.ParameterTypes[^1])} {name} {{ set; }}"
            : $"{substitution.Apply(method.ReturnType)} {name} {{ get; }}";
    }

    private void CheckImplementations(TypeMembers type)
    {
        foreach (var implemented in type.Type.FindInterfaces())
        {
            var substitution = implemented.Substitution();
            foreach (var method in members[implemented.Definition].Functions.Values)
            {
                var position = type.Definition.Syntax.Position;
                if (FindFunction(type.Type, method.Name) is not var (function, owner) ||
                    (function.Syntax.Access == Access.Private && owner != type.Type))
                    throw new CompilationException($"'{type.Type}' does not implement '{implemented}.{method.Description}'.", position);
                var inherited = ((IDeclaredType)owner).Substitution();
                if (function.Syntax.IsStatic || function.Syntax.Access != Access.Public || function.OwnParameters.Count != 0 ||
                    inherited.Apply(function.ReturnType) != substitution.Apply(method.ReturnType) ||
                    !inherited.Apply(function.ParameterTypes).SequenceEqual(substitution.Apply(method.ParameterTypes)))
                {
                    throw new CompilationException(
                        $"To implement '{implemented}', this must be 'public {DescribeSignature(method, substitution)}'.",
                        function.Position);
                }
                if (function.IsUnsafe)
                    throw new CompilationException($"This cannot be 'unsafe', because safe code can call it as '{implemented}.{method.Description}'.", function.Position);
                TaskRules.CheckImplementation(function, method, substitution);
            }
        }
    }
}
