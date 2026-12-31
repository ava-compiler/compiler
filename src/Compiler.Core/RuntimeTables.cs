using System.Globalization;
using System.Text;

namespace Ava.Compiler;

/// <summary>
/// Data that generated code refers to and that depends on type arguments. Code shared by several
/// instantiations finds its own in the dictionary that it is passed.
/// </summary>
internal abstract record RuntimeEntity
{
    public abstract RuntimeEntity Rewrite(Func<AvaType, AvaType?> replace);
}

/// <summary>The number in the header of objects of the type. This and <see cref="ResourceEntity"/> are numbers, and the others are addresses.</summary>
internal sealed record TypeIndexEntity(AvaType Type) : RuntimeEntity
{
    public override RuntimeEntity Rewrite(Func<AvaType, AvaType?> replace) => new TypeIndexEntity(Type.Rewrite(replace));
}

/// <summary>The dictionary to pass when calling a method whose code is shared.</summary>
internal sealed record DictionaryEntity(MethodReference Method) : RuntimeEntity
{
    public override RuntimeEntity Rewrite(Func<AvaType, AvaType?> replace) => new DictionaryEntity(Method.Rewrite(replace));
}

/// <summary>An array, indexed by type index, of the functions that implement an interface or virtual method.</summary>
internal sealed record DispatchEntity(AvaType Owner, FunctionSymbol Method) : RuntimeEntity
{
    public override RuntimeEntity Rewrite(Func<AvaType, AvaType?> replace) =>
        new DispatchEntity(Owner.Rewrite(replace), Method);
}

/// <summary>An array, indexed by type index, of bytes that tell whether such objects have the type.</summary>
internal sealed record TypeTestEntity(AvaType Type) : RuntimeEntity
{
    public override RuntimeEntity Rewrite(Func<AvaType, AvaType?> replace) => new TypeTestEntity(Type.Rewrite(replace));

    public bool Matches(AvaType objectType)
    {
        var wanted = Type is NullableType nullable ? nullable.Element : Type;
        return objectType.SelfAndBases().Contains(wanted) || objectType.FindInterfaces().Contains(wanted);
    }
}

/// <summary>
/// 1 if a value of the type can hold something that must be disposed of, and 0 if not. Losing such a value
/// would leak it.
/// </summary>
/// <param name="Disposable">The interface that types with cleanup implement, or null if no package has one.</param>
internal sealed record ResourceEntity(AvaType Type, AvaType? Disposable) : RuntimeEntity
{
    public override RuntimeEntity Rewrite(Func<AvaType, AvaType?> replace) => new ResourceEntity(Type.Rewrite(replace), Disposable);

    public int Value => Disposable is not null && HoldsResource(Type, []) ? 1 : 0;

    private bool HoldsResource(AvaType type, HashSet<AvaType> visited)
    {
        // A struct can have a list of itself, even with ever larger type arguments.
        if (!visited.Add(type) || AvaType.AreEndless([type]))
            return false;
        if (type.FindInterfaces().Contains(Disposable))
            return true;
        IEnumerable<AvaType> parts = type switch
        {
            NullableType nullable => [nullable.Element],
            ArrayType array => [array.Element],
            SliceType slice => [slice.Element],
            AggregateType aggregate => aggregate.Declarations.Select(field => field.Type),
            _ => [],
        };
        return parts.Concat(type is IDeclaredType declared ? declared.Arguments : []).Any(part => HoldsResource(part, visited));
    }
}

/// <summary>The storage of a static field.</summary>
internal sealed record StaticEntity(AvaType Owner, int Index) : RuntimeEntity
{
    public override RuntimeEntity Rewrite(Func<AvaType, AvaType?> replace) => new StaticEntity(Owner.Rewrite(replace), Index);

    public StaticInitializerSymbol FindInitializer(ProgramSymbols symbols) => symbols.Find(Owner)!.StaticInitializers[Index];

    public AvaType FieldType
    {
        get
        {
            var owner = (IDeclaredType)Owner;
            return owner.Substitution().Apply(owner.Definition.StaticFields[Index].Type);
        }
    }
}

/// <summary>Names the entities and constant strings a program uses, and prints them as data.</summary>
internal sealed class RuntimeTables
{
    private readonly Dictionary<RuntimeEntity, string> labels = new();
    private readonly Dictionary<string, string> strings = new(StringComparer.Ordinal);
    private readonly Dictionary<MethodReference, IReadOnlyList<RuntimeEntity>> dictionaries = new();
    private readonly Dictionary<DispatchEntity, SortedDictionary<int, string>> dispatchRows = new();

    public string LabelOf(RuntimeEntity entity)
    {
        if (!labels.TryGetValue(entity, out var label))
        {
            label = $".Lava_entity{labels.Count}";
            labels.Add(entity, label);
        }
        return label;
    }

    /// <summary>The static fields that the program uses, and where they are.</summary>
    public IEnumerable<(StaticEntity Field, string Label)> Statics =>
        labels.Where(item => item.Key is StaticEntity).Select(item => ((StaticEntity)item.Key, item.Value));

    public string LabelOf(string text)
    {
        if (!strings.TryGetValue(text, out var label))
        {
            label = $".Lava_string{strings.Count}";
            strings.Add(text, label);
        }
        return label;
    }

    public void DefineDictionary(MethodReference method, IReadOnlyList<RuntimeEntity> slots) => dictionaries[method] = slots;

