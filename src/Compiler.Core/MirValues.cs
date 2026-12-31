namespace Ava.Compiler;

/// <summary>Lists the values that MIR instructions define and use.</summary>
internal static class MirValues
{
    public static IEnumerable<(int Value, ScalarType Type)> Definitions(MirInstruction instruction) => instruction switch
    {
        MirConstant constant => [(constant.Destination, constant.Type)],
        MirUnary unary => [(unary.Destination, unary.OperandType)],
        MirConversion conversion => [(conversion.Destination, conversion.TargetType)],
        MirBinary binary => [(binary.Destination, IsComparison(binary.Operator) ? ScalarType.Bool : binary.OperandType)],
        MirCall call => call.Destinations.Zip(call.ReturnType.Leaves, (destination, leaf) => (destination, leaf.Type)),
        MirSymbolAddress address => [(address.Destination, address.Type)],
        MirAllocateObject allocation => [(allocation.Destination, ScalarType.Reference)],
        MirAllocateArray allocation => [(allocation.Destination, ScalarType.Reference)],
        MirScale scale => [(scale.Destination, ScalarType.Long)],
        MirLoad load => [(load.Destination, load.Type)],
        MirOverlay overlay => overlay.Loads.Select(load => (load.Destination, load.Leaf.Type)),
        _ => [],
    };

    /// <summary>The values used, once for each use.</summary>
    public static IEnumerable<int> Uses(MirInstruction instruction) => instruction switch
    {
        MirUnary unary => [unary.Operand],
        MirConversion conversion => [conversion.Operand],
        MirBinary binary => [binary.Left, binary.Right],
        MirCall call => [.. call.Arguments.SelectMany(argument => argument.Values), .. Optional(call.Hidden)],
        MirAllocateObject allocation => [allocation.TypeIndex],
        MirAllocateArray allocation => [allocation.Length, allocation.TypeIndex],
        MirBoundsCheck check => [check.Index, check.Limit],
        MirScale scale => [scale.Index],
        MirLoad load => Uses(load.Address),
        MirStore store => [.. Uses(store.Address), store.Value],
        MirOverlay overlay => overlay.Stores.Select(store => store.Value),
        MirSetVariable set => [set.Value],
        _ => [],
    };

    public static IEnumerable<int> Uses(MirTerminator terminator) => terminator switch
    {
        MirBranch branch => [branch.Condition],
        MirReturn returnStatement => returnStatement.Values,
        _ => [],
    };

    /// <summary>Uses other values instead. Its own results keep their numbers.</summary>
    public static MirInstruction ReplaceUses(MirInstruction instruction, Func<int, int> replace) => instruction switch
    {
        MirUnary unary => unary with { Operand = replace(unary.Operand) },
        MirConversion conversion => conversion with { Operand = replace(conversion.Operand) },
        MirBinary binary => binary with { Left = replace(binary.Left), Right = replace(binary.Right) },
        MirCall call => call with
        {
            Arguments = [.. call.Arguments.Select(argument => argument with { Values = [.. argument.Values.Select(replace)] })],
            Hidden = call.Hidden is int hidden ? replace(hidden) : null,
        },
        MirAllocateObject allocation => allocation with { TypeIndex = replace(allocation.TypeIndex) },
        MirAllocateArray allocation => allocation with { Length = replace(allocation.Length), TypeIndex = replace(allocation.TypeIndex) },
        MirBoundsCheck check => check with { Index = replace(check.Index), Limit = replace(check.Limit) },
        MirScale scale => scale with { Index = replace(scale.Index) },
        MirLoad load => load with { Address = ReplaceUses(load.Address, replace) },
        MirStore store => store with { Address = ReplaceUses(store.Address, replace), Value = replace(store.Value) },
        MirOverlay overlay => overlay with { Stores = [.. overlay.Stores.Select(store => (store.Leaf, replace(store.Value)))] },
        MirSetVariable set => set with { Value = replace(set.Value) },
        MirConstant or MirSymbolAddress or MirSafepoint or MirPanic => instruction,
        _ => throw new InvalidOperationException($"Unknown MIR instruction {instruction.GetType().Name}."),
    };

