namespace Ava.Compiler;

internal sealed class DebugSource
{
    private readonly string source;
    private readonly int[] lineStarts;

    public DebugSource(string name, string source)
    {
        this.source = source;
        Name = name;
        var starts = new List<int> { 0 };
        for (var index = 0; index < source.Length; index++)
        {
            if (source[index] == '\n')
                starts.Add(index + 1);
        }
        lineStarts = starts.ToArray();
    }

    public string Name { get; }

    public (int Line, int Column) GetLineAndColumn(int offset)
    {
        var clamped = Math.Clamp(offset, 0, source.Length);
        var index = Array.BinarySearch(lineStarts, clamped);
        if (index < 0)
            index = ~index - 1;
        return (index + 1, clamped - lineStarts[index] + 1);
    }

    public string EscapedName() => Name
        .Replace("\\", "\\\\", StringComparison.Ordinal)
        .Replace("\"", "\\\"", StringComparison.Ordinal)
        .Replace("\r", "\\r", StringComparison.Ordinal)
        .Replace("\n", "\\n", StringComparison.Ordinal);
}
