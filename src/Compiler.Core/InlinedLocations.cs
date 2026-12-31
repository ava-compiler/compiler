namespace Ava.Compiler;

/// <summary>
/// Places in functions that became part of others. Code knows where it comes from by a number: a source offset, or a
/// negative number for an entry of this table, which also says which call the code was put in place of. In a debug build,
/// where that never happens, it says instead which variables there are.
/// </summary>
internal sealed class InlinedLocations
{
    private readonly List<(int Offset, int Call, string Function)> entries = [];
    private readonly Dictionary<(int, int, string), int> numbers = [];
    private readonly List<(int Offset, DebugScope Scope)> scoped = [];
    private readonly Dictionary<(int, DebugScope), int> scopedNumbers = [];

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

    /// <param name="scope">The scope of the last variable that can be used there.</param>
    public int Add(int offset, DebugScope scope)
    {
        if (!scopedNumbers.TryGetValue((offset, scope), out var number))
        {
            scoped.Add((offset, scope));
            number = -scoped.Count;
            scopedNumbers.Add((offset, scope), number);
        }
        return number;
    }

    /// <summary>The source offset of the code itself.</summary>
    public int OffsetOf(int location) => location >= 0 ? location : IsDebug ? scoped[-location - 1].Offset : entries[-location - 1].Offset;

    public DebugScope? ScopeOf(int location) => location < 0 && IsDebug ? scoped[-location - 1].Scope : null;

    /// <summary>Whether this is about a debug build.</summary>
    public bool IsDebug => scoped.Count != 0;

    /// <summary>The call that the code was put in place of and the function that it called, or null for code that is where it was written.</summary>
    public (int Location, string Function)? CallOf(int location) =>
        location < 0 && !IsDebug ? (entries[-location - 1].Call, entries[-location - 1].Function) : null;
}
