namespace Ava.Compiler;

/// <summary>A value that fits in one register. Every Ava type is made of zero or more of these.</summary>
public enum ScalarType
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

    /// <summary>A Unicode scalar value, which is a code point that is not a surrogate.</summary>
    Char,
    Float,
    Double,
    Reference,
}

public static class ScalarTypeExtensions
{
    public static int Size(this ScalarType type) => type switch
    {
        ScalarType.SByte or ScalarType.Byte or ScalarType.Bool => 1,
        ScalarType.Short or ScalarType.UShort => 2,
        ScalarType.Int or ScalarType.UInt or ScalarType.Char or ScalarType.Float => 4,
        _ => 8,
    };

    public static bool Is64Bit(this ScalarType type) => type.Size() == 8;

    public static bool IsNumeric(this ScalarType type) => type is not (ScalarType.Bool or ScalarType.Reference);

    public static bool IsFloat(this ScalarType type) => type is ScalarType.Float or ScalarType.Double;

    /// <summary>Whether a value is a whole number, which every number but a floating-point one is.</summary>
    public static bool IsInteger(this ScalarType type) => type.IsNumeric() && !type.IsFloat();

    public static bool IsUnsigned(this ScalarType type) => type
        is ScalarType.Byte or ScalarType.UShort or ScalarType.UInt or ScalarType.ULong
        or ScalarType.Bool or ScalarType.Char or ScalarType.Reference;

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
        ScalarType.Char => (0, 0x10FFFF),
        _ => throw new InvalidOperationException($"Type {type} is not an integer."),
    };
}

/// <summary>One scalar inside a type, at its byte offset in memory.</summary>
/// <param name="MayBeString">Whether equality must look at the object, because strings compare by value.</param>
internal readonly record struct Leaf(ScalarType Type, int Offset, bool MayBeString = false);

/// <param name="Owner">The type that declares the field, or null for the parts of a built-in type.</param>
internal sealed record FieldDeclaration(
    string Name,
    AvaType Type,
    Access Access = Access.Public,
    bool IsReadonly = false,
    TypeDefinition? Owner = null)
{
    /// <summary>Where [Offset] puts the field, or null if it follows the one before it.</summary>
    public int? Offset { get; init; }

    public string Description => PropertyNames.DescribeField(Name);
}

/// <param name="FirstLeaf">Index of the field's first scalar within the containing layout's leaves.</param>
/// <param name="Index">Position in declaration order, which is the same for every instantiation of a generic type.</param>
internal sealed record Field(FieldDeclaration Declaration, int Index, int Offset, int FirstLeaf)
{
    /// <summary>Whether another field has some of the same bytes.</summary>
    public bool Overlaps { get; init; }

    public string Name => Declaration.Name;
    public AvaType Type => Declaration.Type;
}

/// <summary>
/// Fields in declaration order with C-style natural alignment and padding, unless attributes say
/// otherwise (D48).
/// </summary>
internal sealed class FieldLayout
{
    /// <param name="maximumAlignment">What [Pack] limits the alignment of every field to.</param>
    public FieldLayout(IEnumerable<FieldDeclaration> declarations, int maximumAlignment = int.MaxValue)
    {
        var fields = new List<Field>();
        var leaves = new List<Leaf>();
        var end = 0;
        foreach (var declaration in declarations)
        {
            var type = declaration.Type;
            var alignment = Math.Min(type.Alignment, maximumAlignment);
            var offset = declaration.Offset ?? AlignUp(end, alignment);
            fields.Add(new Field(declaration, fields.Count, offset, leaves.Count));
            leaves.AddRange(type.Leaves.Select(leaf => leaf with { Offset = offset + leaf.Offset }));
            end = Math.Max(end, offset + type.Size);
            Alignment = Math.Max(Alignment, alignment);
        }
        Size = Math.Max(1, AlignUp(end, Alignment));
        for (var index = 0; index < fields.Count; index++)
        {
            var field = fields[index];
            if (field.Declaration.Offset is not null && fields.Exists(other => other.Index != index &&
                    other.Offset < field.Offset + field.Type.Size && field.Offset < other.Offset + other.Type.Size))
                fields[index] = field with { Overlaps = true };
        }
        HasOverlap = fields.Exists(field => field.Overlaps);
        Fields = fields;
        Leaves = HasOverlap ? CreateRawLeaves() : leaves;
    }

    /// <summary>
    /// Whether fields share bytes. The leaves are then the bytes of the whole value, in units of its
    /// alignment, and fields have none of their own.
    /// </summary>
    public bool HasOverlap { get; }

    public IReadOnlyList<Field> Fields { get; }
    public IReadOnlyList<Leaf> Leaves { get; }
    public int Size { get; }
    public int Alignment { get; } = 1;

