using System.Text;

namespace Ava.Compiler;

/// <summary>The kinds of entries. The numbers are those that refer to <see cref="DebugInfo.EmitAbbreviations"/>.</summary>
internal enum DebugEntry
{
    Unit = 1,
    Function,

    /// <summary>What the copies of a function have in common, if some of them are in place of calls.</summary>
    InlinedFunction,

    /// <summary>The copy of an inlined function that can be called.</summary>
    OutOfLineCopy,
    InlinedCall,

    // Only debug builds have these.
    Scope,
    Parameter,
    Variable,
    BaseType,
    Structure,
    Member,
    Enumeration,
    Enumerator,
    Pointer,
    PlainPointer,
    Array,
    ArrayRange,
}

/// <summary>
/// Describes in DWARF 5 where code comes from. The assembler makes the table of lines from the .loc directives. The rest,
/// which it only makes itself if there is none, says which functions there are and which calls were replaced by their code.
/// For a debug build, it also describes the variables and types.
/// </summary>
/// <param name="names">What to call the function of each symbol. Others are called by the symbol itself.</param>
internal sealed class DebugInfo(StringBuilder output, SourceSet sources, InlinedLocations locations, IReadOnlyDictionary<string, string> names)
{
    private const string CodeStart = ".Ltext";
    private const string CodeEnd = ".Ltext_end";
    private const string LineTable = ".Ldebug_line";
    private const string AbbreviationTable = ".Ldebug_abbrev";
    private const string UnitStart = ".Ldebug_unit";

    private readonly List<(string Symbol, StringBuilder Calls)> functions = [];
    private readonly Dictionary<string, int> inlinedFunctions = [];
    private readonly List<(int Location, string Function, int Number)> openCalls = [];
    private (int File, int Line, int Column)? lastPosition;
    private int location;

    /// <summary>The location that the open calls belong to.</summary>
    private int coveredLocation;
    private int callCount;

    // The scopes of the function with the places of their code, in the order in which the first code of each comes. Those
    // that the last instruction was in are open, the outermost first.
    private readonly Dictionary<DebugScope, List<int>> scopes = [];
    private readonly List<DebugScope> openScopes = [];
    private readonly StringBuilder ranges = new();
    private readonly DebugTypes types = new(output, UnitStart);
    private int rangeCount;
    private int rangeListCount;
    private int locationCount;
    private int variablesDepth;
    private bool isInPrologue;

    public void StartCode()
    {
        output.AppendLine(".text");
        foreach (var (index, file) in sources.AllFiles.Index())
        {
            // Number 0 is the main file of the program. Having it selects version 5 of the table. Without its folder,
            // the assembler would add the one that it runs in.
            if (index == 0)
                output.AppendLine($".file 0 \".\" \"{SourceSet.Escape(file.RecordedName)}\"");
            output.AppendLine($".file {index + 1} \"{SourceSet.Escape(file.RecordedName)}\"");
        }
        output.AppendLine($"{CodeStart}:");
    }

    /// <param name="depth">The distance from rbp down to the variables of a debug build.</param>
    public void StartFunction(string symbol, int depth)
    {
        variablesDepth = depth;
        isInPrologue = true;
        functions.Add((symbol, new StringBuilder()));
        lastPosition = null;
        location = coveredLocation = 0;
    }

    /// <summary>Says where the code that follows comes from.</summary>
    public void SetLocation(int newLocation)
    {
        // Most instructions come from the same place as the one before.
        if (newLocation == location && lastPosition is not null)
            return;
        location = newLocation;
        var position = sources.Locate(locations.OffsetOf(location));
        if (position == lastPosition)
            return;
        // Debuggers stop at a function where its own code starts, so that the arguments are in their places.
        var isStart = isInPrologue && lastPosition is not null && locations.IsDebug;
        isInPrologue &= !isStart;
        output.AppendLine($"    .loc {position.File + 1} {position.Line} {position.Column}{(isStart ? " prologue_end" : "")}");
        lastPosition = position;
    }

    /// <summary>
    /// Ends and starts entries for inlined calls, if the next instruction is not in the same ones as the last. A call whose
    /// code is in several places gets several entries, which is simpler than one with a list of places. Waiting for an
    /// instruction avoids entries without code.
    /// </summary>
    public void BeforeInstruction()
    {
        if (location == coveredLocation)
            return;
        coveredLocation = location;
        CoverScopes(locations.ScopeOf(location));
        var calls = new List<(int Location, string Function)>();
        for (var call = locations.CallOf(location); call is not null; call = locations.CallOf(call.Value.Location))
            calls.Insert(0, call.Value);
        var shared = 0;
        while (shared < calls.Count && shared < openCalls.Count && calls[shared] == (openCalls[shared].Location, openCalls[shared].Function))
            shared++;
        CloseCalls(shared);
        foreach (var (call, function) in calls.Skip(shared))
            OpenCall(call, function);
    }

