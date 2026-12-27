namespace Ava.Compiler;

/// <summary>A value that fits in one register. Every Ava type is made of zero or more of these.</summary>
internal enum ScalarType
{
    SByte,
    Byte,
    Short,
    UShort,
    Int,
    UInt,
    Long,
    ULong,
    Bool,
    Reference,
}

internal static class ScalarTypeExtensions
{
    public static int Size(this ScalarType type) => type switch
    {
        ScalarType.SByte or ScalarType.Byte or ScalarType.Bool => 1,
        ScalarType.Short or ScalarType.UShort => 2,
        ScalarType.Int or ScalarType.UInt => 4,
        _ => 8,
    };

    public static bool Is64Bit(this ScalarType type) => type.Size() == 8;

    public static bool IsNumeric(this ScalarType type) => type is not (ScalarType.Bool or ScalarType.Reference);

    public static bool IsUnsigned(this ScalarType type) => type
        is ScalarType.Byte or ScalarType.UShort or ScalarType.UInt or ScalarType.ULong
        or ScalarType.Bool or ScalarType.Reference;

    public static (Int128 Minimum, Int128 Maximum) IntegerRange(this ScalarType type) => type switch
    {
        ScalarType.SByte => (sbyte.MinValue, sbyte.MaxValue),
        ScalarType.Byte => (byte.MinValue, byte.MaxValue),
        ScalarType.Short => (short.MinValue, short.MaxValue),
        ScalarType.UShort => (ushort.MinValue, ushort.MaxValue),
        ScalarType.Int => (int.MinValue, int.MaxValue),
        ScalarType.UInt => (uint.MinValue, uint.MaxValue),
        ScalarType.Long => (long.MinValue, long.MaxValue),
        ScalarType.ULong => (ulong.MinValue, ulong.MaxValue),
        _ => throw new InvalidOperationException($"Type {type} is not an integer."),
    };
}

/// <summary>One scalar inside a type, at its byte offset in memory.</summary>
internal readonly record struct Leaf(ScalarType Type, int Offset);

internal sealed record FieldDeclaration(string Name, AvaType Type, bool IsPrivate = false, bool IsReadonly = false);

/// <param name="FirstLeaf">Index of the field's first scalar within the containing layout's leaves.</param>
internal sealed record Field(FieldDeclaration Declaration, int Offset, int FirstLeaf)
{
    public string Name => Declaration.Name;
    public AvaType Type => Declaration.Type;
}

/// <summary>Fields in declaration order with C-style natural alignment and padding (D48).</summary>
internal sealed class FieldLayout
{
    public FieldLayout(IEnumerable<FieldDeclaration> declarations)
    {
        var fields = new List<Field>();
        var leaves = new List<Leaf>();
        var end = 0;
        foreach (var declaration in declarations)
        {
            var type = declaration.Type;
            var offset = AlignUp(end, type.Alignment);
            fields.Add(new Field(declaration, offset, leaves.Count));
            leaves.AddRange(type.Leaves.Select(leaf => new Leaf(leaf.Type, offset + leaf.Offset)));
            end = offset + type.Size;
            Alignment = Math.Max(Alignment, type.Alignment);
        }
        Fields = fields;
        Leaves = leaves;
        Size = Math.Max(1, AlignUp(end, Alignment));
    }

    public IReadOnlyList<Field> Fields { get; }
    public IReadOnlyList<Leaf> Leaves { get; }
    public int Size { get; }
    public int Alignment { get; } = 1;

    private static int AlignUp(int offset, int alignment) => (offset + alignment - 1) / alignment * alignment;
}

internal abstract class AvaType : IEquatable<AvaType>
{
    public static readonly AvaType SByte = new PrimitiveType(ScalarType.SByte);
    public static readonly AvaType Byte = new PrimitiveType(ScalarType.Byte);
    public static readonly AvaType Short = new PrimitiveType(ScalarType.Short);
    public static readonly AvaType UShort = new PrimitiveType(ScalarType.UShort);
    public static readonly AvaType Int = new PrimitiveType(ScalarType.Int);
    public static readonly AvaType UInt = new PrimitiveType(ScalarType.UInt);
    public static readonly AvaType Long = new PrimitiveType(ScalarType.Long);
    public static readonly AvaType ULong = new PrimitiveType(ScalarType.ULong);
    public static readonly AvaType Bool = new PrimitiveType(ScalarType.Bool);
    public static readonly AvaType Unit = new ValuelessType("void");
    public static readonly AvaType Never = new ValuelessType("never");

