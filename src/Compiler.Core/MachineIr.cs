namespace Ava.Compiler;

internal enum PhysicalRegister
{
    Rax,
    Rcx,
    Rdx,
    Rbx,
    Rsi,
    Rdi,
    R8,
    R9,
    R10,
    R11,
    R12,
    R13,
    R14,
    R15,
}

internal abstract record MachineOperand;

internal sealed record VirtualRegister(int Id) : MachineOperand;

internal sealed record FixedRegister(PhysicalRegister Register) : MachineOperand;

/// <summary>32-bit values are stored sign-extended, matching how x86-64 encodes them.</summary>
internal sealed record Immediate(long Value) : MachineOperand;

internal sealed record SpillSlot(int Index) : MachineOperand;

internal enum FrameArea
{
    /// <summary>Stack arguments this function received.</summary>
    IncomingArguments,

    /// <summary>Stack arguments for the calls this function makes.</summary>
    OutgoingArguments,

    /// <summary>Where calls returning large values put them, until they are read right after the call.</summary>
    ReturnBuffer,
}

/// <summary>The start of a part of the stack frame. Valid only as the base of an address.</summary>
internal sealed record FrameBase(FrameArea Area) : MachineOperand;

/// <summary>Base + Index * Scale + Displacement, where Scale is 1, 2, 4, or 8.</summary>
internal sealed record MachineAddress(MachineOperand Base, MachineOperand? Index, int Scale, int Displacement)
{
    public IEnumerable<MachineOperand> Operands => Index is null ? [Base] : [Base, Index];
}

internal enum MachineCondition
{
    Equal,
    NotEqual,
    Less,
    LessEqual,
    Greater,
    GreaterEqual,
    Below,
    BelowEqual,
    Above,
    AboveEqual,
    Overflow,
    Carry,
    Negative,
}

internal enum PanicKind
{
    Explicit,
    Overflow,
    RemainderByZero,
    IndexOutOfRange,
}

internal enum MachineBinaryOperator
{
    Add,
    Subtract,
    SignedMultiply,
    And,
    Or,
    Xor,
    ShiftLeft,
    ShiftRightLogical,
}

internal abstract record MachineInstruction
{
    public virtual IEnumerable<MachineOperand> Uses => [];
    public virtual IEnumerable<MachineOperand> Definitions => [];
}

internal sealed record MachineMove(MachineOperand Destination, MachineOperand Source, bool Is64Bit) : MachineInstruction
{
    public override IEnumerable<MachineOperand> Uses => [Source];
    public override IEnumerable<MachineOperand> Definitions => [Destination];
}

/// <summary>Widens the low 1, 2, or 4 bytes of the source to a full register.</summary>
internal sealed record MachineExtend(MachineOperand Destination, MachineOperand Source, int SourceSize, bool IsSigned)
    : MachineInstruction
{
    public override IEnumerable<MachineOperand> Uses => [Source];
    public override IEnumerable<MachineOperand> Definitions => [Destination];
}

/// <summary>Reads memory, extending small types to 32 bits.</summary>
internal sealed record MachineLoad(MachineOperand Destination, MachineAddress Address, ScalarType Type) : MachineInstruction
{
    public override IEnumerable<MachineOperand> Uses => Address.Operands;
    public override IEnumerable<MachineOperand> Definitions => [Destination];
}

internal sealed record MachineStore(MachineAddress Address, MachineOperand Source, ScalarType Type) : MachineInstruction
{
    public override IEnumerable<MachineOperand> Uses => [.. Address.Operands, Source];
}

internal sealed record MachineLoadAddress(MachineOperand Destination, MachineAddress Address) : MachineInstruction
{
    public override IEnumerable<MachineOperand> Uses => Address.Operands;
    public override IEnumerable<MachineOperand> Definitions => [Destination];
}

/// <summary>Moves that all read their sources before any destination is written.</summary>
internal sealed record MachineParallelMove(IReadOnlyList<MachineMove> Moves) : MachineInstruction
{
    public override IEnumerable<MachineOperand> Uses => Moves.Select(move => move.Source);
    public override IEnumerable<MachineOperand> Definitions => Moves.Select(move => move.Destination);
}

/// <summary>Two-address form: the destination is also the left operand.</summary>
internal sealed record MachineBinary(
    MachineBinaryOperator Operator,
    MachineOperand Destination,
    MachineOperand Right,
    bool Is64Bit) : MachineInstruction
{
    public override IEnumerable<MachineOperand> Uses => [Destination, Right];
    public override IEnumerable<MachineOperand> Definitions => [Destination];
}