    private Leaf[] CreateRawLeaves()
    {
        var type = Alignment switch
        {
            1 => ScalarType.Byte,
            2 => ScalarType.UShort,
            4 => ScalarType.UInt,
            _ => ScalarType.ULong,
        };
        return Enumerable.Range(0, Size / Alignment).Select(index => new Leaf(type, index * Alignment)).ToArray();
    }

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
    public static readonly AvaType Char = new PrimitiveType(ScalarType.Char);
    public static readonly AvaType Float = new PrimitiveType(ScalarType.Float);
    public static readonly AvaType Double = new PrimitiveType(ScalarType.Double);

    /// <summary>The type of void functions, also written '()'. It has one value and takes no storage.</summary>
    public static readonly AvaType Unit = new ValuelessType("void", isUnit: true);

    public static readonly AvaType Never = new ValuelessType("never", isUnit: false);
    public static readonly AvaType String = new StringType();

    /// <summary>The type of the 'null' literal, which converts to every nullable type.</summary>
    public static readonly AvaType Null = new NullType();

    /// <summary>The scalar for numbers, bool, and char; null for every other type.</summary>
    public virtual ScalarType? Primitive => null;

    public abstract int Size { get; }
    public abstract int Alignment { get; }
    public abstract IReadOnlyList<Leaf> Leaves { get; }

    /// <summary>Whether all-zero bits are a valid value, which length-only array creation needs (D74).</summary>
    public abstract bool HasZeroValue { get; }

    /// <summary>Whether == and hashing are defined (D54, D80).</summary>
    public abstract bool IsEquatable { get; }

    /// <summary>
    /// Whether values may be copied to another thread without sharing mutable state (D68). Every type
    /// for which this holds without being checked field by field is verified by its declaration.
    /// </summary>
    public virtual bool IsSendable => false;

    /// <summary>Whether a value is one managed reference, so that generic code can be shared (D73).</summary>
    public virtual bool IsReference => false;

    /// <summary>Replaces each type within this one for which <paramref name="replace"/> returns another.</summary>
    public AvaType Rewrite(Func<AvaType, AvaType?> replace) => replace(this) ?? RewriteParts(replace);

    protected virtual AvaType RewriteParts(Func<AvaType, AvaType?> replace) => this;

    protected static AvaType[] RewriteAll(IEnumerable<AvaType> types, Func<AvaType, AvaType?> replace) =>
        types.Select(type => type.Rewrite(replace)).ToArray();

    // More than any tuple with as many fields as are allowed.
    private const int MaximumParts = 2 * AggregateType.MaximumFields;
    private const int MaximumDepth = 100;

    /// <summary>
    /// Whether these are far larger than what programs write by hand, which means that a generic type or function uses
    /// itself with ever larger type arguments. These are always deeper as well, and that shows sooner than their size.
    /// </summary>
    public static bool AreEndless(IReadOnlyList<AvaType> types) =>
        types.Sum(type => type.CountParts()) > MaximumParts || types.Any(type => type.FindDepth() > MaximumDepth);

    private int FindDepth()
    {
        var deepest = 0;
        Rewrite(part =>
        {
            if (ReferenceEquals(part, this))
                return null;
            deepest = Math.Max(deepest, part.FindDepth());
            return part;
        });
        return deepest + 1;
    }

    private int CountParts()
    {
        var count = 0;
        Rewrite(_ =>
        {
            count++;
            return null;
        });
        return count;
    }

    public bool Contains(Func<AvaType, bool> predicate)
    {
        var found = false;
        Rewrite(type =>
        {
            found |= predicate(type);
            return found ? type : null;
        });
        return found;
    }

    public bool IsNumeric => Primitive?.IsNumeric() == true;
    public bool IsInteger => Primitive?.IsInteger() == true;
    public bool IsFloat => Primitive?.IsFloat() == true;

    /// <summary>Whether values hold no managed references, so that they can be stored outside the managed heap.</summary>
    public bool IsUnmanaged => Leaves.All(leaf => leaf.Type != ScalarType.Reference);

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
    public override bool IsSendable => true;
    public override bool Equals(AvaType? other) => other?.Primitive == scalar;
    public override int GetHashCode() => scalar.GetHashCode();
    public override string ToString() => scalar.ToString().ToLowerInvariant();
}

