using System.Globalization;
using System.Numerics;
using System.Text;

namespace Ava.Compiler;

/// <summary>Prints register-allocated machine IR as Intel-syntax assembly.</summary>
internal sealed class X86AssemblyEmitter
{
    // Never allocated: r11 and xmm15 stand in when an instruction cannot take a memory operand, or needs one more register.
    private static readonly FixedRegister Scratch = new(PhysicalRegister.R11);
    private static readonly FixedRegister FloatScratch = new(PhysicalRegister.Xmm15);
    private static readonly FixedRegister OtherFloatScratch = new(PhysicalRegister.Xmm14);

    private readonly StringBuilder output;
    private readonly MachineFunction function;
    private readonly RegisterAllocation allocation;
    private readonly DebugInfo debugInfo;
    private readonly string symbol;
    private readonly GcMetadata metadata;
    private readonly IReadOnlyDictionary<MachineInstruction, IReadOnlyList<int>> safepointReferences;
    private readonly Dictionary<(PanicKind Kind, int SourceOffset), string> panicLabels = new();
    private readonly List<SlowPath> slowPaths = new();
    private readonly Dictionary<long, string> floatLabels = new();
    private readonly Dictionary<int, int> targets = new();
    private readonly bool hasFrame;
    private int currentBlock;

    /// <summary>A rarely taken call into the runtime, placed after the function's normal code.</summary>
    private sealed record SlowPath(string Label, string ReturnLabel, string[] Code, MachineInstruction Safepoint, int BlockId, int SourceOffset);

    private X86AssemblyEmitter(
        StringBuilder output,
        RegisterAllocation allocation,
        DebugInfo debugInfo,
        GcMetadata metadata)
    {
        this.debugInfo = debugInfo;
        this.metadata = metadata;
        this.output = output;
        function = allocation.Function;
        safepointReferences = Liveness.FindSafepointReferences(function);
        this.allocation = allocation;
        symbol = function.Symbol;
        hasFrame = NeedsFrame();
    }

    public static string Emit(
        MirProgram program,
        SourceSet sources,
        IReadOnlyList<PhysicalRegister> registers)
    {
        var metadata = new GcMetadata();
        var output = new StringBuilder();
        var debugInfo = new DebugInfo(output, sources, program.Locations, program.DisplayNames);
        output.AppendLine(".intel_syntax noprefix");

        // Only debuggers need to know how to get from a function to its caller, so this is not part of what is loaded.
        output.AppendLine(".cfi_sections .debug_frame");
        debugInfo.StartCode();
        output.AppendLine();
        output.AppendLine(".globl main");
        output.AppendLine(".type main, @function");
        output.AppendLine("main:");
        output.AppendLine(".cfi_startproc");
        output.AppendLine("    push rbp");
        output.AppendLine(".cfi_def_cfa_offset 16");
        output.AppendLine(".cfi_offset rbp, -16");
        output.AppendLine("    mov rbp, rsp");
        output.AppendLine(".cfi_def_cfa_register rbp");
        output.AppendLine("    call ava_set_arguments"); // Still with the arguments of main.
        output.AppendLine("    call ava_thread_register");
        output.AppendLine("    call ava_thread_enter");
        foreach (var (initializer, dictionary) in program.StaticInitializers)
        {
            if (dictionary is not null)
                output.AppendLine($"    lea r10, {dictionary}[rip]");
            output.AppendLine($"    call {initializer}");
        }
        output.AppendLine($"    call {program.EntryPointSymbol}");
        if (!program.EntryPointReturnsValue)
            output.AppendLine("    xor eax, eax");
        output.AppendLine("    leave");
        output.AppendLine(".cfi_restore rbp");
        output.AppendLine(".cfi_def_cfa rsp, 8");
        output.AppendLine("    ret");
        output.AppendLine(".cfi_endproc");
        output.AppendLine(".size main, .-main");
        output.AppendLine();
        output.AppendLine($"{GcMetadata.CodeStart}:");

        foreach (var mirFunction in program.Functions)
        {
            var function = InstructionSelector.Select(mirFunction);
            Phases.Ended?.Invoke(nameof(InstructionSelector));
            var allocation = RegisterAllocator.Allocate(function, registers);
            Phases.Ended?.Invoke(nameof(RegisterAllocator));
            new X86AssemblyEmitter(output, allocation, debugInfo, metadata).EmitFunction();
            Phases.Ended?.Invoke("emission");
        }

        foreach (var thunk in program.Thunks)
        {
            output.AppendLine();
            output.AppendLine($"{thunk.Symbol}:");
            output.AppendLine(".cfi_startproc");
            output.AppendLine($"    lea r10, {thunk.Dictionary}[rip]");
            output.AppendLine($"    jmp {thunk.Target}");
            output.AppendLine(".cfi_endproc");
        }

        output.AppendLine($"{GcMetadata.CodeEnd}:");
        output.AppendLine();
        program.Tables.Emit(output, program.ObjectTypes);
        metadata.Emit(output, program.ObjectTypes);
        debugInfo.Emit(program.ObjectTypes, program.Tables.Statics);
        output.AppendLine();
        output.AppendLine(".section .note.GNU-stack,\"\",@progbits");
        return output.ToString();
    }