    /// <param name="functions">What to call for each type index.</param>
    public void DefineDispatch(DispatchEntity entity, SortedDictionary<int, string> functions) => dispatchRows.Add(entity, functions);

    /// <summary>What the dictionaries and type tests will contain. All code has to exist by now.</summary>
    /// <param name="unshared">The functions that ignore the dictionary which some of their callers still pass.</param>
    public ProgramFacts Describe(
        IReadOnlyDictionary<string, IReadOnlyDictionary<int, DispatchTarget>> dispatch, ObjectTypeTable objectTypes, IEnumerable<string> unshared)
    {
        var slots = dictionaries.ToDictionary(
            pair => LabelOf(new DictionaryEntity(pair.Key)),
            IReadOnlyList<DictionarySlot> (pair) => [.. pair.Value.Select(slot => DescribeSlot(slot, objectTypes))]);
        var tests = labels.Where(pair => pair.Key is TypeTestEntity).ToDictionary(
            pair => pair.Value,
            IReadOnlySet<int> (pair) => objectTypes.Types.Where(((TypeTestEntity)pair.Key).Matches).Select(objectTypes.IndexOf).ToHashSet());
        return new ProgramFacts(dispatch, slots, tests, unshared.ToHashSet());
    }

    private DictionarySlot DescribeSlot(RuntimeEntity slot, ObjectTypeTable objectTypes) => slot switch
    {
        TypeIndexEntity type => new DictionarySlot((ulong)objectTypes.IndexOf(type.Type), null),
        ResourceEntity resource => new DictionarySlot((ulong)resource.Value, null),
        _ => new DictionarySlot(0, LabelOf(slot)),
    };

    public void Emit(StringBuilder output, ObjectTypeTable objectTypes)
    {
        // Slots may name entities that nothing else mentions, so these come first.
        var dictionaryLines = new List<string>();
        foreach (var (method, slots) in dictionaries)
        {
            dictionaryLines.Add($"{LabelOf(new DictionaryEntity(method))}:");
            foreach (var slot in slots)
            {
                var (number, label) = DescribeSlot(slot, objectTypes);
                dictionaryLines.Add($"    .quad {label ?? number.ToString(CultureInfo.InvariantCulture)}");
            }
        }

        output.AppendLine(".section .data.rel.ro, \"aw\"");
        output.AppendLine(".balign 8");
        foreach (var line in dictionaryLines)
            output.AppendLine(line);
        EmitDispatch(output);

        output.AppendLine(".section .rodata");
        foreach (var (entity, label) in labels)
        {
            if (entity is TypeTestEntity test)
            {
                var results = objectTypes.Types.Select(type => test.Matches(type) ? "1" : "0");
                output.AppendLine($"{label}: .byte {string.Join(", ", Enumerable.Repeat("0", ObjectTypeTable.FirstIndex).Concat(results))}");
            }
        }
        foreach (var (text, label) in strings)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            output.AppendLine(".balign 8");
            output.AppendLine($"{label}:");
            output.AppendLine($"    .quad {Number(ObjectTypeTable.StringIndex)}");
            output.AppendLine($"    .long 0, {Number(bytes.Length)}");
            if (bytes.Length != 0)
                output.AppendLine($"    .byte {string.Join(", ", bytes)}");
        }

        output.AppendLine(".bss");
        var roots = new List<string>();
        foreach (var (entity, label) in labels)
        {
            if (entity is StaticEntity { FieldType: var type })
            {
                output.AppendLine($".balign {Number(type.Alignment)}");
                output.AppendLine($"{label}: .zero {Number(type.Size)}");
                roots.AddRange(type.Leaves
                    .Where(leaf => leaf.Type == ScalarType.Reference)
                    .Select(leaf => $"    .quad {label} + {Number(leaf.Offset)}"));
            }
        }

        // Where the static fields hold references, for the collector.
        output.AppendLine(".section .data.rel.ro, \"aw\"");
        output.AppendLine(".balign 8");
        output.AppendLine(".globl ava_static_roots, ava_static_root_count");
        output.AppendLine("ava_static_roots:");
        foreach (var root in roots)
            output.AppendLine(root);
        output.AppendLine($"ava_static_root_count: .long {Number(roots.Count)}");
    }

    /// <summary>
    /// Lays the rows over each other so that they fill each other's gaps. That is safe because no
    /// object without an implementation is ever looked up in a row.
    /// </summary>
    private void EmitDispatch(StringBuilder output)
    {
        var table = new SortedDictionary<int, string>();
        var offsets = new List<(string Label, int Offset)>();
        foreach (var (entity, row) in dispatchRows.OrderByDescending(pair => pair.Value.Count))
        {
            var offset = 0;
            while (row.Keys.Any(index => table.ContainsKey(offset + index)))
                offset++;
            foreach (var (index, function) in row)
                table.Add(offset + index, function);
            offsets.Add((LabelOf(entity), offset));
        }
        output.AppendLine("ava_dispatch:");
        var size = table.Count == 0 ? 0 : table.Keys.Last() + 1;
        for (var index = 0; index < size; index++)
            output.AppendLine($"    .quad {table.GetValueOrDefault(index, "0")}");
        foreach (var (label, offset) in offsets)
            output.AppendLine($".set {label}, ava_dispatch + {Number(offset * 8)}");
    }

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);
}