/// <summary>Unit and Never, which carry no runtime value.</summary>
internal sealed class ValuelessType(string name, bool isUnit) : AvaType
{
    public override int Size => 1;
    public override int Alignment => 1;
    public override IReadOnlyList<Leaf> Leaves => [];
    public override bool HasZeroValue => isUnit;
    public override bool IsEquatable => isUnit;
    public override bool IsSendable => isUnit;
    public override bool Equals(AvaType? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => name.GetHashCode(StringComparison.Ordinal);
    public override string ToString() => name;
}

/// <summary>
/// An address that the collector knows nothing about, so what it points to must not contain managed
/// references. The element type is Unit for 'void*'.
/// </summary>
internal sealed class PointerType(AvaType element) : AvaType
{
    public AvaType Element => element;
    public override int Size => 8;
    public override int Alignment => 8;
    public override IReadOnlyList<Leaf> Leaves { get; } = [new Leaf(ScalarType.ULong, 0)];
    public override bool HasZeroValue => true;
    public override bool IsEquatable => true;
    protected override AvaType RewriteParts(Func<AvaType, AvaType?> replace) => new PointerType(element.Rewrite(replace));
    public override bool Equals(AvaType? other) => other is PointerType pointer && pointer.Element == element;
    public override int GetHashCode() => HashCode.Combine(12, element);
    public override string ToString() => $"{element}*";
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
    public override bool IsReference => true;
    protected override AvaType RewriteParts(Func<AvaType, AvaType?> replace) => new ArrayType(element.Rewrite(replace));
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
    protected override AvaType RewriteParts(Func<AvaType, AvaType?> replace) => new SliceType(element.Rewrite(replace));
    public override bool Equals(AvaType? other) => other is SliceType slice && slice.Element == element;
    public override int GetHashCode() => HashCode.Combine(2, element);
    public override string ToString() => $"Slice<{element}>";
}

/// <summary>A type whose fields are found by name: a struct, a tuple, or a class.</summary>
internal interface IFieldContainer
{
    IReadOnlyList<Field> Fields { get; }
}

/// <summary>
/// A tuple, struct, or union has too many fields. Whoever knows what the compiler is working on makes this a
/// <see cref="CompilationException"/> with its position.
/// </summary>
internal sealed class ValueTooLargeException : Exception
{
    public CompilationException At(int position) => new(
        $"A tuple, struct, or union here has more than {AggregateType.MaximumFields} fields, counting those inside of others. Use an array or a class.", position);
}

/// <summary>A value type made of fields.</summary>
internal abstract class AggregateType : AvaType, IFieldContainer
{
    /// <summary>How many fields a value can have, with those inside of others (D264).</summary>
    public const int MaximumFields = 1000;

    private FieldLayout? layout;

    /// <summary>Known before layout, so that types can refer to each other through references.</summary>
    public abstract IReadOnlyList<FieldDeclaration> Declarations { get; }

    protected virtual int MaximumAlignment => int.MaxValue;

    private FieldLayout Layout => layout ??= CreateLayout();

    /// <summary>The fields with those inside of them, where each value without fields counts as one.</summary>
    private int fieldCount;

    private FieldLayout CreateLayout()
    {
        // Every type inside has at most the maximum, so this ends soon even if each is twice in the next one.
        var count = 0;
        foreach (var field in Declarations)
        {
            _ = (field.Type as AggregateType)?.Layout;
            count += Math.Max(1, (field.Type as AggregateType)?.fieldCount ?? 1);
            if (count > MaximumFields)
                throw new ValueTooLargeException();
        }
        fieldCount = count;
        return new FieldLayout(Declarations, MaximumAlignment);
    }

    /// <summary>Whether fields share bytes, as in a C union.</summary>
    public bool HasOverlap => Layout.HasOverlap;

    public IReadOnlyList<Field> Fields => Layout.Fields;
    public override int Size => Layout.Size;
    public override int Alignment => Layout.Alignment;
    public override IReadOnlyList<Leaf> Leaves => Layout.Leaves;
    public override bool HasZeroValue => Declarations.All(field => field.Type.HasZeroValue);
    public override bool IsEquatable => Declarations.All(field => field.Type.IsEquatable) && !HasOverlap;
    public override bool IsSendable => Declarations.All(field => field.Type.IsSendable);
}

/// <summary>A class, struct, interface, enum, or union declaration, which may have type parameters.</summary>
/// <param name="packageNumber">Distinguishes installed packages, which may have types with the same full name. 0 for others.</param>
internal sealed class TypeDefinition(TypeDeclarationSyntax syntax, IReadOnlyList<TypeParameterType> parameters, int packageNumber = 0)
{
    // Shared so that the layout of a type without parameters is computed only once.
    private AvaType? onlyInstance;

    public TypeDeclarationSyntax Syntax => syntax;
    public string Name => syntax.Name;
    public int PackageNumber => packageNumber;

    /// <summary>The name with its namespace.</summary>
    public string FullName { get; } = syntax.Namespace.Length == 0 ? syntax.Name : $"{syntax.Namespace}.{syntax.Name}";

    /// <summary>The name to show in messages, which is the full one if several types have the same name.</summary>
    public string Description { get; set; } = syntax.Name;