    private void EmitFunction()
    {
        output.AppendLine();

        // The processor fetches code in blocks of up to 64 bytes. Where a function starts in them can change its speed
        // by 15%, which would then depend on the size of the code before it.
        output.AppendLine(".p2align 6");
        output.AppendLine($".type {symbol}, @function");
        output.AppendLine($"{symbol}:");
        output.AppendLine(".cfi_startproc");
        debugInfo.StartFunction(symbol, VariablesDepth);
        debugInfo.SetLocation(function.SourceOffset);
        EmitPrologue();

        SkipEmptyBlocks();
        var blocks = function.Blocks.Where(block => block.Id == Target(block.Id)).ToArray();
        for (var index = 0; index < blocks.Length; index++)
        {
            var block = blocks[index];
            var next = index + 1 < blocks.Length ? blocks[index + 1].Id : -1;
            currentBlock = block.Id;
            output.AppendLine($"{BlockLabel(block.Id)}:");
            for (var place = 0; place < block.Instructions.Count; place++)
            {
                var (instruction, sourceOffset) = block.Instructions[place];
                debugInfo.SetLocation(sourceOffset);
                if (TryEmitMoveAndCalculate(block.Instructions, place))
                    place++;
                else
                    EmitInstruction(instruction, sourceOffset);
            }
            debugInfo.SetLocation(block.TerminatorOffset);
            EmitTerminator(block.Terminator!, next);
        }

        foreach (var path in slowPaths)
        {
            output.AppendLine($"{path.Label}:");
            debugInfo.SetLocation(path.SourceOffset);
            output.AppendLine(".cfi_remember_state");
            EmitLateFrame();
            foreach (var line in path.Code)
                Line(line);
            RecordSafepoint(path.Safepoint, path.BlockId);
            if (!hasFrame)
            {
                Line("pop rbp");
                output.AppendLine(".cfi_restore rbp");
                output.AppendLine(".cfi_def_cfa rsp, 8");
            }
            Line($"jmp {path.ReturnLabel}");
            output.AppendLine(".cfi_restore_state");
        }

        // Panic calls sit out of line so that checks fall through on the expected path.
        foreach (var ((kind, sourceOffset), label) in panicLabels)
        {
            output.AppendLine($"{label}:");
            debugInfo.SetLocation(sourceOffset);
            output.AppendLine(".cfi_remember_state");
            EmitLateFrame();
            Line($"call {PanicSymbol(kind)}");
            output.AppendLine(".cfi_restore_state");
        }
        debugInfo.EndFunction();
        output.AppendLine(".cfi_endproc");
        output.AppendLine($".size {symbol}, .-{symbol}");
        if (floatLabels.Count == 0)
            return;

        // The linker keeps one copy of equal constants.
        output.AppendLine(".section .rodata.cst8, \"aM\", @progbits, 8");
        output.AppendLine(".balign 8");
        foreach (var (bits, label) in floatLabels)
            output.AppendLine($"{label}: .quad {Number(bits)}");
        output.AppendLine(".text");
    }

    /// <summary>Finds blocks that only jump, often because the values that they would copy share registers.</summary>
    private void SkipEmptyBlocks()
    {
        foreach (var block in function.Blocks.Skip(1))
        {
            currentBlock = block.Id;
            if (block.Terminator is MachineJump jump && block.Instructions.TrueForAll(located => HasNoCode(located.Instruction)))
                targets.Add(block.Id, jump.Target);
        }
    }

    private bool HasNoCode(MachineInstruction instruction) => instruction switch
    {
        MachineMove move => Locate(move.Destination) == Locate(move.Source) && !ClearsUpperHalf(move),
        MachineParallelMove parallel => parallel.Moves.All(move => Locate(move.Destination) == Locate(move.Source)),
        _ => false,
    };

    /// <summary>The block whose code runs first if this one is entered. An endless loop without code stays as it is.</summary>
    private int Target(int blockId)
    {
        var target = blockId;
        for (var count = targets.Count; targets.TryGetValue(target, out var next); target = next)
        {
            if (count-- == 0)
                return blockId;
        }
        return target;
    }

    /// <summary>Distance from rbp down to the start of the return buffer.</summary>
    private int ReturnBufferDepth => ForeignCallDepth + ((function.ReturnBufferSize + 7) & ~7);

    /// <summary>Distance from rbp down to the variables of a debug build.</summary>
    private int VariablesDepth => ReturnBufferDepth + ((function.Variables.Size + 7) & ~7);

    /// <summary>Distance from rbp down to the struct foreign_call of gc.c, which only wrappers of C functions have.</summary>
    private int ForeignCallDepth =>
        (allocation.SavedRegisters.Count + allocation.SpillSlotCount + (function.CallsForeign ? 3 : 0)) * 8;

    private string ForeignReturnLabel => $".L{symbol}_foreign";

    /// <summary>The bytes of the return address and the caller's rbp, which are above where rbp points.</summary>
    private const int SavedByCall = 16;

    /// <summary>
    /// Frame, from rbp downwards: saved registers, spill slots, the record of a foreign call, the
    /// return buffer, the variables of a debug build, then outgoing stack arguments at rsp.
    /// </summary>
    private void EmitPrologue()
    {
        if (!hasFrame)
            return;
        EmitFrame();
        var frameSize = (VariablesDepth + function.OutgoingArgumentSize + 15) & ~15;
        if (frameSize != 0)
            Line($"sub rsp, {Number(frameSize)}");
        for (var index = 0; index < allocation.SavedRegisters.Count; index++)
        {
            var register = RegisterName(allocation.SavedRegisters[index], is64Bit: true);
            Line($"mov {FrameSlot(index)}, {register}");
            output.AppendLine($".cfi_offset {register}, {Number(-(SavedByCall + (index + 1) * 8))}");
        }
        foreach (var offset in function.Variables.References)
            Line($"mov QWORD PTR [rbp - {Number(VariablesDepth - offset)}], 0");
    }

    private void EmitFrame()
    {
        Line("push rbp");
        output.AppendLine($".cfi_def_cfa_offset {Number(SavedByCall)}");
        output.AppendLine($".cfi_offset rbp, -{Number(SavedByCall)}");
        Line("mov rbp, rsp");
        output.AppendLine(".cfi_def_cfa_register rbp");
    }