    /// <summary>The type of the 'null' literal, which converts to every nullable type.</summary>
    public static readonly AvaType Null = new NullType();

    /// <summary>The scalar for integers and bool; null for every other type.</summary>
    public virtual ScalarType? Primitive => null;

    public abstract int Size { get; }
    public abstract int Alignment { get; }
    public abstract IReadOnlyList<Leaf> Leaves { get; }

    /// <summary>Whether all-zero bits are a valid value, which length-only array creation needs (D74).</summary>
    public abstract bool HasZeroValue { get; }

    /// <summary>Whether == and hashing are defined (D54, D80).</summary>
    public abstract bool IsEquatable { get; }

    public bool IsNumeric => Primitive?.IsNumeric() == true;

    public static AvaType FromScalar(ScalarType scalar) => new PrimitiveType(scalar);

    public abstract bool Equals(AvaType? other);

    public sealed override bool Equals(object? other) => Equals(other as AvaType);

    public abstract override int GetHashCode();

    public static bool operator ==(AvaType? left, AvaType? right) => left is null ? right is null : left.Equals(right);

    public static bool operator !=(AvaType? left, AvaType? right) => !(left == right);
}

internal sealed class PrimitiveType(ScalarType scalar) : AvaType
{
    public override ScalarType? Primitive => scalar;
    public override int Size => scalar.Size();
    public override int Alignment => scalar.Size();
    public override IReadOnlyList<Leaf> Leaves { get; } = [new Leaf(scalar, 0)];
    public override bool HasZeroValue => true;
    public override bool IsEquatable => true;
    public override bool Equals(AvaType? other) => other?.Primitive == scalar;
    public override int GetHashCode() => scalar.GetHashCode();
    public override string ToString() => scalar.ToString().ToLowerInvariant();
}

/// <summary>Unit and Never, which carry no runtime value.</summary>
internal sealed class ValuelessType(string name) : AvaType
{
    public override int Size => 1;
    public override int Alignment => 1;
    public override IReadOnlyList<Leaf> Leaves => [];
    public override bool HasZeroValue => false;
    public override bool IsEquatable => false;
    public override bool Equals(AvaType? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => name.GetHashCode(StringComparison.Ordinal);
    public override string ToString() => name;
}

/// <summary>A managed reference to an array object. Its length and elements live in the object.</summary>
internal sealed class ArrayType(AvaType element) : AvaType
{
    // Must match struct ava_object in runtime.c.
    public const int LengthOffset = 12;
    public const int ElementsOffset = 16;

    public AvaType Element => element;
    public override int Size => 8;
    public override int Alignment => 8;
    public override IReadOnlyList<Leaf> Leaves { get; } = [new Leaf(ScalarType.Reference, 0)];
    public override bool HasZeroValue => false;
    public override bool IsEquatable => true;
    public override bool Equals(AvaType? other) => other is ArrayType array && array.Element == element;
    public override int GetHashCode() => HashCode.Combine(1, element);
    public override string ToString() => $"{element}[]";
}

/// <summary>
/// A window onto an array: the array, the first index, and the length. Keeping the array itself
/// rather than an interior pointer lets a moving collector update slices like any reference (D75).
/// The zero value is an empty slice; its null array is never read because every access is checked.
/// </summary>
internal sealed class SliceType(AvaType element) : AvaType
{
    public AvaType Element => element;
    public override int Size => 16;
    public override int Alignment => 8;
    public override IReadOnlyList<Leaf> Leaves { get; } =
    [
        new Leaf(ScalarType.Reference, 0),
        new Leaf(ScalarType.Int, 8),
        new Leaf(ScalarType.Int, 12),
    ];
    public override bool HasZeroValue => true;
    public override bool IsEquatable => false;
    public override bool Equals(AvaType? other) => other is SliceType slice && slice.Element == element;
    public override int GetHashCode() => HashCode.Combine(2, element);
    public override string ToString() => $"Slice<{element}>";
}

/// <summary>A type whose fields are found by name: a struct, a tuple, or a class.</summary>
internal interface IFieldContainer
{
    IReadOnlyList<Field> Fields { get; }
}

/// <summary>A value type made of fields.</summary>
internal abstract class AggregateType : AvaType, IFieldContainer
{
    private FieldLayout? layout;