    public IReadOnlyList<TypeParameterType> Parameters => parameters;

    // The resolver fills these in, in declaration order, before anything uses them.
    public List<FieldDeclaration> Fields { get; } = new();
    public List<FieldDeclaration> StaticFields { get; } = new();
    public List<InterfaceType> Interfaces { get; } = new();

    /// <summary>The cases of a union. Empty for other types.</summary>
    public List<UnionCase> Cases { get; } = new();
    public ClassType? BaseClass { get; set; }

    /// <summary>
    /// Whether every object of this class or interface is sendable: because it is deeply immutable, which
    /// <see cref="Sendability.CheckDeclaration"/> verifies, or because its author vouches for it.
    /// </summary>
    public bool HasSendableObjects => syntax.IsReadonly || syntax.PromisesSendable;

    /// <summary>Whether any class in the program derives from this one.</summary>
    public bool HasDerived { get; set; }

    public AvaType Instantiate(IReadOnlyList<AvaType> arguments) =>
        arguments.Count == 0 ? onlyInstance ??= Create(arguments) : Create(arguments);

    private AvaType Create(IReadOnlyList<AvaType> arguments) => syntax.Kind switch
    {
        DeclarationKind.Class => new ClassType(this, arguments),
        DeclarationKind.Struct => new StructType(this, arguments),
        DeclarationKind.Enum => new EnumType(this),
        DeclarationKind.Union => new UnionType(this, arguments),
        _ => new InterfaceType(this, arguments),
    };
}

/// <summary>Gives type parameters their arguments.</summary>
internal sealed class Substitution(IReadOnlyList<TypeParameterType> parameters, IReadOnlyList<AvaType> arguments)
{
    public AvaType Apply(AvaType type) => parameters.Count == 0 ? type : type.Rewrite(Find);

    public AvaType[] Apply(IEnumerable<AvaType> types) => types.Select(Apply).ToArray();

    private AvaType? Find(AvaType type)
    {
        for (var index = 0; index < parameters.Count; index++)
        {
            if (ReferenceEquals(parameters[index], type))
                return arguments[index];
        }
        return null;
    }
}

/// <summary>A type the program declares by name, with arguments for its type parameters.</summary>
internal interface IDeclaredType
{
    TypeDefinition Definition { get; }
    IReadOnlyList<AvaType> Arguments { get; }
}

internal static class DeclaredTypeExtensions
{
    public static Substitution Substitution(this IDeclaredType type) => new(type.Definition.Parameters, type.Arguments);

    public static IEnumerable<FieldDeclaration> SubstituteFields(this IDeclaredType type)
    {
        var substitution = type.Substitution();
        return type.Definition.Fields.Select(field => field with { Type = substitution.Apply(field.Type) });
    }

    public static bool IsSame(this IDeclaredType type, AvaType? other) =>
        other is IDeclaredType declared && declared.Definition == type.Definition &&
        declared.Arguments.SequenceEqual(type.Arguments);

    public static int Hash(this IDeclaredType type) =>
        type.Arguments.Aggregate(type.Definition.FullName.GetHashCode(StringComparison.Ordinal), HashCode.Combine);

    public static string Describe(this IDeclaredType type) => type.Arguments.Count == 0 || TaskRules.IsPlainTask(type)
        ? type.Definition.Description
        : $"{type.Definition.Description}<{string.Join(", ", type.Arguments)}>";

    public static AvaType WithoutNull(this AvaType type) => type is NullableType nullable ? nullable.Element : type;

    /// <summary>The type, then the class it derives from, and so on.</summary>
    public static IEnumerable<AvaType> SelfAndBases(this AvaType type)
    {
        for (var current = type; current is not null; current = (current as ClassType)?.BaseType)
            yield return current;
    }

    /// <summary>Every interface a value of the type implements, including inherited ones.</summary>
    public static IEnumerable<InterfaceType> FindInterfaces(this AvaType type)
    {
        IEnumerable<InterfaceType> direct = type switch
        {
            IDeclaredType declared => declared.Substitution().Apply(declared.Definition.Interfaces).Cast<InterfaceType>(),
            TypeParameterType parameter => parameter.Constraints,
            BoxType box => box.ValueType.FindInterfaces(),
            _ => [],
        };
        var all = direct.SelectMany(FindInterfaces);
        if (type is ClassType { BaseType: { } baseType })
            all = all.Concat(baseType.FindInterfaces());
        return (type is InterfaceType self ? all.Prepend(self) : all).Distinct().Cast<InterfaceType>();
    }
}

/// <summary>
/// A generic type or function's parameter, as its own body sees it. Values are opaque: one leaf
/// stands for whatever the argument has, and instantiation replaces the type before code generation.
/// </summary>
internal sealed class TypeParameterType(string name) : AvaType
{
    // Set by the resolver, because constraints may refer to the parameters themselves.
    public IReadOnlyList<InterfaceType> Constraints { get; set; } = [];
    public bool RequiresEquatable { get; set; }
    public bool RequiresSendable { get; set; }

