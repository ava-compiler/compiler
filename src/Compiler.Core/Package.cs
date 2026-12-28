namespace Ava.Compiler;

/// <summary>Files that can use each other's internal types (D81).</summary>
/// <param name="name">Its address, or 'ava/...' for one of the standard library. Can be empty for a program.</param>
/// <param name="dependencies">The names of the other packages that it can use, besides the standard library.</param>
public sealed class Package(string name, IEnumerable<string>? dependencies = null)
{
    /// <summary>What the names of the standard library's packages start with.</summary>
    public const string StandardPrefix = "ava/";

    private readonly HashSet<string> dependencies = [.. dependencies ?? []];

    /// <summary>A program without a project.</summary>
    public static Package Program { get; } = new("") { IsProgram = true };

    public string Name => name;

    /// <summary>Whether it is what is being built, and not only used by it.</summary>
    public bool IsProgram { get; init; }

    /// <summary>Whether its types must be in namespaces, so that they cannot be mixed up with a program's.</summary>
    public bool NeedsNamespaces { get; init; }

    internal bool IsStandard => name.StartsWith(StandardPrefix, StringComparison.Ordinal);

    internal bool CanUse(Package other) =>
        other == this || other.IsStandard || (!other.IsProgram && dependencies.Contains(other.Name));
}
