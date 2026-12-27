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
        _ => [],
    };

    public static IEnumerable<int> Uses(MirTerminator terminator) => terminator switch
    {
        MirBranch branch => [branch.Condition],
        MirReturn returnStatement => returnStatement.Values,
        _ => [],
    };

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
