using System.Numerics;

namespace Ava.Compiler;

/// <summary>
/// Lowers SSA MIR to x86-64 machine IR. φ-nodes become parallel moves on incoming edges, and
/// rax and rdx appear only where an instruction or the calling convention requires them.
/// </summary>
internal sealed class InstructionSelector
{
    private static readonly FixedRegister Rax = new(PhysicalRegister.Rax);
    private static readonly FixedRegister Rdx = new(PhysicalRegister.Rdx);
    // Passes a dictionary, or the address of the function to call. No argument uses it.
    private static readonly FixedRegister Hidden = new(PhysicalRegister.R10);
    private static readonly Immediate Zero = new(0);

    private readonly MirFunction function;
    private readonly List<MachineBlock> blocks = new();
    private readonly Dictionary<int, MirBasicBlock> mirBlocks;
    private readonly Dictionary<int, int> entryBlocks = new();
    private readonly Dictionary<int, Immediate> constants = new();
    private readonly Dictionary<int, VirtualRegister> registers = new();
    private readonly Dictionary<int, int> useCounts = new();

    // Conversions in the current block that need no instruction: those that a load does along the way, by the value
    // that is loaded, and the operands of those that only addresses use.
    private readonly Dictionary<int, MirConversion> widenedLoads = new();
    private readonly Dictionary<int, int> narrowIndexes = new();
    private readonly List<ScalarType> registerTypes = new();

    // Loads in the current block that their only user does itself, and the tests that its branch does.
    private readonly Dictionary<int, MirLoad> foldedLoads = new();
    private readonly HashSet<MirInstruction> branchTests = new(ReferenceEqualityComparer.Instance);

    // Addresses of static data that are only needed to access it, which instructions can do without a register.
    private readonly Dictionary<int, string> symbols = new();
    private readonly Dictionary<int, int> accessCounts = new();

    // Quotients in the current block, because a remainder by the same constant often comes next.
    private readonly Dictionary<(int Value, long Divisor, ScalarType Type), VirtualRegister> quotients = new();
    private MachineBlock current;
    private int sourceOffset;
    private int outgoingArgumentSize;
    private int returnBufferSize;
    private VirtualRegister? returnAddress;

    private InstructionSelector(MirFunction function)
    {
        this.function = function;
        sourceOffset = function.SourceOffset;
        mirBlocks = function.Blocks.ToDictionary(block => block.Id);
        foreach (var leaf in function.ParameterTypes.SelectMany(type => type.Leaves))
            registers.Add(registers.Count, CreateRegister(leaf.Type));
        if (function.Dictionary is int dictionary)
            registers.Add(dictionary, CreateRegister(ScalarType.Long));
        foreach (var block in function.Blocks)
        {
            entryBlocks.Add(block.Id, CreateBlock().Id);
            ScanValues(block);
        }
        foreach (var value in symbols.Keys.Where(value => useCounts.GetValueOrDefault(value) != accessCounts.GetValueOrDefault(value)).ToArray())
            symbols.Remove(value);
        current = blocks[0];
    }

    public static MachineFunction Select(MirFunction function) => new InstructionSelector(function).Select();

    private MachineFunction Select()
    {
        SelectParameters();
        foreach (var block in function.Blocks)
        {
            current = blocks[entryBlocks[block.Id]];
            SelectBlock(block);
        }
        return new MachineFunction(
            function.Symbol,
            BlockOrder.Find(blocks),
            registerTypes,
            outgoingArgumentSize,
            returnBufferSize,
            function.SourceOffset) { Variables = function.Variables };
    }

    private void SelectParameters()
    {
        var (locations, _) = CallingConvention.Locate(function.ParameterTypes, function.ReturnType);
        var moves = new List<MachineMove>();
        if (CallingConvention.ReturnsInMemory(function.ReturnType))
        {
            returnAddress = CreateRegister(ScalarType.Long);
            moves.Add(new MachineMove(returnAddress, new FixedRegister(PhysicalRegister.Rdi), Is64Bit: true));
        }

        if (function.Dictionary is int dictionary)
            moves.Add(new MachineMove(registers[dictionary], Hidden, Is64Bit: true));

        // Everything must leave the argument registers before anything else is computed.
        var unpacking = new List<Action>();
        var firstValue = 0;
        for (var index = 0; index < function.ParameterTypes.Count; index++)
        {
            var type = function.ParameterTypes[index];
            var destinations = Enumerable.Range(firstValue, type.Leaves.Count).Select(value => registers[value]).ToArray();
            firstValue += destinations.Length;
            if (locations[index].StackOffset is int offset)
            {
                var area = new MachineAddress(new FrameBase(FrameArea.IncomingArguments), null, 1, offset);
                unpacking.Add(() => LoadLeaves(area, type, destinations));
            }
            else
            {
                unpacking.Add(ReceiveInRegisters(type, locations[index].Registers, destinations, moves, function.IsCallback));
            }
        }
        EmitParallelMove(moves);
        foreach (var unpack in unpacking)
            unpack();
    }

    /// <summary>
    /// Adds the moves that take a value out of its registers and returns the work of splitting
    /// packed eightbytes into scalars, to be run after those moves.
    /// </summary>
    /// <param name="isFromC">Whether C code supplies the value, which leaves the rest of the register undefined.</param>
    private Action ReceiveInRegisters(
        AvaType type,
        IReadOnlyList<PhysicalRegister> sources,
        IReadOnlyList<VirtualRegister> destinations,
        List<MachineMove> moves,
        bool isFromC)
    {
        var isUndefinedAbove = isFromC && type.Size < 8 && type.Primitive?.IsFloat() != true;
        if (type is not AggregateType and not SliceType && !isUndefinedAbove)
        {
            for (var index = 0; index < destinations.Count; index++)
                moves.Add(new MachineMove(destinations[index], new FixedRegister(sources[index]), type.Leaves[index].Type.Is64Bit()));
            return () => { };
        }

        var packed = sources.Select((_, eightbyte) => CreateRegister(EightbyteType(type, eightbyte))).ToArray();
        for (var index = 0; index < packed.Length; index++)
            moves.Add(new MachineMove(packed[index], new FixedRegister(sources[index]), Is64Bit: true));
        return () =>
        {
            for (var index = 0; index < destinations.Count; index++)
                Unpack(packed[type.Leaves[index].Offset / 8], type.Leaves[index], destinations[index]);
        };
    }