    /// <summary>Gives its results other numbers.</summary>
    public static MirInstruction ReplaceDefinitions(MirInstruction instruction, Func<int, int> replace) => instruction switch
    {
        MirConstant constant => constant with { Destination = replace(constant.Destination) },
        MirUnary unary => unary with { Destination = replace(unary.Destination) },
        MirConversion conversion => conversion with { Destination = replace(conversion.Destination) },
        MirBinary binary => binary with { Destination = replace(binary.Destination) },
        MirCall call => call with { Destinations = [.. call.Destinations.Select(replace)] },
        MirSymbolAddress address => address with { Destination = replace(address.Destination) },
        MirAllocateObject allocation => allocation with { Destination = replace(allocation.Destination) },
        MirAllocateArray allocation => allocation with { Destination = replace(allocation.Destination) },
        MirScale scale => scale with { Destination = replace(scale.Destination) },
        MirLoad load => load with { Destination = replace(load.Destination) },
        MirOverlay overlay => overlay with { Loads = [.. overlay.Loads.Select(load => (load.Leaf, replace(load.Destination)))] },
        MirStore or MirSetVariable or MirBoundsCheck or MirSafepoint or MirPanic => instruction,
        _ => throw new InvalidOperationException($"Unknown MIR instruction {instruction.GetType().Name}."),
    };

    /// <summary>Whether this calls Ava code, which can lead to the function that it is in.</summary>
    public static bool MayRecurse(MirInstruction instruction) =>
        instruction is MirCall { IsRuntimeCall: false, Foreign: ForeignCall.None };

    public static MirTerminator ReplaceUses(MirTerminator terminator, Func<int, int> replace) => terminator switch
    {
        MirBranch branch => branch with { Condition = replace(branch.Condition) },
        MirReturn returnStatement => new MirReturn([.. returnStatement.Values.Select(replace)]),
        _ => terminator,
    };

    /// <summary>Replaces the values that the block uses, also in its phis.</summary>
    public static MirBasicBlock ReplaceUses(MirBasicBlock block, Func<int, int> replace) => block with
    {
        Phis = [.. block.Phis.Select(phi => phi with { Sources = phi.Sources.ToDictionary(source => source.Key, source => replace(source.Value)) })],
        Instructions = [.. block.Instructions.Select(located => located with { Instruction = ReplaceUses(located.Instruction, replace) })],
        Terminator = ReplaceUses(block.Terminator, replace),
    };

    /// <summary>
    /// Whether ordinary memory can change here without a store in this function, or be read by others. That is also
    /// so in <see cref="MirFunction.Pauses"/>. A safepoint is no barrier, because what it moves stays the same.
    /// </summary>
    public static bool IsBarrier(MirInstruction instruction) =>
        instruction is MirCall or MirLoad { Memory: MirMemory.Shared } or MirStore { Memory: MirMemory.Shared };

    private static MirAddress ReplaceUses(MirAddress address, Func<int, int> replace) =>
        address with { Base = replace(address.Base), Index = address.Index is int index ? replace(index) : null };

    public static IEnumerable<int> Successors(MirTerminator terminator) => terminator switch
    {
        MirGoto jump => [jump.Target],
        MirBranch branch => [branch.TrueTarget, branch.FalseTarget],
        _ => [],
    };

    public static bool IsComparison(MirBinaryOperator operation) => operation
        is MirBinaryOperator.Equal
        or MirBinaryOperator.NotEqual
        or MirBinaryOperator.Less
        or MirBinaryOperator.LessEqual
        or MirBinaryOperator.Greater
        or MirBinaryOperator.GreaterEqual;

    private static IEnumerable<int> Uses(MirAddress address) => [address.Base, .. Optional(address.Index)];

    private static IEnumerable<int> Optional(int? value) => value is int used ? [used] : [];
}
