namespace Ava.Compiler;

public enum PhysicalRegister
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
    Xmm0,
    Xmm1,
    Xmm2,
    Xmm3,
    Xmm4,
    Xmm5,
    Xmm6,
    Xmm7,
    Xmm8,
    Xmm9,
    Xmm10,
    Xmm11,
    Xmm12,
    Xmm13,
    Xmm14,
    Xmm15,
}

public abstract record MachineOperand;

public sealed record VirtualRegister(int Id) : MachineOperand;

public sealed record FixedRegister(PhysicalRegister Register) : MachineOperand;

/// <summary>32-bit values are stored sign-extended, matching how x86-64 encodes them.</summary>
public sealed record Immediate(long Value) : MachineOperand;

public sealed record SpillSlot(int Index) : MachineOperand;

public enum FrameArea
{
    /// <summary>Stack arguments this function received.</summary>
    IncomingArguments,

    /// <summary>Stack arguments for the calls this function makes.</summary>
    OutgoingArguments,

    /// <summary>Where calls returning large values put them, until they are read right after the call.</summary>
    ReturnBuffer,

    /// <summary>What the collector needs to know while C code runs: struct foreign_call in gc.c.</summary>
    ForeignCall,

    /// <summary>What a debug build keeps for debuggers.</summary>
    Variables,
}

/// <summary>The start of a part of the stack frame. Valid only as the base of an address.</summary>
public sealed record FrameBase(FrameArea Area) : MachineOperand;

/// <summary>Static data. Valid only as the base of an address without an index.</summary>
public sealed record SymbolBase(string Symbol) : MachineOperand;

/// <summary>What an instruction finds at the address, if it can read memory itself. Other instructions need a load.</summary>
public sealed record MemoryOperand(MachineAddress Address) : MachineOperand;

/// <summary>Base + Index * Scale + Displacement, where Scale is 1, 2, 4, or 8.</summary>
/// <param name="IsIndex32Bit">Whether the index is a register of 32 bits that holds no negative number, so that its upper half is zero.</param>
public sealed record MachineAddress(MachineOperand Base, MachineOperand? Index, int Scale, int Displacement, bool IsIndex32Bit = false)
{
    public IEnumerable<MachineOperand> Operands => Index is null ? [Base] : [Base, Index];
}

public enum MachineCondition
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

public enum PanicKind
{
    Explicit,
    Overflow,
    RemainderByZero,
    IndexOutOfRange,
    NoEnumMember,
    ShiftCount,
}

public enum MachineBinaryOperator
{
    Add,
    Subtract,
    SignedMultiply,
    And,
    Or,
    Xor,
    ShiftLeft,
    ShiftRightLogical,
    ShiftRightArithmetic,
}

public enum MachineFloatOperator
{
    Add,
    Subtract,
    Multiply,
    Divide,
}

public abstract record MachineInstruction
{
    public virtual IEnumerable<MachineOperand> Uses => [];
    public virtual IEnumerable<MachineOperand> Definitions => [];

    /// <summary>The operands that must be known to read this one.</summary>
    protected static IEnumerable<MachineOperand> Read(MachineOperand operand) =>
        operand is MemoryOperand memory ? memory.Address.Operands : [operand];
}

public sealed record MachineMove(MachineOperand Destination, MachineOperand Source, bool Is64Bit) : MachineInstruction
{
    public override IEnumerable<MachineOperand> Uses => [Source];
    public override IEnumerable<MachineOperand> Definitions => [Destination];
}

/// <summary>Widens the low 1, 2, or 4 bytes of the source to a full register.</summary>
public sealed record MachineExtend(MachineOperand Destination, MachineOperand Source, int SourceSize, bool IsSigned)
    : MachineInstruction
{
    public override IEnumerable<MachineOperand> Uses => [Source];
    public override IEnumerable<MachineOperand> Definitions => [Destination];
}

/// <summary>Reads memory, extending small types to 32 bits.</summary>
/// <param name="IsWidened">Whether to extend it to 64 bits.</param>
public sealed record MachineLoad(MachineOperand Destination, MachineAddress Address, ScalarType Type, bool IsWidened = false) : MachineInstruction
{
    public override IEnumerable<MachineOperand> Uses => Address.Operands;
    public override IEnumerable<MachineOperand> Definitions => [Destination];
}

