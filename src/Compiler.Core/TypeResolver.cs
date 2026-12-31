namespace Ava.Compiler;

/// <summary>Turns type syntax into types and checks type declarations.</summary>
internal sealed class TypeResolver
{
    private readonly TypeNames names;

    // Type arguments can only be checked once every declaration's interfaces are known.
    private List<Action>? delayedChecks = new();

    public TypeResolver(IReadOnlyList<SourceFile> files)
    {
        names = new TypeNames(files);
        foreach (var definition in Definitions)
        {
            var scope = CreateScope(definition.Parameters, null);
            ResolveConstraints(definition.Syntax.TypeParameters, definition.Parameters, scope);
            foreach (var (index, syntax) in definition.Syntax.Bases.Index())
            {
                if (definition.Syntax.Kind == DeclarationKind.Class && Resolve(syntax, scope) is ClassType baseClass)
                {
                    SetBaseClass(definition, baseClass, index, syntax.Position);
                    continue;
                }
                var resolved = ResolveInterface(syntax, scope);
                if (definition.Interfaces.Contains(resolved))
                    throw new CompilationException($"'{resolved}' is listed twice.", syntax.Position);
                definition.Interfaces.Add(resolved);
            }
            if (definition.Syntax.BaseArguments is not null)
            {
                if (definition.BaseClass is null)
                    throw new CompilationException("An interface has no constructor to pass arguments to.", definition.Syntax.Position);
                if (definition.Syntax.PrimaryParameters is null)
                {
                    throw new CompilationException(
                        $"Arguments for the base class need a primary constructor: 'class {definition.Description}(...) : {definition.BaseClass}(...)'.",
                        definition.Syntax.Position);
                }
            }
        }
        foreach (var definition in Definitions)
            CheckInheritance(definition, new HashSet<TypeDefinition>(), definition.Syntax.Position);

        foreach (var definition in Definitions)
            ResolveFields(definition);
        var finiteTypes = new HashSet<AvaType>();
        foreach (var definition in Definitions)
            CheckFinite(definition.Instantiate(definition.Parameters), new HashSet<AvaType>(), finiteTypes, definition.Syntax);
        foreach (var definition in Definitions)
        {
            Sendability.CheckDeclaration(definition);
            CheckLayout(definition);
            foreach (var (syntax, field) in definition.Syntax.Fields.Where(field => field.IsStatic).Zip(definition.StaticFields))
            {
                if (!syntax.IsReadonly)
                    throw new CompilationException("Static fields must be 'readonly'.", syntax.Position);
                if (!field.Type.IsSendable)
                {
                    throw new CompilationException(
                        $"Static field '{field.Description}' has type '{field.Type}', which threads cannot safely share: {Sendability.Explain(field.Type)}.", syntax.Position);
                }
            }
        }
    }

    public IEnumerable<TypeDefinition> Definitions => names.Definitions;

    public TypeNames Names => names;

    /// <summary>Runs the checks that had to wait for every signature. Later ones run at once.</summary>
    public void FinishDeclarations()
    {
        var checks = delayedChecks!;
        delayedChecks = null;
        foreach (var check in checks)
            check();
    }

