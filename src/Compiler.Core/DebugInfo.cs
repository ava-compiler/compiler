using System.Text;

namespace Ava.Compiler;

/// <summary>
/// Describes in DWARF 5 where code comes from. The assembler makes the table of lines from the .loc directives. The rest,
/// which it only makes itself if there is none, says which functions there are and which calls were replaced by their code.
/// </summary>
/// <param name="names">What to call the function of each symbol. Others are called by the symbol itself.</param>
internal sealed class DebugInfo(StringBuilder output, SourceSet sources, InlinedLocations locations, IReadOnlyDictionary<string, string> names)
{
    private const string CodeStart = ".Ltext";
    private const string CodeEnd = ".Ltext_end";
    private const string LineTable = ".Ldebug_line";
    private const string AbbreviationTable = ".Ldebug_abbrev";
    private const string UnitStart = ".Ldebug_unit";

    /// <summary>The kinds of entries. The numbers are those that refer to <see cref="EmitAbbreviations"/>.</summary>
    private enum Entry
    {
        Unit = 1,
        Function,

        /// <summary>What the copies of a function have in common, if some of them are in place of calls.</summary>
        InlinedFunction,

        /// <summary>The copy of an inlined function that can be called.</summary>
        OutOfLineCopy,
        InlinedCall,
    }

    private readonly List<(string Symbol, StringBuilder Calls)> functions = [];
    private readonly Dictionary<string, int> inlinedFunctions = [];
    private readonly List<(int Location, string Function, int Number)> openCalls = [];
    private (int File, int Line, int Column)? lastPosition;
    private int location;

    /// <summary>The location that the open calls belong to.</summary>
    private int coveredLocation;
    private int callCount;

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

    public void StartFunction(string symbol)
    {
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
        output.AppendLine($"    .loc {position.File + 1} {position.Line} {position.Column}");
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
        output.AppendLine($"{FunctionEnd(functions[^1].Symbol)}:");
    }

    /// <summary>Must come after all code.</summary>
    public void Emit()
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
        AppendEntry(output, Entry.Unit);
        output.AppendLine($"    .long {LineTable}");
        AppendRange(output, CodeStart, CodeEnd);
        output.AppendLine($"    .asciz \"{SourceSet.Escape(sources.AllFiles[0].RecordedName)}\"");
        output.AppendLine("    .value 0x8001"); // There is no number for Ava. This is assembly, as the assembler itself says.
        foreach (var (symbol, number) in inlinedFunctions)
        {
            output.AppendLine($"{InlinedFunctionLabel(number)}:");
            AppendEntry(output, Entry.InlinedFunction);
            AppendNames(symbol);
        }
        foreach (var (symbol, calls) in functions)
        {
            if (inlinedFunctions.TryGetValue(symbol, out var number))
            {
                AppendEntry(output, Entry.OutOfLineCopy);
                AppendReference(output, number);
            }
            else
            {
                AppendEntry(output, Entry.Function);
                AppendNames(symbol);
            }
            AppendRange(output, symbol, FunctionEnd(symbol));
            output.Append(calls);
            AppendEndOfChildren(output);
        }
        AppendEndOfChildren(output);
        output.AppendLine(".Ldebug_unit_end:");
    }

    /// <summary>The name in the source, and the one that the linker knows.</summary>
    private void AppendNames(string symbol)
    {
        output.AppendLine($"    .asciz \"{SourceSet.Escape(names.GetValueOrDefault(symbol, symbol))}\"");
        output.AppendLine($"    .asciz \"{symbol}\"");
    }

    private void OpenCall(int call, string function)
    {
        if (!inlinedFunctions.TryGetValue(function, out var number))
            inlinedFunctions.Add(function, number = inlinedFunctions.Count);
        var (file, line, column) = sources.Locate(locations.OffsetOf(call));
        var start = $".Linlined{callCount}";
        output.AppendLine($"{start}:");
        var calls = functions[^1].Calls;
        AppendEntry(calls, Entry.InlinedCall);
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
        const string Names = $"{Name}, 0x6e, 0x08"; // DW_AT_linkage_name, DW_FORM_string
        const string Range = "0x11, 0x01, 0x12, 0x0f"; // DW_AT_low_pc, DW_FORM_addr, DW_AT_high_pc, DW_FORM_udata
        const string Origin = "0x31, 0x13"; // DW_AT_abstract_origin, DW_FORM_ref4

        output.AppendLine(".section .debug_abbrev,\"\",@progbits");
        output.AppendLine($"{AbbreviationTable}:");

        // DW_TAG_compile_unit: DW_AT_stmt_list, DW_FORM_sec_offset, and DW_AT_language, DW_FORM_data2
        Add(Entry.Unit, 0x11, true, $"0x10, 0x17, {Range}, {Name}, 0x13, 0x05");

        // DW_TAG_subprogram
        Add(Entry.Function, 0x2e, true, $"{Names}, {Range}");
        Add(Entry.InlinedFunction, 0x2e, false, $"{Names}, 0x20, 0x21, 1"); // DW_AT_inline, DW_FORM_implicit_const, DW_INL_inlined
        Add(Entry.OutOfLineCopy, 0x2e, true, $"{Origin}, {Range}");

        // DW_TAG_inlined_subroutine: DW_AT_call_file, DW_AT_call_line, and DW_AT_call_column, all DW_FORM_udata
        Add(Entry.InlinedCall, 0x1d, true, $"{Origin}, {Range}, 0x58, 0x0f, 0x59, 0x0f, 0x57, 0x0f");
        output.AppendLine("    .byte 0");

        void Add(Entry entry, int tag, bool hasChildren, string attributes) =>
            output.AppendLine($"    .byte {(int)entry}, {tag}, {(hasChildren ? 1 : 0)}, {attributes}, 0, 0");
    }

    private static void AppendEntry(StringBuilder text, Entry entry) => text.AppendLine($"    .byte {(int)entry}");

    private static void AppendEndOfChildren(StringBuilder text) => text.AppendLine("    .byte 0");

    private static void AppendReference(StringBuilder text, int inlinedFunction) =>
        text.AppendLine($"    .long {InlinedFunctionLabel(inlinedFunction)} - {UnitStart}");

    private static void AppendRange(StringBuilder text, string start, string end)
    {
        text.AppendLine($"    .quad {start}");
        text.AppendLine($"    .uleb128 {end} - {start}");
    }

    private static string FunctionEnd(string symbol) => $".L{symbol}_end";

    private static string InlinedFunctionLabel(int number) => $".Linlined_function{number}";

    private static string InlinedCallEnd(int number) => $".Linlined{number}_end";
}
