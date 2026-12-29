namespace Ava.Compiler;

/// <summary>Knows where the calling convention and some instructions need certain registers.</summary>
internal static class FixedRegisters
{
    private static readonly PhysicalRegister[] ChangedByCalls =
        [.. RegisterAllocator.AllRegisters.Where(register => !RegisterAllocator.IsCalleeSaved(register))];
    private static readonly PhysicalRegister[] Rax = [PhysicalRegister.Rax];
    private static readonly PhysicalRegister[] RaxAndRdx = [PhysicalRegister.Rax, PhysicalRegister.Rdx];

    /// <summary>The registers that an instruction reads without having them as operands.</summary>
    public static IReadOnlyList<PhysicalRegister> ReadBy(MachineInstruction instruction) =>
        instruction is MachineDivide or MachineUnsignedMultiply or MachineAllocateArray ? Rax : [];

    /// <summary>The registers that an instruction changes without having them as operands.</summary>
    public static IReadOnlyList<PhysicalRegister> ChangedBy(MachineInstruction instruction) => instruction switch
    {
        MachineCall or MachineRuntimeCall or MachineForeignCall => ChangedByCalls,
        MachineDivide or MachineUnsignedMultiply => RaxAndRdx,
        MachineAllocateObject or MachineAllocateArray => Rax,
        _ => [],
    };

    /// <summary>Whether it changes them before it has read all of its operands, which must be somewhere else then.</summary>
    public static bool ChangesEarly(MachineInstruction instruction) => instruction is MachineDivide or MachineAllocateObject;

    /// <summary>
    /// Finds where registers hold something that has no virtual register, at the positions of <see cref="LiveRanges"/>. The
    /// arguments of calls are missing after they are written, because nothing is between that and the call.
    /// </summary>
    public static IEnumerable<(PhysicalRegister Register, (int Start, int End) Range)> FindRanges(MachineFunction function)
    {
        var position = 0;
        var starts = new Dictionary<PhysicalRegister, int>();
        foreach (var block in function.Blocks)
        {
            var blockStart = position;
            starts.Clear();
            foreach (var (instruction, _) in block.Instructions)
            {
                foreach (var register in Physical(instruction.Uses).Concat(ReadBy(instruction)))
                    yield return (register, (starts.GetValueOrDefault(register, blockStart), position));
                foreach (var register in Physical(instruction.Definitions).Concat(ChangedBy(instruction)))
                {
                    yield return (register, (ChangesEarly(instruction) ? position : position + 1, position + 1));
                    starts[register] = position + 1;
                }
                position += 2;
            }
            position += 2;
        }
    }

    private static IEnumerable<PhysicalRegister> Physical(IEnumerable<MachineOperand> operands) =>
        operands.OfType<FixedRegister>().Select(operand => operand.Register);
}
