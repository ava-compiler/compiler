using System.Text;

namespace Ava.Compiler;

/// <summary>
/// Describes types in DWARF. A class, an array, or a string is a pointer to a structure with the parts of the object.
/// What an interface or a type parameter refers to shows only in the object, whose header has a number for its type.
/// The structure <see cref="ObjectTypes"/> says which type that is: the one of its member at that offset. ava_gdb.py reads
/// all this.
/// </summary>
internal sealed class DebugTypes(StringBuilder output, string unitStart)
{
    public const string ObjectTypes = "Ava.ObjectTypes";

    private enum Kind
    {
        Value,

        /// <summary>What a reference refers to.</summary>
        Object,

        /// <summary>The numbers of the cases of a union.</summary>
        Tag,

        /// <summary>Any number of values of the type, one after the other.</summary>
        Elements,
    }

    private readonly Dictionary<(Kind, AvaType), int> numbers = [];
    private readonly HashSet<AvaType> withFields = [];
    private readonly Queue<(Kind Kind, AvaType Type, int Number)> pending = new();

    /// <summary>The place of a type's entry from the start of the unit.</summary>
    public string Refer(AvaType type) => Refer(Kind.Value, type.WithoutNull());

    /// <summary>Describes all types that anything refers to, and those of all objects. Only these show their fields.</summary>
    public void Emit(ObjectTypeTable objectTypes)
    {
        // Types can refer to ever larger ones without an end, but only so many have objects.
        foreach (var type in objectTypes.Types)
        {
            withFields.Add(type);
            for (var parent = (type as ClassType)?.BaseType; parent is not null; parent = parent.BaseType)
                withFields.Add(parent);
        }
        Start(DebugEntry.Structure, ObjectTypes);
        output.AppendLine($"    .uleb128 {ObjectTypeTable.FirstIndex + objectTypes.Types.Count}");
        foreach (var (index, type) in objectTypes.Types.Index())
            Member(NameOf(type), Refer(Kind.Object, type), ObjectTypeTable.FirstIndex + index);
        End();
        while (pending.TryDequeue(out var next))
        {
            output.AppendLine($"{Label(next.Number)}:");
            switch (next.Kind)
            {
                case Kind.Value:
                    EmitValue(next.Type);
                    break;
                case Kind.Object:
                    EmitObject(next.Type);
                    break;
                case Kind.Tag:
                    var union = (UnionType)next.Type;
                    EmitEnumeration($"{union} case", union.Fields[0].Type.Size, union.Definition.Cases.Select(item => (item.Name, (Int128)item.Tag)));
                    break;
                case Kind.Elements:
                    Start(DebugEntry.Array);
                    output.AppendLine($"    .long {Refer(next.Type)}");
                    Start(DebugEntry.ArrayRange);
                    End();
                    break;
            }
        }
    }

    private static string NameOf(AvaType type) => type is SharedReferenceType ? "reference" : type.ToString()!;

