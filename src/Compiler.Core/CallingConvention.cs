namespace Ava.Compiler;

/// <summary>
/// Where the System V AMD64 ABI passes a value. An aggregate of up to 16 bytes travels as packed
/// eightbytes, in vector registers for those that contain only floating-point numbers.
/// </summary>
/// <param name="Registers">One register per eightbyte; empty if the value is on the stack.</param>
/// <param name="StackOffset">Byte offset into the stack argument area, if passed there.</param>
internal sealed record ArgumentLocation(IReadOnlyList<PhysicalRegister> Registers, int? StackOffset);

internal static class CallingConvention
{
    public static readonly IReadOnlyList<PhysicalRegister> ArgumentRegisters =
    [
        PhysicalRegister.Rdi,
        PhysicalRegister.Rsi,
        PhysicalRegister.Rdx,
        PhysicalRegister.Rcx,
        PhysicalRegister.R8,
        PhysicalRegister.R9,
    ];

    private const int FloatArgumentRegisterCount = 8;

    private static readonly IReadOnlyList<PhysicalRegister> returnRegisters = [PhysicalRegister.Rax, PhysicalRegister.Rdx];

    /// <summary>The registers that hold a result, one for each eightbyte.</summary>
    public static IReadOnlyList<PhysicalRegister> ReturnRegisters(AvaType type)
    {
        var integers = 0;
        var floats = 0;
        return FindFloats(type).Select(isFloat => isFloat ? PhysicalRegister.Xmm0 + floats++ : returnRegisters[integers++]).ToArray();
    }

    /// <summary>Which eightbytes contain only floating-point numbers. Fields that share bytes all count.</summary>
    private static bool[] FindFloats(AvaType type)
    {
        var result = Enumerable.Repeat(true, EightbyteCount(type)).ToArray();
        Visit(type, 0);
        return result;

        void Visit(AvaType part, int offset)
        {
            if (part is AggregateType aggregate)
            {
                foreach (var field in aggregate.Fields)
                    Visit(field.Type, offset + field.Offset);
                return;
            }
            foreach (var leaf in part.Leaves.Where(leaf => !leaf.Type.IsFloat()))
                result[(offset + leaf.Offset) / 8] = false;
        }
    }

    /// <summary>Such results are written to a caller-provided buffer whose address is in rdi.</summary>
    public static bool ReturnsInMemory(AvaType type) => type.Leaves.Count != 0 && IsMemoryClass(type);

    /// <summary>Whether a value does not fit in registers or has fields that are not aligned.</summary>
    private static bool IsMemoryClass(AvaType type) => type.Size > 16 || !IsAligned(type, 0);

    private static bool IsAligned(AvaType type, int offset) => type is AggregateType aggregate
        ? aggregate.Fields.All(field => IsAligned(field.Type, offset + field.Offset))
        : offset % type.Alignment == 0;

    public static int EightbyteCount(AvaType type) => type.Leaves.Count == 0 ? 0 : (type.Size + 7) / 8;

    public static (IReadOnlyList<ArgumentLocation> Arguments, int StackSize) Locate(
        IEnumerable<AvaType> types,
        AvaType returnType)
    {
        var locations = new List<ArgumentLocation>();
        var nextRegister = ReturnsInMemory(returnType) ? 1 : 0;
        var nextFloat = 0;
        var stackSize = 0;
        foreach (var type in types)
        {
            var count = EightbyteCount(type);
            var areFloats = IsMemoryClass(type) ? [] : FindFloats(type);
            var floatCount = areFloats.Count(isFloat => isFloat);
            if (!IsMemoryClass(type) && nextRegister + count - floatCount <= ArgumentRegisters.Count &&
                nextFloat + floatCount <= FloatArgumentRegisterCount)
            {
                locations.Add(new ArgumentLocation(
                    areFloats.Select(isFloat => isFloat ? PhysicalRegister.Xmm0 + nextFloat++ : ArgumentRegisters[nextRegister++]).ToArray(), null));
            }
            else if (count == 0)
            {
                locations.Add(new ArgumentLocation([], null));
            }
            else
            {
                locations.Add(new ArgumentLocation([], stackSize));
                stackSize += count * 8;
            }
        }
        return (locations, stackSize);
    }
}