public sealed record MachineStore(MachineAddress Address, MachineOperand Source, ScalarType Type) : MachineInstruction
{
    public override IEnumerable<MachineOperand> Uses => [.. Address.Operands, Source];
}

/// <summary>The address of static data.</summary>
public sealed record MachineSymbolAddress(MachineOperand Destination, string Symbol) : MachineInstruction
{
    public override IEnumerable<MachineOperand> Definitions => [Destination];
}

public sealed record MachineLoadAddress(MachineOperand Destination, MachineAddress Address) : MachineInstruction
{
    public override IEnumerable<MachineOperand> Uses => Address.Operands;
    public override IEnumerable<MachineOperand> Definitions => [Destination];
}

/// <summary>Moves that all read their sources before any destination is written.</summary>
public sealed record MachineParallelMove(IReadOnlyList<MachineMove> Moves) : MachineInstruction
{
    public override IEnumerable<MachineOperand> Uses => Moves.Select(move => move.Source);
    public override IEnumerable<MachineOperand> Definitions => Moves.Select(move => move.Destination);
}

/// <summary>Two-address form: the destination is also the left operand. The right one can be in memory, unless it is a shift count.</summary>
public sealed record MachineBinary(
    MachineBinaryOperator Operator,
    MachineOperand Destination,
    MachineOperand Right,
    bool Is64Bit) : MachineInstruction
{
    public override IEnumerable<MachineOperand> Uses => [Destination, .. Read(Right)];
    public override IEnumerable<MachineOperand> Definitions => [Destination];
}

public sealed record MachineNegate(MachineOperand Destination, bool Is64Bit) : MachineInstruction
{
    public override IEnumerable<MachineOperand> Uses => [Destination];
    public override IEnumerable<MachineOperand> Definitions => [Destination];
}

/// <summary>rdx:rax = rax * Right.</summary>
public sealed record MachineUnsignedMultiply(MachineOperand Right, bool Is64Bit) : MachineInstruction
{
    public override IEnumerable<MachineOperand> Uses => [Right];
}

/// <summary>Extends rax into rdx:rax, then leaves the quotient in rax and the remainder in rdx.</summary>
public sealed record MachineDivide(MachineOperand Right, bool IsSigned, bool Is64Bit) : MachineInstruction
{
    public override IEnumerable<MachineOperand> Uses => [Right];
}

/// <summary>Either operand can be in memory.</summary>
public sealed record MachineCompare(MachineOperand Left, MachineOperand Right, bool Is64Bit) : MachineInstruction
{
    public override IEnumerable<MachineOperand> Uses => [.. Read(Left), .. Read(Right)];
}

/// <summary>Compares a bool in memory with false.</summary>
public sealed record MachineCompareBool(MachineAddress Address) : MachineInstruction
{
    public override IEnumerable<MachineOperand> Uses => Address.Operands;
}

/// <summary>
/// Two-address form on floating-point numbers: the destination is also the left operand. In this and the two comparisons,
/// the right one can be in memory or a constant.
/// </summary>
public sealed record MachineFloatBinary(MachineFloatOperator Operator, MachineOperand Destination, MachineOperand Right, ScalarType Type)
    : MachineInstruction
{
    public override IEnumerable<MachineOperand> Uses => [Destination, .. Read(Right)];
    public override IEnumerable<MachineOperand> Definitions => [Destination];
}

public sealed record MachineFloatNegate(MachineOperand Destination, ScalarType Type) : MachineInstruction
{
    public override IEnumerable<MachineOperand> Uses => [Destination];
    public override IEnumerable<MachineOperand> Definitions => [Destination];
}

/// <summary>Sets the flags for Above and AboveEqual, neither of which holds if an operand is not a number.</summary>
public sealed record MachineFloatCompare(MachineOperand Left, MachineOperand Right, ScalarType Type) : MachineInstruction
{
    public override IEnumerable<MachineOperand> Uses => [Left, .. Read(Right)];
}

/// <summary>Sets an integer to 1 if the operands are equal, or if they are not, and to 0 otherwise.</summary>
public sealed record MachineFloatEqual(MachineOperand Destination, MachineOperand Left, MachineOperand Right, ScalarType Type, bool IsNegated)
    : MachineInstruction
{
    public override IEnumerable<MachineOperand> Uses => [Left, .. Read(Right)];
    public override IEnumerable<MachineOperand> Definitions => [Destination];
}