    /// <summary>
    /// Whether the function needs its frame all the time. One that only calls the runtime in rare cases makes a frame then,
    /// so that the collector and the trace of a panic find it and its caller.
    /// </summary>
    private bool NeedsFrame() =>
        allocation.SavedRegisters.Count + allocation.SpillSlotCount + function.ReturnBufferSize + function.OutgoingArgumentSize + function.Variables.Size != 0 ||
        function.Blocks.Any(block => block.Instructions.Exists(located =>
            located.Instruction is MachineCall or MachineRuntimeCall or MachineForeignCall or MachineAllocateArray ||
            located.Instruction.Uses.Any(use => use is FrameBase)));

    /// <summary>Makes a frame before a call into the runtime if there is none yet.</summary>
    private void EmitLateFrame()
    {
        if (!hasFrame)
            EmitFrame();
    }

    private void EmitTerminator(MachineTerminator terminator, int next)
    {
        switch (terminator)
        {
            case MachineJump jump:
                EmitJump(jump.Target, next);
                break;
            case MachineBranch branch when Target(branch.TrueTarget) == Target(branch.FalseTarget):
                EmitJump(branch.TrueTarget, next);
                break;
            case MachineBranch branch when Target(branch.TrueTarget) == next:
                Line($"j{Suffix(Negate(branch.Condition))} {BlockLabel(Target(branch.FalseTarget))}");
                break;
            case MachineBranch branch:
                Line($"j{Suffix(branch.Condition)} {BlockLabel(Target(branch.TrueTarget))}");
                EmitJump(branch.FalseTarget, next);
                break;
            case MachineReturn:
                output.AppendLine(".cfi_remember_state");
                for (var index = 0; index < allocation.SavedRegisters.Count; index++)
                {
                    var register = RegisterName(allocation.SavedRegisters[index], is64Bit: true);
                    Line($"mov {register}, {FrameSlot(index)}");
                    output.AppendLine($".cfi_restore {register}");
                }
                if (hasFrame)
                {
                    Line("leave");
                    output.AppendLine(".cfi_restore rbp");
                    output.AppendLine(".cfi_def_cfa rsp, 8");
                }
                Line("ret");
                output.AppendLine(".cfi_restore_state");
                break;
            case MachinePanic panic:
                output.AppendLine(".cfi_remember_state");
                EmitLateFrame();
                Line($"call {PanicSymbol(panic.Kind)}");
                output.AppendLine(".cfi_restore_state");
                break;
            default:
                throw new InvalidOperationException($"Unknown machine terminator {terminator.GetType().Name}.");
        }
    }

    private void EmitJump(int target, int next)
    {
        if (Target(target) != next)
            Line($"jmp {BlockLabel(Target(target))}");
    }

