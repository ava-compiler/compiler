namespace Ava.Compiler;

/// <summary>A function that a dispatched call can reach, and the label of the dictionary that it needs, if any.</summary>
internal readonly record struct DispatchTarget(string Symbol, string? Dictionary);

/// <summary>What a slot of a dictionary holds: a number, or the address of a label.</summary>
internal readonly record struct DictionarySlot(ulong Number, string? Label);

/// <summary>What is known about the program's constant data once all of its code exists.</summary>
/// <param name="Dispatch">
/// By the label of each row for an interface, virtual, or function type's method: what it calls for each type index.
/// No object of another type is ever looked up in the row, and each entry takes 8 bytes.
/// </param>
/// <param name="Dictionaries">By the label of each dictionary: its slots, which take 8 bytes each.</param>
/// <param name="TypeTests">By the label of each type test: the type indexes for which its byte is 1. For others it is 0.</param>
/// <param name="Unshared">The functions that ignore the dictionary which some of their callers still pass.</param>
internal sealed record ProgramFacts(
    IReadOnlyDictionary<string, IReadOnlyDictionary<int, DispatchTarget>> Dispatch,
    IReadOnlyDictionary<string, IReadOnlyList<DictionarySlot>> Dictionaries,
    IReadOnlyDictionary<string, IReadOnlySet<int>> TypeTests,
    IReadOnlySet<string> Unshared);