    private void Unpack(VirtualRegister packed, Leaf leaf, VirtualRegister destination)
    {
        if (leaf.Type.Is64Bit())
        {
            Emit(new MachineMove(destination, packed, Is64Bit: true));
            return;
        }
        var source = packed;
        if (leaf.Offset % 8 != 0)
        {
            source = CreateRegister(ScalarType.Long);
            Emit(new MachineMove(source, packed, Is64Bit: true));
            Emit(new MachineBinary(
                MachineBinaryOperator.ShiftRightLogical, source, new Immediate(leaf.Offset % 8 * 8), Is64Bit: true));
        }
        if (leaf.Type.Size() == 4)
            Emit(new MachineMove(destination, source, Is64Bit: false));
        else
            Emit(new MachineExtend(destination, source, leaf.Type.Size(), !leaf.Type.IsUnsigned()));
    }

    /// <summary>A reference fills its eightbyte, so an eightbyte is either a reference or plain bits.</summary>
    private static ScalarType EightbyteType(AvaType type, int eightbyte) =>
        type.Leaves.Any(leaf => leaf.Type == ScalarType.Reference && leaf.Offset == eightbyte * 8)
            ? ScalarType.Reference : ScalarType.Long;

    /// <summary>Builds the register image of a value, one operand per eightbyte, with zeroed padding.</summary>
    private IReadOnlyList<MachineOperand> Pack(AvaType type, IReadOnlyList<int> values)
    {
        if (type is not AggregateType and not SliceType)
            return values.Select(Use).ToArray();

        var packed = new List<MachineOperand>();
        for (var eightbyte = 0; eightbyte < CallingConvention.EightbyteCount(type); eightbyte++)
        {
            var constantBits = 0UL;
            VirtualRegister? result = null;
            foreach (var (leaf, value) in type.Leaves.Zip(values).Where(pair => pair.First.Offset / 8 == eightbyte))
            {
                var size = leaf.Type.Size();
                var shift = leaf.Offset % 8 * 8;
                if (constants.TryGetValue(value, out var constant))
                {
                    constantBits |= (unchecked((ulong)constant.Value) & (ulong.MaxValue >> (64 - size * 8))) << shift;
                    continue;
                }

                var part = CreateRegister(EightbyteType(type, eightbyte));
                if (size == 8)
                    Emit(new MachineMove(part, registers[value], Is64Bit: true));
                else
                    Emit(new MachineExtend(part, registers[value], size, IsSigned: false));
                if (shift != 0)
                    Emit(new MachineBinary(MachineBinaryOperator.ShiftLeft, part, new Immediate(shift), Is64Bit: true));
                if (result is null)
                    result = part;
                else
                    Emit(new MachineBinary(MachineBinaryOperator.Or, result, part, Is64Bit: true));
            }

            var bits = new Immediate(unchecked((long)constantBits));
            if (result is null)
            {
                packed.Add(bits);
                continue;
            }
            if (constantBits != 0)
            {
                var operand = AsRegisterOrImmediate32(bits, ScalarType.Long);
                Emit(new MachineBinary(MachineBinaryOperator.Or, result, operand, Is64Bit: true));
            }
            packed.Add(result);
        }
        return packed;
    }

    private void LoadLeaves(MachineAddress address, AvaType type, IReadOnlyList<VirtualRegister> destinations)
    {
        foreach (var (leaf, destination) in type.Leaves.Zip(destinations))
            Emit(new MachineLoad(destination, address with { Displacement = address.Displacement + leaf.Offset }, leaf.Type));
    }

    private void StoreLeaves(MachineAddress address, AvaType type, IReadOnlyList<int> values)
    {
        foreach (var (leaf, value) in type.Leaves.Zip(values))
        {
            // Small scalar arguments are passed extended to 32 bits, but fields keep their size.
            var storedType = type.Primitive is { } scalar && scalar.Size() < 4 ? ScalarType.Int : leaf.Type;
            Emit(new MachineStore(address with { Displacement = address.Displacement + leaf.Offset }, Use(value), storedType));
        }
    }

    private void SelectBlock(MirBasicBlock block)
    {
        var test = FindBranchTest(block);
        FindWidenings(block);
        FindFoldedLoads(block, test);
        quotients.Clear();
        foreach (var located in block.Instructions)
        {
            sourceOffset = located.SourceOffset;
            if (located.Instruction is MirPanic panic)
            {
                Terminate(new MachinePanic(panic.Kind));
                return;
            }
            if (!branchTests.Contains(located.Instruction))
                SelectInstruction(located.Instruction);
        }

        sourceOffset = block.TerminatorOffset;
        switch (block.Terminator)
        {
            case MirGoto goTo:
                EmitEdgeMoves(block.Id, goTo.Target);
                Terminate(new MachineJump(entryBlocks[goTo.Target]));
                break;
            case MirBranch branch:
                SelectBranch(block.Id, branch, test!);
                break;
            case MirReturn returnStatement:
                SelectReturn(returnStatement);
                break;
            default:
                throw new InvalidOperationException($"Unknown MIR terminator {block.Terminator.GetType().Name}.");
        }
    }

    private void SelectReturn(MirReturn returnStatement)
    {
        var type = function.ReturnType;
        if (returnAddress is not null)
        {
            // The caller gets the address back in rax. Having it there first saves loading it for every store if it was spilled.
            Emit(new MachineMove(Rax, returnAddress, Is64Bit: true));
            StoreLeaves(new MachineAddress(Rax, null, 1, 0), type, returnStatement.Values);
        }
        else
        {
            var is64Bit = type.Primitive?.Is64Bit() ?? true;
            EmitParallelMove(Pack(type, returnStatement.Values)
                .Zip(CallingConvention.ReturnRegisters(type))
                .Select(pair => new MachineMove(new FixedRegister(pair.Second), pair.First, is64Bit))
                .ToArray());
        }
        Terminate(new MachineReturn());
    }

    /// <summary>What a branch depends on, without the comparison that nothing else uses and any negations before it.</summary>
    /// <param name="Comparison">Null to go by a value.</param>
    private sealed record BranchTest(int Value, MirBinary? Comparison, bool IsNegated);

    /// <summary>
    /// Finds what the block's branch can do itself, and adds it to <see cref="branchTests"/>. Nothing moves over a call,
    /// which operands would have to survive.
    /// </summary>
    private BranchTest? FindBranchTest(MirBasicBlock block)
    {
        branchTests.Clear();
        if (block.Terminator is not MirBranch { Condition: var value })
            return null;
        var isNegated = false;
        for (var index = block.Instructions.Count - 1; index >= 0 && useCounts[value] == 1; index--)
        {
            switch (block.Instructions[index].Instruction)
            {
                case MirUnary { Operator: MirUnaryOperator.Not } negation when negation.Destination == value:
                    branchTests.Add(negation);
                    (value, isNegated) = (negation.Operand, !isNegated);
                    break;
                case MirBinary comparison when comparison.Destination == value && MirValues.IsComparison(comparison.Operator):
                    branchTests.Add(comparison);
                    return new BranchTest(value, comparison, isNegated);
                case MirCall:
                    return new BranchTest(value, null, isNegated);
            }
        }
        return new BranchTest(value, null, isNegated);
    }