    private void EmitInstruction(MachineInstruction instruction, int sourceOffset)
    {
        switch (instruction)
        {
            case MachineMove move:
                if (ClearsUpperHalf(move))
                    Line($"mov {Text(Locate(move.Source), is64Bit: false)}, {Text(Locate(move.Source), is64Bit: false)}");
                EmitMove(Locate(move.Destination), Locate(move.Source), move.Is64Bit);
                break;
            case MachineParallelMove parallel:
                EmitParallelMove(parallel);
                break;
            case MachineExtend extend:
                WithRegisterDestination(Locate(extend.Destination), is64Bit: true, load: false, destination =>
                {
                    if (IsFloat(Locate(extend.Source))) // The bits of a float, which clear the upper half as below.
                    {
                        EmitMove(destination, Locate(extend.Source), is64Bit: false);
                        return;
                    }
                    var source = SizedText(Locate(extend.Source), extend.SourceSize);
                    if (extend.IsSigned)
                        Line($"{(extend.SourceSize == 4 ? "movsxd" : "movsx")} {Text(destination, true)}, {source}");
                    else // Writing a 32-bit register clears its upper half.
                        Line($"{(extend.SourceSize == 4 ? "mov" : "movzx")} {Text(destination, false)}, {source}");
                });
                break;
            case MachineLoad load:
                EmitLoad(load);
                break;
            case MachineStore store:
                EmitStore(store);
                break;
            case MachineLoadAddress loadAddress:
                WithRegisterDestination(Locate(loadAddress.Destination), is64Bit: true, load: false, destination =>
                    Line($"lea {Text(destination, true)}, {AddressText(loadAddress.Address)}"));
                break;
            case MachineSymbolAddress address:
                WithRegisterDestination(Locate(address.Destination), is64Bit: true, load: false, destination =>
                    Line($"lea {Text(destination, true)}, {address.Symbol}[rip]"));
                break;
            case MachineBinary binary:
                EmitBinary(binary);
                break;
            case MachineFloatBinary binary:
                WithFloatDestination(Locate(binary.Destination), binary.Type, load: true, destination =>
                    Line($"{FloatOperation(binary.Operator)}{FloatSuffix(binary.Type)} {FloatName(destination)}, {FloatText(Locate(binary.Right), binary.Type)}"));
                break;
            case MachineFloatNegate negate:
                WithFloatDestination(Locate(negate.Destination), negate.Type, load: true, destination =>
                {
                    var is64Bit = negate.Type.Is64Bit();
                    Line($"mov {Text(Scratch, is64Bit)}, {(is64Bit ? "0x8000000000000000" : "0x80000000")}");
                    EmitMove(OtherFloatScratch, Scratch, is64Bit);
                    Line($"xorps {FloatName(destination)}, {FloatName(OtherFloatScratch)}");
                });
                break;
            case MachineFloatCompare compare:
                Line($"ucomi{FloatSuffix(compare.Type)} {FloatName(InFloatRegister(compare.Left, compare.Type))}, {FloatText(Locate(compare.Right), compare.Type)}");
                break;
            case MachineFloatEqual equal:
                EmitMove(FloatScratch, Locate(equal.Left), equal.Type.Is64Bit());
                Line($"cmp{(equal.IsNegated ? "neq" : "eq")}{FloatSuffix(equal.Type)} {FloatName(FloatScratch)}, {FloatText(Locate(equal.Right), equal.Type)}");
                WithRegisterDestination(Locate(equal.Destination), is64Bit: false, load: false, destination =>
                {
                    Line($"movd {Text(destination, false)}, {FloatName(FloatScratch)}");
                    Line($"and {Text(destination, false)}, 1");
                });
                break;
            case MachineFloatConvert convert:
                EmitFloatConvert(convert);
                break;
            case MachineNegate negate:
                Line($"neg {Text(Locate(negate.Destination), negate.Is64Bit)}");
                break;
            case MachineUnsignedMultiply multiply:
                Line($"mul {Text(Locate(multiply.Right), multiply.Is64Bit)}");
                break;
            case MachineDivide divide:
                if (divide.IsSigned)
                    Line(divide.Is64Bit ? "cqo" : "cdq");
                else
                    Line("xor edx, edx");
                Line($"{(divide.IsSigned ? "idiv" : "div")} {Text(Locate(divide.Right), divide.Is64Bit)}");
                break;
            case MachineCompare compare:
                EmitCompare(compare);
                break;
            case MachineCompareBool compare:
                Line($"cmp BYTE PTR {AddressText(compare.Address)}, 0");
                break;
            case MachineSet set:
                WithRegisterDestination(Locate(set.Destination), is64Bit: false, load: false, destination =>
                {
                    Line($"set{Suffix(set.Condition)} {ByteRegisterName(destination.Register)}");
                    Line($"movzx {Text(destination, false)}, {ByteRegisterName(destination.Register)}");
                });
                break;
            case MachinePanicIf panic:
                Line($"j{Suffix(panic.Condition)} {PanicLabel(panic.Kind, sourceOffset)}");
                break;
            case MachineCall call:
                Line($"call {call.Symbol ?? "r10"}");
                RecordSafepoint(call, currentBlock);
                break;
            case MachineRuntimeCall call:
                Line($"call {call.Symbol}");
                break;
            case MachineForeignCallStart:
                Line("mov r11, QWORD PTR fs:ava_thread@tpoff+16");
                Line($"mov {ForeignCallField(0)}, r11");
                Line($"mov {ForeignCallField(8)}, rbp");
                Line($"lea r11, {ForeignReturnLabel}[rip]");
                Line($"mov {ForeignCallField(16)}, r11");
                Line($"lea r11, {AddressText(ForeignCallAddress)}");
                Line("mov QWORD PTR fs:ava_thread@tpoff+16, r11");
                break;
            case MachineForeignCall call:
                // A function with variable arguments expects at least the number of vector registers used in al. The
                // quotes keep names such as 'add' from being taken for something else.
                Line("mov eax, 8");
                Line($"call \"{call.Symbol}\"");
                output.AppendLine($"{ForeignReturnLabel}:");
                RecordSafepoint(call, currentBlock);
                break;
            case MachineForeignCallEnd:
                Line($"mov r11, {ForeignCallField(0)}");
                Line("mov QWORD PTR fs:ava_thread@tpoff+16, r11");
                break;
            case MachineAllocateObject allocate:
                EmitAllocateObject(allocate, sourceOffset);
                break;
            case MachineAllocateArray allocate:
                Line($"mov r11d, {Text(Locate(allocate.TypeIndex), is64Bit: false)}");
                Line("call ava_allocate_array");
                RecordSafepoint(allocate, currentBlock);
                break;
            case MachineSafepoint:
                Line("cmp DWORD PTR ava_safepoint_requested[rip], 0");
                EmitSlowPath("jne", ["call ava_safepoint"], instruction, sourceOffset);
                break;
            case MachineWriteBarrier barrier:
                // Marks the card that holds the address; see CARD_SHIFT in gc.c.
                Line($"lea r11, {AddressText(barrier.Address)}");
                Line("shr r11, 9");
                Line("add r11, QWORD PTR ava_cards[rip]");
                Line("mov BYTE PTR [r11], 1");
                break;
            default:
                throw new InvalidOperationException($"Unknown machine instruction {instruction.GetType().Name}.");
        }
    }

    /// <summary>
    /// Whether the move stays in a register but must still clear its upper half. Everything else that writes a register of
    /// 32 bits does so, which addresses rely on.
    /// </summary>
    private bool ClearsUpperHalf(MachineMove move) =>
        !move.Is64Bit && move.Source is VirtualRegister { Id: var source } && function.RegisterTypes[source] is var type && type.Is64Bit() &&
        !type.IsFloat() && Locate(move.Source) is FixedRegister register && Locate(move.Destination) == register;

    private static MachineAddress ForeignCallAddress { get; } = new(new FrameBase(FrameArea.ForeignCall), null, 1, 0);

    private string ForeignCallField(int offset) => $"QWORD PTR {AddressText(ForeignCallAddress with { Displacement = offset })}";

    /// <summary>
    /// Takes the space from the thread's allocation buffer, which is already zeroed, or calls the
    /// runtime if it does not fit. The offsets are those of struct ava_thread in gc.c.
    /// </summary>
    private void EmitAllocateObject(MachineAllocateObject allocate, int sourceOffset)
    {
        var typeIndex = Locate(allocate.TypeIndex);
        Line("mov rax, QWORD PTR fs:ava_thread@tpoff");
        Line($"lea r11, [rax + {Number(allocate.Size)}]");
        Line("cmp r11, QWORD PTR fs:ava_thread@tpoff+8");
        EmitSlowPath("ja", [$"mov r11d, {Text(typeIndex, is64Bit: false)}", "call ava_allocate_object"], allocate, sourceOffset, () =>
        {
            Line("mov QWORD PTR fs:ava_thread@tpoff, r11");
            if (typeIndex is SpillSlot)
            {
                EmitMove(Scratch, typeIndex, is64Bit: true);
                typeIndex = Scratch;
            }
            Line($"mov QWORD PTR [rax], {Text(typeIndex, is64Bit: true)}");
        });
    }

