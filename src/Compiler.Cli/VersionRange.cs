using System.Globalization;

namespace Ava.Cli;

/// <summary>
/// Either one version, as in 1.2.3, or every version that is compatible with one, as in ^1.2: a higher one
/// whose first number that is not zero is the same. If all numbers are zero, the last one that is written counts.
/// </summary>
/// <param name="FixedCount">How many of the first numbers must be the same.</param>
public sealed record VersionRange(Version Minimum, int FixedCount)
{
    public static VersionRange Any { get; } = new(new Version(0, 0, 0), 0);

    /// <summary>If this is not null, it allows only this commit of a Git repository, whatever version that has.</summary>
    public string? Commit { get; init; }

    /// <summary>Like <see cref="TryParse"/>, but also accepts a commit, which has 40 or 64 digits.</summary>
    public static bool TryParseWithCommit(string text, out VersionRange range)
    {
        if (!IsCommit(text))
            return TryParse(text, out range);
        range = Any with { Commit = text };
        return true;
    }

    public static bool IsCommit(string text) => text.Length is 40 or 64 && text.All(char.IsAsciiHexDigitLower);

    public static bool TryParse(string text, out VersionRange range)
    {
        var isCompatible = text.StartsWith('^');
        var isValid = TryParseVersion(isCompatible ? text[1..] : text, isCompatible ? null : 3, out var version);
        int[] numbers = [version.Major, version.Minor, version.Build];
        var firstNonzero = Array.FindIndex(numbers, number => number != 0);
        range = new VersionRange(version, !isCompatible ? 3 : firstNonzero < 0 ? text.Split('.').Length : firstNonzero + 1);
        return isValid;
    }

    /// <param name="partCount">How many numbers there must be, or null for one to three.</param>
    public static bool TryParseVersion(string text, int? partCount, out Version version)
    {
        version = new Version(0, 0, 0);
        var parts = text.Split('.');
        if (parts.Length > 3 || (partCount is not null && parts.Length != partCount))
            return false;
        var numbers = new int[3];
        foreach (var (index, part) in parts.Index())
        {
            if ((part.Length > 1 && part[0] == '0') || !int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out numbers[index]))
                return false;
        }
        version = new Version(numbers[0], numbers[1], numbers[2]);
        return true;
    }

    public bool Contains(Version version, string commit) => Commit is null ? Contains(version) : Commit == commit;

    public bool Contains(Version version) =>
        version >= Minimum &&
        (FixedCount < 1 || version.Major == Minimum.Major) &&
        (FixedCount < 2 || version.Minor == Minimum.Minor) &&
        (FixedCount < 3 || version.Build == Minimum.Build);
}
