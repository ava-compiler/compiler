namespace Ava.Compiler;

/// <summary>
/// Places in functions that became part of others. Code knows where it comes from by a number: a source offset, or a
/// negative number for an entry of this table, which also says which call the code was put in place of.
/// </summary>
internal sealed class InlinedLocations
{
    private readonly List<(int Offset, int Call, string Function)> entries = [];
    private readonly Dictionary<(int, int, string), int> numbers = [];

    /// <param name="offset">Where the code is in the function that was called.</param>
    /// <param name="call">Where the call was, which can itself be a number from here.</param>
    /// <param name="function">The symbol of the function that was called.</param>
    public int Add(int offset, int call, string function)
    {
        if (!numbers.TryGetValue((offset, call, function), out var number))
        {
            entries.Add((offset, call, function));
            number = -entries.Count;
            numbers.Add((offset, call, function), number);
        }
        return number;
    }

    /// <summary>The source offset of the code itself.</summary>
    public int OffsetOf(int location) => location < 0 ? entries[-location - 1].Offset : location;

    /// <summary>The call that the code was put in place of and the function that it called, or null for code that is where it was written.</summary>
    public (int Location, string Function)? CallOf(int location) =>
        location < 0 ? (entries[-location - 1].Call, entries[-location - 1].Function) : null;
}
