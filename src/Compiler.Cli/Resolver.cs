using System.Collections.Immutable;
using Ava.Compiler;

namespace Ava.Cli;

/// <summary>A version that something needs.</summary>
/// <param name="Text">The range as it is written.</param>
/// <param name="By">Who needs it, for messages.</param>
internal sealed record Requirement(PackageAddress? Address, string Name, VersionRange Range, string Text, string By);

/// <summary>
/// Chooses one version for every package that a project needs, directly or through others: the newest that
/// fits all of them (D202).
/// </summary>
/// <param name="requirements">What the project itself needs.</param>
/// <param name="locked">The versions that were chosen before, which stay if they fit.</param>
internal sealed class Resolver(Project project, IReadOnlyList<Requirement> requirements, IReadOnlyDictionary<string, LockedPackage> locked, GitRepository git)
{
    /// <summary>The first problem comes from the newest versions, so it is the most useful to know.</summary>
    private string? problem;

    /// <summary>Every package besides those that come with the compiler.</summary>
    public async Task<IReadOnlyList<InstalledPackage>> Resolve()
    {
        var all = GetFirst();
        var chosen = await FindLocked(all) ?? await Choose(all, ImmutableDictionary<string, InstalledPackage>.Empty) ?? throw new CommandException($"error: {problem}");
        if (project.Replacements.Keys.FirstOrDefault(name => !chosen.ContainsKey(name)) is { } unused)
            throw project.CreateError($"Nothing uses '{unused}', which 'replace' mentions.");
        return [.. chosen.Values.OrderBy(package => package.Name, StringComparer.Ordinal)];
    }

    /// <summary>The standard library is always there, so its packages can be replaced without being needed.</summary>
    private ImmutableList<Requirement> GetFirst() =>
    [
        .. requirements,
        .. project.Replacements.Keys
            .Where(name => name.StartsWith(Package.StandardPrefix, StringComparison.Ordinal))
            .Select(name => new Requirement(null, name, VersionRange.Any, "any version", "This project")),
    ];

    /// <summary>Uses only what is locked, which needs no search. Returns null if that is not all that is needed now.</summary>
    private async Task<ImmutableDictionary<string, InstalledPackage>?> FindLocked(ImmutableList<Requirement> needed)
    {
        var chosen = ImmutableDictionary<string, InstalledPackage>.Empty;
        for (var index = 0; index < needed.Count; index++)
        {
            var next = needed[index];
            if (IsInstalledWithCompiler(next))
                continue;
            if (!chosen.TryGetValue(next.Name, out var package))
            {
                package = FindReplacement(next.Name);
                if (package is null)
                {
                    if (!locked.TryGetValue(next.Name, out var entry) || (entry.Version is null && !needed.Any(item => item.Name == next.Name && item.Range.Commit == entry.Commit)))
                        return null;
                    package = await PackageStore.FindOrDownload(git, entry.Address, entry.Version, entry.Commit, entry.Hash);
                    if (!package.Project.FitsCompiler)
                        return null;
                }
                chosen = chosen.Add(next.Name, package);
                needed = needed.AddRange(package.Project.GetRequirements($"'{package.Name}' {package.Label}"));
            }
            if (!package.IsReplaced && !next.Range.Contains(package.Version, package.Commit))
                return null;
        }
        return chosen;
    }