    private void SelectBranch(int blockId, MirBranch branch, BranchTest test)
    {
        // With floating-point numbers, the opposite of a comparison is not another one.
        if (test.IsNegated)
            branch = branch with { TrueTarget = branch.FalseTarget, FalseTarget = branch.TrueTarget };
        if (constants.TryGetValue(test.Value, out var constant))
        {
            var target = constant.Value != 0 ? branch.TrueTarget : branch.FalseTarget;
            EmitEdgeMoves(blockId, target);
            Terminate(new MachineJump(entryBlocks[target]));
            return;
        }

        var condition = MachineCondition.NotEqual;
        if (test.Comparison is not null)
            condition = SelectComparison(test.Comparison);
        else if (foldedLoads.TryGetValue(test.Value, out var load))
            Emit(new MachineCompareBool(SelectAddress(load.Address)));
        else
            Emit(new MachineCompare(Use(test.Value), Zero, Is64Bit: false));

        var origin = current;
        var trueTarget = CreateEdge(blockId, branch.TrueTarget);
        var falseTarget = CreateEdge(blockId, branch.FalseTarget);
        current = origin;
        Terminate(new MachineBranch(condition, trueTarget, falseTarget));
    }

    /// <summary>Gives a branch edge its own block when the target has φ-nodes to fill in.</summary>
    private int CreateEdge(int predecessor, int target)
    {
        if (mirBlocks[target].Phis.Count == 0)
            return entryBlocks[target];
        current = CreateBlock();
        var id = current.Id;
        EmitEdgeMoves(predecessor, target);
        Terminate(new MachineJump(entryBlocks[target]));
        return id;
    }

    private void EmitEdgeMoves(int predecessor, int target)
    {
        var moves = new List<MachineMove>();
        foreach (var phi in mirBlocks[target].Phis)
        {
            if (!phi.Sources.TryGetValue(predecessor, out var source))
                throw new InvalidOperationException($"Missing φ operand from block {predecessor} to {target}.");
            moves.Add(new MachineMove(registers[phi.Destination], Use(source), phi.Type.Is64Bit()));
        }
        EmitParallelMove(moves);
    }

    private void SelectInstruction(MirInstruction instruction)
    {
        switch (instruction)
        {
            case MirConstant:
                break;
            case MirConversion conversion:
                if (!widenedLoads.ContainsKey(conversion.Operand) && !narrowIndexes.ContainsKey(conversion.Destination))
                    SelectConversion(conversion);
                break;
            case MirUnary { OperandType: ScalarType.Float or ScalarType.Double } unary:
                Emit(new MachineMove(registers[unary.Destination], Use(unary.Operand), unary.OperandType.Is64Bit()));
                Emit(new MachineFloatNegate(registers[unary.Destination], unary.OperandType));
                break;
            case MirUnary unary:
            {
                var is64Bit = unary.OperandType.Is64Bit();
                var destination = registers[unary.Destination];
                Emit(new MachineMove(destination, Use(unary.Operand), is64Bit));
                if (unary.Operator == MirUnaryOperator.Not)
                {
                    Emit(new MachineBinary(MachineBinaryOperator.Xor, destination, new Immediate(1), is64Bit));
                    break;
                }
                Emit(new MachineNegate(destination, is64Bit));
                if (!unary.IsUnchecked)
                    Emit(new MachinePanicIf(MachineCondition.Overflow, PanicKind.Overflow));
                break;
            }
            case MirBinary binary when MirValues.IsComparison(binary.Operator):
            {
                var condition = SelectComparison(binary);
                Emit(new MachineSet(condition, registers[binary.Destination]));
                break;
            }
            case MirBinary { OperandType: ScalarType.Float or ScalarType.Double } binary:
                SelectFloatArithmetic(binary);
                break;
            case MirBinary { Operator: MirBinaryOperator.Divide or MirBinaryOperator.Remainder } division:
                SelectDivision(division);
                break;
            case MirBinary binary:
                SelectArithmetic(binary);
                break;
            case MirBoundsCheck check:
            {
                var condition = check.IsInclusive ? MachineCondition.Above : MachineCondition.AboveEqual;
                Emit(new MachinePanicIf(EmitCompare(check.Index, check.Limit, check.Type, condition), check.Kind));
                break;
            }
            case MirScale scale:
                Emit(new MachineMove(registers[scale.Destination], Use(scale.Index), Is64Bit: true));
                EmitMultiply(registers[scale.Destination], new Immediate(scale.Factor), is64Bit: true);
                break;
            case MirLoad folded when foldedLoads.ContainsKey(folded.Destination):
                break;
            case MirLoad load when widenedLoads.TryGetValue(load.Destination, out var widening):
                Emit(new MachineLoad(
                    registers[widening.Destination],
                    SelectAddress(load.Address),
                    load.Type.Size() == 4 ? widening.SourceType : load.Type,
                    IsWidened: true));
                break;
            case MirLoad load:
                Emit(new MachineLoad(registers[load.Destination], SelectAddress(load.Address), load.Type));
                break;
            case MirStore store:
            {
                var address = SelectAddress(store.Address);
                var value = Use(store.Value);
                Emit(new MachineStore(address, value, store.Type));
                // The only constant reference is null, which the collector need not find.
                if (store.Type == ScalarType.Reference && value is not Immediate && !store.IsStatic)
                    Emit(new MachineWriteBarrier(address));
                break;
            }
            case MirSetVariable set:
                Emit(new MachineStore(new MachineAddress(new FrameBase(FrameArea.Variables), null, 1, set.Offset), Use(set.Value), set.Type));
                break;
            case MirAllocateObject allocation:
                Emit(new MachineAllocateObject(Use(allocation.TypeIndex), allocation.Type.ObjectSize));
                Emit(new MachineMove(registers[allocation.Destination], Rax, Is64Bit: true));
                break;
            case MirAllocateArray allocation:
                Emit(new MachineMove(Rax, Use(allocation.Length), Is64Bit: true));
                Emit(new MachineAllocateArray(Use(allocation.TypeIndex)));
                Emit(new MachineMove(registers[allocation.Destination], Rax, Is64Bit: true));
                break;
            case MirSymbolAddress address when symbols.ContainsKey(address.Destination):
                break;
            case MirSymbolAddress address:
                Emit(new MachineSymbolAddress(registers[address.Destination], address.Symbol));
                break;
            case MirOverlay overlay:
            {
                // The buffer is otherwise used only right after a call.
                returnBufferSize = Math.Max(returnBufferSize, overlay.Size);
                var buffer = new MachineAddress(new FrameBase(FrameArea.ReturnBuffer), null, 1, 0);
                foreach (var (leaf, value) in overlay.Stores)
                    Emit(new MachineStore(buffer with { Displacement = leaf.Offset }, Use(value), leaf.Type));
                foreach (var (leaf, destination) in overlay.Loads)
                    Emit(new MachineLoad(registers[destination], buffer with { Displacement = leaf.Offset }, leaf.Type));
                break;
            }
            case MirSafepoint:
                Emit(new MachineSafepoint());
                break;
            case MirCall call:
                SelectCall(call);
                break;
            default:
                throw new InvalidOperationException($"Unknown MIR instruction {instruction.GetType().Name}.");
        }
    }