    public void EndFunction()
    {
        CloseCalls(0);
        CoverScopes(null);
        output.AppendLine($"{FunctionEnd(functions[^1].Symbol)}:");
        DescribeScopes();
    }

    /// <summary>Says that the next instruction is in a scope and those around it, and in no others.</summary>
    private void CoverScopes(DebugScope? innermost)
    {
        var next = new List<DebugScope>();
        for (var scope = innermost; scope is not null; scope = scope.Outer)
            next.Insert(0, scope);
        var shared = 0;
        while (shared < next.Count && shared < openScopes.Count && next[shared] == openScopes[shared])
            shared++;
        if (openScopes.Count > shared)
        {
            foreach (var scope in openScopes.Skip(shared))
                output.AppendLine($"{RangeEnd(scopes[scope][^1])}:");
            openScopes.RemoveRange(shared, openScopes.Count - shared);
        }
        foreach (var scope in next.Skip(shared))
        {
            if (!scopes.TryGetValue(scope, out var places))
                scopes.Add(scope, places = []);
            places.Add(rangeCount);
            output.AppendLine($"{RangeStart(rangeCount++)}:");
            openScopes.Add(scope);
        }
    }

    private void DescribeScopes()
    {
        var inner = scopes.Keys.ToLookup(scope => scope.Outer);
        var text = functions[^1].Calls;
        Describe(null);
        scopes.Clear();

        void Describe(DebugScope? outer)
        {
            foreach (var scope in inner[outer])
            {
                // Parameters belong to the function itself.
                if (scope.Variable.IsParameter)
                {
                    DescribeVariable(text, DebugEntry.Parameter, scope.Variable);
                    Describe(scope);
                    continue;
                }
                AppendEntry(text, DebugEntry.Scope);
                text.AppendLine($"    .long .Lrange_list{rangeListCount}");
                ranges.AppendLine($".Lrange_list{rangeListCount++}:");
                foreach (var range in scopes[scope])
                {
                    ranges.AppendLine("    .byte 6"); // DW_RLE_start_end
                    ranges.AppendLine($"    .quad {RangeStart(range)}, {RangeEnd(range)}");
                }
                ranges.AppendLine("    .byte 0"); // DW_RLE_end_of_list
                DescribeVariable(text, DebugEntry.Variable, scope.Variable);
                Describe(scope);
                AppendEndOfChildren(text);
            }
        }
    }

    private void DescribeVariable(StringBuilder text, DebugEntry entry, DebugVariable variable)
    {
        var start = $".Llocation{locationCount++}";
        AppendEntry(text, entry);
        text.AppendLine($"    .asciz \"{SourceSet.Escape(variable.Name)}\"");
        text.AppendLine($"    .long {types.Refer(variable.Type)}");
        text.AppendLine($"    .uleb128 {start}_end - {start}");
        text.AppendLine($"{start}:");
        text.AppendLine($"    .byte 0x76"); // DW_OP_breg6, which is rbp.
        text.AppendLine($"    .sleb128 {variable.Offset - variablesDepth}");
        if (variable.IsShared)
        {
            text.AppendLine("    .byte 0x06, 0x23"); // DW_OP_deref, DW_OP_plus_uconst
            text.AppendLine($"    .uleb128 {ObjectType.FieldsOffset + new CellType(variable.Type).ValueField.Offset}");
        }
        text.AppendLine($"{start}_end:");
    }