    private async Task<ImmutableDictionary<string, InstalledPackage>?> Choose(ImmutableList<Requirement> needed, ImmutableDictionary<string, InstalledPackage> chosen)
    {
        if (needed.Find(item => chosen.TryGetValue(item.Name, out var package) && !package.IsReplaced && !item.Range.Contains(package.Version, package.Commit)) is { } unmet)
        {
            problem ??= Describe(unmet.Name, needed, "");
            return null;
        }
        if (needed.Find(item => !chosen.ContainsKey(item.Name) && !IsInstalledWithCompiler(item)) is not { } next)
            return chosen;
        if (FindReplacement(next.Name) is { } replacement)
            return await Try(replacement);

        var ranges = needed.Where(item => item.Name == next.Name).Select(item => item.Range).ToArray();
        if (ranges.FirstOrDefault(range => range.Commit is not null)?.Commit is { } pinned)
        {
            var package = await PackageStore.FindOrDownload(git, next.Address!, null, pinned, locked.GetValueOrDefault(next.Name) is { } old && old.Commit == pinned ? old.Hash : null);
            package.Project.RequireCompiler();
            return await Try(package);
        }
        var before = locked.GetValueOrDefault(next.Name);
        if (before?.Version is not null && Fits(before.Version))
        {
            var package = await PackageStore.FindOrDownload(git, before.Address, before.Version, before.Commit, before.Hash);
            if (package.Project.FitsCompiler && await Try(package) is { } result)
                return result;
        }
        var versions = await git.FindVersions(next.Address!);
        var skipped = 0;
        foreach (var (version, commit) in versions.Where(item => Fits(item.Version) && item.Version != before?.Version))
        {
            var package = await PackageStore.FindOrDownload(git, next.Address!, version, commit, hash: null);
            if (!package.Project.FitsCompiler)
                skipped++;
            else if (await Try(package) is { } result)
                return result;
        }
        problem ??= Describe(next.Name, needed, versions.Count == 0
            ? $" It has no versions at all, which are tags such as '{next.Address!.Prefix}v1.0.0'. A commit can be used instead of a version."
            : skipped != 0
                ? $" {skipped} of its versions would fit, but not Ava {AvaCompiler.Version}."
                : $" It has {string.Join(", ", versions.Take(5).Select(item => item.Version))}{(versions.Count > 5 ? ", and older ones" : "")}.");
        return null;

        bool Fits(Version version) => ranges.All(range => range.Contains(version));

        Task<ImmutableDictionary<string, InstalledPackage>?> Try(InstalledPackage package) => Choose(
            needed.AddRange(package.Project.GetRequirements($"'{package.Name}' {package.Label}")), chosen.Add(package.Name, package));
    }

    private static string Describe(string name, IEnumerable<Requirement> needed, string versions) =>
        $"No version of '{name}' fits. {string.Join(". ", needed.Where(item => item.Name == name).Select(item => $"{item.By} needs {item.Text}").Distinct())}.{versions}";

    /// <summary>Whether it is a package of the standard library that the project does not replace. There is only one version of it.</summary>
    private bool IsInstalledWithCompiler(Requirement requirement)
    {
        if (requirement.Address is not null || project.Replacements.ContainsKey(requirement.Name))
            return false;
        if (!Library.Installed.Packages.Contains(requirement.Name))
            throw new CommandException($"error: {requirement.By} needs '{requirement.Name}', but there is no such package. Those of Ava are {string.Join(", ", Library.Installed.Packages)}.");
        return requirement.Range.Contains(AvaCompiler.Version)
            ? true
            : throw new CommandException($"error: {requirement.By} needs {requirement.Name} {requirement.Text}, but only {AvaCompiler.Version} is available, which comes with Ava.");
    }

    private InstalledPackage? FindReplacement(string name)
    {
        if (!project.Replacements.TryGetValue(name, out var folder))
            return null;
        if (!File.Exists(Path.Combine(folder, Project.FileName)))
            throw project.CreateError($"'replace' uses '{folder}' for '{name}', but there is no '{Project.FileName}' in it.");
        var replacement = Project.Load(folder);
        replacement.RequireCompiler();
        if (!replacement.IsLibrary)
            throw project.CreateError($"'replace' uses '{folder}' for '{name}', but that is a program and not a library.");
        return new InstalledPackage(
            PackageAddress.Parse(name), name, replacement.Version, "", "", replacement,
            [.. replacement.FindSources("src").Select(path => (path, File.ReadAllText(path)))]);
    }
}