    public override int Size => 8;
    public override int Alignment => 8;
    public override IReadOnlyList<Leaf> Leaves { get; } = [new Leaf(ScalarType.Reference, 0)];
    public override bool HasZeroValue => false;
    public override bool IsEquatable => RequiresEquatable;
    public override bool IsSendable => RequiresSendable;
    public override bool Equals(AvaType? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => name.GetHashCode(StringComparison.Ordinal);
    public override string ToString() => name;
}

/// <summary>
/// Stands for some reference type while compiling code that all reference types share. The index
/// tells apart the reference types among the arguments of one instantiation.
/// </summary>
internal sealed class SharedReferenceType(int index) : AvaType
{
    public int Index => index;
    public override int Size => 8;
    public override int Alignment => 8;
    public override IReadOnlyList<Leaf> Leaves { get; } = [new Leaf(ScalarType.Reference, 0, MayBeString: true)];
    public override bool HasZeroValue => false;
    public override bool IsEquatable => true;
    public override bool IsReference => true;
    public override bool Equals(AvaType? other) => other is SharedReferenceType shared && shared.Index == index;
    public override int GetHashCode() => HashCode.Combine(6, index);
    public override string ToString() => $"reference{index}";
}

internal sealed class StructType(TypeDefinition definition, IReadOnlyList<AvaType> arguments) : AggregateType, IDeclaredType
{
    private IReadOnlyList<FieldDeclaration>? declarations;

    public TypeDefinition Definition => definition;
    public IReadOnlyList<AvaType> Arguments => arguments;
    public override IReadOnlyList<FieldDeclaration> Declarations => declarations ??= this.SubstituteFields().ToArray();
    protected override int MaximumAlignment => definition.Syntax.Pack ?? base.MaximumAlignment;

    protected override AvaType RewriteParts(Func<AvaType, AvaType?> replace) =>
        arguments.Count == 0 ? this : new StructType(definition, RewriteAll(arguments, replace));

    public override bool Equals(AvaType? other) => this.IsSame(other);
    public override int GetHashCode() => this.Hash();
    public override string ToString() => this.Describe();
}

/// <summary>
/// One of a set of named numbers. It is not a primitive, so nothing treats it as a number by accident.
/// Every value has a name, which is what makes a switch that names every member complete.
/// </summary>
internal sealed class EnumType(TypeDefinition definition) : AvaType, IDeclaredType
{
    public TypeDefinition Definition => definition;
    public IReadOnlyList<AvaType> Arguments => [];
    public IReadOnlyList<EnumMember> Members => definition.Syntax.Enum!.Members;
    public ScalarType Underlying => definition.Syntax.Enum!.Underlying;
    public override int Size => Underlying.Size();
    public override int Alignment => Size;
    public override IReadOnlyList<Leaf> Leaves { get; } = [new Leaf(definition.Syntax.Enum!.Underlying, 0)];
    public override bool HasZeroValue => Members.Any(member => member.Value == 0);
    public override bool IsEquatable => true;
    public override bool IsSendable => true;
    public override bool Equals(AvaType? other) => this.IsSame(other);
    public override int GetHashCode() => this.Hash();
    public override string ToString() => this.Describe();
}

/// <summary>A reference to an object of any class, or to a boxed struct, that implements the interface.</summary>
internal sealed class InterfaceType(TypeDefinition definition, IReadOnlyList<AvaType> arguments) : AvaType, IDeclaredType
{
    public TypeDefinition Definition => definition;
    public IReadOnlyList<AvaType> Arguments => arguments;
    public override int Size => 8;
    public override int Alignment => 8;
    public override IReadOnlyList<Leaf> Leaves { get; } = [new Leaf(ScalarType.Reference, 0)];
    public override bool HasZeroValue => false;
    public override bool IsEquatable => true;
    public override bool IsReference => true;
    public override bool IsSendable => definition.HasSendableObjects;

    protected override AvaType RewriteParts(Func<AvaType, AvaType?> replace) =>
        arguments.Count == 0 ? this : new InterfaceType(definition, RewriteAll(arguments, replace));

