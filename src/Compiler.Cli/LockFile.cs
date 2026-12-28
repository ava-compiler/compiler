using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Ava.Cli;

/// <param name="Version">Null if a commit is used that was not chosen because of its version.</param>
/// <param name="Commit">What the version's tag stood for when it was chosen.</param>
/// <param name="Hash">Of the package's files, see <see cref="PackageStore"/>.</param>
internal sealed record LockedPackage(PackageAddress Address, Version? Version, string Commit, string Hash);

/// <summary>The file 'ava.lock', which keeps the versions that were chosen, so that every build uses the same ones.</summary>
internal static partial class LockFile
{
    public const string FileName = "ava.lock";
    private const int Format = 1;

    /// <returns>The packages by their addresses. Empty if there is no such file.</returns>
    public static IReadOnlyDictionary<string, LockedPackage> Read(Project project)
    {
        var path = Path.Combine(project.Directory, FileName);
        var packages = new Dictionary<string, LockedPackage>();
        if (!File.Exists(path))
            return packages;
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            var root = document.RootElement;
            if (root.GetProperty("format").GetInt32() != Format)
                throw new CommandException($"{path}: error: Another version of Ava wrote this file.");
            foreach (var item in root.GetProperty("packages").EnumerateObject())
            {
                var commit = item.Value.GetProperty("commit").GetString()!;
                var hash = item.Value.GetProperty("hash").GetString()!;
                if (PackageAddress.Parse(item.Name) is not { } address || !VersionRange.IsCommit(commit) || !HashPattern().IsMatch(hash))
                    throw new FormatException();
                Version? version = null;
                if (item.Value.TryGetProperty("version", out var text) && !VersionRange.TryParseVersion(text.GetString()!, partCount: 3, out version))
                    throw new FormatException();
                packages.Add(address.ToString(), new LockedPackage(address, version, commit, hash));
            }
            return packages;
        }
        catch (Exception exception) when (exception is JsonException 
                                                    or InvalidOperationException 
                                                    or KeyNotFoundException 
                                                    or FormatException 
                                                    or ArgumentException)
        {
            throw new CommandException($"{path}: error: This file is damaged. Get it back from Git, or delete it to choose versions again.");
        }
    }

    /// <summary>Writes the file if that changes it. A project without packages has none.</summary>
    public static void Write(Project project, IEnumerable<InstalledPackage> packages)
    {
        var path = Path.Combine(project.Directory, FileName);
        var locked = packages.Where(package => !package.IsReplaced).OrderBy(package => package.Name, StringComparer.Ordinal).ToArray();
        if (locked.Length == 0)
        {
            File.Delete(path);
            return;
        }
        var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true, NewLine = "\n", Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("format", Format);
            writer.WriteStartObject("packages");
            foreach (var package in locked)
            {
                writer.WriteStartObject(package.Name);
                if (!package.IsPinned)
                    writer.WriteString("version", package.Version.ToString());
                writer.WriteString("commit", package.Commit);
                writer.WriteString("hash", package.Hash);
                writer.WriteEndObject();
            }
            writer.WriteEndObject();
            writer.WriteEndObject();
        }
        var text = Encoding.UTF8.GetString(stream.ToArray()) + "\n";
        if (!File.Exists(path) || File.ReadAllText(path) != text)
            File.WriteAllText(path, text);
    }

    [GeneratedRegex(@"\Asha256-[0-9a-f]{64}\z")]
    private static partial Regex HashPattern();
}
