using System.Security.Cryptography;
using System.Text;

namespace Ava.Cli;

/// <summary>One version of a package on this computer.</summary>
/// <param name="Address">Null for one of the standard library's.</param>
/// <param name="Name">The address, or 'ava/...'.</param>
/// <param name="Commit">Empty if the project replaces the package by a folder.</param>
/// <param name="Sources">The paths of its files and what is in them.</param>
internal sealed record InstalledPackage(
    PackageAddress? Address, string Name, Version Version, string Commit, string Hash, Project Project, IReadOnlyList<(string Path, string Text)> Sources)
{
    public bool IsReplaced => Commit.Length == 0;

    /// <summary>Whether the commit was chosen, and not the version, which is then what the project file says.</summary>
    public bool IsPinned { get; init; }

    public string Label => IsPinned ? $"{Version} (commit {Commit[..10]})" : $"{Version}";
}

/// <summary>
/// The folder '~/.ava/packages', which all projects share. Each package has a folder for each commit, whose
/// files never change. A hash of them is compared whenever they are used.
/// </summary>
internal static class PackageStore
{
    private const string HashFile = "ava.hash";

    private static string Directory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify) is { Length: not 0 } home
            ? home
            : throw new CommandException("error: Packages need a home folder, and 'HOME' does not name one."),
        ".ava", "packages");

    /// <summary>Whether a file belongs to a package: the project file, and those that <see cref="Project.FindSources"/> finds.</summary>
    /// <param name="path">Relative to the package.</param>
    public static bool IsUsed(string path) => path == Project.FileName ||
        (path.StartsWith("src/", StringComparison.Ordinal) && path.EndsWith(".ava", StringComparison.Ordinal) && !path.Split('/').Any(name => name.StartsWith('.')));

    /// <summary>Returns null if the package is not here yet.</summary>
    /// <param name="version">Null to use the commit whatever version it has.</param>
    /// <param name="hash">What its hash must be, or null if nothing has recorded that yet.</param>
    public static InstalledPackage? Find(PackageAddress address, Version? version, string commit, string? hash)
    {
        var folder = FolderOf(address, version, commit);
        var label = LabelOf(version, commit);
        if (!System.IO.Directory.Exists(folder))
            return null;
        var files = Project.FindSources(folder, "src").Append(Path.Combine(folder, Project.FileName)).Where(File.Exists)
            .Select(path => (Path: Path.GetRelativePath(folder, path), Content: File.ReadAllBytes(path)))
            .ToArray();
        var actual = ComputeHash(files);
        var hashPath = Path.Combine(folder, HashFile);
        if (!File.Exists(hashPath) || File.ReadAllText(hashPath) != actual)
            throw new CommandException($"error: The files in '{folder}' were changed. Delete that folder, and run 'ava restore' to download them again.");
        if (hash is not null && hash != actual)
            throw new CommandException($"error: '{address}' {label} is not the same as when '{LockFile.FileName}' was written. Do not use it before you know why.");

        // Nothing that is in the files is used before they are known to be the right ones.
        var project = Project.Parse(folder, Decode(files.First(file => file.Path == Project.FileName).Content));
        if (!project.IsLibrary)
            throw new CommandException($"error: '{address}' {label} is a program and not a library, so nothing can depend on it.");
        return new InstalledPackage(address, address.ToString(), version ?? project.Version, commit, actual, project, [.. files
            .Where(file => file.Path != Project.FileName)
            .Select(file => (Path.Combine(folder, file.Path), Decode(file.Content)))])
        {
            IsPinned = version is null,
        };
    }

    public static async Task<InstalledPackage> FindOrDownload(GitRepository git, PackageAddress address, Version? version, string commit, string? hash)
    {
        if (Find(address, version, commit, hash) is { } found)
            return found;
        var label = LabelOf(version, commit);
        var files = await git.Download(address, label, commit);
        if (!files.Any(file => file.Path == Project.FileName))
            throw new CommandException($"error: '{address}' {label} has no '{Project.FileName}', so it is not a package.");

        // The folder appears only once it is complete, because another 'ava' may be looking for it.
        var folder = FolderOf(address, version, commit);
        var temporary = Path.Combine(Directory, $".{Path.GetRandomFileName()}");
        System.IO.Directory.CreateDirectory(temporary);
        try
        {
            foreach (var (path, content) in files)
            {
                var target = Path.Combine(temporary, path);
                System.IO.Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.WriteAllBytes(target, content);
            }
            File.WriteAllText(Path.Combine(temporary, HashFile), ComputeHash(files));
            try
            {
                System.IO.Directory.Move(temporary, folder);
            }
            catch (IOException) when (System.IO.Directory.Exists(folder))
            {
                // Another one was faster.
            }
        }
        finally
        {
            if (System.IO.Directory.Exists(temporary))
                System.IO.Directory.Delete(temporary, recursive: true);
        }
        return Find(address, version, commit, hash)!;
    }

    private static string LabelOf(Version? version, string commit) => version?.ToString() ?? $"commit {commit[..10]}";

    private static string FolderOf(PackageAddress address, Version? version, string commit)
    {
        var id = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{address}\n{commit}")))[..16];
        return Path.Combine(Directory, $"{string.Concat(address.ShortName.Take(50))}-{version?.ToString() ?? commit[..10]}-{id}");
    }

    /// <summary>The hash of all paths and contents. Unlike Git's, it does not depend on SHA-1, and needs no Git to compare.</summary>
    private static string ComputeHash(IEnumerable<(string Path, byte[] Content)> files)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var (path, content) in files.OrderBy(file => file.Path, StringComparer.Ordinal))
        {
            hash.AppendData(Encoding.UTF8.GetBytes($"{path}\0{content.Length}\0"));
            hash.AppendData(content);
        }
        return $"sha256-{Convert.ToHexStringLower(hash.GetHashAndReset())}";
    }

    private static string Decode(byte[] content)
    {
        using var reader = new StreamReader(new MemoryStream(content));
        return reader.ReadToEnd();
    }
}
