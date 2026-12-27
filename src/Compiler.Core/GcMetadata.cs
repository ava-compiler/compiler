using System.Text;

namespace Ava.Compiler;

/// <summary>
/// The tables that let the collector find every reference: which registers and stack slots hold
/// one at each safepoint, and where they are in each type of object. gc.c defines the formats.
/// </summary>
internal sealed class GcMetadata
{
    public const string CodeStart = "ava_code_start";
    public const string CodeEnd = "ava_code_end";

    // Safepoints are numbered in emission order, so their return addresses are already sorted.
    private readonly List<int> safepoints = new();
    private readonly List<string> maps = new();
    private readonly Dictionary<string, int> mapOffsets = new(StringComparer.Ordinal);
    private int mapSize;

    /// <summary>Returns the label to place at the return address of the safepoint's call.</summary>
    public string AddSafepoint(
        IReadOnlyList<PhysicalRegister> liveRegisters,
        IReadOnlyList<PhysicalRegister> savedRegisters,
        IReadOnlyList<int> liveSlotDepths)
    {
        var words = liveSlotDepths.Order().Prepend(liveSlotDepths.Count).Prepend(Mask(liveRegisters) | Mask(savedRegisters) << 16);
        var map = string.Join(", ", words.Select(word => unchecked((uint)word)));
        if (!mapOffsets.TryGetValue(map, out var offset))
        {
            offset = mapSize;
            mapOffsets.Add(map, offset);
            maps.Add(map);
            mapSize += 2 + liveSlotDepths.Count;
        }
        safepoints.Add(offset);
        return Label(safepoints.Count - 1);
    }

    public void Emit(StringBuilder output, ObjectTypeTable objectTypes)
    {
        output.AppendLine($".globl {CodeStart}, {CodeEnd}");
        output.AppendLine(".section .rodata");
        output.AppendLine(".balign 4");
        Define(output, "ava_safepoint_count");
        output.AppendLine($"    .long {safepoints.Count}");
        Define(output, "ava_safepoints");
        for (var index = 0; index < safepoints.Count; index++)
            output.AppendLine($"    .long {Label(index)} - {CodeStart}, {safepoints[index]}");
        Define(output, "ava_stack_maps");
        foreach (var map in maps)
            output.AppendLine($"    .long {map}");

        Define(output, "ava_type_count");
        output.AppendLine($"    .long {ObjectTypeTable.FirstIndex + objectTypes.Types.Count}");
        for (var index = 0; index < objectTypes.Types.Count; index++)
        {
            output.AppendLine($"{TypeLabel(index)}: # {objectTypes.Types[index]}");
            output.AppendLine($"    .long {string.Join(", ", Describe(objectTypes.Types[index]))}");
        }

        // The addresses are filled in when the program is loaded, so they need a writable section.
        output.AppendLine(".section .data.rel.ro, \"aw\"");
        output.AppendLine(".balign 8");
        Define(output, "ava_types");
        output.AppendLine($"    .zero {ObjectTypeTable.FirstIndex * 8}");
        for (var index = 0; index < objectTypes.Types.Count; index++)
            output.AppendLine($"    .quad {TypeLabel(index)}");
    }

    private static IEnumerable<int> Describe(AvaType type)
    {
        var (size, isArray, leaves, start) = type switch
        {
            ObjectType objectType => (objectType.ObjectSize, 0, objectType.ObjectLayout.Leaves, ObjectType.FieldsOffset),
            StringType => (1, 1, [], 0),
            ArrayType array => (array.Element.Size, 1, array.Element.Leaves, 0),
            _ => throw new InvalidOperationException($"Values of type '{type}' are not objects."),
        };
        var references = leaves.Where(leaf => leaf.Type == ScalarType.Reference).Select(leaf => start + leaf.Offset).ToArray();
        return [size, isArray, references.Length, .. references];
    }

    private static int Mask(IEnumerable<PhysicalRegister> registers) =>
        registers.Aggregate(0, (mask, register) => mask | 1 << (int)register);

    private static void Define(StringBuilder output, string symbol)
    {
        output.AppendLine($".globl {symbol}");
        output.AppendLine($"{symbol}:");
    }

    private static string Label(int safepoint) => $".Lava_safepoint{safepoint}";

    private static string TypeLabel(int index) => $".Lava_type{index}";
}
