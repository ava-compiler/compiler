using System.Numerics;

namespace Ava.Compiler;

/// <summary>Finds which virtual registers may still be read at each point of a function.</summary>
internal static class Liveness
{
    /// <summary>
    /// The references that are live after each safepoint. Unlike the allocator's intervals this is
    /// exact, because a register that merely is reserved may hold a stale reference.
    /// </summary>
    public static IReadOnlyDictionary<MachineInstruction, IReadOnlyList<int>> FindSafepointReferences(MachineFunction function)
    {
        var liveOut = ComputeLiveOut(function);
        var result = new Dictionary<MachineInstruction, IReadOnlyList<int>>(ReferenceEqualityComparer.Instance);
        for (var index = 0; index < function.Blocks.Count; index++)
        {
            var live = SetBits(liveOut[index]).Where(IsReference).ToHashSet();
            foreach (var (instruction, _) in function.Blocks[index].Instructions.AsEnumerable().Reverse())
            {
                if (instruction is ISafepoint)
                    result.Add(instruction, live.Order().ToArray());
                foreach (var definition in instruction.Definitions.OfType<VirtualRegister>())
                    live.Remove(definition.Id);
                live.UnionWith(instruction.Uses.OfType<VirtualRegister>().Select(use => use.Id).Where(IsReference));
            }
        }
        return result;

        bool IsReference(int register) => function.RegisterTypes[register] == ScalarType.Reference;
    }

    /// <summary>One bit set per block, in emission order, of the registers live at its end.</summary>
    public static ulong[][] ComputeLiveOut(MachineFunction function)
    {
        var blocks = function.Blocks;
        var wordCount = (function.RegisterTypes.Count + 63) / 64;
        var indices = Enumerable.Range(0, blocks.Count).ToDictionary(index => blocks[index].Id);
        var upwardExposed = new ulong[blocks.Count][];
        var defined = new ulong[blocks.Count][];
        var liveIn = new ulong[blocks.Count][];
        var liveOut = new ulong[blocks.Count][];
        for (var index = 0; index < blocks.Count; index++)
        {
            upwardExposed[index] = new ulong[wordCount];
            defined[index] = new ulong[wordCount];
            liveIn[index] = new ulong[wordCount];
            liveOut[index] = new ulong[wordCount];
            foreach (var (instruction, _) in blocks[index].Instructions)
            {
                foreach (var use in instruction.Uses.OfType<VirtualRegister>())
                {
                    var bit = 1UL << (use.Id & 63);
                    if ((defined[index][use.Id >> 6] & bit) == 0)
                        upwardExposed[index][use.Id >> 6] |= bit;
                }
                foreach (var definition in instruction.Definitions.OfType<VirtualRegister>())
                    defined[index][definition.Id >> 6] |= 1UL << (definition.Id & 63);
            }
        }

        bool changed;
        do
        {
            changed = false;
            for (var index = blocks.Count - 1; index >= 0; index--)
            {
                foreach (var successor in blocks[index].Terminator!.Successors)
                {
                    var successorLiveIn = liveIn[indices[successor]];
                    for (var word = 0; word < wordCount; word++)
                        liveOut[index][word] |= successorLiveIn[word];
                }
                for (var word = 0; word < wordCount; word++)
                {
                    var live = upwardExposed[index][word] | (liveOut[index][word] & ~defined[index][word]);
                    changed |= live != liveIn[index][word];
                    liveIn[index][word] = live;
                }
            }
        }
        while (changed);
        return liveOut;
    }

    public static IEnumerable<int> SetBits(ulong[] words)
    {
        for (var index = 0; index < words.Length; index++)
        {
            for (var word = words[index]; word != 0; word &= word - 1)
                yield return index * 64 + BitOperations.TrailingZeroCount(word);
        }
    }
}
