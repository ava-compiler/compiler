namespace Ava.Compiler;

/// <summary>Finds declared types by the names that each file can use for them.</summary>
internal sealed class TypeNames
{
    private readonly Dictionary<string, TypeDefinition> definitions = new(StringComparer.Ordinal);
    private readonly HashSet<string> namespaces = new(StringComparer.Ordinal);
    private readonly IReadOnlyList<SourceFile> files;
    private readonly int[] starts;

    /// <param name="files">The files of the program, in order of their positions.</param>
    public TypeNames(IReadOnlyList<SourceFile> files)
    {
        this.files = files;
        starts = files.Select(file => file.Start).ToArray();
        foreach (var declaration in Prelude.File.Types)
            Add(declaration);
        foreach (var file in files)
        {
            if (file.Namespace == Prelude.Namespace || file.Namespace.StartsWith($"{Prelude.Namespace}.", StringComparison.Ordinal))
                throw new CompilationException($"The namespace '{file.Namespace}' belongs to the standard library.", file.NamespacePosition);
            AddNamespace(file.Namespace);
            foreach (var declaration in file.Types)
                Add(declaration);
        }

        foreach (var definition in Definitions.Where(definition => namespaces.Contains(definition.FullName)))
            throw new CompilationException($"'{definition.FullName}' is also the name of a namespace.", definition.Syntax.Position);
        foreach (var group in Definitions.GroupBy(definition => definition.Name).Where(group => group.Count() > 1))
        {
            foreach (var definition in group)
                definition.Description = definition.FullName;
        }
        foreach (var file in files)
            CheckUsings(file);
    }

    /// <summary>Every type, those of the library first, then in the order of their declarations.</summary>
    public IEnumerable<TypeDefinition> Definitions => definitions.Values;

    /// <summary>A type that the compiler itself needs, from the library's main namespace.</summary>
    public TypeDefinition FindInLibrary(string name) => definitions[$"{Prelude.Namespace}.{name}"];

    /// <summary>
    /// Finds the type that a name stands for at a position, or null. What the file itself names comes first,
    /// then its own namespace and those around it, then those that it imports, and then the library's main one.
    /// </summary>
    /// <param name="name">May contain dots.</param>
    public TypeDefinition? Find(string name, int position)
    {
        var file = FindFile(position);
        var end = name.IndexOf('.');
        var first = end < 0 ? name : name[..end];
        if (file.Usings.FirstOrDefault(item => item.ShortName == first) is { } alias)
            return definitions.GetValueOrDefault(alias.Name + name[first.Length..]);

        for (var current = file.Namespace; current.Length != 0; current = ParentOf(current))
        {
            if (definitions.TryGetValue($"{current}.{name}", out var found))
                return found;
        }

        // A program's own types must not take the place of those that the library uses.
        if (file != Prelude.File && definitions.TryGetValue(name, out var outermost))
            return outermost;
        if (end >= 0)
            return null;

        var imported = file.Usings
            .Where(item => item.ShortName is null)
            .Select(item => definitions.GetValueOrDefault($"{item.Name}.{name}"))
            .OfType<TypeDefinition>()
            .Distinct()
            .ToArray();
        if (imported.Length > 1)
        {
            throw new CompilationException(
                $"'{name}' could be '{imported[0].FullName}' or '{imported[1].FullName}'. Write one of them in full, or give it a short name with 'using'.",
                position);
        }
        return imported.FirstOrDefault() ?? definitions.GetValueOrDefault($"{Prelude.Namespace}.{name}");
    }

    /// <summary>What to add to a message about an unknown name, if a type in another namespace has it.</summary>
    public string Suggest(string name)
    {
        var candidates = Definitions.Where(definition => definition.Name == name && definition.Syntax.Namespace.Length != 0).ToArray();
        return candidates.Length == 0 ? "" : $" To use '{candidates[0].FullName}', add 'using {candidates[0].Syntax.Namespace};'.";
    }

    public bool IsNamespace(string name) => namespaces.Contains(name);

    private SourceFile FindFile(int position) =>
        position == Prelude.Position ? Prelude.File : files[SourceSet.FindLast(starts, position)];

    private void Add(TypeDeclarationSyntax declaration)
    {
        if (Prelude.ReservedTypeNames.Contains(declaration.Name))
            throw new CompilationException($"The type name '{declaration.Name}' is reserved.", declaration.Position);
        var definition = new TypeDefinition(declaration, TypeResolver.CreateParameters(declaration.TypeParameters));
        AddNamespace(declaration.Namespace);
        if (!definitions.TryAdd(definition.FullName, definition))
            throw new CompilationException($"Type '{definition.FullName}' is already declared.", declaration.Position);
    }

    private void AddNamespace(string name)
    {
        for (; name.Length != 0; name = ParentOf(name))
            namespaces.Add(name);
    }

    private static string ParentOf(string name) => name[..Math.Max(name.LastIndexOf('.'), 0)];

    private void CheckUsings(SourceFile file)
    {
        var shortNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in file.Usings)
        {
            if (item.ShortName is not null && Prelude.ReservedTypeNames.Contains(item.ShortName))
                throw new CompilationException($"The type name '{item.ShortName}' is reserved.", item.Position);
            if (item.ShortName is not null && !shortNames.Add(item.ShortName))
                throw new CompilationException($"The short name '{item.ShortName}' is already declared.", item.Position);
            if (namespaces.Contains(item.Name))
                continue;
            if (!definitions.ContainsKey(item.Name))
                throw new CompilationException($"There is no namespace{(item.ShortName is null ? "" : " or type")} '{item.Name}'.", item.Position);
            if (item.ShortName is null)
            {
                throw new CompilationException(
                    $"'{item.Name}' is a type, not a namespace. To give it a short name, write 'using Name = {item.Name};'.", item.Position);
            }
        }
    }
}
