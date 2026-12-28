namespace Ava.Compiler;

/// <summary>Finds declared types by the names that each file can use for them.</summary>
internal sealed class TypeNames
{
    private readonly List<TypeDefinition> all = [];

    /// <summary>The types by their full names. Packages do not know each other, so they can choose the same ones.</summary>
    private readonly Dictionary<string, List<TypeDefinition>> definitions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<TypeDefinition>> unionsByCase = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TypeDefinition> marked = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<Package>> namespaces = new(StringComparer.Ordinal);
    private readonly List<Package> installed = [];
    private readonly IReadOnlyList<SourceFile> files;
    private readonly int[] starts;

    /// <param name="files">The files of the program and its libraries, in order of their positions.</param>
    public TypeNames(IReadOnlyList<SourceFile> files)
    {
        this.files = files;
        starts = files.Select(file => file.Start).ToArray();
        foreach (var file in files.OrderBy(file => file.Package.IsProgram))
        {
            if (!file.Package.IsStandard &&
                (file.Namespace == Library.Namespace || file.Namespace.StartsWith($"{Library.Namespace}.", StringComparison.Ordinal)))
                throw new CompilationException($"The namespace '{file.Namespace}' belongs to the standard library.", file.NamespacePosition);
            if (file.Package.NeedsNamespaces && file.Namespace.Length == 0 && file.Types.Count != 0)
                throw new CompilationException("The files of a package need a 'namespace', so that its types cannot be mixed up with a program's.", file.Types[0].Position);
            AddNamespace(file.Namespace, file.Package);
            foreach (var declaration in file.Types)
                Add(declaration);
        }

        foreach (var definition in all.Where(definition => namespaces.TryGetValue(definition.FullName, out var packages) && packages.Contains(definition.Syntax.Package)))
            throw new CompilationException($"'{definition.FullName}' is also the name of a namespace.", definition.Syntax.Position);
        foreach (var group in Definitions.Where(IsShown).GroupBy(definition => definition.Name).Where(group => group.Count() > 1))
        {
            foreach (var definition in group)
            {
                definition.Description = group.Count(other => other.FullName == definition.FullName) == 1 || definition.Syntax.Package.IsProgram
                    ? definition.FullName
                    : $"{definition.FullName} ({definition.Syntax.Package.Name})";
            }
        }
        foreach (var file in files)
            CheckUsings(file);
    }

    /// <summary>Every type, those of the library first, then in the order of their declarations.</summary>
    public IEnumerable<TypeDefinition> Definitions => all;

    /// <summary>The type that is marked with [Language] as the one that syntax needs, or null.</summary>
    public TypeDefinition? FindMarkedOrNull(string marker) => marked.GetValueOrDefault(marker);

    public TypeDefinition FindMarked(string marker, int position) => FindMarkedOrNull(marker) ??
        throw new CompilationException($"This needs a type that is marked with [Language(\"{marker}\")], and no package has one.", position);

    /// <summary>
    /// Finds the type that a name stands for at a position, or null. What the file itself names comes first,
    /// then its own namespace and those around it, then those that it imports, and then the library's main one.
    /// </summary>
    /// <param name="name">May contain dots.</param>
    public TypeDefinition? Find(string name, int position)
    {
        var found = FindAll(name, position);
        if (found.Count > 1)
        {
            if (found[0].FullName == found[1].FullName)
            {
                throw new CompilationException(
                    $"'{found[0].FullName}' is in the package '{found[0].Syntax.Package.Name}' and in '{found[1].Syntax.Package.Name}', so it cannot be used.", position);
            }
            throw new CompilationException(
                $"'{name}' could be '{found[0].FullName}' or '{found[1].FullName}'. Write one of them in full, or give it a short name with 'using'.",
                position);
        }
        return found.FirstOrDefault();
    }

    /// <summary>The unions that a file can use by their names alone and that have a case with this name.</summary>
    public IReadOnlyList<TypeDefinition> FindUnionsWithCase(string name, int position)
    {
        if (!unionsByCase.TryGetValue(name, out var unions))
            return [];
        var file = FindFile(position);
        return unions
            .Where(union => FindAll(union.Name, position).Contains(union) || file.Usings.Any(item => item.ShortName is not null && item.Name == union.FullName))
            .ToArray();
    }

    /// <summary>Like <see cref="Find"/>, but returns every type of that name if there are several imports.</summary>
    private IReadOnlyList<TypeDefinition> FindAll(string name, int position)
    {
        var file = FindFile(position);
        var end = name.IndexOf('.');
        var first = end < 0 ? name : name[..end];
        if (file.Usings.FirstOrDefault(item => item.ShortName == first) is { } alias)
            return FindVisible(alias.Name + name[first.Length..], file);

        for (var current = file.Namespace; current.Length != 0; current = ParentOf(current))
        {
            if (FindVisible($"{current}.{name}", file) is { Count: not 0 } found)
                return found;
        }

        if (FindVisible(name, file) is { Count: not 0 } outermost)
            return outermost;
        if (end >= 0)
            return [];

        var imported = file.Usings
            .Where(item => item.ShortName is null)
            .SelectMany(item => FindVisible($"{item.Name}.{name}", file))
            .Distinct()
            .ToArray();
        if (imported.Length != 0)
            return imported;
        return FindVisible($"{Library.Namespace}.{name}", file);
    }

    /// <summary>The types with a full name that a file can use. One of its own package hides the others.</summary>
    private IReadOnlyList<TypeDefinition> FindVisible(string fullName, SourceFile file)
    {
        if (!definitions.TryGetValue(fullName, out var found))
            return [];
        return found.FirstOrDefault(definition => definition.Syntax.Package == file.Package) is { } own
            ? [own]
            : found.Where(definition => IsVisible(definition, file)).ToArray();
    }

