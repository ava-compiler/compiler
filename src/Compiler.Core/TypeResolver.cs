namespace Ava.Compiler;

/// <summary>Turns type syntax into types and checks type declarations.</summary>
internal sealed class TypeResolver
{
    private readonly Dictionary<string, AvaType> types = new(StringComparer.Ordinal);

    public TypeResolver(SourceFile source)
    {
        foreach (var declaration in source.Types)
        {
            AvaType type = declaration.IsClass ? new ClassType(declaration.Name) : new StructType(declaration.Name);
            if (!types.TryAdd(declaration.Name, type))
                throw new CompilationException($"Type '{declaration.Name}' is already declared.", declaration.Position);
        }

        foreach (var declaration in source.Types)
        {
            var type = (IDeclaredType)types[declaration.Name];
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var field in declaration.Fields)
            {
                if (!names.Add(field.Name))
                    throw new CompilationException($"Field '{field.Name}' is already declared.", field.Position);
                type.AddField(new FieldDeclaration(field.Name, Resolve(field.Type), field.IsPrivate, field.IsReadonly));
            }
        }

        var finished = new HashSet<StructType>();
        foreach (var declaration in source.Types)
            CheckFinite(types[declaration.Name], new HashSet<StructType>(), finished, declaration.Position);
    }

    public AvaType? Find(string name) => types.GetValueOrDefault(name);

    public AvaType Resolve(TypeSyntax syntax) => syntax switch
    {
        KeywordTypeSyntax keyword => keyword.Type,
        NamedTypeSyntax name => Find(name.Name)
            ?? throw new CompilationException($"Unknown type '{name.Name}'.", name.Position),
        ArrayTypeSyntax array => new ArrayType(Resolve(array.Element)),
        NullableTypeSyntax nullable => ResolveNullable(nullable),
        SliceTypeSyntax slice => new SliceType(Resolve(slice.Element)),
        TupleTypeSyntax tuple => new TupleType(tuple.Elements.Select(Resolve).ToArray()),
        _ => throw new InvalidOperationException($"Type syntax {syntax.GetType().Name} has no concrete type."),
    };

    private NullableType ResolveNullable(NullableTypeSyntax syntax)
    {
        var element = Resolve(syntax.Element);
        if (element is not (ClassType or ArrayType))
            throw new CompilationException($"'?' applies only to class and array types, not '{element}'.", syntax.Position);
        return new NullableType(element);
    }

    /// <summary>Rejects structs that contain themselves by value. Arrays and slices are references.</summary>
    private static void CheckFinite(AvaType type, HashSet<StructType> containers, HashSet<StructType> finished, int position)
    {
        if (type is not AggregateType aggregate)
            return;
        var structType = type as StructType;
        if (structType is not null)
        {
            if (finished.Contains(structType))
                return;
            if (!containers.Add(structType))
                throw new CompilationException($"Struct '{structType}' contains itself.", position);
        }
        foreach (var field in aggregate.Declarations)
            CheckFinite(field.Type, containers, finished, position);
        if (structType is not null)
        {
            containers.Remove(structType);
            finished.Add(structType);
        }
    }
}