/// <summary>Between the two floating-point types, or between one of them and long. Numbers lose what comes after the point.</summary>
public sealed record MachineFloatConvert(MachineOperand Destination, MachineOperand Source, ScalarType TargetType, ScalarType SourceType)
    : MachineInstruction
{
    public override IEnumerable<MachineOperand> Uses => [Source];
    public override IEnumerable<MachineOperand> Definitions => [Destination];
}

public sealed record MachineSet(MachineCondition Condition, MachineOperand Destination) : MachineInstruction
{
    public override IEnumerable<MachineOperand> Definitions => [Destination];
}

public sealed record MachinePanicIf(MachineCondition Condition, PanicKind Kind) : MachineInstruction;

/// <summary>
/// An instruction during which the collector may run and move objects. It needs a stack map of
/// the references that are live after it.
/// </summary>
public interface ISafepoint;

/// <summary>A call into Ava code, which clobbers every caller-saved register.</summary>
/// <param name="Symbol">The function, or null to call the address in r10.</param>
public sealed record MachineCall(string? Symbol) : MachineInstruction, ISafepoint;

/// <summary>A call to a C function in the runtime that never collects garbage.</summary>
public sealed record MachineRuntimeCall(string Symbol) : MachineInstruction;

/// <summary>
/// Tells the collector where the Ava code is that the next foreign call returns to. Changes no
/// allocatable register.
/// </summary>
public sealed record MachineForeignCallStart : MachineInstruction;

/// <summary>A call to a C function outside the runtime, which may call back into Ava.</summary>
public sealed record MachineForeignCall(string Symbol) : MachineInstruction, ISafepoint;

/// <summary>Undoes <see cref="MachineForeignCallStart"/>.</summary>
public sealed record MachineForeignCallEnd : MachineInstruction;

/// <summary>Leaves a zeroed object in rax. Changes no other allocatable register.</summary>
public sealed record MachineAllocateObject(MachineOperand TypeIndex, int Size) : MachineInstruction, ISafepoint
{
    public override IEnumerable<MachineOperand> Uses => [TypeIndex];
}

/// <summary>Takes the length in rax and leaves a zeroed array there. Changes no other allocatable register.</summary>
public sealed record MachineAllocateArray(MachineOperand TypeIndex) : MachineInstruction, ISafepoint
{
    public override IEnumerable<MachineOperand> Uses => [TypeIndex];
}

/// <summary>Stops here if another thread is about to collect garbage. Changes no allocatable register.</summary>
public sealed record MachineSafepoint : MachineInstruction, ISafepoint;

/// <summary>Records that a reference was just stored at the address, for the next minor collection.</summary>
public sealed record MachineWriteBarrier(MachineAddress Address) : MachineInstruction
{
    public override IEnumerable<MachineOperand> Uses => Address.Operands;
}

public abstract record MachineTerminator
{
    public virtual IReadOnlyList<int> Successors => [];
}

public sealed record MachineJump(int Target) : MachineTerminator
{
    public override IReadOnlyList<int> Successors => [Target];
}

public sealed record MachineBranch(MachineCondition Condition, int TrueTarget, int FalseTarget) : MachineTerminator
{
    public override IReadOnlyList<int> Successors => [TrueTarget, FalseTarget];
}

public sealed record MachineReturn : MachineTerminator;

public sealed record MachinePanic(PanicKind Kind) : MachineTerminator;

public sealed record LocatedMachineInstruction(MachineInstruction Instruction, int SourceOffset);

public sealed class MachineBlock(int id)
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
public sealed record MachineFunction(
    string Symbol,
    IReadOnlyList<MachineBlock> Blocks,
    IReadOnlyList<ScalarType> RegisterTypes,
    int OutgoingArgumentSize,
    int ReturnBufferSize,
    int SourceOffset)
{
    public VariableArea Variables { get; init; } = VariableArea.None;

    /// <summary>Whether this is the wrapper of a C function, which contains a single <see cref="MachineForeignCall"/>.</summary>
    public bool CallsForeign { get; } =
        Blocks.Any(block => block.Instructions.Exists(located => located.Instruction is MachineForeignCall));
}