internal sealed record MachineNegate(MachineOperand Destination, bool Is64Bit) : MachineInstruction
{
    public override IEnumerable<MachineOperand> Uses => [Destination];
    public override IEnumerable<MachineOperand> Definitions => [Destination];
}

/// <summary>rdx:rax = rax * Right.</summary>
internal sealed record MachineUnsignedMultiply(MachineOperand Right, bool Is64Bit) : MachineInstruction
{
    public override IEnumerable<MachineOperand> Uses => [Right];
}

/// <summary>Extends rax into rdx:rax, then leaves the quotient in rax and the remainder in rdx.</summary>
internal sealed record MachineDivide(MachineOperand Right, bool IsSigned, bool Is64Bit) : MachineInstruction
{
    public override IEnumerable<MachineOperand> Uses => [Right];
}

internal sealed record MachineCompare(MachineOperand Left, MachineOperand Right, bool Is64Bit) : MachineInstruction
{
    public override IEnumerable<MachineOperand> Uses => [Left, Right];
}

internal sealed record MachineSet(MachineCondition Condition, MachineOperand Destination) : MachineInstruction
{
    public override IEnumerable<MachineOperand> Definitions => [Destination];
}

internal sealed record MachinePanicIf(MachineCondition Condition, PanicKind Kind) : MachineInstruction;

/// <summary>
/// An instruction during which the collector may run and move objects. It needs a stack map of
/// the references that are live after it.
/// </summary>
internal interface ISafepoint;

/// <summary>A call into Ava code, which clobbers every caller-saved register.</summary>
internal sealed record MachineCall(string Symbol) : MachineInstruction, ISafepoint;

/// <summary>A call to a C function in the runtime that never collects garbage.</summary>
internal sealed record MachineRuntimeCall(string Symbol) : MachineInstruction;

/// <summary>Leaves a zeroed object in rax. Changes no other allocatable register.</summary>
internal sealed record MachineAllocateObject(int TypeIndex, int Size) : MachineInstruction, ISafepoint;

/// <summary>Takes the length in rax and leaves a zeroed array there. Changes no other allocatable register.</summary>
internal sealed record MachineAllocateArray(int TypeIndex) : MachineInstruction, ISafepoint;

/// <summary>Stops here if another thread is about to collect garbage. Changes no allocatable register.</summary>
internal sealed record MachineSafepoint : MachineInstruction, ISafepoint;

/// <summary>Records that a reference was just stored at the address, for the next minor collection.</summary>
internal sealed record MachineWriteBarrier(MachineAddress Address) : MachineInstruction
{
    public override IEnumerable<MachineOperand> Uses => Address.Operands;
}

internal abstract record MachineTerminator
{
    public virtual IReadOnlyList<int> Successors => [];
}

internal sealed record MachineJump(int Target) : MachineTerminator
{
    public override IReadOnlyList<int> Successors => [Target];
}

internal sealed record MachineBranch(MachineCondition Condition, int TrueTarget, int FalseTarget) : MachineTerminator
{
    public override IReadOnlyList<int> Successors => [TrueTarget, FalseTarget];
}

internal sealed record MachineReturn : MachineTerminator;

internal sealed record MachinePanic(PanicKind Kind) : MachineTerminator;

internal sealed record LocatedMachineInstruction(MachineInstruction Instruction, int SourceOffset);

internal sealed class MachineBlock(int id)
{
    public int Id { get; } = id;
    public List<LocatedMachineInstruction> Instructions { get; } = new();
    public MachineTerminator? Terminator { get; set; }
    public int TerminatorOffset { get; set; }
}

/// <param name="Blocks">Reachable blocks in emission order; the entry block is first.</param>
/// <param name="RegisterTypes">The type of each virtual register, indexed by its ID.</param>
/// <param name="OutgoingArgumentSize">Bytes reserved for the stack arguments of any call.</param>
/// <param name="ReturnBufferSize">Bytes reserved for the largest value returned in memory by any call.</param>
internal sealed record MachineFunction(
    string Symbol,
    IReadOnlyList<MachineBlock> Blocks,
    IReadOnlyList<ScalarType> RegisterTypes,
    int OutgoingArgumentSize,
    int ReturnBufferSize,
    int SourceOffset);