    /// <summary>Jumps out of line on the condition, and continues after the code for the common case.</summary>
    private void EmitSlowPath(
        string jump,
        string[] code,
        MachineInstruction safepoint,
        int sourceOffset,
        Action? emitFastPath = null)
    {
        var label = $".L{symbol}_slow{slowPaths.Count}";
        var returnLabel = $".L{symbol}_resume{slowPaths.Count}";
        slowPaths.Add(new SlowPath(label, returnLabel, code, safepoint, currentBlock, sourceOffset));
        Line($"{jump} {label}");
        emitFastPath?.Invoke();
        output.AppendLine($"{returnLabel}:");
    }

    /// <summary>Describes the frame to the collector as of the call just emitted.</summary>
    private void RecordSafepoint(MachineInstruction safepoint, int blockId)
    {
        var registers = new List<PhysicalRegister>();
        var slotDepths = new List<int>();
        foreach (var location in safepointReferences[safepoint].SelectMany(id => allocation.FindReferences(id, blockId)))
        {
            if (location is SpillSlot slot)
                slotDepths.Add(SpillSlotDepth(slot));
            else
                registers.Add(((FixedRegister)location).Register);
        }
        slotDepths.AddRange(function.Variables.References.Select(offset => VariablesDepth - offset));
        output.AppendLine($"{metadata.AddSafepoint(registers, allocation.SavedRegisters, slotDepths)}:");
    }

    private void EmitMove(MachineOperand destination, MachineOperand source, bool is64Bit)
    {
        if (destination == source)
            return;
        if (IsFloat(destination) || IsFloat(source))
        {
            EmitFloatMove(destination, source, is64Bit);
            return;
        }
        if (destination is FixedRegister && source is Immediate { Value: >= 0 and <= uint.MaxValue } constant)
        {
            // These are shorter and clear the upper half. No move is between an instruction that sets flags and one that reads them.
            var register = Text(destination, is64Bit: false);
            Line(constant.Value == 0 ? $"xor {register}, {register}" : $"mov {register}, {Number(constant.Value)}");
            return;
        }
        var needsScratch = destination is not FixedRegister && source switch
        {
            FixedRegister => false,
            Immediate immediate => immediate.Value is < int.MinValue or > int.MaxValue,
            _ => true,
        };
        if (needsScratch)
        {
            Line($"mov {Text(Scratch, is64Bit)}, {Text(source, is64Bit)}");
            source = Scratch;
        }
        Line($"mov {Text(destination, is64Bit)}, {Text(source, is64Bit)}");
    }

    /// <summary>Moves bits to or from a floating-point register, whatever they mean.</summary>
    private void EmitFloatMove(MachineOperand destination, MachineOperand source, bool is64Bit)
    {
        if (source is Immediate { Value: 0 })
        {
            Line($"xorps {FloatName(destination)}, {FloatName(destination)}");
            return;
        }
        if (source is Immediate constant)
        {
            // No instruction contains such a number, and making it from an integer takes longer than a load.
            var label = FloatLabel(is64Bit ? constant.Value : (uint)constant.Value);
            Line(is64Bit ? $"movsd {FloatName(destination)}, QWORD PTR {label}[rip]" : $"movss {FloatName(destination)}, DWORD PTR {label}[rip]");
            return;
        }
        var name = IsFloat(destination) && IsFloat(source) ? "movaps"
            : destination is SpillSlot || source is SpillSlot ? is64Bit ? "movsd" : "movss"
            : is64Bit ? "movq" : "movd";
        Line($"{name} {AnyText(destination)}, {AnyText(source)}");

        string AnyText(MachineOperand operand) => IsFloat(operand) ? FloatName(operand) : Text(operand, is64Bit);
    }

    private string FloatLabel(long bits)
    {
        if (!floatLabels.TryGetValue(bits, out var label))
        {
            label = $".L{symbol}_float{floatLabels.Count}";
            floatLabels.Add(bits, label);
        }
        return label;
    }

    private static bool IsFloat(MachineOperand operand) => operand is FixedRegister { Register: var register } && RegisterAllocator.IsFloat(register);

    private static string FloatName(MachineOperand register) => ((FixedRegister)register).Register.ToString().ToLowerInvariant();

    private static string FloatSuffix(ScalarType type) => type == ScalarType.Double ? "sd" : "ss";

    private static string FloatOperation(MachineFloatOperator operation) => operation switch
    {
        MachineFloatOperator.Add => "add",
        MachineFloatOperator.Subtract => "sub",
        MachineFloatOperator.Multiply => "mul",
        _ => "div",
    };

    /// <summary>Formats a floating-point register, memory, or a constant, which is in memory too.</summary>
    private string FloatText(MachineOperand operand, ScalarType type) => operand switch
    {
        Immediate constant => $"{SizeKeyword(type.Size())} {FloatLabel(type.Is64Bit() ? constant.Value : (uint)constant.Value)}[rip]",
        _ => IsFloat(operand) ? FloatName(operand) : Text(operand, type.Is64Bit()),
    };

    private FixedRegister InFloatRegister(MachineOperand operand, ScalarType type)
    {
        var location = Locate(operand);
        if (IsFloat(location))
            return (FixedRegister)location;
        EmitMove(FloatScratch, location, type.Is64Bit());
        return FloatScratch;
    }

    private void WithFloatDestination(MachineOperand destination, ScalarType type, bool load, Action<FixedRegister> emit)
    {
        if (IsFloat(destination))
        {
            emit((FixedRegister)destination);
            return;
        }
        if (load)
            EmitMove(FloatScratch, destination, type.Is64Bit());
        emit(FloatScratch);
        EmitMove(destination, FloatScratch, type.Is64Bit());
    }

