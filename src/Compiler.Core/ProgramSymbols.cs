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

    /// <summary>Unique among symbols. Instantiations of generic code add a number.</summary>
    public string AssemblySymbol => $"Ava_{Mangle(owner.Name)}_{NamePart}";

    // Functions have one part here and everything else two, so they never collide.
    protected abstract string NamePart { get; }

    /// <summary>Keeps '_' free as the separator. Identifiers cannot contain '.', but symbols can.</summary>
    protected static string Mangle(string name) => name.Replace('_', '.');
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
    protected override string NamePart => Mangle(Name);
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

    public bool IsPrivate => syntax?.IsPrivate == true;
    protected override string NamePart => $"new_{index}";
}

/// <summary>Computes a static field's initial value before Main runs.</summary>
internal sealed class StaticInitializerSymbol(TypeDefinition owner, int index, FieldSyntax syntax)
    : CallableSymbol(owner, [], AvaType.Unit, [], syntax.Position)
{
    public int Index => index;
    public FieldSyntax Syntax => syntax;
    protected override string NamePart => $"static_{index}";
}

/// <summary>Implements an interface method for a boxed struct by calling the struct's method.</summary>
internal sealed class UnboxingSymbol(FunctionSymbol target)
    : CallableSymbol(target.Owner, [], target.ReturnType, target.ParameterTypes, target.Position)
{
    public FunctionSymbol Target => target;
    protected override string NamePart => $"unbox_{Mangle(target.Name)}";
}

/// <summary>The program's entry point when Main returns a Result: reports an error, if any.</summary>
internal sealed class ResultMainSymbol(FunctionSymbol main)
    : CallableSymbol(main.Owner, [], AvaType.Int, [], main.Position)
{
    protected override string NamePart => "main_result";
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

    public ProgramSymbols(SourceFile source)
    {
        Types = new TypeResolver([.. Prelude.Declarations, .. source.Types]);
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
        foreach (var type in members.Values.Where(type => type.Definition.Syntax.Kind != DeclarationKind.Interface))
            CheckImplementations(type);
    }

    public TypeResolver Types { get; }

    public IEnumerable<TypeMembers> Members => members.Values;

    /// <summary>The members of a declared type, or null for any other.</summary>
    public TypeMembers? Find(AvaType type) => type is IDeclaredType declared ? members[declared.Definition] : null;

    /// <summary>The method that a class or struct implements an interface method with.</summary>
    public MethodReference FindImplementation(AvaType type, FunctionSymbol method) =>
        new(Find(type)!.Functions[method.Name], ((IDeclaredType)type).Arguments);

    private Dictionary<string, FunctionSymbol> CollectFunctions(
        TypeDefinition definition,
        IReadOnlyDictionary<string, TypeParameterType> scope)
    {
        var functions = new Dictionary<string, FunctionSymbol>(StringComparer.Ordinal);
        foreach (var function in definition.Syntax.Functions)
        {
            if (Prelude.ReservedFunctionNames.Contains(function.Name))
                throw new CompilationException($"{function.Name} is built in and cannot be declared.", function.Position);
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
            if (!functions.TryAdd(function.Name, symbol))
                throw new CompilationException($"Function '{function.Name}' is already declared.", function.Position);
        }
        return functions;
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
            if (syntax is { ChainedArguments: null } && declaration.PrimaryParameters is not null)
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

    private void CheckImplementations(TypeMembers type)
    {
        foreach (var implemented in type.Type.FindInterfaces())
        {
            var substitution = implemented.Substitution();
            foreach (var method in members[implemented.Definition].Functions.Values)
            {
                var position = type.Definition.Syntax.Position;
                if (!type.Functions.TryGetValue(method.Name, out var function))
                    throw new CompilationException($"'{type.Type}' does not implement '{implemented}.{method.Name}'.", position);
                if (function.Syntax.IsStatic || function.Syntax.IsPrivate || function.OwnParameters.Count != 0 ||
                    function.ReturnType != substitution.Apply(method.ReturnType) ||
                    !function.ParameterTypes.SequenceEqual(substitution.Apply(method.ParameterTypes)))
                {
                    var parameters = string.Join(", ", substitution.Apply(method.ParameterTypes)
                        .Zip(method.Syntax.Parameters, (parameterType, parameter) => $"{parameterType} {parameter.Name}"));
                    throw new CompilationException(
                        $"To implement '{implemented}', this must be 'public {substitution.Apply(method.ReturnType)} {method.Name}({parameters})'.",
                        function.Position);
                }
            }
        }
    }
}