    private void EmitValue(AvaType type)
    {
        switch (type)
        {
            case PrimitiveType { Primitive: { } scalar }:
                // DW_ATE_boolean, DW_ATE_UTF, DW_ATE_float, DW_ATE_unsigned, and DW_ATE_signed.
                var encoding = scalar switch
                {
                    ScalarType.Bool => 2,
                    ScalarType.Char => 0x10,
                    _ => scalar.IsFloat() ? 4 : scalar.IsUnsigned() ? 7 : 5,
                };
                Start(DebugEntry.BaseType, NameOf(type));
                output.AppendLine($"    .byte {encoding}, {scalar.Size()}");
                break;
            case EnumType enumeration:
                EmitEnumeration(NameOf(type), type.Size, enumeration.Members.Select(member => (member.Name, member.Value)));
                break;
            // Structs can also have pointers to ever larger ones.
            case PointerType { Element: var element } when AvaType.AreEndless([element]) || element.Leaves.Count == 0:
                Start(DebugEntry.PlainPointer);
                break;
            case PointerType pointer:
                Start(DebugEntry.Pointer);
                output.AppendLine($"    .long {Refer(pointer.Element)}");
                break;
            case SliceType slice:
                StartStructure(type, type.Size);
                Member("array", Refer(new ArrayType(slice.Element)), 0);
                Member("start", Refer(AvaType.Int), 8);
                Member("length", Refer(AvaType.Int), 12);
                End();
                break;
            case UnionType union:
                StartStructure(type, type.Size);
                Member("tag", Refer(Kind.Tag, type), 0);
                Members(union.Fields.Skip(1), 0);
                End();
                break;
            case AggregateType aggregate:
                StartStructure(type, type.Size);
                Members(aggregate.Fields, 0);
                End();
                break;
            case { IsReference: true } or ObjectType:
                Start(DebugEntry.Pointer);
                output.AppendLine($"    .long {Refer(Kind.Object, type)}");
                break;
            default:
                StartStructure(type, type.Size);
                End();
                break;
        }
    }

    private void EmitObject(AvaType type)
    {
        var hasFields = withFields.Contains(type);
        StartStructure(type, hasFields && type is ObjectType { ObjectSize: var size } ? size : ObjectType.FieldsOffset);
        Member("header", Refer(AvaType.ULong), 0);
        switch (hasFields ? type : null)
        {
            case ObjectType objectType:
                Members(objectType.Fields, ObjectType.FieldsOffset);
                break;
            case StringType:
                Member("length", Refer(AvaType.Int), ArrayType.LengthOffset);
                Member("bytes", Refer(Kind.Elements, AvaType.Byte), ArrayType.ElementsOffset);
                break;
            case ArrayType array:
                Member("length", Refer(AvaType.Int), ArrayType.LengthOffset);
                Member("items", Refer(Kind.Elements, array.Element), ArrayType.ElementsOffset);
                break;
        }
        End();
    }

    private void EmitEnumeration(string name, int size, IEnumerable<(string Name, Int128 Value)> members)
    {
        Start(DebugEntry.Enumeration, name);
        output.AppendLine($"    .byte {size}");
        foreach (var member in members)
        {
            Start(DebugEntry.Enumerator, member.Name);
            output.AppendLine($"    .byte {string.Join(", ", Encode(member.Value))}");
        }
        End();
    }

    private void Members(IEnumerable<Field> fields, int start)
    {
        foreach (var field in fields)
            Member(field.Name, Refer(field.Type), start + field.Offset);
    }

    private void Member(string name, string type, int offset)
    {
        Start(DebugEntry.Member, name);
        output.AppendLine($"    .long {type}");
        output.AppendLine($"    .uleb128 {offset}");
    }

    private void StartStructure(AvaType type, int size)
    {
        Start(DebugEntry.Structure, NameOf(type));
        output.AppendLine($"    .uleb128 {size}");
    }

    private void Start(DebugEntry entry, string? name = null)
    {
        output.AppendLine($"    .byte {(int)entry}");
        if (name is not null)
            output.AppendLine($"    .asciz \"{SourceSet.Escape(name)}\"");
    }

    private void End() => output.AppendLine("    .byte 0");

    private string Refer(Kind kind, AvaType type)
    {
        if (!numbers.TryGetValue((kind, type), out var number))
        {
            numbers.Add((kind, type), number = numbers.Count);
            pending.Enqueue((kind, type, number));
        }
        return $"{Label(number)} - {unitStart}";
    }

    private static string Label(int number) => $".Ldebug_type{number}";

    /// <summary>The bytes of a number in the form SLEB128, which the assembler only writes for up to 64 bits.</summary>
    private static IEnumerable<int> Encode(Int128 value)
    {
        while (value < -64 || value > 63)
        {
            yield return (int)(value & 0x7f) | 0x80;
            value >>= 7;
        }
        yield return (int)(value & 0x7f);
    }
}