    /// <summary>Must come after all code.</summary>
    /// <param name="objectTypes">The types of all objects, which only a debug build describes.</param>
    public void Emit(ObjectTypeTable objectTypes, IEnumerable<(StaticEntity Field, string Label)> statics)
    {
        output.AppendLine(".text");
        output.AppendLine($"{CodeEnd}:");
        output.AppendLine(".section .debug_line,\"\",@progbits");
        output.AppendLine($"{LineTable}:");
        EmitAbbreviations();

        output.AppendLine(".section .debug_info,\"\",@progbits");
        output.AppendLine($"{UnitStart}:");
        output.AppendLine("    .long .Ldebug_unit_end - .Ldebug_unit_content");
        output.AppendLine(".Ldebug_unit_content:");
        output.AppendLine("    .value 5"); // The version.
        output.AppendLine("    .byte 1, 8"); // DW_UT_compile and the size of an address.
        output.AppendLine($"    .long {AbbreviationTable}");
        AppendEntry(output, DebugEntry.Unit);
        output.AppendLine($"    .long {LineTable}");
        AppendRange(output, CodeStart, CodeEnd);
        output.AppendLine($"    .asciz \"{SourceSet.Escape(sources.AllFiles[0].RecordedName)}\"");

        // This is C, because there is no number for Ava. With that of assembly, GDB would stop at functions before their
        // arguments are in their places.
        output.AppendLine("    .value 0x1d");
        foreach (var (symbol, number) in inlinedFunctions)
        {
            output.AppendLine($"{InlinedFunctionLabel(number)}:");
            AppendEntry(output, DebugEntry.InlinedFunction);
            AppendName(symbol);
        }
        foreach (var (symbol, calls) in functions)
        {
            if (inlinedFunctions.TryGetValue(symbol, out var number))
            {
                AppendEntry(output, DebugEntry.OutOfLineCopy);
                AppendReference(output, number);
            }
            else
            {
                AppendEntry(output, DebugEntry.Function);
                AppendName(symbol);
            }
            AppendRange(output, symbol, FunctionEnd(symbol));
            output.Append(calls);
            AppendEndOfChildren(output);
        }
        if (locations.IsDebug)
        {
            foreach (var (field, label) in statics)
            {
                var name = $"{field.Owner}.{((IDeclaredType)field.Owner).Definition.StaticFields[field.Index].Name}";
                AppendEntry(output, DebugEntry.Variable);
                output.AppendLine($"    .asciz \"{SourceSet.Escape(name)}\"");
                output.AppendLine($"    .long {types.Refer(field.FieldType)}");
                output.AppendLine("    .byte 9, 0x03"); // The size, and DW_OP_addr.
                output.AppendLine($"    .quad {label}");
            }
            types.Emit(objectTypes);
        }
        AppendEndOfChildren(output);
        output.AppendLine(".Ldebug_unit_end:");
        if (ranges.Length == 0)
            return;
        output.AppendLine(".section .debug_rnglists,\"\",@progbits");
        output.AppendLine("    .long .Lranges_end - .Lranges_content");
        output.AppendLine(".Lranges_content:");
        output.AppendLine("    .value 5"); // The version.
        output.AppendLine("    .byte 8, 0"); // The sizes of addresses and segments.
        output.AppendLine("    .long 0"); // There is no table of the lists, because entries refer to them by their places.
        output.Append(ranges);
        output.AppendLine(".Lranges_end:");
    }

    /// <summary>The name in the source. GDB would show the one that the linker knows instead if it were there too.</summary>
    private void AppendName(string symbol) =>
        output.AppendLine($"    .asciz \"{SourceSet.Escape(names.GetValueOrDefault(symbol, symbol))}\"");

    private void OpenCall(int call, string function)
    {
        if (!inlinedFunctions.TryGetValue(function, out var number))
            inlinedFunctions.Add(function, number = inlinedFunctions.Count);
        var (file, line, column) = sources.Locate(locations.OffsetOf(call));
        var start = $".Linlined{callCount}";
        output.AppendLine($"{start}:");
        var calls = functions[^1].Calls;
        AppendEntry(calls, DebugEntry.InlinedCall);
        AppendReference(calls, number);
        AppendRange(calls, start, InlinedCallEnd(callCount));
        calls.AppendLine($"    .uleb128 {file + 1}, {line}, {column}");
        openCalls.Add((call, function, callCount++));
    }

    /// <summary>Ends the innermost calls, so that only the given number stays open.</summary>
    private void CloseCalls(int remaining)
    {
        while (openCalls.Count > remaining)
        {
            output.AppendLine($"{InlinedCallEnd(openCalls[^1].Number)}:");
            AppendEndOfChildren(functions[^1].Calls);
            openCalls.RemoveAt(openCalls.Count - 1);
        }
    }