    public override bool Equals(AvaType? other) => this.IsSame(other);
    public override int GetHashCode() => this.Hash();
    public override string ToString() => this.Describe();
}

/// <summary>Immutable UTF-8 text, compared by value. The object is laid out like a byte array.</summary>
internal sealed class StringType : AvaType
{
    public override int Size => 8;
    public override int Alignment => 8;
    public override IReadOnlyList<Leaf> Leaves { get; } = [new Leaf(ScalarType.Reference, 0, MayBeString: true)];
    public override bool HasZeroValue => false;
    public override bool IsEquatable => true;
    public override bool IsSendable => true;
    public override bool IsReference => true;
    public override bool Equals(AvaType? other) => other is StringType;
    public override int GetHashCode() => 7;
    public override string ToString() => "string";
}

/// <summary>One case of a union, as its declaration sees it.</summary>
/// <param name="tag">The number that marks values of this case. If there are cases without values, 0 is the first of them.</param>
internal sealed class UnionCase(TypeDefinition definition, UnionCaseSyntax syntax, int tag, IReadOnlyList<AvaType> parameterTypes)
{
    public TypeDefinition Definition => definition;
    public string Name => syntax.Name;
    public int Tag => tag;
    public IReadOnlyList<AvaType> ParameterTypes => parameterTypes;

    /// <summary>What a value of this case holds: nothing, its only value, or a tuple of them.</summary>
    public AvaType? Payload { get; } = Combine(parameterTypes);

    public static AvaType? Combine(IReadOnlyList<AvaType> types) => types.Count switch
    {
        0 => null,
        1 => types[0],
        _ => new TupleType(types),
    };

    public string Describe(IReadOnlyList<object> values) => values.Count == 0 ? Name : $"{Name}({string.Join(", ", values)})";
}

/// <summary>
/// A value that is one of the declared cases: a tag, then room for what each case holds. What is not in
/// use is zero, so comparing every field compares the values.
/// </summary>
internal sealed class UnionType(TypeDefinition definition, IReadOnlyList<AvaType> arguments) : AggregateType, IDeclaredType
{
    private IReadOnlyList<FieldDeclaration>? declarations;

    public TypeDefinition Definition => definition;
    public IReadOnlyList<AvaType> Arguments => arguments;
    public bool IsOption => definition.Syntax.Language == LanguageTypes.Option;
    public bool IsResult => definition.Syntax.Language == LanguageTypes.Result;

    public override IReadOnlyList<FieldDeclaration> Declarations => declarations ??=
    [
        new FieldDeclaration("tag", definition.Cases.Count switch { <= 2 => Bool, <= 256 => Byte, _ => UShort }),
        .. definition.Cases.Where(item => item.Payload is not null).Select(item => new FieldDeclaration(item.Name, this.Substitution().Apply(item.Payload!))),
    ];

    /// <summary>The zero value is the first case without values. Which other case it should be would not be obvious.</summary>
    public override bool HasZeroValue => definition.Cases.Any(item => item.Payload is null);

    public UnionCase FindCase(string name) => definition.Cases.First(item => item.Name == name);

    /// <summary>The field that holds the case's payload, or null if it has none.</summary>
    public Field? PayloadOf(UnionCase item) => item.Payload is null ? null : Fields.Skip(1).First(field => field.Name == item.Name);

    protected override AvaType RewriteParts(Func<AvaType, AvaType?> replace) =>
        arguments.Count == 0 ? this : new UnionType(definition, RewriteAll(arguments, replace));

    public override bool Equals(AvaType? other) => this.IsSame(other);
    public override int GetHashCode() => this.Hash();
    public override string ToString() => this.Describe();
}

/// <summary>
/// The type of None, Ok(x), or the like on its own, which does not say everything about the union that it
/// belongs to. It converts to any that fits.
/// </summary>
internal sealed class UnresolvedUnionType(UnionCase item, IReadOnlyList<AvaType> valueTypes) : AvaType
{
    public IReadOnlyList<AvaType> ValueTypes => valueTypes;
    public override int Size => 1;
    public override int Alignment => 1;
    public override IReadOnlyList<Leaf> Leaves => [];
    public override bool HasZeroValue => false;
    public override bool IsEquatable => false;
    public override bool Equals(AvaType? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => item.Name.GetHashCode(StringComparison.Ordinal);
    public override string ToString() => item.Describe(valueTypes);
}

/// <summary>
/// The type of a 'switch' whose values have no type in common on their own. It converts to any type that
/// all of them convert to.
/// </summary>
internal sealed class UnresolvedSwitchType(IReadOnlyList<AvaType> valueTypes) : AvaType
{
    public override int Size => 1;
    public override int Alignment => 1;
    public override IReadOnlyList<Leaf> Leaves => [];
    public override bool HasZeroValue => false;
    public override bool IsEquatable => false;
    public override bool Equals(AvaType? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => valueTypes.Count;
    public override string ToString() => string.Join(" or ", valueTypes.Distinct());
}

internal sealed class TupleType(IReadOnlyList<AvaType> elements) : AggregateType
{
    public IReadOnlyList<AvaType> Elements => elements;

