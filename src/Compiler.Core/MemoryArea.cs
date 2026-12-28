namespace Ava.Compiler;

/// <summary>Ordinary memory that a load may read, in a form that shows which stores may change it.</summary>
/// <param name="Owner">The class that declares the field, or null for elements and all else that is not in a class.</param>
/// <param name="Offset">Where the field is. Elsewhere this is zero, because any two elements may be the same.</param>
internal readonly record struct MemoryArea(TypeDefinition? Owner, int Offset, int Size, bool IsReference)
{
    public static MemoryArea Of(MirLoad load) => Of(load.Address, load.Type, load.Owner);

    /// <summary>Whether the instruction may change something here, by itself or by letting others do it.</summary>
    public bool MayChangeAt(MirInstruction instruction) =>
        MirValues.IsBarrier(instruction) || instruction is MirStore { IsStatic: false } store && Overlaps(Of(store.Address, store.Type, store.Owner));

    private static MemoryArea Of(MirAddress address, ScalarType type, TypeDefinition? owner) =>
        new(owner, owner is null ? 0 : address.Displacement, type.Size(), type == ScalarType.Reference);

    /// <summary>References never share bytes with other data, and an object has only the fields of its class.</summary>
    private bool Overlaps(MemoryArea other) => Owner == other.Owner && IsReference == other.IsReference &&
        (Owner is null || Offset < other.Offset + other.Size && other.Offset < Offset + Size);
}