    private MachineAddress SelectAddress(MirAddress address)
    {
        MachineOperand start = symbols.TryGetValue(address.Base, out var symbol) ? new SymbolBase(symbol) : UseRegister(address.Base, ScalarType.Long);
        if (address.Index is int fixedIndex && constants.TryGetValue(fixedIndex, out var constant))
        {
            var displacement = (Int128)constant.Value * address.Scale + address.Displacement;
            if (displacement >= int.MinValue && displacement <= int.MaxValue)
                return new MachineAddress(start, null, 1, (int)displacement);
        }
        var isNarrow = narrowIndexes.TryGetValue(address.Index ?? -1, out var narrow);
        var index = isNarrow ? registers[narrow] : address.Index is int value ? UseRegister(value, ScalarType.Long) : null;
        return new MachineAddress(start, index, address.Scale, address.Displacement, isNarrow);
    }

    /// <summary>Finds the conversions from 32 to 64 bits that other instructions in the block can do as well.</summary>
    private void FindWidenings(MirBasicBlock block)
    {
        widenedLoads.Clear();
        narrowIndexes.Clear();
        var loads = new Dictionary<int, MirLoad>();
        var indexCounts = new Dictionary<int, int>();
        foreach (var (instruction, _) in block.Instructions)
        {
            if (instruction is MirLoad { Address.Index: int loaded })
                indexCounts[loaded] = indexCounts.GetValueOrDefault(loaded) + 1;
            else if (instruction is MirStore { Address.Index: int stored })
                indexCounts[stored] = indexCounts.GetValueOrDefault(stored) + 1;
        }
        foreach (var (instruction, _) in block.Instructions)
        {
            if (instruction is MirLoad load && load.Type.IsInteger() && !load.Type.Is64Bit())
                loads.Add(load.Destination, load);
            if (instruction is not MirConversion { SourceType: var source, TargetType: var target } conversion || !source.IsInteger() || source.Is64Bit() ||
                !target.IsInteger() || !target.Is64Bit() || constants.ContainsKey(conversion.Operand))
                continue;
            var canPanic = !source.IsUnsigned() && target.IsUnsigned() && !conversion.IsUnchecked;
            if (source.IsUnsigned() && useCounts.GetValueOrDefault(conversion.Destination) == indexCounts.GetValueOrDefault(conversion.Destination))
                narrowIndexes.Add(conversion.Destination, conversion.Operand);
            else if (!canPanic && useCounts[conversion.Operand] == 1 && loads.TryGetValue(conversion.Operand, out var widened) &&
                (widened.Type.Size() == 4 || widened.Type.IsUnsigned() || !source.IsUnsigned()))
                widenedLoads.Add(conversion.Operand, conversion);
        }
    }

    /// <summary>
    /// Finds loads whose only user can read memory itself. Nothing between the two may change what is there, and neither
    /// may the collector move it.
    /// </summary>
    private void FindFoldedLoads(MirBasicBlock block, BranchTest? test)
    {
        foldedLoads.Clear();
        var loads = new Dictionary<int, MirLoad>();
        foreach (var (instruction, _) in block.Instructions)
        {
            switch (instruction)
            {
                case MirLoad { Memory: not MirMemory.Shared } load when useCounts.GetValueOrDefault(load.Destination) == 1:
                    loads.Add(load.Destination, load);
                    break;
                case MirStore or MirCall or MirSafepoint or MirAllocateObject or MirAllocateArray or MirOverlay:
                    loads.Clear();
                    break;
                case MirBoundsCheck check:
                    _ = Fold(check.Limit, check.Type) || Fold(check.Index, check.Type);
                    break;
                case MirBinary binary when !branchTests.Contains(binary):
                    FoldOperand(binary);
                    break;
            }
        }
        if (test is { Comparison: { } comparison })
            FoldOperand(comparison);
        else if (test is not null && loads.TryGetValue(test.Value, out var condition) && condition.Type == ScalarType.Bool)
            foldedLoads.Add(test.Value, condition);

        void FoldOperand(MirBinary binary)
        {
            // Many checked products of unsigned numbers and all divisions need their operands in registers.
            var type = binary.OperandType;
            if (!type.IsFloat() && binary.Operator is MirBinaryOperator.Divide or MirBinaryOperator.Remainder or MirBinaryOperator.ShiftLeft or MirBinaryOperator.ShiftRight ||
                binary.Operator == MirBinaryOperator.Multiply && type.IsUnsigned() && !binary.IsUnchecked)
                return;
            if (type.IsFloat() && MirValues.IsComparison(binary.Operator) && binary.Operator is not (MirBinaryOperator.Equal or MirBinaryOperator.NotEqual))
            {
                // Only the second operand can be in memory, and which one that is does not depend on where they are.
                Fold(IsSwapped(binary) ? binary.Left : binary.Right, type);
                return;
            }
            if (!Fold(binary.Right, type) && CanSwap(binary) && !constants.ContainsKey(binary.Right))
                Fold(binary.Left, type);
        }

        bool Fold(int value, ScalarType type) => type.Size() >= 4 && loads.TryGetValue(value, out var load) && load.Type.Size() == type.Size() &&
            load.Type.IsFloat() == type.IsFloat() && foldedLoads.TryAdd(value, load);
    }

    /// <summary>Whether the operands can change places, for a comparison together with its operator.</summary>
    private static bool CanSwap(MirBinary binary) => MirValues.IsComparison(binary.Operator) || binary.Operator
        is MirBinaryOperator.Add
        or MirBinaryOperator.Multiply
        or MirBinaryOperator.And
        or MirBinaryOperator.Or
        or MirBinaryOperator.Xor;