    public override IReadOnlyList<FieldDeclaration> Declarations { get; } = [.. elements.Select((element, index) => new FieldDeclaration($"Item{index + 1}", element))];

    protected override AvaType RewriteParts(Func<AvaType, AvaType?> replace) => new TupleType(RewriteAll(elements, replace));

    public override bool Equals(AvaType? other) => other is TupleType tuple && tuple.Elements.SequenceEqual(elements);

    public override int GetHashCode() => elements.Aggregate(3, HashCode.Combine);

    public override string ToString() => $"({string.Join(", ", elements)})";
}

/// <summary>A type whose objects have fields after their header.</summary>
internal abstract class ObjectType : AvaType, IFieldContainer
{
    // Must match struct ava_object in runtime.c.
    public const int FieldsOffset = 16;

    private FieldLayout? layout;

    protected abstract IEnumerable<FieldDeclaration> FieldDeclarations { get; }

    /// <summary>The layout of the object, with offsets relative to <see cref="FieldsOffset"/>.</summary>
    public FieldLayout ObjectLayout => layout ??= new FieldLayout(FieldDeclarations);

    public IReadOnlyList<Field> Fields => ObjectLayout.Fields;

    /// <summary>The size of an object with its header, rounded up to keep objects aligned.</summary>
    public int ObjectSize => (FieldsOffset + ObjectLayout.Size + 7) & ~7;

    public override int Size => 8;
    public override int Alignment => 8;
    public override IReadOnlyList<Leaf> Leaves { get; } = [new Leaf(ScalarType.Reference, 0)];
    public override bool HasZeroValue => false;
    public override bool IsEquatable => true;
    public override bool IsReference => true;
}

internal sealed class ClassType(TypeDefinition definition, IReadOnlyList<AvaType> arguments)
    : ObjectType, IDeclaredType
{
    private ClassType? baseType;

    public TypeDefinition Definition => definition;
    public IReadOnlyList<AvaType> Arguments => arguments;
    public override bool IsSendable => definition.HasSendableObjects;

    /// <summary>The class this one derives from, or null.</summary>
    public ClassType? BaseType => definition.BaseClass is null
        ? null
        : baseType ??= (ClassType)this.Substitution().Apply(definition.BaseClass);

    // Inherited fields come first, so an object can be used as if it were of its base class.
    protected override IEnumerable<FieldDeclaration> FieldDeclarations =>
        BaseType is null ? this.SubstituteFields() : BaseType.FieldDeclarations.Concat(this.SubstituteFields());

    protected override AvaType RewriteParts(Func<AvaType, AvaType?> replace) =>
        arguments.Count == 0 ? this : new ClassType(definition, RewriteAll(arguments, replace));

    public override bool Equals(AvaType? other) => this.IsSame(other);
    public override int GetHashCode() => this.Hash();
    public override string ToString() => this.Describe();
}

/// <summary>An object that holds a struct, made when the struct is converted to an interface (D73).</summary>
internal sealed class BoxType(AvaType valueType) : ObjectType
{
    public AvaType ValueType => valueType;
    public Field ValueField => ObjectLayout.Fields[0];
    protected override IEnumerable<FieldDeclaration> FieldDeclarations => [new FieldDeclaration("value", valueType)];
    protected override AvaType RewriteParts(Func<AvaType, AvaType?> replace) => new BoxType(valueType.Rewrite(replace));
    public override bool Equals(AvaType? other) => other is BoxType box && box.ValueType == valueType;
    public override int GetHashCode() => HashCode.Combine(8, valueType);
    public override string ToString() => $"box of {valueType}";
}

/// <summary>A reference to a function together with the variables that it captured (D32).</summary>
/// <param name="isSendable">Whether everything it captured is known to be sendable and never to change.</param>
internal sealed class FunctionType(IReadOnlyList<AvaType> parameters, AvaType returnType, bool isSendable = false) : AvaType
{
    /// <summary>The type without 'Sendable', by which functions are called.</summary>
    public FunctionType Plain => isSendable ? new FunctionType(parameters, returnType) : this;

    public IReadOnlyList<AvaType> Parameters => parameters;
    public AvaType ReturnType => returnType;
    public override int Size => 8;
    public override int Alignment => 8;
    public override IReadOnlyList<Leaf> Leaves { get; } = [new Leaf(ScalarType.Reference, 0)];
    public override bool HasZeroValue => false;
    public override bool IsEquatable => false;
    public override bool IsSendable => isSendable;
    public override bool IsReference => true;

    protected override AvaType RewriteParts(Func<AvaType, AvaType?> replace) =>
        new FunctionType(RewriteAll(parameters, replace), returnType.Rewrite(replace), isSendable);

    public override bool Equals(AvaType? other) =>
        other is FunctionType function && function.IsSendable == isSendable && function.ReturnType == returnType &&
        function.Parameters.SequenceEqual(parameters);

