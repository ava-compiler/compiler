namespace Ava.Compiler;

/// <summary>
/// Where the System V AMD64 ABI passes a value. Ava has no floating-point types yet, so every
/// aggregate of up to 16 bytes is INTEGER class and travels as packed eightbytes.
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

    public static readonly IReadOnlyList<PhysicalRegister> ReturnRegisters = [PhysicalRegister.Rax, PhysicalRegister.Rdx];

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
        var stackSize = 0;
        foreach (var type in types)
        {
            var count = EightbyteCount(type);
            if (!IsMemoryClass(type) && nextRegister + count <= ArgumentRegisters.Count)
            {
                locations.Add(new ArgumentLocation(ArgumentRegisters.Skip(nextRegister).Take(count).ToArray(), null));
                nextRegister += count;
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
