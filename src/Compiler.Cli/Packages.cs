using Ava.Compiler;

namespace Ava.Cli;

/// <summary>The packages that a project uses, and the commands that change them.</summary>
internal sealed class Packages
{
    private readonly Project project;

    private Packages(Project project, IReadOnlyList<InstalledPackage> packages)
    {
        this.project = project;
        var files = new List<SourceText>();
        foreach (var installed in packages)
        {
            var package = new Package(installed.Name, FindNames(installed.Project)) { NeedsNamespaces = true };
            files.AddRange(installed.Sources.Select(file => new SourceText(file.Path, file.Text)
            {
                Package = package,
                RecordedName = $"{installed.Name[(installed.Name.IndexOf("://", StringComparison.Ordinal) is var end and >= 0 ? end + 3 : 0)..]}/{Path.GetRelativePath(installed.Project.Directory, file.Path)}",
            }));
        }

        // A project can be a package of the standard library itself.
        Library = Library.Installed.With(files, project.Name);
        LinkInputs = [.. project.LinkInputs.Concat(packages.SelectMany(package => package.Project.LinkInputs)).Distinct()];
    }

    public Library Library { get; }
    public IReadOnlyList<string> LinkInputs { get; }

    /// <summary>The project itself, which can use only the packages that it lists.</summary>
    public Package CreateProgram(bool needsNamespaces = false) =>
        new(project.Name, FindNames(project)) { IsProgram = true, NeedsNamespaces = needsNamespaces };

    /// <summary>Finds the packages of a project, and downloads or chooses those that are missing.</summary>
    public static async Task<Packages> Load(Project project) => new(project, await Install(project, LockFile.Read(project)));

    public static async Task Add(Project project, string address, string? range)
    {
        var package = Parse(address);
        var before = LockFile.Read(project);
        var text = File.ReadAllText(project.FilePath);
        using var git = new GitRepository();
        if (range is not null && !VersionRange.TryParseWithCommit(range, out _))
        {
            range = await git.FindCommit(package, range) ??
                throw new CommandException($"error: '{range}' is neither a version such as 1.2.0 or ^1.2, nor a branch, a tag, or all digits of a commit of '{package.Repository}'.");
        }
        if (range is null && !project.Replacements.ContainsKey(package.ToString()) && (await git.FindVersions(package)).Count == 0)
        {
            // Without versions, the newest commit is the best that there is.
            range = await git.FindCommit(package, null) ?? throw new CommandException($"error: '{package.Repository}' is empty.");
        }
        if (range is null)
        {
            var requirements = project.GetRequirements("This project").Where(item => item.Address != package)
                .Append(new Requirement(package, package.ToString(), VersionRange.Any, "any version", "This project")).ToArray();
            var found = await new Resolver(project, requirements, before.Where(item => item.Value.Address != package).ToDictionary(), git).Resolve();
            range = $"^{found.First(item => item.Address == package).Version}";
        }

        // Nothing is written before it is certain that everything fits.
        var changed = Project.Parse(project.Directory, ProjectEditor.Set(text, package, range));
        var packages = await new Resolver(changed, changed.GetRequirements("This project"), before.Where(item => item.Value.Address != package).ToDictionary(), git).Resolve();
        File.WriteAllText(project.FilePath, ProjectEditor.Set(text, package, range));
        LockFile.Write(project, packages);
        Console.WriteLine($"Added {package} {packages.First(item => item.Address == package).Label}");
        if (package.IsOpen)
            Console.WriteLine("This address is not encrypted, so others could have changed what was downloaded. Later downloads must be the same.");
        foreach (var other in packages.Where(item => item.Address != package && !item.IsReplaced && !before.ContainsKey(item.Name)))
            Console.WriteLine($"It also needs {other.Name} {other.Label}");
        ReportUnsafe(packages.Where(item => !before.TryGetValue(item.Name, out var old) || old.Commit != item.Commit));
    }

    public static async Task Remove(Project project, string address)
    {
        var package = Parse(address);
        if (!project.GetRequirements("").Any(item => item.Address == package))
            throw new CommandException($"error: This project does not depend on '{package}'.");
        var text = ProjectEditor.Remove(File.ReadAllText(project.FilePath), package);
        var changed = Project.Parse(project.Directory, text);
        var packages = await FindPackages(changed, LockFile.Read(project));
        File.WriteAllText(project.FilePath, text);
        LockFile.Write(project, packages);
        Console.WriteLine($"Removed {package}{(packages.Any(item => item.Address == package) ? ", but another package still needs it" : "")}");
    }

    public static async Task Restore(Project project, bool isUpdate)
    {
        var before = LockFile.Read(project);
        var packages = await Install(project, isUpdate ? new Dictionary<string, LockedPackage>() : before);
        if (packages.Count == 0)
            Console.WriteLine("This project uses no packages.");
        foreach (var package in packages)
        {
            var old = package.IsPinned ? null : before.GetValueOrDefault(package.Name)?.Version;
            Console.WriteLine(package.IsReplaced
                ? $"{package.Name}: {package.Project.Directory}"
                : $"{package.Name} {package.Label}{(old is null || old == package.Version ? "" : $" (was {old})")}");
        }
        ReportUnsafe(packages.Where(item => !before.TryGetValue(item.Name, out var old) || old.Commit != item.Commit));
    }

    private static async Task<IReadOnlyList<InstalledPackage>> Install(Project project, IReadOnlyDictionary<string, LockedPackage> locked)
    {
        var packages = await FindPackages(project, locked);
        LockFile.Write(project, packages);
        return packages;
    }

    private static async Task<IReadOnlyList<InstalledPackage>> FindPackages(Project project, IReadOnlyDictionary<string, LockedPackage> locked)
    {
        using var git = new GitRepository();
        return await new Resolver(project, project.GetRequirements("This project"), locked, git).Resolve();
    }

    /// <summary>The compiler cannot check such code, so whoever installs it should know.</summary>
    private static void ReportUnsafe(IEnumerable<InstalledPackage> packages)
    {
        foreach (var package in packages.Where(package => !package.IsReplaced && package.Sources.Any(file => AvaCompiler.HasUnsafeCode(file.Text))))
            Console.WriteLine($"{package.Name} contains unsafe code, which the compiler cannot check.");
    }

    private static PackageAddress Parse(string address)
    {
        if (address.StartsWith(Package.StandardPrefix, StringComparison.Ordinal))
            throw new CommandException("error: The packages of Ava are always available. To use your own instead, add it to 'replace' in the project file.");
        if (address is "." or ".." || address.StartsWith("./", StringComparison.Ordinal) || address.StartsWith("../", StringComparison.Ordinal))
        {
            var parts = address.Split("//", 2);
            address = string.Join("//", parts.Skip(1).Prepend(Path.GetFullPath(parts[0])));
        }
        return PackageAddress.Parse(address) ?? throw new CommandException($"error: '{address}' is not a package. {PackageAddress.Explanation}");
    }

    private static IEnumerable<string> FindNames(Project project) => project.GetRequirements("").Select(item => item.Name);
}