    public override int GetHashCode() => parameters.Aggregate(HashCode.Combine(9, returnType), HashCode.Combine);
    public override string ToString() => isSendable ? $"{BuiltIn.SendableType}<{Plain}>" : $"({string.Join(", ", parameters)}) -> {returnType}";
}

/// <summary>The type of a lambda before its context decides which function type it has.</summary>
internal sealed class UnresolvedLambdaType : AvaType
{
    public override int Size => 1;
    public override int Alignment => 1;
    public override IReadOnlyList<Leaf> Leaves => [];
    public override bool HasZeroValue => false;
    public override bool IsEquatable => false;
    public override bool Equals(AvaType? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => 10;
    public override string ToString() => "lambda";
}

/// <summary>The object that a lambda evaluates to. Its fields are the captured variables.</summary>
internal sealed class ClosureType(LambdaSymbol lambda, IReadOnlyList<AvaType> arguments) : ObjectType
{
    private Substitution Substitution => new(lambda.AllParameters, arguments);

    /// <summary>The code of the lambda, for its enclosing function's type arguments.</summary>
    public MethodReference Method => new(lambda, arguments);

    public FunctionType FunctionType => (FunctionType)Substitution.Apply(new FunctionType(lambda.ParameterTypes, lambda.ReturnType));

    protected override IEnumerable<FieldDeclaration> FieldDeclarations => lambda.Function!.Captures.Select(variable =>
        new FieldDeclaration(variable.Name, Substitution.Apply(variable.IsHoisted ? new CellType(variable.Type) : variable.Type)))
        .Concat(lambda.IsAsyncBody
            ? [new FieldDeclaration("state", AvaType.Int), new FieldDeclaration("frame", new NullableType(new FrameType(string.Empty)))]
            : []);

    /// <summary>For an async function: where it goes on, counting from 1, or 0 to start.</summary>
    public Field StateField => Fields[^2];

    /// <summary>For an async function: the values that it needs once it goes on.</summary>
    public Field FrameField => Fields[^1];

    protected override AvaType RewriteParts(Func<AvaType, AvaType?> replace) =>
        arguments.Count == 0 ? this : new ClosureType(lambda, RewriteAll(arguments, replace));

    public override bool Equals(AvaType? other) => other is ClosureType closure && closure.Method.Equals(Method);
    public override int GetHashCode() => Method.GetHashCode();
    public override string ToString() => $"lambda {lambda.AssemblySymbol}";
}

/// <summary>An object that holds the values that a paused function needs later: references first, then numbers of up to 8 bytes.</summary>
internal sealed class FrameType(string function) : ObjectType
{
    // Both are set once the code of the function is known, before anything needs the layout.
    public int ReferenceCount { get; set; }
    public int NumberCount { get; set; }

    protected override IEnumerable<FieldDeclaration> FieldDeclarations =>
        Enumerable.Range(0, ReferenceCount + NumberCount).Select(index =>
            new FieldDeclaration($"value{index}", index < ReferenceCount ? new NullableType(AvaType.String) : AvaType.ULong));

    protected override AvaType RewriteParts(Func<AvaType, AvaType?> replace) => this;
    public override bool Equals(AvaType? other) => other is FrameType frame && frame.Function == function;
    public string Function => function;
    public override int GetHashCode() => function.GetHashCode(StringComparison.Ordinal);
    public override string ToString() => $"paused {function}";
}

/// <summary>An object that holds one variable, which functions share with the lambdas that captured it (D39).</summary>
internal sealed class CellType(AvaType valueType) : ObjectType
{
    public Field ValueField => ObjectLayout.Fields[0];
    protected override IEnumerable<FieldDeclaration> FieldDeclarations => [new FieldDeclaration("value", valueType)];
    protected override AvaType RewriteParts(Func<AvaType, AvaType?> replace) => new CellType(valueType.Rewrite(replace));
    public override bool Equals(AvaType? other) => other is CellType cell && cell.ValueType == valueType;
    public AvaType ValueType => valueType;
    public override int GetHashCode() => HashCode.Combine(11, valueType);
    public override string ToString() => $"variable of type {valueType}";
}

/// <summary>A reference that may be null (D10).</summary>
internal sealed class NullableType(AvaType element) : AvaType
{
    public AvaType Element => element;
    public override int Size => 8;
    public override int Alignment => 8;
    public override IReadOnlyList<Leaf> Leaves => element.Leaves;
    public override bool HasZeroValue => true;
    public override bool IsEquatable => element.IsEquatable;
    public override bool IsSendable => element.IsSendable;
    public override bool IsReference => true;
    protected override AvaType RewriteParts(Func<AvaType, AvaType?> replace) => new NullableType(element.Rewrite(replace));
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