    /// <summary>
    /// Whether a file can use a type. Packages do not share internal types, and a program's own types never take
    /// the place of those that a library uses.
    /// </summary>
    private static bool IsVisible(TypeDefinition definition, SourceFile file) =>
        definition.Syntax.Package == file.Package || (definition.Syntax.IsPublic && file.Package.CanUse(definition.Syntax.Package));

    public bool CanUse(TypeDefinition definition, int position) => IsVisible(definition, FindFile(position));

    /// <summary>Whether messages about a program can mention a type.</summary>
    private static bool IsShown(TypeDefinition definition) => definition.Syntax.IsPublic || definition.Syntax.Package.IsProgram;

    /// <summary>What to add to a message about an unknown name, if a type in another namespace has it.</summary>
    public string Suggest(string name, int position)
    {
        var file = FindFile(position);
        var candidates = all.Where(definition => IsVisible(definition, file) && definition.Name == name && definition.Syntax.Namespace.Length != 0).ToArray();
        return candidates.Length == 0 ? "" : $" To use '{candidates[0].FullName}', add 'using {candidates[0].Syntax.Namespace};'.";
    }

    /// <summary>
    /// How far away a type is whose extensions a file can use: 0 in its own namespace or one around it, 1 in
    /// an imported one, and 2 in the library's main one. Null if it cannot use them.
    /// </summary>
    public int? FindDistance(TypeDefinition definition, int position)
    {
        var file = FindFile(position);
        if (!IsVisible(definition, file))
            return null;
        var place = definition.Syntax.Namespace;
        if (place == file.Namespace || place.Length == 0 || file.Namespace.StartsWith($"{place}.", StringComparison.Ordinal))
            return 0;
        return file.Usings.Any(item => item.ShortName is null && item.Name == place) ? 1
            : place == Library.Namespace ? 2
            : null;
    }

    public bool IsNamespace(string name, int position) => IsNamespace(name, FindFile(position));

    private bool IsNamespace(string name, SourceFile file) => namespaces.TryGetValue(name, out var packages) && packages.Any(file.Package.CanUse);

    private SourceFile FindFile(int position) => files[SourceSet.FindLast(starts, position)];

    private void Add(TypeDeclarationSyntax declaration)
    {
        if (BuiltIn.ReservedTypeNames.Contains(declaration.Name))
            throw new CompilationException($"The type name '{declaration.Name}' is reserved.", declaration.Position);
        var package = declaration.Package;
        if (!package.IsProgram && !package.IsStandard && !installed.Contains(package))
            installed.Add(package);
        var definition = new TypeDefinition(declaration, TypeResolver.CreateParameters(declaration.TypeParameters), installed.IndexOf(package) + 1);
        AddNamespace(declaration.Namespace, package);
        if (!definitions.TryGetValue(definition.FullName, out var sameName))
            definitions.Add(definition.FullName, sameName = []);
        if (sameName.Any(other => other.Syntax.Package == package || (other.PackageNumber == 0 && definition.PackageNumber == 0)))
            throw new CompilationException($"Type '{definition.FullName}' is already declared.", declaration.Position);
        sameName.Add(definition);
        all.Add(definition);
        if (declaration.Language is { } marker && !marked.TryAdd(marker, definition))
        {
            throw new CompilationException(
                $"'{marked[marker].FullName}' is already marked with [Language(\"{marker}\")], and a program can have only one such type.", declaration.Position);
        }
        foreach (var item in declaration.Cases)
        {
            if (!unionsByCase.TryGetValue(item.Name, out var unions))
                unionsByCase.Add(item.Name, unions = []);
            unions.Add(definition);
        }
    }

    private void AddNamespace(string name, Package package)
    {
        for (; name.Length != 0; name = ParentOf(name))
        {
            if (!namespaces.TryGetValue(name, out var packages))
                namespaces.Add(name, packages = []);
            packages.Add(package);
        }
    }

    private static string ParentOf(string name) => name[..Math.Max(name.LastIndexOf('.'), 0)];

    private void CheckUsings(SourceFile file)
    {
        var shortNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in file.Usings)
        {
            if (item.ShortName is not null && BuiltIn.ReservedTypeNames.Contains(item.ShortName))
                throw new CompilationException($"The type name '{item.ShortName}' is reserved.", item.Position);
            if (item.ShortName is not null && !shortNames.Add(item.ShortName))
                throw new CompilationException($"The short name '{item.ShortName}' is already declared.", item.Position);
            if (IsNamespace(item.Name, file))
                continue;
            if (FindVisible(item.Name, file).Count == 0)
            {
                var place = files.Select(other => other.Package).FirstOrDefault(package => !file.Package.CanUse(package) && !package.IsProgram &&
                    ((namespaces.TryGetValue(item.Name, out var packages) && packages.Contains(package)) ||
                     (definitions.TryGetValue(item.Name, out var types) && types.Any(type => type.Syntax.Package == package))));
                throw new CompilationException(
                    $"There is no namespace{(item.ShortName is null ? "" : " or type")} '{item.Name}'.{(place is null ? "" : $" It is in '{place.Name}', which is not among the dependencies of this package.")}",
                    item.Position);
            }
            if (item.ShortName is null)
            {
                throw new CompilationException(
                    $"'{item.Name}' is a type, not a namespace. To give it a short name, write 'using Name = {item.Name};'.", item.Position);
            }
        }
    }
}
