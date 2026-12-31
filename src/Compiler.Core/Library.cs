namespace Ava.Compiler;

/// <summary>
/// Packages that are compiled together with a program. Their positions come after those of every program, so
/// that their files are parsed only once.
/// </summary>
public sealed class Library
{
    internal const int Start = 1 << 30;

    /// <summary>The namespace that every file imports, and which only libraries can add to (D189).</summary>
    internal const string Namespace = "Ava";

    private static readonly Lazy<Library> installed = new(() => Load(Path.Combine(AppContext.BaseDirectory, "library")));
    private readonly Lazy<IReadOnlyList<SourceFile>> parsed;

    public Library(IReadOnlyList<SourceText> files) : this(files, new HashSet<Package>())
    {
    }

    /// <param name="checkedPackages">Those that are known to have no errors, so that only what a program uses is looked at.</param>
    internal Library(IReadOnlyList<SourceText> files, IReadOnlySet<Package> checkedPackages)
    {
        Files = files;
        Checked = checkedPackages;
        parsed = new(() => files.Zip(SourceSet.FindStarts(files, Start), AvaCompiler.Parse).ToArray());
    }

    /// <summary>The packages that come with the compiler.</summary>
    public static Library Installed => installed.Value;

    public IReadOnlyList<SourceText> Files { get; }

    internal IReadOnlySet<Package> Checked { get; }

    /// <summary>The names of its packages.</summary>
    public IEnumerable<string> Packages => Files.Select(file => file.Package.Name).Distinct();

    /// <summary>Adds packages, which take the place of those with the same names.</summary>
    /// <param name="removed">The name of one more package to leave out.</param>
    public Library With(IReadOnlyList<SourceText> files, string removed)
    {
        var replaced = files.Select(file => file.Package.Name).Append(removed).ToHashSet();
        if (files.Count == 0 && !Files.Any(file => file.Package.Name == removed))
            return this;
        SourceText[] remaining = [.. Files.Where(file => !replaced.Contains(file.Package.Name))];

        // The others may not fit to what takes the place of one.
        return new Library([.. remaining, .. files], remaining.Length == Files.Count ? Checked : new HashSet<Package>());
    }

    internal IReadOnlyList<SourceFile> Parsed => parsed.Value;

    /// <summary>Reads every package in a folder, which have no errors. Each has a folder of its own, with its sources in 'src'.</summary>
    public static Library Load(string directory)
    {
        var files = new List<SourceText>();
        foreach (var folder in Directory.GetDirectories(directory).Order(StringComparer.Ordinal))
        {
            var package = new Package(Package.StandardPrefix + Path.GetFileName(folder)) { NeedsNamespaces = true };
            foreach (var path in Directory.GetFiles(Path.Combine(folder, "src"), "*.ava", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
                files.Add(new SourceText(path, File.ReadAllText(path)) { Package = package, RecordedName = $"{package.Name}/{Path.GetRelativePath(folder, path)}" });
        }
        return new Library(files, files.Select(file => file.Package).ToHashSet());
    }
}
