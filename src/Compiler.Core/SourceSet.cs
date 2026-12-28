namespace Ava.Compiler;

public sealed record SourceText(string Name, string Text);

/// <summary>
/// The files of a program. Positions count through all of them, so that each one belongs to exactly one file.
/// </summary>
public sealed class SourceSet
{
    private readonly int[] starts;
    private readonly int[][] lineStarts;

    public SourceSet(IReadOnlyList<SourceText> files)
    {
        Files = files;
        starts = new int[files.Count];
        lineStarts = new int[files.Count][];
        var start = 0;
        foreach (var (index, file) in files.Index())
        {
            starts[index] = start;
            lineStarts[index] = [0, .. file.Text.Index().Where(item => item.Item == '\n').Select(item => item.Index + 1)];

            // The position at the end of a file is its own too.
            start += file.Text.Length + 1;
        }
    }

    public IReadOnlyList<SourceText> Files { get; }

    /// <summary>The position of the file's first character.</summary>
    public int StartOf(int file) => starts[file];

    /// <summary>Finds a position's file, and its line and column, which count from 1.</summary>
    public (int File, int Line, int Column) Locate(int position)
    {
        var file = FindLast(starts, position);
        var offset = Math.Clamp(position - starts[file], 0, Files[file].Text.Length);
        var line = FindLast(lineStarts[file], offset);
        return (file, line + 1, offset - lineStarts[file][line] + 1);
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
