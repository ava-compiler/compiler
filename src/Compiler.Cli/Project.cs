using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Ava.Compiler;

namespace Ava.Cli;

/// <summary>Something is wrong with the arguments, the project, or the tools, and not with the compiler.</summary>
public sealed class CommandException(string message, int exitCode = 1) : Exception(message)
{
    public int ExitCode => exitCode;
}

/// <summary>A folder with an 'ava.jsonc', which describes what to build from its sources (D199).</summary>
public sealed partial class Project
{
    public const string FileName = "ava.jsonc";
    private readonly string? requiredCompiler;
    private readonly IReadOnlyList<(PackageAddress? Address, string Name, VersionRange Range, string Text)> dependencies;
    private static readonly string[] fields = ["name", "version", "kind", "ava", "link", "dependencies", "replace"];

    private Project(string directory, JsonElement root)
    {
        Directory = directory;
        if (root.ValueKind != JsonValueKind.Object)
            throw CreateError("The file must contain an object in braces.");
        foreach (var property in root.EnumerateObject())
        {
            if (!fields.Contains(property.Name))
                throw CreateError($"There is no field '{property.Name}'. The fields are {string.Join(", ", fields)}.");
        }
        if (root.EnumerateObject().GroupBy(property => property.Name).FirstOrDefault(group => group.Count() > 1) is { } repeated)
            throw CreateError($"'{repeated.Key}' is repeated.");

        var name = FindText("name") ?? throw CreateError("'name' is missing.");
        Name = name;
        ShortName = name[(name.LastIndexOf('/') + 1)..];
        if (!IsName(ShortName))
            throw CreateError($"'{name}' must be a name of letters, digits, '-', and '_' that starts with a letter, or an address that ends with one.");
        var version = FindText("version") ?? throw CreateError("'version' is missing.");
        if (!VersionRange.TryParseVersion(version, partCount: 3, out var number))
            throw CreateError($"'version' must have three numbers, as in \"0.1.0\", not \"{version}\".");
        Version = number;
        IsLibrary = FindText("kind") switch
        {
            null or "program" => false,
            "library" => true,
            var kind => throw CreateError($"'kind' must be \"program\" or \"library\", not \"{kind}\"."),
        };
        if (FindText("ava") is { } required)
        {
            if (!VersionRange.TryParse(required, out var range))
                throw CreateError($"'ava' must be a version such as \"0.1.0\", or \"^0.1\" for all that are compatible with it, not \"{required}\".");
            FitsCompiler = range.Contains(AvaCompiler.Version);
            requiredCompiler = required;
        }
        if (root.TryGetProperty("link", out var link))
        {
            if (link.ValueKind != JsonValueKind.Array || link.EnumerateArray().Any(item => item.ValueKind != JsonValueKind.String || !LibraryPattern().IsMatch(item.GetString()!)))
                throw CreateError("'link' must be a list of names of C libraries, as in [\"m\"], and not of files. Give those to 'ava build'.");
            LinkInputs = [.. link.EnumerateArray().Select(item => $"-l{item.GetString()}")];
        }

        var dependencies = new List<(PackageAddress? Address, string Name, VersionRange Range, string Text)>();
        foreach (var (key, packageName, address, value) in FindPackages("dependencies"))
        {
            if (value.ValueKind != JsonValueKind.String || !VersionRange.TryParseWithCommit(value.GetString()!, out var range) || (address is null && range.Commit is not null))
                throw CreateError($"The version of '{key}' must be a text such as \"1.2.0\", or \"^1.2\" for all that are compatible with it, or all digits of a commit.");
            dependencies.Add((address, packageName, range, value.GetString()!));
        }
        this.dependencies = dependencies;
        var replacements = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, packageName, _, value) in FindPackages("replace"))
        {
            if (value.ValueKind != JsonValueKind.Object || value.EnumerateObject().ToArray() is not [{ Name: "path", Value: { ValueKind: JsonValueKind.String } path }] || path.GetString()!.Length == 0)
                throw CreateError($"'{key}' in 'replace' must have a folder, as in {{ \"path\": \"../my-package\" }}.");
            replacements.Add(packageName, Path.GetFullPath(path.GetString()!, directory));
        }
        Replacements = replacements;

        IEnumerable<(string Key, string Name, PackageAddress? Address, JsonElement Value)> FindPackages(string field)
        {
            if (!root.TryGetProperty(field, out var packages))
                yield break;
            if (packages.ValueKind != JsonValueKind.Object)
                throw CreateError($"'{field}' must contain an object in braces.");
            var names = new HashSet<string>();
            foreach (var property in packages.EnumerateObject())
            {
                var isStandard = property.Name.StartsWith(Package.StandardPrefix, StringComparison.Ordinal);
                var address = isStandard ? null : PackageAddress.Parse(property.Name) ?? throw CreateError($"'{property.Name}' in '{field}' is not a package. {PackageAddress.Explanation}");
                var packageName = address?.ToString() ?? property.Name;
                if (!names.Add(packageName))
                    throw CreateError($"'{packageName}' is repeated in '{field}'.");
                yield return (property.Name, packageName, address, property.Value);
            }
        }

        string? FindText(string field)
        {
            if (!root.TryGetProperty(field, out var value))
                return null;
            return value.ValueKind == JsonValueKind.String ? value.GetString() : throw CreateError($"'{field}' must be a text in quotes.");
        }
    }

    public string Directory { get; }

    public string Name { get; }

    /// <summary>The last part of the name, which the program that is built gets.</summary>
    public string ShortName { get; }

    public Version Version { get; }
    public bool IsLibrary { get; }
    public IReadOnlyList<string> LinkInputs { get; } = [];

    /// <summary>Whether this version of Ava can build the project.</summary>
    public bool FitsCompiler { get; } = true;

    /// <summary>The folders to use in place of packages, by the names of those. Only the project that is being built can do this.</summary>
    public IReadOnlyDictionary<string, string> Replacements { get; }

    public string FilePath => Path.Combine(Directory, FileName);

    /// <summary>Everything that the commands create is in here.</summary>
    public string BuildDirectory => Path.Combine(Directory, "build");
    public string ProgramPath => Path.Combine(BuildDirectory, ShortName);
    public string BenchmarkPath => Path.Combine(BuildDirectory, $"{ShortName}.benchmarks");

    /// <summary>The program that 'ava bench --save' keeps. The names of its benchmarks are beside it.</summary>
    public string SavedBenchmarkPath => BenchmarkPath + ".saved";
    public string TestPath => Path.Combine(BuildDirectory, $"{ShortName}.tests");

    /// <summary>Finds the project that the current folder belongs to.</summary>
    /// <param name="needsCompiler">Whether the project must fit this version of the compiler.</param>
    public static Project Find(bool needsCompiler = true)
    {
        for (var directory = System.IO.Directory.GetCurrentDirectory(); directory is not null; directory = Path.GetDirectoryName(directory))
        {
            if (!File.Exists(Path.Combine(directory, FileName)))
                continue;
            var project = Load(directory);
            if (needsCompiler)
                project.RequireCompiler();
            return project;
        }
        throw new CommandException($"There is no '{FileName}' in this folder or those around it. Name the source files, or create a project with 'ava new'.");
    }

    public static Project Load(string directory) => Parse(directory, File.ReadAllText(Path.Combine(directory, FileName)));

    /// <param name="text">What the project file contains.</param>
    public static Project Parse(string directory, string text)
    {
        var path = Path.Combine(directory, FileName);
        try
        {
            using var document = JsonDocument.Parse(
                text, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            return new Project(directory, document.RootElement);
        }
        catch (JsonException exception)
        {
            // The position in the line counts bytes.
            var line = Encoding.UTF8.GetBytes(text.Split('\n')[(int)(exception.LineNumber ?? 0)]);
            var column = Encoding.UTF8.GetCharCount(line, 0, Math.Min((int)(exception.BytePositionInLine ?? 0), line.Length));
            throw new CommandException($"{path}:{exception.LineNumber + 1}:{column + 1}: error: This is not valid JSON.");
        }
        catch (InvalidOperationException)
        {
            throw new CommandException($"{path}: error: A text contains half of a character ('\\ud800' to '\\udfff').");
        }
    }

    /// <summary>
    /// The sources in 'src', 'tests', or 'benchmarks', in an order that does not depend on the file system. Hidden files are
    /// often leftovers of editors, and links to folders could lead back to where they are.
    /// </summary>
    public IReadOnlyList<string> FindSources(string folder) => FindSources(Directory, folder);

    public static IReadOnlyList<string> FindSources(string project, string folder)
    {
        var sources = new List<string>();
        var directory = new DirectoryInfo(Path.Combine(project, folder));
        if (directory.Exists)
            AddFrom(directory);
        return [.. sources.Order(StringComparer.Ordinal)];

        void AddFrom(DirectoryInfo current)
        {
            foreach (var item in current.EnumerateFileSystemInfos().Where(item => !item.Name.StartsWith('.')))
            {
                if (item is DirectoryInfo inner)
                {
                    if (inner.LinkTarget is null)
                        AddFrom(inner);
                }
                else if (item.Extension == ".ava")
                {
                    sources.Add(item.FullName);
                }
            }
        }
    }

    public void RequireCompiler()
    {
        if (!FitsCompiler)
            throw CreateError($"This project needs Ava {requiredCompiler}, but this is Ava {AvaCompiler.Version}.");
    }

    /// <summary>The versions of packages that this one needs.</summary>
    /// <param name="by">What to call this one in messages.</param>
    internal IReadOnlyList<Requirement> GetRequirements(string by) =>
        [.. dependencies.Select(item => new Requirement(item.Address, item.Name, item.Range, item.Text, by))];

    /// <summary>The linker also takes ':' and the name of a file, but would look for a path like '../x' outside of its folders.</summary>
    [GeneratedRegex(@"\A:?[a-zA-Z0-9_][a-zA-Z0-9_.+-]*\z")]
    private static partial Regex LibraryPattern();

    public static bool IsName(string name) =>
        name.Length != 0 && char.IsAsciiLetter(name[0]) && name.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_');

    public CommandException CreateError(string message) => new($"{FilePath}: error: {message}");
}