    private void EmitFloatConvert(MachineFloatConvert convert)
    {
        var source = Locate(convert.Source);
        if (!convert.TargetType.IsFloat())
        {
            WithRegisterDestination(Locate(convert.Destination), is64Bit: true, load: false, destination =>
                Line($"cvtt{FloatSuffix(convert.SourceType)}2si {Text(destination, true)}, {FloatText(source, convert.SourceType)}"));
            return;
        }
        WithFloatDestination(Locate(convert.Destination), convert.TargetType, load: false, destination =>
        {
            if (convert.SourceType.IsFloat())
            {
                Line($"cvt{FloatSuffix(convert.SourceType)}2{FloatSuffix(convert.TargetType)} {FloatName(destination)}, {FloatText(source, convert.SourceType)}");
                return;
            }

            // The conversion keeps the upper half of the register, and so would wait for whatever was in it.
            Line($"xorps {FloatName(destination)}, {FloatName(destination)}");
            Line($"cvtsi2{FloatSuffix(convert.TargetType)} {FloatName(destination)}, {Text(source, true)}");
        });
    }

    private void EmitLoad(MachineLoad load)
    {
        var is64Bit = load.Type.Is64Bit() || load.IsWidened;
        var address = AddressText(load.Address);
        if (IsFloat(Locate(load.Destination)))
        {
            Line($"mov{FloatSuffix(load.Type)} {FloatName(Locate(load.Destination))}, {SizeKeyword(load.Type.Size())} {address}");
            return;
        }
        WithRegisterDestination(Locate(load.Destination), is64Bit, load: false, destination =>
        {
            // Writing 32 bits clears the upper half.
            var name = load.Type.Size() == 8 || load.Type.Size() == 4 && (load.Type.IsUnsigned() || !load.IsWidened) ? "mov"
                : load.Type.IsUnsigned() ? "movzx"
                : load.Type.Size() == 4 ? "movsxd" : "movsx";
            Line($"{name} {Text(destination, load.Type.Is64Bit() || load.IsWidened && !load.Type.IsUnsigned())}, {SizeKeyword(load.Type.Size())} {address}");
        });
    }

    private void EmitStore(MachineStore store)
    {
        var size = store.Type.Size();
        var source = Locate(store.Source);
        if (IsFloat(source))
        {
            Line($"mov{FloatSuffix(store.Type)} {SizeKeyword(size)} {AddressText(store.Address)}, {FloatName(source)}");
            return;
        }
        var isEncodable = source is FixedRegister or Immediate { Value: >= int.MinValue and <= int.MaxValue };
        if (isEncodable)
        {
            var address = AddressText(store.Address);
            Line($"mov {SizeKeyword(size)} {address}, {SizedText(source, size)}");
        }
        else if (!store.Address.Operands.Any(operand => Locate(operand) is SpillSlot))
        {
            EmitMove(Scratch, source, size == 8);
            Line($"mov {SizeKeyword(size)} {AddressText(store.Address)}, {SizedText(Scratch, size)}");
        }
        else if (size >= 4)
        {
            EmitMove(Scratch, source, size == 8);
            EmitMove(FloatScratch, Scratch, size == 8);
            var address = AddressText(store.Address);
            Line($"{(size == 8 ? "movsd" : "movss")} {SizeKeyword(size)} {address}, {FloatName(FloatScratch)}");
        }
        else
        {
            // Only registers for integers can store less, so one is saved meanwhile.
            var borrowed = new FixedRegister(PhysicalRegister.Rax);
            var address = AddressText(store.Address);
            Line($"lea {Text(Scratch, true)}, {address}");
            EmitMove(FloatScratch, borrowed, is64Bit: true);
            EmitMove(borrowed, source, is64Bit: false);
            Line($"mov {SizeKeyword(size)} [{Text(Scratch, true)}], {SizedText(borrowed, size)}");
            EmitMove(borrowed, FloatScratch, is64Bit: true);
        }
    }

    /// <summary>Formats an address, first loading or adding any spilled parts of it in the scratch register.</summary>
    private string AddressText(MachineAddress address)
    {
        if (address.Index is not null && Locate(address.Index) is SpillSlot index && Locate(address.Base) is SpillSlot start)
        {
            EmitMove(Scratch, index, !address.IsIndex32Bit);
            if (address.Scale != 1)
                Line($"shl {Text(Scratch, true)}, {BitOperations.Log2((uint)address.Scale)}");
            Line($"add {Text(Scratch, true)}, {Text(start, true)}");
            return $"[{Text(Scratch, true)}{Offset(address.Displacement)}]";
        }

        var (baseText, displacement) = address.Base switch
        {
            FrameBase { Area: FrameArea.IncomingArguments } => ("rbp", 16),
            FrameBase { Area: FrameArea.OutgoingArguments } => ("rsp", 0),
            FrameBase { Area: FrameArea.ReturnBuffer } => ("rbp", -ReturnBufferDepth),
            FrameBase { Area: FrameArea.ForeignCall } => ("rbp", -ForeignCallDepth),
            FrameBase { Area: FrameArea.Variables } => ("rbp", -VariablesDepth),
            SymbolBase { Symbol: var name } => ($"rip + {name}", 0),
            var register => (InRegister(register, is64Bit: true), 0),
        };
        displacement += address.Displacement;
        var text = baseText;
        if (address.Index is not null)
            text += $" + {InRegister(address.Index, !address.IsIndex32Bit)}*{address.Scale}";
        return $"[{text}{Offset(displacement)}]";

        string InRegister(MachineOperand operand, bool is64Bit)
        {
            var location = Locate(operand);
            if (location is not FixedRegister)
            {
                EmitMove(Scratch, location, is64Bit);
                location = Scratch;
            }
            return Text(location, is64Bit: true);
        }
    }

    private static string Offset(long value) => value switch
    {
        0 => "",
        < 0 => $" - {Number(-value)}",
        _ => $" + {Number(value)}",
    };