    private void SelectFloatArithmetic(MirBinary binary)
    {
        var type = binary.OperandType;
        var operation = binary.Operator switch
        {
            MirBinaryOperator.Add => MachineFloatOperator.Add,
            MirBinaryOperator.Subtract => MachineFloatOperator.Subtract,
            MirBinaryOperator.Multiply => MachineFloatOperator.Multiply,
            MirBinaryOperator.Divide => MachineFloatOperator.Divide,
            _ => throw new InvalidOperationException($"{binary.Operator} is not defined for floating-point numbers."),
        };
        var (left, right) = foldedLoads.ContainsKey(binary.Left) ? (binary.Right, binary.Left) : (binary.Left, binary.Right);
        var operand = UseOperand(right);
        Emit(new MachineMove(registers[binary.Destination], Use(left), type.Is64Bit()));
        Emit(new MachineFloatBinary(operation, registers[binary.Destination], operand, type));
    }

    private void SelectArithmetic(MirBinary binary)
    {
        var type = binary.OperandType;
        var is64Bit = type.Is64Bit();
        var destination = registers[binary.Destination];

        if (binary.Operator == MirBinaryOperator.Multiply && type.IsUnsigned() && !binary.IsUnchecked)
        {
            // imul only reports signed overflow, so unsigned products need the widening form.
            var factor = UseRegister(binary.Right, type);
            Emit(new MachineMove(Rax, Use(binary.Left), is64Bit));
            Emit(new MachineUnsignedMultiply(factor, is64Bit));
            Emit(new MachinePanicIf(MachineCondition.Overflow, PanicKind.Overflow));
            Emit(new MachineMove(destination, Rax, is64Bit));
            return;
        }

        var operation = binary.Operator switch
        {
            MirBinaryOperator.Add => MachineBinaryOperator.Add,
            MirBinaryOperator.Subtract => MachineBinaryOperator.Subtract,
            MirBinaryOperator.Multiply => MachineBinaryOperator.SignedMultiply,
            MirBinaryOperator.And => MachineBinaryOperator.And,
            MirBinaryOperator.Or => MachineBinaryOperator.Or,
            MirBinaryOperator.Xor => MachineBinaryOperator.Xor,
            MirBinaryOperator.ShiftLeft => MachineBinaryOperator.ShiftLeft,
            MirBinaryOperator.ShiftRight when type.IsUnsigned() => MachineBinaryOperator.ShiftRightLogical,
            MirBinaryOperator.ShiftRight => MachineBinaryOperator.ShiftRightArithmetic,
            _ => throw new InvalidOperationException($"Unknown MIR binary operator {binary.Operator}."),
        };
        var isShift = binary.Operator is MirBinaryOperator.ShiftLeft or MirBinaryOperator.ShiftRight;
        var (left, right) = foldedLoads.ContainsKey(binary.Left) ? (binary.Right, binary.Left) : (binary.Left, binary.Right);
        var operand = AsRegisterOrImmediate32(UseOperand(right), isShift ? ScalarType.Int : type);
        if (isShift && operand is Immediate count) // The processor also ignores the upper bits of a count.
            operand = new Immediate(count.Value & (is64Bit ? 63 : 31));
        Emit(new MachineMove(destination, Use(left), is64Bit));
        if (operation == MachineBinaryOperator.SignedMultiply && binary.IsUnchecked)
        {
            EmitMultiply(destination, operand, is64Bit);
            return;
        }
        Emit(new MachineBinary(operation, destination, operand, is64Bit));
        if (binary.IsUnchecked || binary.Operator is not (MirBinaryOperator.Add or MirBinaryOperator.Subtract or MirBinaryOperator.Multiply))
            return;
        Emit(new MachinePanicIf(
            type.IsUnsigned() ? MachineCondition.Carry : MachineCondition.Overflow,
            PanicKind.Overflow));
    }

    /// <summary>Without regard to overflow, of which a shift does not tell.</summary>
    private void EmitMultiply(VirtualRegister destination, MachineOperand factor, bool is64Bit)
    {
        if (factor is Immediate { Value: > 0 and var value } && BitOperations.IsPow2(value))
            Emit(new MachineBinary(MachineBinaryOperator.ShiftLeft, destination, new Immediate(BitOperations.Log2((ulong)value)), is64Bit));
        else
            Emit(new MachineBinary(MachineBinaryOperator.SignedMultiply, destination, factor, is64Bit));
    }

    /// <summary>Divides by a constant that is larger than 1.</summary>
    private void SelectConstantDivision(MirBinary division, long divisor)
    {
        var type = division.OperandType;
        var is64Bit = type.Is64Bit();
        var destination = registers[division.Destination];
        var isPowerOfTwo = BitOperations.IsPow2(divisor);
        if (division.Operator == MirBinaryOperator.Remainder && isPowerOfTwo && type.IsUnsigned())
        {
            var mask = AsRegisterOrImmediate32(new Immediate(divisor - 1), type);
            Emit(new MachineMove(destination, Use(division.Left), is64Bit));
            Emit(new MachineBinary(MachineBinaryOperator.And, destination, mask, is64Bit));
            return;
        }

        if (!quotients.TryGetValue((division.Left, divisor, type), out var quotient))
        {
            quotient = isPowerOfTwo ? DivideByPowerOfTwo(division.Left, BitOperations.Log2((ulong)divisor), type)
                : type.IsUnsigned() ? is64Bit ? DivideULong(registers[division.Left], (ulong)divisor, ulong.MaxValue) : DivideUInt(registers[division.Left], (uint)divisor)
                : is64Bit ? DivideLong(registers[division.Left], (ulong)divisor) : DivideInt(registers[division.Left], (int)divisor);
            quotients.Add((division.Left, divisor, type), quotient);
        }
        if (division.Operator == MirBinaryOperator.Divide)
        {
            Emit(new MachineMove(destination, quotient, is64Bit));
            return;
        }
        var product = Copy(quotient, type);
        EmitMultiply(product, AsRegisterOrImmediate32(new Immediate(divisor), type), is64Bit);
        Emit(new MachineMove(destination, registers[division.Left], is64Bit));
        Emit(new MachineBinary(MachineBinaryOperator.Subtract, destination, product, is64Bit));
    }

