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

    public Library(IReadOnlyList<SourceText> files)
    {
        Files = files;
        parsed = new(() => files.Zip(SourceSet.FindStarts(files, Start), AvaCompiler.Parse).ToArray());
    }

    /// <summary>The packages that come with the compiler.</summary>
    public static Library Installed => installed.Value;

    public IReadOnlyList<SourceText> Files { get; }

    internal IReadOnlyList<SourceFile> Parsed => parsed.Value;

    /// <summary>Reads every package in a folder. Each has a folder of its own, with its sources in 'src'.</summary>
    public static Library Load(string directory)
    {
        var files = new List<SourceText>();
        foreach (var package in Directory.GetDirectories(directory).Order(StringComparer.Ordinal))
        {
            foreach (var path in Directory.GetFiles(Path.Combine(package, "src"), "*.ava", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
                files.Add(new SourceText(path, File.ReadAllText(path)) { Package = Path.GetFileName(package) });
        }
        return new Library(files);
    }
}
