using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Ava.Compiler;

namespace Ava.Cli;

/// <summary>
/// Reads packages from Git repositories. Files come straight from Git's storage, so that neither hooks nor
/// filters run, and settings for checking out files do not change them.
/// </summary>
internal sealed class GitRepository : IDisposable
{
    /// <summary>The names and commits of each repository.</summary>
    private readonly Dictionary<string, IReadOnlyDictionary<string, string>> references = [];

    /// <summary>The address of each repository that worked.</summary>
    private readonly Dictionary<string, string> urls = [];

    private static readonly string[] unreachable = ["Could not resolve", "Permission denied", "Connection refused", "Connection timed out", "Host key verification", "Authentication failed", "could not read Username", "returned error: 5"];
    private string? directory;

    /// <summary>The versions of a package and their commits, the newest first.</summary>
    public async Task<IReadOnlyList<(Version Version, string Commit)>> FindVersions(PackageAddress address)
    {
        var versions = new Dictionary<Version, string>();
        var prefix = $"refs/tags/{address.Prefix}";

        // Many repositories leave out the 'v'. If there are both, the one with it counts.
        foreach (var (name, commit) in (await FindReferences(address)).OrderBy(item => item.Key, StringComparer.Ordinal))
        {
            if (name.StartsWith(prefix, StringComparison.Ordinal) &&
                VersionRange.TryParseVersion(name[prefix.Length..] is ['v', .. var rest] ? rest : name[prefix.Length..], partCount: 3, out var version))
                versions[version] = commit;
        }
        return [.. versions.OrderByDescending(item => item.Key).Select(item => (item.Key, item.Value))];
    }

    /// <summary>The commit of a branch or tag, or null if there is none with this name.</summary>
    /// <param name="name">Null for the newest commit of the main branch.</param>
    public async Task<string?> FindCommit(PackageAddress address, string? name)
    {
        var found = await FindReferences(address);
        return name is null ? found.GetValueOrDefault("HEAD") : found.GetValueOrDefault($"refs/tags/{name}") ?? found.GetValueOrDefault($"refs/heads/{name}");
    }