    private VirtualRegister DivideByPowerOfTwo(int value, int shift, ScalarType type)
    {
        var is64Bit = type.Is64Bit();
        var result = Copy(registers[value], type);
        if (type.IsUnsigned())
        {
            Emit(new MachineBinary(MachineBinaryOperator.ShiftRightLogical, result, new Immediate(shift), is64Bit));
            return result;
        }

        // Shifting rounds down. Adding the divisor minus one to negative numbers first makes that up.
        var width = is64Bit ? 64 : 32;
        Emit(new MachineBinary(MachineBinaryOperator.ShiftRightArithmetic, result, new Immediate(width - 1), is64Bit));
        Emit(new MachineBinary(MachineBinaryOperator.ShiftRightLogical, result, new Immediate(width - shift), is64Bit));
        Emit(new MachineBinary(MachineBinaryOperator.Add, result, registers[value], is64Bit));
        Emit(new MachineBinary(MachineBinaryOperator.ShiftRightArithmetic, result, new Immediate(shift), is64Bit));
        return result;
    }

    private VirtualRegister DivideInt(VirtualRegister value, int divisor)
    {
        var (factor, shift) = ConstantDivision.ForInt(divisor);

        // Holds 64 bits until the last calculation, which only uses the lower half.
        var result = CreateRegister(ScalarType.Int);
        var multiplier = AsRegisterOrImmediate32(new Immediate(factor), ScalarType.Long);
        Emit(new MachineExtend(result, value, SourceSize: 4, IsSigned: true));
        Emit(new MachineBinary(MachineBinaryOperator.SignedMultiply, result, multiplier, Is64Bit: true));
        Emit(new MachineBinary(MachineBinaryOperator.ShiftRightArithmetic, result, new Immediate(shift), Is64Bit: true));
        var sign = Copy(value, ScalarType.Int);
        Emit(new MachineBinary(MachineBinaryOperator.ShiftRightLogical, sign, new Immediate(31), Is64Bit: false));
        Emit(new MachineBinary(MachineBinaryOperator.Add, result, sign, Is64Bit: false));
        return result;
    }

    private VirtualRegister DivideUInt(VirtualRegister value, uint divisor)
    {
        var multiplier = Materialize(new Immediate(unchecked((long)ConstantDivision.ForUInt(divisor))), ScalarType.Long);
        Emit(new MachineMove(Rax, value, Is64Bit: false));
        Emit(new MachineUnsignedMultiply(multiplier, Is64Bit: true));
        var result = CreateRegister(ScalarType.UInt);
        Emit(new MachineMove(result, Rdx, Is64Bit: false));
        return result;
    }

    private VirtualRegister DivideULong(VirtualRegister value, ulong divisor, ulong maximum)
    {
        var (factor, shift, isBitMissing) = ConstantDivision.ForULong(divisor, maximum);
        var multiplier = Materialize(new Immediate(unchecked((long)factor)), ScalarType.Long);
        Emit(new MachineMove(Rax, value, Is64Bit: true));
        Emit(new MachineUnsignedMultiply(multiplier, Is64Bit: true));
        var upper = Copy(Rdx, ScalarType.ULong);
        var result = upper;
        if (isBitMissing)
        {
            result = Copy(value, ScalarType.ULong);
            Emit(new MachineBinary(MachineBinaryOperator.Subtract, result, upper, Is64Bit: true));
            Emit(new MachineBinary(MachineBinaryOperator.ShiftRightLogical, result, new Immediate(1), Is64Bit: true));
            Emit(new MachineBinary(MachineBinaryOperator.Add, result, upper, Is64Bit: true));
        }
        if (shift != 0)
            Emit(new MachineBinary(MachineBinaryOperator.ShiftRightLogical, result, new Immediate(shift), Is64Bit: true));
        return result;
    }

    /// <summary>Divides without the sign and then puts it back. Subtracting -1 after inverting all bits negates a number.</summary>
    private VirtualRegister DivideLong(VirtualRegister value, ulong divisor)
    {
        var sign = Copy(value, ScalarType.Long);
        Emit(new MachineBinary(MachineBinaryOperator.ShiftRightArithmetic, sign, new Immediate(63), Is64Bit: true));
        var magnitude = Copy(value, ScalarType.Long);
        Emit(new MachineBinary(MachineBinaryOperator.Xor, magnitude, sign, Is64Bit: true));
        Emit(new MachineBinary(MachineBinaryOperator.Subtract, magnitude, sign, Is64Bit: true));
        var result = DivideULong(magnitude, divisor, 1UL << 63);
        Emit(new MachineBinary(MachineBinaryOperator.Xor, result, sign, Is64Bit: true));
        Emit(new MachineBinary(MachineBinaryOperator.Subtract, result, sign, Is64Bit: true));
        return result;
    }

    private VirtualRegister Copy(MachineOperand source, ScalarType type)
    {
        var result = CreateRegister(type);
        Emit(new MachineMove(result, source, type.Is64Bit()));
        return result;
    }

    private void SelectDivision(MirBinary division)
    {
        var type = division.OperandType;
        var is64Bit = type.Is64Bit();
        if (constants.TryGetValue(division.Right, out var fixedDivisor) && !constants.ContainsKey(division.Left))
        {
            var number = is64Bit ? fixedDivisor.Value : type.IsUnsigned() ? unchecked((uint)fixedDivisor.Value) : unchecked((int)fixedDivisor.Value);
            if (number > 1)
            {
                SelectConstantDivision(division, number);
                return;
            }
        }

        var isRemainder = division.Operator == MirBinaryOperator.Remainder;
        var divisor = UseRegister(division.Right, type);
        var destination = registers[division.Destination];
        var constant = constants.GetValueOrDefault(division.Right);
        var mayBeZero = !division.IsUnchecked && (constant is null or { Value: 0 });
        var mayBeMinusOne = !division.IsUnchecked && !type.IsUnsigned() && (constant is null or { Value: -1 });
        var done = CreateBlock();

        if (mayBeZero)
        {
            Emit(new MachineCompare(divisor, Zero, is64Bit));
            if (isRemainder)
            {
                Emit(new MachinePanicIf(MachineCondition.Equal, PanicKind.RemainderByZero));
            }
            else
            {
                var zero = CreateBlock();
                BranchAndContinue(MachineCondition.Equal, zero);
                EmitInto(zero, () =>
                {
                    Emit(new MachineMove(destination, Zero, is64Bit));
                    Terminate(new MachineJump(done.Id));
                });
            }
        }

        if (mayBeMinusOne)
        {
            // MIN / -1 faults in hardware. Negation gives the same quotient and flags the overflow.
            var minusOne = CreateBlock();
            Emit(new MachineCompare(divisor, new Immediate(-1), is64Bit));
            BranchAndContinue(MachineCondition.Equal, minusOne);
            EmitInto(minusOne, () =>
            {
                Emit(new MachineMove(destination, Use(division.Left), is64Bit));
                Emit(new MachineNegate(destination, is64Bit));
                Emit(new MachinePanicIf(MachineCondition.Overflow, PanicKind.Overflow));
                if (isRemainder)
                    Emit(new MachineMove(destination, Zero, is64Bit));
                Terminate(new MachineJump(done.Id));
            });
        }

        Emit(new MachineMove(Rax, Use(division.Left), is64Bit));
        Emit(new MachineDivide(divisor, !type.IsUnsigned(), is64Bit));
        Emit(new MachineMove(destination, isRemainder ? Rdx : Rax, is64Bit));
        Terminate(new MachineJump(done.Id));
        current = done;
    }

