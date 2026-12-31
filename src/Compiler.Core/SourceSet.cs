namespace Ava.Compiler;

/// <param name="Name">The path to show in messages.</param>
public sealed record SourceText(string Name, string Text)
{
    /// <summary>
    /// The path in debug information. For programs that others get, it should not depend on where the files are, so that
    /// everyone who builds the same sources gets the same program, and nobody learns the names of folders from it.
    /// </summary>
    public string RecordedName { get; init; } = Name;

    public Package Package { get; init; } = Package.Program;
}

/// <summary>
/// The files of a program and its libraries. Positions count through all of them, so that each one belongs to exactly one file.
/// </summary>
public sealed class SourceSet
{
    private readonly int[] starts;
    private readonly int[]?[] lineStarts;

    /// <param name="library">Null for the packages that come with the compiler.</param>
    public SourceSet(IReadOnlyList<SourceText> files, Library? library = null)
    {
        Files = files;
        Library = library ?? Library.Installed;
        AllFiles = [.. files, .. Library.Files];
        starts = [.. FindStarts(files, 0), .. FindStarts(Library.Files, Library.Start)];
        lineStarts = new int[AllFiles.Count][];
    }

    /// <summary>The files of the program itself.</summary>
    public IReadOnlyList<SourceText> Files { get; }

    public Library Library { get; }

    /// <summary>The files of the program, and then those of the libraries.</summary>
    public IReadOnlyList<SourceText> AllFiles { get; }

    internal static int[] FindStarts(IReadOnlyList<SourceText> files, int start)
    {
        var starts = new int[files.Count];
        foreach (var (index, file) in files.Index())
        {
            starts[index] = start;

            // The position at the end of a file is its own too.
            start += file.Text.Length + 1;
        }
        return starts;
    }

    /// <summary>The position of the file's first character.</summary>
    public int StartOf(int file) => starts[file];

    /// <summary>Finds a position's file among all of them, and its line and column, which count from 1.</summary>
    public (int File, int Line, int Column) Locate(int position)
    {
        var file = FindLast(starts, position);
        var offset = Math.Clamp(position - starts[file], 0, AllFiles[file].Text.Length);
        var lines = lineStarts[file] ??= FindLines(AllFiles[file].Text);
        var line = FindLast(lines, offset);
        return (file, line + 1, offset - lines[line] + 1);
    }

    private static int[] FindLines(string text)
    {
        var lines = new List<int> { 0 };
        for (var end = text.IndexOf('\n'); end >= 0; end = text.IndexOf('\n', end + 1))
            lines.Add(end + 1);
        return [.. lines];
    }

    /// <summary>The index of the last start that is not after the position.</summary>
    internal static int FindLast(int[] starts, int position)
    {
        var index = Array.BinarySearch(starts, position);
        return Math.Max(index < 0 ? ~index - 1 : index, 0);
    }

    internal static string Escape(string name) => name
        .Replace("\\", "\\\\", StringComparison.Ordinal)
        .Replace("\"", "\\\"", StringComparison.Ordinal)
        .Replace("\r", "\\r", StringComparison.Ordinal)
        .Replace("\n", "\\n", StringComparison.Ordinal);
}