    /// <summary>Says which attributes each kind of entry has, and in which form.</summary>
    private void EmitAbbreviations()
    {
        const string Name = "0x03, 0x08"; // DW_AT_name, DW_FORM_string
        const string Range = "0x11, 0x01, 0x12, 0x0f"; // DW_AT_low_pc, DW_FORM_addr, DW_AT_high_pc, DW_FORM_udata
        const string Origin = "0x31, 0x13"; // DW_AT_abstract_origin, DW_FORM_ref4

        output.AppendLine(".section .debug_abbrev,\"\",@progbits");
        output.AppendLine($"{AbbreviationTable}:");

        // DW_TAG_compile_unit: DW_AT_stmt_list, DW_FORM_sec_offset, and DW_AT_language, DW_FORM_data2
        Add(DebugEntry.Unit, 0x11, true, $"0x10, 0x17, {Range}, {Name}, 0x13, 0x05");

        // DW_TAG_subprogram
        Add(DebugEntry.Function, 0x2e, true, $"{Name}, {Range}");
        Add(DebugEntry.InlinedFunction, 0x2e, false, $"{Name}, 0x20, 0x21, 1"); // DW_AT_inline, DW_FORM_implicit_const, DW_INL_inlined
        Add(DebugEntry.OutOfLineCopy, 0x2e, true, $"{Origin}, {Range}");

        // DW_TAG_inlined_subroutine: DW_AT_call_file, DW_AT_call_line, and DW_AT_call_column, all DW_FORM_udata
        Add(DebugEntry.InlinedCall, 0x1d, true, $"{Origin}, {Range}, 0x58, 0x0f, 0x59, 0x0f, 0x57, 0x0f");
        if (locations.IsDebug)
        {
            const string Type = "0x49, 0x13"; // DW_AT_type, DW_FORM_ref4
            const string Size = "0x0b, 0x0b"; // DW_AT_byte_size, DW_FORM_data1
            const string LargeSize = "0x0b, 0x0f"; // DW_AT_byte_size, DW_FORM_udata
            const string Location = "0x02, 0x18"; // DW_AT_location, DW_FORM_exprloc
            Add(DebugEntry.Scope, 0x0b, true, "0x55, 0x17"); // DW_TAG_lexical_block: DW_AT_ranges, DW_FORM_sec_offset
            Add(DebugEntry.Parameter, 0x05, false, $"{Name}, {Type}, {Location}"); // DW_TAG_formal_parameter
            Add(DebugEntry.Variable, 0x34, false, $"{Name}, {Type}, {Location}"); // DW_TAG_variable
            Add(DebugEntry.BaseType, 0x24, false, $"{Name}, 0x3e, 0x0b, {Size}"); // DW_TAG_base_type: DW_AT_encoding, DW_FORM_data1
            Add(DebugEntry.Structure, 0x13, true, $"{Name}, {LargeSize}"); // DW_TAG_structure_type
            Add(DebugEntry.Member, 0x0d, false, $"{Name}, {Type}, 0x38, 0x0f"); // DW_TAG_member: DW_AT_data_member_location, DW_FORM_udata
            Add(DebugEntry.Enumeration, 0x04, true, $"{Name}, {Size}"); // DW_TAG_enumeration_type
            Add(DebugEntry.Enumerator, 0x28, false, $"{Name}, 0x1c, 0x0d"); // DW_TAG_enumerator: DW_AT_const_value, DW_FORM_sdata
            Add(DebugEntry.Pointer, 0x0f, false, $"{Type}"); // DW_TAG_pointer_type
            Add(DebugEntry.PlainPointer, 0x0f, false, "0x0b, 0x21, 8"); // DW_AT_byte_size, DW_FORM_implicit_const
            Add(DebugEntry.Array, 0x01, true, $"{Type}"); // DW_TAG_array_type
            Add(DebugEntry.ArrayRange, 0x21, false, null); // DW_TAG_subrange_type, whose size is not known
        }
        output.AppendLine("    .byte 0");

        void Add(DebugEntry entry, int tag, bool hasChildren, string? attributes) =>
            output.AppendLine($"    .byte {(int)entry}, {tag}, {(hasChildren ? 1 : 0)}{(attributes is null ? "" : $", {attributes}")}, 0, 0");
    }

    private static void AppendEntry(StringBuilder text, DebugEntry entry) => text.AppendLine($"    .byte {(int)entry}");

    private static void AppendEndOfChildren(StringBuilder text) => text.AppendLine("    .byte 0");

    private static void AppendReference(StringBuilder text, int inlinedFunction) =>
        text.AppendLine($"    .long {InlinedFunctionLabel(inlinedFunction)} - {UnitStart}");

    private static void AppendRange(StringBuilder text, string start, string end)
    {
        text.AppendLine($"    .quad {start}");
        text.AppendLine($"    .uleb128 {end} - {start}");
    }

    private static string RangeStart(int number) => $".Lrange{number}";

    private static string RangeEnd(int number) => $".Lrange{number}_end";

    private static string FunctionEnd(string symbol) => $".L{symbol}_end";

    private static string InlinedFunctionLabel(int number) => $".Linlined_function{number}";

    private static string InlinedCallEnd(int number) => $".Linlined{number}_end";
}