    public static TypeParameterType[] CreateParameters(IReadOnlyList<TypeParameterSyntax> syntax)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var parameter in syntax)
        {
            if (!names.Add(parameter.Name))
                throw new CompilationException($"Type parameter '{parameter.Name}' is already declared.", parameter.Position);
        }
        return syntax.Select(parameter => new TypeParameterType(parameter.Name)).ToArray();
    }

    /// <summary>The type parameters in reach by name; inner ones hide outer ones.</summary>
    public static IReadOnlyDictionary<string, TypeParameterType> CreateScope(
        IReadOnlyList<TypeParameterType> parameters,
        IReadOnlyDictionary<string, TypeParameterType>? outer)
    {
        var scope = new Dictionary<string, TypeParameterType>(outer ?? new Dictionary<string, TypeParameterType>(), StringComparer.Ordinal);
        foreach (var parameter in parameters)
            scope[parameter.ToString()] = parameter;
        return scope;
    }

    public void ResolveConstraints(
        IReadOnlyList<TypeParameterSyntax> syntax,
        IReadOnlyList<TypeParameterType> parameters,
        IReadOnlyDictionary<string, TypeParameterType> scope)
    {
        foreach (var (parameterSyntax, parameter) in syntax.Zip(parameters))
        {
            parameter.RequiresEquatable = parameterSyntax.IsEquatable;
            parameter.RequiresSendable = parameterSyntax.IsSendable;
            parameter.Constraints = parameterSyntax.Constraints
                .Select(constraint => ResolveInterface(constraint, scope))
                .ToArray();
        }
    }

    public AvaType Resolve(TypeSyntax syntax, IReadOnlyDictionary<string, TypeParameterType> scope) => syntax switch
    {
        KeywordTypeSyntax keyword => keyword.Type,
        NamedTypeSyntax name => ResolveNamed(name, scope),
        ArrayTypeSyntax array => new ArrayType(Resolve(array.Element, scope)),
        NullableTypeSyntax nullable => ResolveNullable(nullable, scope),
        PointerTypeSyntax pointer => ResolvePointer(pointer, scope),
        FunctionTypeSyntax function => new FunctionType(
            function.Parameters.Select(parameter => Resolve(parameter, scope)).ToArray(),
            Resolve(function.ReturnType, scope)),
        TupleTypeSyntax tuple => new TupleType(tuple.Elements.Select(element => Resolve(element, scope)).ToArray()),
        _ => throw new InvalidOperationException($"Type syntax {syntax.GetType().Name} has no concrete type."),
    };

    /// <summary>Requires that each argument meets the requirements of its parameter.</summary>
    public void CheckArguments(IReadOnlyList<TypeParameterType> parameters, IReadOnlyList<AvaType> arguments, int position)
    {
        if (delayedChecks is not null)
        {
            delayedChecks.Add(() => CheckArguments(parameters, arguments, position));
            return;
        }
        var substitution = new Substitution(parameters, arguments);
        foreach (var (parameter, argument) in parameters.Zip(arguments))
        {
            if (FindProblem(parameter, argument, substitution) is { } problem)
                throw new CompilationException(problem, position);
        }
    }

    /// <summary>Says which requirement of its parameter an argument does not meet, or returns null.</summary>
    public static string? FindProblem(TypeParameterType parameter, AvaType argument, Substitution substitution)
    {
        foreach (var constraint in parameter.Constraints.Select(substitution.Apply))
        {
            if (!argument.FindInterfaces().Contains(constraint))
                return $"Type '{argument}' does not implement '{constraint}', which '{parameter}' requires.";
        }
        if (parameter.RequiresEquatable && !argument.IsEquatable)
            return $"Type '{argument}' has no equality, which '{parameter}' requires.";
        return parameter.RequiresSendable && !argument.IsSendable
            ? $"'{argument}' is not sendable, which '{parameter}' requires: {Sendability.Explain(argument)}."
            : null;
    }

    private AvaType ResolveNamed(NamedTypeSyntax syntax, IReadOnlyDictionary<string, TypeParameterType> scope)
    {
        var arguments = syntax.Arguments.Select(argument => Resolve(argument, scope)).ToArray();
        if (scope.TryGetValue(syntax.Name, out var parameter))
        {
            RequireCount(0);
            return parameter;
        }
        switch (syntax.Name)
        {
            case "string":
                RequireCount(0);
                return AvaType.String;
            case "Slice":
                RequireCount(1);
                return new SliceType(arguments[0]);
            case BuiltIn.SendableType:
                RequireCount(1);
                return arguments[0] is FunctionType function
                    ? new FunctionType(function.Parameters, function.ReturnType, isSendable: true)
                    : throw new CompilationException($"'{BuiltIn.SendableType}' is only for function types, not '{arguments[0]}'.", syntax.Position);
            case BuiltIn.EquatableInterface or BuiltIn.SendableInterface:
                throw new CompilationException(
                    $"'{syntax.Name}' can only be used in a 'where' clause. The compiler finds out by itself which types meet it.", syntax.Position);
        }
        if (names.Find(syntax.Name, syntax.Position) is not { } definition)
            throw new CompilationException($"Unknown type '{syntax.Name}'.{names.Suggest(syntax.Name, syntax.Position)}", syntax.Position);
        if (arguments.Length == 0 && TaskRules.IsTask(definition))
            arguments = [AvaType.Unit];
        RequireCount(definition.Parameters.Count);
        CheckArguments(definition.Parameters, arguments, syntax.Position);
        return definition.Instantiate(arguments);

        void RequireCount(int count)
        {
            if (arguments.Length != count)
            {
                throw new CompilationException(
                    $"Type '{syntax.Name}' takes {count} type argument{(count == 1 ? "" : "s")}, not {arguments.Length}.",
                    syntax.Position);
            }
        }
    }

    private InterfaceType ResolveInterface(TypeSyntax syntax, IReadOnlyDictionary<string, TypeParameterType> scope) =>
        Resolve(syntax, scope) is var type && type is InterfaceType resolved
            ? resolved
            : throw new CompilationException($"'{type}' is not an interface.", syntax.Position);

    private static void SetBaseClass(TypeDefinition definition, ClassType baseClass, int index, int position)
    {
        if (index != 0)
        {
            throw new CompilationException(
                definition.BaseClass is null ? "The base class must come before the interfaces." : "A class can have only one base class.",
                position);
        }
        if (baseClass.Definition.Syntax.IsSealed)
            throw new CompilationException($"Class '{baseClass}' is sealed, so nothing can derive from it.", position);
        definition.BaseClass = baseClass;
        baseClass.Definition.HasDerived = true;
    }

    private NullableType ResolveNullable(NullableTypeSyntax syntax, IReadOnlyDictionary<string, TypeParameterType> scope)
    {
        var element = Resolve(syntax.Element, scope);
        if (!element.IsReference || element is NullableType)
        {
            throw new CompilationException(
                $"'?' applies only to reference types, not '{element}'. Use 'Option<{element}>' instead.", syntax.Position);
        }
        return new NullableType(element);
    }

    private PointerType ResolvePointer(PointerTypeSyntax syntax, IReadOnlyDictionary<string, TypeParameterType> scope)
    {
        var element = Resolve(syntax.Element, scope);
        if (delayedChecks is null)
            RequireUnmanaged(element, "A pointer cannot point to", syntax.Position);
        else
            delayedChecks.Add(() => RequireUnmanaged(element, "A pointer cannot point to", syntax.Position));
        return new PointerType(element);
    }

    public static void RequireUnmanaged(AvaType type, string problem, int position)
    {
        if (type.IsUnmanaged)
            return;
        var reason = type is TypeParameterType ? "it could stand for a managed reference"
            : type.IsReference ? "it is a managed reference"
            : "it contains or could contain managed references";
        throw new CompilationException($"{problem} '{type}', because {reason}.", position);
    }

    private void ResolveFields(TypeDefinition definition)
    {
        var scope = CreateScope(definition.Parameters, null);
        var names = new HashSet<string>(StringComparer.Ordinal);
        var tag = definition.Syntax.Cases.Any(item => item.Parameters.Count == 0) ? 1 : 0;
        var first = definition.Syntax.Cases.FirstOrDefault(item => item.Parameters.Count == 0);
        foreach (var item in definition.Syntax.Cases)
        {
            if (item.Parameters.GroupBy(parameter => parameter.Name).FirstOrDefault(group => group.Count() > 1) is { } repeated)
                throw new CompilationException($"Value '{repeated.Key}' is already declared.", repeated.Last().Position);
            definition.Cases.Add(new UnionCase(
                definition, item, item == first ? 0 : tag++, item.Parameters.Select(parameter => Resolve(parameter.Type, scope)).ToArray()));
        }
        foreach (var property in definition.Syntax.Properties)
        {
            if (!names.Add(property.Name))
                throw new CompilationException($"Property '{property.Name}' is already declared.", property.Position);
        }
        foreach (var field in definition.Syntax.Fields)
        {
            if (!names.Add(field.Name))
                throw new CompilationException($"Field '{field.Name}' is already declared.", field.Position);
            (field.IsStatic ? definition.StaticFields : definition.Fields)
                .Add(new FieldDeclaration(field.Name, Resolve(field.Type, scope), field.Access, field.IsReadonly, definition) { Offset = field.Offset });
        }
    }

    /// <summary>Checks what [Pack] and [Offset] do to a type.</summary>
    private static void CheckLayout(TypeDefinition definition)
    {
        var syntax = definition.Syntax;
        var fields = syntax.Fields.Where(field => !field.IsStatic).ToArray();
        if (syntax.Fields.FirstOrDefault(field => field.Offset is not null && (field.IsStatic || syntax.Kind != DeclarationKind.Struct)) is { } misplaced)
            throw new CompilationException("[Offset] is only for the fields of a struct that are not static.", misplaced.Position);
        var hasOffsets = fields.Any(field => field.Offset is not null);
        if (!hasOffsets && syntax.Pack is null)
            return;
        if (definition.Parameters.Count != 0)
            throw new CompilationException("A generic struct cannot have [Pack] or [Offset].", syntax.Position);
        foreach (var (field, declaration) in fields.Zip(definition.Fields))
        {
            var description = $"Field '{declaration.Description}'";
            if (declaration.Type.Leaves.Any(leaf => leaf.Type == ScalarType.Reference))
            {
                throw new CompilationException(
                    $"{description} contains a reference, which a struct with [Pack] or [Offset] cannot have.", field.Position);
            }
            if (!hasOffsets)
                continue;
            if (field.Offset is not { } offset)
                throw new CompilationException($"{description} needs an [Offset], because another field has one.", field.Position);
            var alignment = Math.Min(declaration.Type.Alignment, syntax.Pack ?? int.MaxValue);
            if (offset % alignment != 0)
            {
                throw new CompilationException(
                    $"The offset of a '{declaration.Type}' must be a multiple of {alignment}. Add [Pack(1)] to the struct to allow any.", field.Position);
            }
        }
    }

    private static void CheckInheritance(TypeDefinition definition, HashSet<TypeDefinition> path, int position)
    {
        if (!path.Add(definition))
            throw new CompilationException($"'{definition.Description}' inherits from itself.", position);
        foreach (var inherited in definition.Interfaces)
            CheckInheritance(inherited.Definition, path, position);
        if (definition.BaseClass is not null)
            CheckInheritance(definition.BaseClass.Definition, path, position);
        path.Remove(definition);
    }

    /// <summary>Rejects structs that contain themselves by value, which would need infinite space.</summary>
    /// <param name="finished">Types already found to be finite, which need not be visited again.</param>
    private static void CheckFinite(
        AvaType type,
        HashSet<AvaType> containers,
        HashSet<AvaType> finished,
        TypeDeclarationSyntax start)
    {
        if (type is not AggregateType aggregate || finished.Contains(type))
            return;
        if (!containers.Add(type) || AvaType.AreEndless([type]))
            throw new CompilationException($"{start.Kind} '{start.Name}' contains itself.", start.Position);
        foreach (var field in aggregate.Declarations)
            CheckFinite(field.Type, containers, finished, start);
        containers.Remove(type);
        finished.Add(type);
        if (containers.Count != 0)
            return;
        try
        {
            _ = type.Size;
        }
        catch (ValueTooLargeException exception)
        {
            throw exception.At(start.Position);
        }
    }
}