    private void EmitParallelMove(MachineParallelMove parallel)
    {
        var pending = parallel.Moves
            .Select(move => new MachineMove(Locate(move.Destination), Locate(move.Source), move.Is64Bit))
            .Where(move => move.Destination != move.Source)
            .ToList();
        while (pending.Count != 0)
        {
            var ready = pending.FindIndex(move => pending.All(other => other.Source != move.Destination));
            if (ready >= 0)
            {
                EmitMove(pending[ready].Destination, pending[ready].Source, pending[ready].Is64Bit);
                pending.RemoveAt(ready);
                continue;
            }

            // Only cycles remain, in which each location is read once.
            var move = pending[0];
            if (move is { Destination: FixedRegister destination, Source: FixedRegister source } && !IsFloat(destination) && !IsFloat(source))
            {
                Line($"xchg {Text(destination, true)}, {Text(source, true)}");
                pending.RemoveAt(0);
                var other = pending.FindIndex(other => other.Source == destination);
                pending[other] = pending[other] with { Source = source };
                pending.RemoveAll(rest => rest.Destination == rest.Source);
                continue;
            }

            // Saving one source frees the location that another move writes.
            EmitMove(FloatScratch, move.Source, move.Is64Bit);
            pending[0] = move with { Source = FloatScratch };
        }
    }

    private void EmitBinary(MachineBinary binary)
    {
        var is64Bit = binary.Is64Bit;
        var destination = Locate(binary.Destination);
        var right = Locate(binary.Right);
        if (binary.Operator == MachineBinaryOperator.SignedMultiply)
        {
            if (right is Immediate)
            {
                WithRegisterDestination(destination, is64Bit, load: false, register =>
                    Line($"imul {Text(register, is64Bit)}, {Text(destination, is64Bit)}, {Text(right, is64Bit)}"));
                return;
            }
            if (destination is FixedRegister)
            {
                Line($"imul {Text(destination, is64Bit)}, {Text(right, is64Bit)}");
                return;
            }

            // The address of the right operand may need the scratch register before it can hold a factor.
            Line($"mov {Text(Scratch, is64Bit)}, {Text(right, is64Bit)}");
            Line($"imul {Text(Scratch, is64Bit)}, {Text(destination, is64Bit)}");
            Line($"mov {Text(destination, is64Bit)}, {Text(Scratch, is64Bit)}");
            return;
        }

        var name = binary.Operator switch
        {
            MachineBinaryOperator.Add => "add",
            MachineBinaryOperator.Subtract => "sub",
            MachineBinaryOperator.And => "and",
            MachineBinaryOperator.Or => "or",
            MachineBinaryOperator.Xor => "xor",
            MachineBinaryOperator.ShiftLeft => "shl",
            MachineBinaryOperator.ShiftRightLogical => "shr",
            MachineBinaryOperator.ShiftRightArithmetic => "sar",
            _ => throw new InvalidOperationException($"Unknown machine operator {binary.Operator}."),
        };
        if (right is not Immediate && binary.Operator
            is MachineBinaryOperator.ShiftLeft or MachineBinaryOperator.ShiftRightLogical or MachineBinaryOperator.ShiftRightArithmetic)
        {
            EmitShift(name, destination, right, is64Bit);
            return;
        }
        Line($"{name} {Text(destination, is64Bit)}, {Text(AvoidTwoMemoryOperands(destination, right, is64Bit), is64Bit)}");
    }

    /// <summary>
    /// Copies a value to another register and calculates with it in one instruction, if there is one. That for additions
    /// does not set the flags.
    /// </summary>
    private bool TryEmitMoveAndCalculate(List<LocatedMachineInstruction> instructions, int place)
    {
        if (instructions[place].Instruction is not MachineMove move || place + 1 == instructions.Count ||
            instructions[place + 1].Instruction is not MachineBinary binary || binary.Destination != move.Destination || binary.Is64Bit != move.Is64Bit ||
            Locate(move.Destination) is not FixedRegister destination || Locate(move.Source) is not FixedRegister source || source == destination ||
            IsFloat(destination) || IsFloat(source))
            return false;
        var target = Text(destination, binary.Is64Bit);
        if (binary is { Operator: MachineBinaryOperator.SignedMultiply, Right: Immediate factor })
        {
            Line($"imul {target}, {Text(source, binary.Is64Bit)}, {Text(factor, binary.Is64Bit)}");
            return true;
        }
        if (place + 2 < instructions.Count && instructions[place + 2].Instruction is MachinePanicIf)
            return false;
        var addend = (binary.Operator, Locate(binary.Right)) switch
        {
            (MachineBinaryOperator.Add, FixedRegister register) => $" + {Text(register, is64Bit: true)}",
            (MachineBinaryOperator.Add, Immediate { Value: var value }) => Offset(value),
            (MachineBinaryOperator.Subtract, Immediate { Value: var value }) => Offset(-value),
            _ => null,
        };
        if (addend is null)
            return false;
        Line($"lea {target}, [{Text(source, is64Bit: true)}{addend}]");
        return true;
    }

    /// <summary>The processor takes the count only in cl, whose register may hold something else.</summary>
    private void EmitShift(string name, MachineOperand destination, MachineOperand count, bool is64Bit)
    {
        var counter = new FixedRegister(PhysicalRegister.Rcx);
        if (count == counter)
        {
            Line($"{name} {Text(destination, is64Bit)}, cl");
            return;
        }
        Line($"mov {Text(Scratch, true)}, {Text(counter, true)}");
        Line($"mov {Text(counter, false)}, {Text(count, false)}");
        Line($"{name} {Text(destination == counter ? Scratch : destination, is64Bit)}, cl");
        Line($"mov {Text(counter, true)}, {Text(Scratch, true)}");
    }

    private void EmitCompare(MachineCompare compare)
    {
        var is64Bit = compare.Is64Bit;
        var left = Locate(compare.Left);
        var right = Locate(compare.Right);
        if (left is MemoryOperand && right is SpillSlot)
        {
            Line($"mov {Text(Scratch, is64Bit)}, {Text(left, is64Bit)}");
            left = Scratch;
        }
        if (left is FixedRegister && right is Immediate { Value: 0 })
            Line($"test {Text(left, is64Bit)}, {Text(left, is64Bit)}");
        else
            Line($"cmp {Text(left, is64Bit)}, {Text(AvoidTwoMemoryOperands(left, right, is64Bit), is64Bit)}");
    }