    private void SelectConversion(MirConversion conversion)
    {
        var source = conversion.SourceType;
        var target = conversion.TargetType;
        if (source.IsFloat() || target.IsFloat())
        {
            Emit(new MachineFloatConvert(registers[conversion.Destination], UseRegister(conversion.Operand, source), target, source));
            return;
        }
        var is64Bit = source.Is64Bit();
        var (sourceMinimum, sourceMaximum) = source.IntegerRange();
        var (targetMinimum, targetMaximum) = target.IntegerRange();
        var operand = UseRegister(conversion.Operand, source);
        var destination = registers[conversion.Destination];

        if (conversion.IsUnchecked)
        {
            // Small types are always kept extended to 32 bits.
            if (target.Size() < 4)
            {
                Emit(new MachineExtend(destination, operand, target.Size(), !target.IsUnsigned()));
                return;
            }
        }
        else if (sourceMinimum < targetMinimum && sourceMaximum <= targetMaximum)
        {
            Emit(new MachineCompare(operand, Zero, is64Bit));
            Emit(new MachinePanicIf(MachineCondition.Negative, PanicKind.Overflow));
        }
        else if (sourceMaximum > targetMaximum)
        {
            // For an unsigned target, one unsigned comparison also rejects negative sources.
            var isSignedCheck = !source.IsUnsigned() && !target.IsUnsigned();
            if (isSignedCheck)
            {
                Emit(new MachineCompare(operand, new Immediate((long)targetMinimum), is64Bit));
                Emit(new MachinePanicIf(MachineCondition.Less, PanicKind.Overflow));
            }
            Emit(new MachineCompare(operand, AsRegisterOrImmediate32(new Immediate((long)targetMaximum), source), is64Bit));
            Emit(new MachinePanicIf(
                isSignedCheck ? MachineCondition.Greater : MachineCondition.Above,
                PanicKind.Overflow));
        }

        if (!is64Bit && target.Is64Bit())
            Emit(new MachineExtend(destination, operand, SourceSize: 4, !source.IsUnsigned()));
        else
            Emit(new MachineMove(destination, operand, target.Is64Bit()));
    }

    private void SelectCall(MirCall call)
    {
        var (locations, stackSize) = CallingConvention.Locate(call.Arguments.Select(argument => argument.Type), call.ReturnType);
        var returnBuffer = new MachineAddress(new FrameBase(FrameArea.ReturnBuffer), null, 1, 0);
        var returnsInMemory = CallingConvention.ReturnsInMemory(call.ReturnType);
        outgoingArgumentSize = Math.Max(outgoingArgumentSize, stackSize);

        // Values are packed first; the final parallel move is all that touches argument registers.
        var moves = new List<MachineMove>();
        if (returnsInMemory)
        {
            returnBufferSize = Math.Max(returnBufferSize, call.ReturnType.Size);
            var address = CreateRegister(ScalarType.Long);
            Emit(new MachineLoadAddress(address, returnBuffer));
            moves.Add(new MachineMove(new FixedRegister(PhysicalRegister.Rdi), address, Is64Bit: true));
        }
        foreach (var (argument, location) in call.Arguments.Zip(locations))
        {
            if (location.StackOffset is int offset)
            {
                var area = new MachineAddress(new FrameBase(FrameArea.OutgoingArguments), null, 1, offset);
                StoreLeaves(area, argument.Type, argument.Values);
                continue;
            }
            var is64Bit = argument.Type.Primitive?.Is64Bit() ?? true;
            foreach (var (register, value) in location.Registers.Zip(Pack(argument.Type, argument.Values)))
                moves.Add(new MachineMove(new FixedRegister(register), value, is64Bit));
        }
        if (call.Hidden is int hidden)
            moves.Add(new MachineMove(Hidden, Use(hidden), Is64Bit: true));
        var isForeign = call.Foreign != ForeignCall.None;
        if (isForeign)
            Emit(new MachineForeignCallStart());
        if (call.Foreign == ForeignCall.Blocking)
            Emit(new MachineRuntimeCall("ava_thread_leave"));
        EmitParallelMove(moves);
        Emit(isForeign ? new MachineForeignCall(call.Symbol!)
            : call.IsRuntimeCall ? new MachineRuntimeCall(call.Symbol!)
            : new MachineCall(call.Symbol));

        var destinations = call.Destinations.Select(value => registers[value]).ToArray();
        if (returnsInMemory)
        {
            LoadLeaves(returnBuffer, call.ReturnType, destinations);
        }
        else
        {
            var results = new List<MachineMove>();
            var sources = CallingConvention.ReturnRegisters(call.ReturnType);
            var unpack = ReceiveInRegisters(call.ReturnType, sources, destinations, results, isForeign);
            EmitParallelMove(results);
            unpack();
        }
        if (call.Foreign == ForeignCall.Blocking)
            Emit(new MachineRuntimeCall("ava_blocking_call_end"));
        if (isForeign)
            Emit(new MachineForeignCallEnd());
    }

    private MachineCondition SelectComparison(MirBinary comparison)
    {
        var type = comparison.OperandType;
        if (type.IsFloat())
            return SelectFloatComparison(comparison);
        var isUnsigned = type.IsUnsigned();
        return EmitCompare(comparison.Left, comparison.Right, type, comparison.Operator switch
        {
            MirBinaryOperator.Equal => MachineCondition.Equal,
            MirBinaryOperator.NotEqual => MachineCondition.NotEqual,
            MirBinaryOperator.Less => isUnsigned ? MachineCondition.Below : MachineCondition.Less,
            MirBinaryOperator.LessEqual => isUnsigned ? MachineCondition.BelowEqual : MachineCondition.LessEqual,
            MirBinaryOperator.Greater => isUnsigned ? MachineCondition.Above : MachineCondition.Greater,
            MirBinaryOperator.GreaterEqual => isUnsigned ? MachineCondition.AboveEqual : MachineCondition.GreaterEqual,
            _ => throw new InvalidOperationException($"{comparison.Operator} is not a comparison."),
        });
    }

