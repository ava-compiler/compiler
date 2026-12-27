namespace Ava.Compiler;

/// <summary>Numbers the class and array types a program allocates, so that objects can name theirs.</summary>
internal sealed class ObjectTypeTable
{
    // Lower indexes mean something else to the collector; see FILLER_TYPES in gc.c.
    public const int FirstIndex = 3;

    /// <summary>The index of strings, which the runtime recognizes.</summary>
    public const int StringIndex = FirstIndex;

    // The object header has room for 20 bits.
    private const int MaximumCount = 1 << 20;

    private readonly List<AvaType> types = new();
    private readonly Dictionary<AvaType, int> indexes = new();

    public ObjectTypeTable() => IndexOf(AvaType.String);

    /// <summary>The types in index order, starting at <see cref="FirstIndex"/>.</summary>
    public IReadOnlyList<AvaType> Types => types;

    public int IndexOf(AvaType type)
    {
        if (indexes.TryGetValue(type, out var index))
            return index;
        index = FirstIndex + types.Count;
        if (index >= MaximumCount)
            throw new CompilationException("The program allocates too many different types.", 0);
        types.Add(type);
        indexes.Add(type, index);
        return index;
    }
}