    private async Task<IReadOnlyDictionary<string, string>> FindReferences(PackageAddress address)
    {
        if (references.TryGetValue(address.Repository, out var known))
            return known;
        var found = new Dictionary<string, string>();
        var output = Encoding.UTF8.GetString(await RunWithUrl(address, ".", url => ["ls-remote", url, "HEAD", "refs/heads/*", "refs/tags/*"]));
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            // A tag with a message is listed twice, and '^{}' marks the commit that it stands for.
            if (line.Split('\t') is [var commit, var name])
            {
                if (name.EndsWith("^{}", StringComparison.Ordinal))
                    found[name[..^3]] = commit;
                else
                    found.TryAdd(name, commit);
            }
        }
        references.Add(address.Repository, found);
        return found;
    }

    /// <summary>Downloads the files of a package that Ava uses, with their paths in the package.</summary>
    /// <param name="label">What to call the version.</param>
    public async Task<IReadOnlyList<(string Path, byte[] Content)>> Download(PackageAddress address, string label, string commit)
    {
        Console.Error.WriteLine($"Downloading {address} {label}");

        // Git cannot mix repositories with different kinds of hashes. Versions before 2.29 know only SHA-1, and not the option.
        var place = commit.Length == 64 ? "sha256" : "sha1";
        if (!Directory.Exists(Path.Combine(GetDirectory(), place)))
            await Run(address, ".", ["init", "--quiet", "--bare", "--template=", .. place == "sha1" ? Array.Empty<string>() : [$"--object-format={place}"], place]);
        if (!await HasCommit())
        {
            try
            {
                await RunWithUrl(address, place, url => ["fetch", "--quiet", "--depth=1", "--no-tags", "--no-recurse-submodules", url, commit]);
            }
            catch (CommandException exception) when (exception.ExitCode == 1)
            {
                // Some servers cannot send single commits, but every one can send all that has a name.
                await RunWithUrl(address, place, url => ["fetch", "--quiet", "--no-tags", "--no-recurse-submodules", url, "+refs/heads/*:refs/all/heads/*", "+refs/tags/*:refs/all/tags/*"]);
                if (!await HasCommit())
                    throw new CommandException($"error: '{address.Repository}' no longer has the commit {commit}, which was {label}. If that is right, run 'ava restore --update'.");
            }
        }

        async Task<bool> HasCommit()
        {
            try
            {
                await Run(address, place, ["cat-file", "-e", $"{commit}^{{commit}}"]);
                return true;
            }
            catch (CommandException exception) when (exception.ExitCode == 1)
            {
                return false;
            }
        }

        var prefix = address.Prefix;
        var list = Encoding.UTF8.GetString(await Run(
            address, place, ["ls-tree", "-r", "-z", "--full-tree", commit, "--", $"{prefix}{Project.FileName}", $"{prefix}src"]));
        var files = new List<(string Path, string Id)>();
        foreach (var line in list.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            // <mode> <type> <id>\t<path>
            var end = line.IndexOf('\t');
            var path = line[(end + 1 + prefix.Length)..];
            if (!PackageStore.IsUsed(path))
                continue;
            if (line[..end].Split(' ') is not [['1', '0', '0', ..], "blob", var id])
                throw new CommandException($"error: '{path}' in '{address}' {label} is not an ordinary file.");
            files.Add((path, id));
        }

        var content = await Run(address, place, ["cat-file", "--batch"], Encoding.ASCII.GetBytes(string.Concat(files.Select(file => $"{file.Id}\n"))));
        var result = new List<(string Path, byte[] Content)>();
        var position = 0;
        foreach (var (path, _) in files)
        {
            // <id> blob <size>\n<content>\n
            var end = Array.IndexOf(content, (byte)'\n', position);
            var size = int.Parse(Encoding.ASCII.GetString(content[position..end]).Split(' ')[2], System.Globalization.CultureInfo.InvariantCulture);
            result.Add((path, content[(end + 1)..(end + 1 + size)]));
            position = end + size + 2;
        }
        return result;
    }

    public void Dispose()
    {
        if (directory is not null)
            Directory.Delete(directory, recursive: true);
    }

    private string GetDirectory() => directory ??= Directory.CreateTempSubdirectory("ava-").FullName;

    /// <summary>Runs Git with the first form of the address that works.</summary>
    private async Task<byte[]> RunWithUrl(PackageAddress address, string place, Func<string, string[]> getArguments)
    {
        if (urls.TryGetValue(address.Repository, out var known))
            return await Run(address, place, getArguments(known));
        CommandException? first = null;
        foreach (var url in address.Urls)
        {
            try
            {
                var output = await Run(address, place, getArguments(url));
                urls.Add(address.Repository, url);
                return output;
            }
            catch (CommandException exception) when (exception.ExitCode == 1)
            {
                first ??= exception;

                // Another form of the address would not change these.
                if (unreachable.Any(text => exception.Message.Contains(text, StringComparison.Ordinal)))
                    break;
            }
        }
        throw first!;
    }

    /// <param name="place">The folder to run in, in the one for temporary files.</param>
    private async Task<byte[]> Run(PackageAddress address, string place, string[] arguments, byte[]? input = null)
    {
        var startInfo = new ProcessStartInfo("git", ["-c", "core.hooksPath=/dev/null", "-c", "maintenance.auto=false", "-c", "gc.auto=0", .. arguments])
        {
            WorkingDirectory = Path.Combine(GetDirectory(), place),
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        // Git sets such variables for its hooks, which could run 'ava'.
        foreach (var name in startInfo.Environment.Keys.Where(name => name is "GIT_DIR" or "GIT_WORK_TREE" or "GIT_INDEX_FILE" or "GIT_OBJECT_DIRECTORY" or "GIT_COMMON_DIR" or "GIT_NAMESPACE").ToArray())
            startInfo.Environment.Remove(name);
        startInfo.Environment["GIT_ALLOW_PROTOCOL"] = "https:http:ssh:git:file";
        startInfo.Environment["GIT_CEILING_DIRECTORIES"] = GetDirectory();

        // Many servers ask for a password if a repository does not exist. Editors have a window for that, which this turns off too.
        startInfo.Environment["GIT_TERMINAL_PROMPT"] = "0";
        startInfo.Environment["GIT_ASKPASS"] = "";
        startInfo.Environment["LC_ALL"] = "C";
        Process process;
        try
        {
            process = Children.Start(startInfo);
        }
        catch (Win32Exception)
        {
            throw new CommandException("error: Downloading packages needs the program 'git', which was not found. Install it, for example with 'sudo apt install git'.");
        }
        try
        {
            var output = new MemoryStream();
            var reading = process.StandardOutput.BaseStream.CopyToAsync(output);
            var error = process.StandardError.ReadToEndAsync();
            try
            {
                await process.StandardInput.BaseStream.WriteAsync(input ?? []);
                process.StandardInput.Close();
            }
            catch (IOException)
            {
                // Git ended without reading it. Its message says why.
            }
            await reading;
            await process.WaitForExitAsync();
            return process.ExitCode == 0
                ? output.ToArray()
                : throw new CommandException($"error: Git could not read '{address.Repository}':\n{(await error).Trim()}\nIf the repository is private, 'git ls-remote {address.Repository}' must work without asking for a password.");
        }
        finally
        {
            Children.Remove(process);
        }
    }
}
