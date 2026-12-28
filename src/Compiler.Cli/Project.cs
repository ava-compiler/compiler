using System.Text;
using System.Text.Json;
using Ava.Compiler;

namespace Ava.Cli;

/// <summary>Something is wrong with the arguments, the project, or the tools, and not with the compiler.</summary>
public sealed class CommandException(string message, int exitCode = 1) : Exception(message)
{
    public int ExitCode => exitCode;
}

/// <summary>A folder with an 'ava.jsonc', which describes what to build from its sources (D199).</summary>
public sealed class Project
{
    public const string FileName = "ava.jsonc";
    private static readonly string[] fields = ["name", "version", "kind", "ava", "link", "dependencies", "replace"];

    /// <param name="needsCompiler">Whether the project must fit this version of the compiler.</param>
    private Project(string directory, JsonElement root, bool needsCompiler)
    {
        Directory = directory;
        if (root.ValueKind != JsonValueKind.Object)
            throw Error("The file must contain an object in braces.");
        foreach (var property in root.EnumerateObject())
        {
            if (!fields.Contains(property.Name))
                throw Error($"There is no field '{property.Name}'. The fields are {string.Join(", ", fields)}.");
            if (property.Name is "dependencies" or "replace" && !(property.Value.ValueKind == JsonValueKind.Object && !property.Value.EnumerateObject().Any()))
                throw Error($"'{property.Name}' does not work yet, because packages cannot be installed yet.");
        }
        if (root.EnumerateObject().GroupBy(property => property.Name).FirstOrDefault(group => group.Count() > 1) is { } repeated)
            throw Error($"'{repeated.Key}' is repeated.");

        var name = FindText("name") ?? throw Error("'name' is missing.");
        ShortName = name[(name.LastIndexOf('/') + 1)..];
        if (!IsName(ShortName))
            throw Error($"'{name}' must be a name of letters, digits, '-', and '_' that starts with a letter, or an address that ends with one.");
        var version = FindText("version") ?? throw Error("'version' is missing.");
        if (!VersionRange.TryParseVersion(version, partCount: 3, out _))
            throw Error($"'version' must have three numbers, as in \"0.1.0\", not \"{version}\".");
        IsLibrary = FindText("kind") switch
        {
            null or "program" => false,
            "library" => true,
            var kind => throw Error($"'kind' must be \"program\" or \"library\", not \"{kind}\"."),
        };
        if (FindText("ava") is { } required)
        {
            if (!VersionRange.TryParse(required, out var range))
                throw Error($"'ava' must be a version such as \"0.1.0\", or \"^0.1\" for all that are compatible with it, not \"{required}\".");
            if (needsCompiler && !range.Contains(AvaCompiler.Version))
                throw Error($"This project needs Ava {required}, but this is Ava {AvaCompiler.Version}.");
        }
        if (root.TryGetProperty("link", out var link))
        {
            if (link.ValueKind != JsonValueKind.Array || link.EnumerateArray().Any(item => item.ValueKind != JsonValueKind.String || item.GetString()!.Length == 0))
                throw Error("'link' must be a list of names of C libraries, as in [\"m\"].");
            LinkInputs = link.EnumerateArray().Select(item => $"-l{item.GetString()}").ToArray();
        }

        string? FindText(string field)
        {
            if (!root.TryGetProperty(field, out var value))
                return null;
            return value.ValueKind == JsonValueKind.String ? value.GetString() : throw Error($"'{field}' must be a text in quotes.");
        }
    }

    public string Directory { get; }

    /// <summary>The last part of the name, which the program that is built gets.</summary>
    public string ShortName { get; }

    public bool IsLibrary { get; }
    public IReadOnlyList<string> LinkInputs { get; } = [];

    /// <summary>Everything that the commands create is in here.</summary>
    public string BuildDirectory => Path.Combine(Directory, "build");
    public string ProgramPath => Path.Combine(BuildDirectory, ShortName);
    public string TestPath => Path.Combine(BuildDirectory, $"{ShortName}.tests");

    /// <summary>Finds the project that the current folder belongs to.</summary>
    public static Project Find(bool needsCompiler = true)
    {
        for (var directory = System.IO.Directory.GetCurrentDirectory(); directory is not null; directory = Path.GetDirectoryName(directory))
        {
            if (File.Exists(Path.Combine(directory, FileName)))
                return Load(directory, needsCompiler);
        }
        throw new CommandException($"There is no '{FileName}' in this folder or those around it. Name the source files, or create a project with 'ava new'.");
    }

    private static Project Load(string directory, bool needsCompiler)
    {
        var path = Path.Combine(directory, FileName);
        var text = File.ReadAllText(path);
        try
        {
            using var document = JsonDocument.Parse(
                text, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            return new Project(directory, document.RootElement, needsCompiler);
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
    /// The sources in 'src' or 'tests', in an order that does not depend on the file system. Hidden files are
    /// often leftovers of editors, and links to folders could lead back to where they are.
    /// </summary>
    public IReadOnlyList<string> FindSources(string folder)
    {
        var sources = new List<string>();
        var directory = new DirectoryInfo(Path.Combine(Directory, folder));
        if (directory.Exists)
            AddFrom(directory);
        return sources.Order(StringComparer.Ordinal).ToArray();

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

    public static bool IsName(string name) =>
        name.Length != 0 && char.IsAsciiLetter(name[0]) && name.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_');

    private CommandException Error(string message) => new($"{Path.Combine(Directory, FileName)}: error: {message}");
}