    /// <summary>Compares values, and swaps them if only the first is a constant, which must be the second operand.</summary>
    /// <returns>The condition to test instead of the one between the values as they were.</returns>
    private MachineCondition EmitCompare(int left, int right, ScalarType type, MachineCondition condition)
    {
        if (constants.ContainsKey(left) && !constants.ContainsKey(right))
        {
            (left, right) = (right, left);
            condition = condition switch
            {
                MachineCondition.Less => MachineCondition.Greater,
                MachineCondition.LessEqual => MachineCondition.GreaterEqual,
                MachineCondition.Greater => MachineCondition.Less,
                MachineCondition.GreaterEqual => MachineCondition.LessEqual,
                MachineCondition.Below => MachineCondition.Above,
                MachineCondition.BelowEqual => MachineCondition.AboveEqual,
                MachineCondition.Above => MachineCondition.Below,
                MachineCondition.AboveEqual => MachineCondition.BelowEqual,
                _ => condition,
            };
        }
        var first = UseOperand(left);
        if (first is Immediate constant)
            first = Materialize(constant, type);
        Emit(new MachineCompare(first, AsRegisterOrImmediate32(UseOperand(right), type), type.Is64Bit()));
        return condition;
    }

    /// <summary>
    /// Whether to compare floating-point numbers the other way around. Only 'above' is false if one of them is not a number.
    /// </summary>
    private static bool IsSwapped(MirBinary comparison) => comparison.Operator is MirBinaryOperator.Less or MirBinaryOperator.LessEqual;

    private MachineCondition SelectFloatComparison(MirBinary comparison)
    {
        var type = comparison.OperandType;
        var isEquality = comparison.Operator is MirBinaryOperator.Equal or MirBinaryOperator.NotEqual;
        var isSwapped = isEquality ? foldedLoads.ContainsKey(comparison.Left) : IsSwapped(comparison);
        var left = UseRegister(isSwapped ? comparison.Right : comparison.Left, type);
        var right = UseOperand(isSwapped ? comparison.Left : comparison.Right);
        if (isEquality)
        {
            var result = CreateRegister(ScalarType.Int);
            Emit(new MachineFloatEqual(result, left, right, type, comparison.Operator == MirBinaryOperator.NotEqual));
            Emit(new MachineCompare(result, Zero, Is64Bit: false));
            return MachineCondition.NotEqual;
        }
        Emit(new MachineFloatCompare(left, right, type));
        return comparison.Operator is MirBinaryOperator.Less or MirBinaryOperator.Greater ? MachineCondition.Above : MachineCondition.AboveEqual;
    }

    /// <summary>Records constants, use counts, and a virtual register for every other value.</summary>
    private void ScanValues(MirBasicBlock block)
    {
        foreach (var phi in block.Phis)
        {
            if (!registers.ContainsKey(phi.Destination))
                registers.Add(phi.Destination, CreateRegister(phi.Type));
            foreach (var source in phi.Sources.Values)
                CountUse(source);
        }

        foreach (var (instruction, _) in block.Instructions)
        {
            if (instruction is MirConstant constant)
            {
                constants.Add(constant.Destination, new Immediate(constant.Type.Is64Bit()
                    ? unchecked((long)constant.Value)
                    : unchecked((int)constant.Value)));
                continue;
            }

            if (instruction is MirSymbolAddress symbol)
                symbols.Add(symbol.Destination, symbol.Symbol);
            if (((instruction as MirLoad)?.Address ?? (instruction as MirStore)?.Address) is { Index: null } address)
                accessCounts[address.Base] = accessCounts.GetValueOrDefault(address.Base) + 1;

            // Values that a paused function loads again have several definitions.
            foreach (var (value, type) in MirValues.Definitions(instruction).Where(definition => !registers.ContainsKey(definition.Value)))
                registers.Add(value, CreateRegister(type));
            foreach (var value in MirValues.Uses(instruction))
                CountUse(value);
        }
        foreach (var value in MirValues.Uses(block.Terminator))
            CountUse(value);
    }

    private void CountUse(int value) => useCounts[value] = useCounts.GetValueOrDefault(value) + 1;

    private MachineOperand Use(int value) =>
        constants.TryGetValue(value, out var constant) ? constant : registers[value];

    /// <summary>The same, or the memory that the value is loaded from, if this is what uses it.</summary>
    private MachineOperand UseOperand(int value) =>
        foldedLoads.TryGetValue(value, out var load) ? new MemoryOperand(SelectAddress(load.Address)) : Use(value);

    private MachineOperand UseRegister(int value, ScalarType type) => Use(value) switch
    {
        Immediate constant => Materialize(constant, type),
        var operand => operand,
    };

    /// <summary>Only moves can encode a 64-bit immediate.</summary>
    private MachineOperand AsRegisterOrImmediate32(MachineOperand operand, ScalarType type)
    {
        if (operand is not Immediate constant)
            return operand;
        if (!type.Is64Bit())
            return new Immediate(unchecked((int)constant.Value));
        return constant.Value is >= int.MinValue and <= int.MaxValue ? constant : Materialize(constant, type);
    }

    private VirtualRegister Materialize(Immediate constant, ScalarType type)
    {
        var register = CreateRegister(type);
        Emit(new MachineMove(register, constant, type.Is64Bit()));
        return register;
    }

    private VirtualRegister CreateRegister(ScalarType type)
    {
        registerTypes.Add(type);
        return new VirtualRegister(registerTypes.Count - 1);
    }

    private MachineBlock CreateBlock()
    {
        var block = new MachineBlock(blocks.Count);
        blocks.Add(block);
        return block;
    }

    private void Emit(MachineInstruction instruction) =>
        current.Instructions.Add(new LocatedMachineInstruction(instruction, sourceOffset));

    private void EmitParallelMove(IReadOnlyList<MachineMove> moves)
    {
        if (moves.Count != 0)
            Emit(new MachineParallelMove(moves));
    }

    private void EmitInto(MachineBlock block, Action emit)
    {
        var previous = current;
        current = block;
        emit();
        current = previous;
    }

    private void Terminate(MachineTerminator terminator)
    {
        current.Terminator = terminator;
        current.TerminatorOffset = sourceOffset;
    }

    private void BranchAndContinue(MachineCondition condition, MachineBlock target)
    {
        var next = CreateBlock();
        Terminate(new MachineBranch(condition, target.Id, next.Id));
        current = next;
    }
}