    private MachineOperand AvoidTwoMemoryOperands(MachineOperand left, MachineOperand right, bool is64Bit)
    {
        if (left is FixedRegister || right is FixedRegister or Immediate)
            return right;
        Line($"mov {Text(Scratch, is64Bit)}, {Text(right, is64Bit)}");
        return Scratch;
    }

    /// <summary>Runs <paramref name="emit"/> on a register, storing it back if the destination is spilled.</summary>
    private void WithRegisterDestination(MachineOperand destination, bool is64Bit, bool load, Action<FixedRegister> emit)
    {
        if (destination is FixedRegister register)
        {
            emit(register);
            return;
        }
        if (load)
            Line($"mov {Text(Scratch, is64Bit)}, {Text(destination, is64Bit)}");
        emit(Scratch);
        Line($"mov {Text(destination, is64Bit)}, {Text(Scratch, is64Bit)}");
    }

    private MachineOperand Locate(MachineOperand operand) => allocation.Locate(operand, currentBlock);

    private string Text(MachineOperand operand, bool is64Bit) => SizedText(operand, is64Bit ? 8 : 4);

    private string SizedText(MachineOperand operand, int size)
    {
        return operand switch
        {
            FixedRegister register => SizedRegisterName(register.Register, size),
            Immediate immediate => Number(immediate.Value),
            MemoryOperand memory => $"{SizeKeyword(size)} {AddressText(memory.Address)}",
            SpillSlot slot => $"{SizeKeyword(size)} [rbp - {Number(SpillSlotDepth(slot))}]",
            _ => throw new InvalidOperationException($"Operand {operand} has no location."),
        };
    }

    /// <summary>Distance from rbp down to the slot.</summary>
    private int SpillSlotDepth(SpillSlot slot) => (allocation.SavedRegisters.Count + slot.Index + 1) * 8;

    private string PanicLabel(PanicKind kind, int sourceOffset)
    {
        if (!panicLabels.TryGetValue((kind, sourceOffset), out var label))
        {
            label = $".L{symbol}_panic{panicLabels.Count}";
            panicLabels.Add((kind, sourceOffset), label);
        }
        return label;
    }

    private void Line(string text)
    {
        debugInfo.BeforeInstruction();
        output.Append("    ").AppendLine(text);
    }

    private string BlockLabel(int blockId) => $".L{symbol}_B{blockId}";

    private static string FrameSlot(int index) => $"QWORD PTR [rbp - {Number((index + 1) * 8)}]";

    private static string PanicSymbol(PanicKind kind) => kind switch
    {
        PanicKind.Explicit => "ava_panic",
        PanicKind.Overflow => "ava_panic_overflow",
        PanicKind.RemainderByZero => "ava_panic_remainder_by_zero",
        PanicKind.IndexOutOfRange => "ava_panic_index_out_of_range",
        PanicKind.NoEnumMember => "ava_panic_no_enum_member",
        PanicKind.ShiftCount => "ava_panic_shift_count",
        _ => throw new InvalidOperationException($"Unknown panic kind {kind}."),
    };

    private static string SizeKeyword(int size) => size switch
    {
        1 => "BYTE PTR",
        2 => "WORD PTR",
        4 => "DWORD PTR",
        _ => "QWORD PTR",
    };

    private static string SizedRegisterName(PhysicalRegister register, int size) => size switch
    {
        1 => ByteRegisterName(register),
        2 when register >= PhysicalRegister.R8 => $"{RegisterName(register, is64Bit: true)}w",
        2 => RegisterName(register, is64Bit: true)[1..],
        _ => RegisterName(register, size == 8),
    };

    private static string RegisterName(PhysicalRegister register, bool is64Bit)
    {
        var name = register.ToString().ToLowerInvariant();
        if (is64Bit)
            return name;
        return register >= PhysicalRegister.R8 ? $"{name}d" : $"e{name[1..]}";
    }

    private static string ByteRegisterName(PhysicalRegister register)
    {
        var name = register.ToString().ToLowerInvariant();
        return register switch
        {
            >= PhysicalRegister.R8 => $"{name}b",
            PhysicalRegister.Rsi or PhysicalRegister.Rdi => $"{name[1..]}l",
            _ => $"{name[1]}l",
        };
    }

    private static string Suffix(MachineCondition condition) => condition switch
    {
        MachineCondition.Equal => "e",
        MachineCondition.NotEqual => "ne",
        MachineCondition.Less => "l",
        MachineCondition.LessEqual => "le",
        MachineCondition.Greater => "g",
        MachineCondition.GreaterEqual => "ge",
        MachineCondition.Below => "b",
        MachineCondition.BelowEqual => "be",
        MachineCondition.Above => "a",
        MachineCondition.AboveEqual => "ae",
        MachineCondition.Overflow => "o",
        MachineCondition.Carry => "c",
        MachineCondition.Negative => "s",
        _ => throw new InvalidOperationException($"Unknown machine condition {condition}."),
    };

    private static MachineCondition Negate(MachineCondition condition) => condition switch
    {
        MachineCondition.Equal => MachineCondition.NotEqual,
        MachineCondition.NotEqual => MachineCondition.Equal,
        MachineCondition.Less => MachineCondition.GreaterEqual,
        MachineCondition.LessEqual => MachineCondition.Greater,
        MachineCondition.Greater => MachineCondition.LessEqual,
        MachineCondition.GreaterEqual => MachineCondition.Less,
        MachineCondition.Below => MachineCondition.AboveEqual,
        MachineCondition.BelowEqual => MachineCondition.Above,
        MachineCondition.Above => MachineCondition.BelowEqual,
        MachineCondition.AboveEqual => MachineCondition.Below,
        _ => throw new InvalidOperationException($"Condition {condition} is never branched on."),
    };

    private static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);
}
