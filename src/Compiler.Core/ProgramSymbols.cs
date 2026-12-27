namespace Ava.Compiler;

/// <param name="Owner">The class or struct that declares the member.</param>
internal sealed record FunctionSymbol(
    AvaType Owner,
    FunctionSyntax Syntax,
    AvaType ReturnType,
    IReadOnlyList<AvaType> ParameterTypes)
{
    public string Name => Syntax.Name;
    public string AssemblySymbol => $"{ProgramSymbols.Prefix(Owner)}_{ProgramSymbols.Mangle(Name)}";
}

/// <param name="Parameters">Syntax of the parameters, matching <paramref name="ParameterTypes"/>.</param>
/// <param name="Syntax">Null for a primary constructor or an implicit parameterless one.</param>
internal sealed record ConstructorSymbol(
    AvaType Owner,
    int Index,
    ConstructorSyntax? Syntax,
    IReadOnlyList<ParameterSyntax> Parameters,
    IReadOnlyList<AvaType> ParameterTypes,
    int Position)
{
    public bool IsPrivate => Syntax?.IsPrivate == true;

    // Functions have two parts after the prefix and constructors three, so they never collide.
    public string AssemblySymbol => $"{ProgramSymbols.Prefix(Owner)}_new_{Index}";
}

internal sealed record TypeMembers(
    TypeDeclarationSyntax Syntax,
    AvaType Type,
    IReadOnlyDictionary<string, FunctionSymbol> Functions,
    IReadOnlyList<ConstructorSymbol> Constructors)
{
    public bool HasPrimaryConstructor => Syntax.PrimaryParameters is not null;
}

/// <summary>The signatures of every declared member, collected before any body is bound.</summary>
internal sealed class ProgramSymbols
{
    private readonly Dictionary<AvaType, TypeMembers> members = new();

    public ProgramSymbols(SourceFile source)
    {
        Types = new TypeResolver(source);
        foreach (var declaration in source.Types)
        {
            var type = Types.Find(declaration.Name)!;
            members.Add(type, new TypeMembers(
                declaration, type, CollectFunctions(declaration, type), CollectConstructors(declaration, type)));
        }
    }

    public TypeResolver Types { get; }

    public IEnumerable<TypeMembers> Members => members.Values;

    public TypeMembers? Find(AvaType type) => members.GetValueOrDefault(type);

    public static string Prefix(AvaType owner) => $"Ava_{Mangle(owner.ToString()!)}";

    /// <summary>Keeps '_' free as the separator. Identifiers cannot contain '.', but symbols can.</summary>
    public static string Mangle(string name) => name.Replace('_', '.');

    private Dictionary<string, FunctionSymbol> CollectFunctions(TypeDeclarationSyntax declaration, AvaType type)
    {
        var functions = new Dictionary<string, FunctionSymbol>(StringComparer.Ordinal);
        foreach (var function in declaration.Functions)
        {
            if (!function.IsStatic && !declaration.IsClass)
                throw new CompilationException("Struct instance methods are not supported in this slice.", function.Position);
            if (function.Name == "GetHashCode")
                throw new CompilationException("GetHashCode is built in and cannot be declared.", function.Position);
            if (declaration.Fields.Any(field => field.Name == function.Name))
                throw new CompilationException($"'{function.Name}' is already declared as a field.", function.Position);
            var symbol = new FunctionSymbol(
                type, function, Types.Resolve(function.ReturnType), ResolveParameters(function.Parameters));
            if (!functions.TryAdd(function.Name, symbol))
                throw new CompilationException($"Function '{function.Name}' is already declared.", function.Position);
        }
        return functions;
    }

    private List<ConstructorSymbol> CollectConstructors(TypeDeclarationSyntax declaration, AvaType type)
    {
        var constructors = new List<ConstructorSymbol>();
        if (declaration.PrimaryParameters is not null)
            Add(null, declaration.PrimaryParameters, declaration.Position);
        foreach (var constructor in declaration.Constructors)
            Add(constructor, constructor.Parameters, constructor.Position);

        // A struct without initializers needs no code: new S() is its zero value.
        var needsImplicit = declaration.IsClass || declaration.Fields.Any(field => field.Initializer is not null);
        if (constructors.Count == 0 && needsImplicit)
            Add(null, [], declaration.Position);
        return constructors;

        void Add(ConstructorSyntax? syntax, IReadOnlyList<ParameterSyntax> parameters, int position)
        {
            var parameterTypes = ResolveParameters(parameters);
            if (constructors.Any(other => other.ParameterTypes.SequenceEqual(parameterTypes)))
                throw new CompilationException("A constructor with the same parameter types is already declared.", position);
            if (syntax is { ChainedArguments: null } && declaration.PrimaryParameters is not null)
            {
                throw new CompilationException(
                    "A constructor beside a primary constructor must call another one with ': this(...)'.", position);
            }
            constructors.Add(new ConstructorSymbol(type, constructors.Count, syntax, parameters, parameterTypes, position));
        }
    }

    private AvaType[] ResolveParameters(IReadOnlyList<ParameterSyntax> parameters)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var parameter in parameters)
        {
            if (!names.Add(parameter.Name))
                throw new CompilationException($"Parameter '{parameter.Name}' is already declared.", parameter.Position);
        }
        return parameters.Select(parameter => Types.Resolve(parameter.Type)).ToArray();
    }
}