    /// <summary>Known before layout, so that types can refer to each other through references.</summary>
    public abstract IReadOnlyList<FieldDeclaration> Declarations { get; }

    private FieldLayout Layout => layout ??= new FieldLayout(Declarations);

    public IReadOnlyList<Field> Fields => Layout.Fields;
    public override int Size => Layout.Size;
    public override int Alignment => Layout.Alignment;
    public override IReadOnlyList<Leaf> Leaves => Layout.Leaves;
    public override bool HasZeroValue => Declarations.All(field => field.Type.HasZeroValue);
    public override bool IsEquatable => Declarations.All(field => field.Type.IsEquatable);
}

/// <summary>A type the program declares by name.</summary>
internal interface IDeclaredType : IFieldContainer
{
    /// <summary>The resolver adds every field, in declaration order, before anything uses the layout.</summary>
    void AddField(FieldDeclaration field);
}

internal sealed class StructType(string name) : AggregateType, IDeclaredType
{
    private readonly List<FieldDeclaration> declarations = new();

    public override IReadOnlyList<FieldDeclaration> Declarations => declarations;

    public void AddField(FieldDeclaration field) => declarations.Add(field);

    public override bool Equals(AvaType? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => name.GetHashCode(StringComparison.Ordinal);
    public override string ToString() => name;
}

internal sealed class TupleType(IReadOnlyList<AvaType> elements) : AggregateType
{
    public IReadOnlyList<AvaType> Elements => elements;

    public override IReadOnlyList<FieldDeclaration> Declarations { get; } = [.. elements.Select((element, index) => new FieldDeclaration($"Item{index + 1}", element))];

    public override bool Equals(AvaType? other) => other is TupleType tuple && tuple.Elements.SequenceEqual(elements);

    public override int GetHashCode() => elements.Aggregate(3, HashCode.Combine);

    public override string ToString() => $"({string.Join(", ", elements)})";
}

/// <summary>A managed reference to an object whose fields follow its header.</summary>
internal sealed class ClassType(string name) : AvaType, IDeclaredType
{
    // Must match struct ava_object in runtime.c.
    public const int FieldsOffset = 16;

    private readonly List<FieldDeclaration> declarations = new();
    private FieldLayout? layout;

    /// <summary>The layout of the object, with offsets relative to <see cref="FieldsOffset"/>.</summary>
    public FieldLayout ObjectLayout => layout ??= new FieldLayout(declarations);

    /// <summary>The size of an object with its header, rounded up to keep objects aligned.</summary>
    public int ObjectSize => (FieldsOffset + ObjectLayout.Size + 7) & ~7;

    public IReadOnlyList<Field> Fields => ObjectLayout.Fields;
    public override int Size => 8;
    public override int Alignment => 8;
    public override IReadOnlyList<Leaf> Leaves { get; } = [new Leaf(ScalarType.Reference, 0)];
    public override bool HasZeroValue => false;
    public override bool IsEquatable => true;

    public void AddField(FieldDeclaration field) => declarations.Add(field);

    public override bool Equals(AvaType? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => name.GetHashCode(StringComparison.Ordinal);
    public override string ToString() => name;
}

/// <summary>A class or array reference that may be null (D10).</summary>
internal sealed class NullableType(AvaType element) : AvaType
{
    public AvaType Element => element;
    public override int Size => 8;
    public override int Alignment => 8;
    public override IReadOnlyList<Leaf> Leaves { get; } = [new Leaf(ScalarType.Reference, 0)];
    public override bool HasZeroValue => true;
    public override bool IsEquatable => true;
    public override bool Equals(AvaType? other) => other is NullableType nullable && nullable.Element == element;
    public override int GetHashCode() => HashCode.Combine(4, element);
    public override string ToString() => $"{element}?";
}

internal sealed class NullType : AvaType
{
    public override int Size => 8;
    public override int Alignment => 8;
    public override IReadOnlyList<Leaf> Leaves { get; } = [new Leaf(ScalarType.Reference, 0)];
    public override bool HasZeroValue => false;
    public override bool IsEquatable => true;
    public override bool Equals(AvaType? other) => other is NullType;
    public override int GetHashCode() => 5;
    public override string ToString() => "null";
}
