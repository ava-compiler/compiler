using System.Globalization;
using System.Numerics;

namespace Ava.Compiler.Tests;

internal static class ConstantFoldingTests
{
    private const ulong IntMinimum = 0xFFFFFFFF_80000000;
    private const ulong LongMinimum = 0x80000000_00000000;
    private const ulong DoubleNaN = 0xFFF80000_00000000;

    public static (string Name, Action Body)[] All =>
    [
        ("folding: integer arithmetic", () =>
        {
            CheckBinary(5, MirBinaryOperator.Add, 2, 3, ScalarType.Int);
            CheckBinary(Negative(-1), MirBinaryOperator.Subtract, 2, 3, ScalarType.Int);
            CheckBinary(0xFFFFFFFF, MirBinaryOperator.Multiply, 0xFFFF, 0x10001, ScalarType.UInt);
            CheckBinary(ulong.MaxValue, MirBinaryOperator.Multiply, uint.MaxValue, 0x1_00000001, ScalarType.ULong);
            CheckBinary(Negative(-3), MirBinaryOperator.Divide, Negative(-7), 2, ScalarType.Long);
            CheckBinary(Negative(-1), MirBinaryOperator.Remainder, Negative(-7), 2, ScalarType.Long);
            CheckBinary(0x7FFFFFFF, MirBinaryOperator.Divide, 0xFFFFFFFF, 2, ScalarType.UInt);
            CheckBinary(LongMinimum, MirBinaryOperator.Subtract, Negative(-long.MaxValue), 1, ScalarType.Long);
        }),
        ("folding: the upper bits of a constant mean nothing", () =>
        {
            CheckBinary(0xFFFFFFF0, MirBinaryOperator.Xor, 15, ulong.MaxValue, ScalarType.UInt);
            CheckBinary(Negative(-16), MirBinaryOperator.Xor, 15, 0xFFFFFFFF, ScalarType.Int);
            CheckBinary(1, MirBinaryOperator.Equal, 0xFFFFFFFF, ulong.MaxValue, ScalarType.Int);
        }),
        ("folding: the user decides the type of a constant", () =>
        {
            var one = Constant(1, 1, ScalarType.Int);
            var large = Constant(0, 0xFFFFFFFF, ScalarType.UInt);
            var small = Constant(0, Negative(-1), ScalarType.SByte);
            CheckResult(0, ScalarType.Int, large, one, new MirBinary(2, MirBinaryOperator.Add, 0, 1, ScalarType.Int));
            CheckResult(1, ScalarType.Bool, large, one, new MirBinary(2, MirBinaryOperator.Less, 0, 1, ScalarType.Int));
            CheckResult(0, ScalarType.Bool, small, one, new MirBinary(2, MirBinaryOperator.Less, 0, 1, ScalarType.UInt));
            CheckStays(small, one, new MirBinary(2, MirBinaryOperator.Add, 0, 1, ScalarType.UInt));
            CheckResult(1, ScalarType.Int, large, new MirUnary(1, MirUnaryOperator.Negate, 0, ScalarType.Int));
            CheckResult(Negative(-1), ScalarType.Long, large, new MirConversion(1, 0, ScalarType.Int, ScalarType.Long));
            CheckResult(0xFFFFFFFF, ScalarType.Long, small, new MirConversion(1, 0, ScalarType.UInt, ScalarType.Long));
            CheckStays(large, new MirConversion(1, 0, ScalarType.Int, ScalarType.UInt));
            CheckResult(Negative(-1), ScalarType.Long, Constant(0, ulong.MaxValue, ScalarType.ULong), one, new MirBinary(2, MirBinaryOperator.Divide, 0, 1, ScalarType.Long));
            CheckUnchanged(0, Block(0, [], new MirReturn([]), large, one, new MirBoundsCheck(0, 1, ScalarType.Int, IsInclusive: false)));
        }),
        ("folding: a phi of constants with other types", () =>
        {
            var blocks = Diamond(Negative(-1), 0, ScalarType.Int);
            blocks[2] = Block(2, [0], new MirGoto(3), Constant(2, 0xFFFFFFFF, ScalarType.UInt));
            CheckBlocks(1, blocks, [.. blocks.SkipLast(1), Block(3, [1, 2], new MirReturn([3]), Constant(3, Negative(-1), ScalarType.Int))]);
        }),
        ("folding: unchecked arithmetic wraps around", () =>
        {
            CheckBinary(IntMinimum, MirBinaryOperator.Add, int.MaxValue, 1, ScalarType.Int, isUnchecked: true);
            CheckBinary(0xFFFFFFFF, MirBinaryOperator.Subtract, 0, 1, ScalarType.UInt, isUnchecked: true);
            CheckBinary(1, MirBinaryOperator.Multiply, ulong.MaxValue, ulong.MaxValue, ScalarType.ULong, isUnchecked: true);
            CheckBinary(0, MirBinaryOperator.Multiply, LongMinimum, 2, ScalarType.Long, isUnchecked: true);
            CheckResult(IntMinimum, ScalarType.Int, Constant(0, IntMinimum, ScalarType.Int), new MirUnary(1, MirUnaryOperator.Negate, 0, ScalarType.Int, IsUnchecked: true));
        }),
        ("folding: overflow stays", () =>
        {
            CheckBinaryStays(MirBinaryOperator.Add, int.MaxValue, 1, ScalarType.Int);
            CheckBinaryStays(MirBinaryOperator.Subtract, IntMinimum, 1, ScalarType.Int);
            CheckBinaryStays(MirBinaryOperator.Subtract, 0, 1, ScalarType.UInt);
            CheckBinaryStays(MirBinaryOperator.Multiply, LongMinimum, Negative(-1), ScalarType.Long);
            CheckBinaryStays(MirBinaryOperator.Add, ulong.MaxValue, 1, ScalarType.ULong);
            CheckBinaryStays(MirBinaryOperator.Multiply, ulong.MaxValue, ulong.MaxValue, ScalarType.ULong);
            CheckBinaryStays(MirBinaryOperator.Multiply, 1UL << 32, 1UL << 32, ScalarType.ULong);
            CheckStays(Constant(0, IntMinimum, ScalarType.Int), new MirUnary(1, MirUnaryOperator.Negate, 0, ScalarType.Int));
            CheckStays(Constant(0, LongMinimum, ScalarType.Long), new MirUnary(1, MirUnaryOperator.Negate, 0, ScalarType.Long));
        }),
        ("folding: division that panics or gives zero stays", () =>
        {
            foreach (var operation in new[] { MirBinaryOperator.Divide, MirBinaryOperator.Remainder })
            {
                foreach (var isUnchecked in new[] { false, true })
                {
                    CheckBinaryStays(operation, 1, 0, ScalarType.Int, isUnchecked);
                    CheckBinaryStays(operation, 1, 0, ScalarType.ULong, isUnchecked);
                    CheckBinaryStays(operation, IntMinimum, Negative(-1), ScalarType.Int, isUnchecked);
                    CheckBinaryStays(operation, LongMinimum, Negative(-1), ScalarType.Long, isUnchecked);
                }
            }
            CheckBinary(0, MirBinaryOperator.Remainder, 7, Negative(-1), ScalarType.Int);
        }),
        ("folding: small types", () =>
        {
            CheckBinary(0xF0, MirBinaryOperator.Or, 0xC0, 0x30, ScalarType.Byte);
            CheckBinary(Negative(-128), MirBinaryOperator.Xor, 127, Negative(-1), ScalarType.SByte);
            CheckBinary(0, MirBinaryOperator.Less, 200, 100, ScalarType.Byte);
            CheckBinary(1, MirBinaryOperator.Less, Negative(-1), 0, ScalarType.Short);

            // The generated code keeps a number that is too large for the type.
            CheckBinaryStays(MirBinaryOperator.Add, 200, 100, ScalarType.Byte, isUnchecked: true);
            CheckBinaryStays(MirBinaryOperator.Xor, 1, ulong.MaxValue, ScalarType.Byte);
        }),
        ("folding: shifts", () =>
        {
            CheckShift(IntMinimum, MirBinaryOperator.ShiftLeft, 1, 31, ScalarType.Int);
            CheckShift(2, MirBinaryOperator.ShiftLeft, 1, 33, ScalarType.Int);
            CheckShift(1UL << 33, MirBinaryOperator.ShiftLeft, 1, 33, ScalarType.Long);
            CheckShift(LongMinimum, MirBinaryOperator.ShiftLeft, 1, Negative(-1), ScalarType.Long);
            CheckShift(0xFFFFFFFE, MirBinaryOperator.ShiftLeft, 0xFFFFFFFF, 1, ScalarType.UInt);
            CheckShift(Negative(-1), MirBinaryOperator.ShiftRight, IntMinimum, 31, ScalarType.Int);
            CheckShift(1, MirBinaryOperator.ShiftRight, 0x80000000, 31, ScalarType.UInt);
            CheckShift(Negative(-1), MirBinaryOperator.ShiftRight, LongMinimum, 63, ScalarType.Long);
            CheckShift(1, MirBinaryOperator.ShiftRight, LongMinimum, 127, ScalarType.ULong);
        }),
        ("folding: comparisons", () =>
        {
            CheckBinary(1, MirBinaryOperator.Less, Negative(-1), 1, ScalarType.Int);
            CheckBinary(0, MirBinaryOperator.Less, 0xFFFFFFFF, 1, ScalarType.UInt);
            CheckBinary(1, MirBinaryOperator.Greater, ulong.MaxValue, 1, ScalarType.ULong);
            CheckBinary(0, MirBinaryOperator.Greater, ulong.MaxValue, 1, ScalarType.Long);
            CheckBinary(1, MirBinaryOperator.GreaterEqual, 0x10FFFF, 0x10FFFF, ScalarType.Char);
            CheckBinary(1, MirBinaryOperator.NotEqual, 0, 1, ScalarType.Bool);
            CheckBinary(1, MirBinaryOperator.LessEqual, 3, 3, ScalarType.Long);
        }),
        ("folding: bools", () =>
        {
            CheckBinary(0, MirBinaryOperator.And, 1, 0, ScalarType.Bool);
            CheckBinary(1, MirBinaryOperator.Or, 1, 0, ScalarType.Bool);
            CheckBinary(0, MirBinaryOperator.Xor, 1, 1, ScalarType.Bool);
            CheckResult(0, ScalarType.Bool, Constant(0, 1, ScalarType.Bool), new MirUnary(1, MirUnaryOperator.Not, 0, ScalarType.Bool));
        }),
        ("folding: references", () =>
        {
            CheckBinary(1, MirBinaryOperator.Equal, 0, 0, ScalarType.Reference);
            CheckBinary(0, MirBinaryOperator.NotEqual, 0, 0, ScalarType.Reference);
            CheckStays(new MirSymbolAddress(0, "text", ScalarType.Reference), Constant(1, 0, ScalarType.Reference), new MirBinary(2, MirBinaryOperator.Equal, 0, 1, ScalarType.Reference));
        }),
        ("folding: double", () =>
        {
            CheckBinary(Bits(0.1 + 0.2), MirBinaryOperator.Add, Bits(0.1), Bits(0.2), ScalarType.Double);
            CheckBinary(Bits(double.PositiveInfinity), MirBinaryOperator.Divide, Bits(1.0), Bits(0.0), ScalarType.Double);
            CheckBinary(Bits(double.NegativeInfinity), MirBinaryOperator.Divide, Bits(1.0), Bits(-0.0), ScalarType.Double);
            CheckBinary(Bits(-0.0), MirBinaryOperator.Multiply, Bits(0.0), Bits(-1.0), ScalarType.Double);
            CheckBinary(Bits(0.0), MirBinaryOperator.Add, Bits(0.0), Bits(-0.0), ScalarType.Double);
            CheckBinary(1, MirBinaryOperator.Equal, Bits(0.0), Bits(-0.0), ScalarType.Double);
            CheckResult(Bits(-0.0), ScalarType.Double, Constant(0, 0, ScalarType.Double), new MirUnary(1, MirUnaryOperator.Negate, 0, ScalarType.Double));
        }),
        ("folding: float", () =>
        {
            CheckBinary(Bits(0.1f + 0.2f), MirBinaryOperator.Add, Bits(0.1f), Bits(0.2f), ScalarType.Float);
            CheckBinary(Bits(float.PositiveInfinity), MirBinaryOperator.Multiply, Bits(1e30f), Bits(1e30f), ScalarType.Float);
            CheckBinary(Bits(1f / 3f), MirBinaryOperator.Divide, Bits(1f), Bits(3f), ScalarType.Float);
            CheckResult(0x80000000, ScalarType.Float, Constant(0, 0, ScalarType.Float), new MirUnary(1, MirUnaryOperator.Negate, 0, ScalarType.Float));
        }),
        ("folding: not a number", () =>
        {
            foreach (var operation in Enum.GetValues<MirBinaryOperator>().Where(MirValues.IsComparison))
            {
                var expected = operation == MirBinaryOperator.NotEqual ? 1UL : 0UL;
                CheckBinary(expected, operation, DoubleNaN, DoubleNaN, ScalarType.Double);
                CheckBinary(expected, operation, DoubleNaN, Bits(1.0), ScalarType.Double);
                CheckBinary(expected, operation, Bits(1f), Bits(float.NaN), ScalarType.Float);
            }
            CheckBinaryStays(MirBinaryOperator.Divide, 0, 0, ScalarType.Double);
            CheckBinaryStays(MirBinaryOperator.Add, DoubleNaN, Bits(1.0), ScalarType.Double);
            CheckConversionStays(DoubleNaN, ScalarType.Double, ScalarType.Float);
            CheckConversionStays(DoubleNaN, ScalarType.Double, ScalarType.Long);
        }),
        ("folding: integer conversions", () =>
        {
            CheckConversion(Negative(-5), Negative(-5), ScalarType.Int, ScalarType.Long);
            CheckConversion(0xFFFFFFFF, ulong.MaxValue, ScalarType.UInt, ScalarType.Long);
            CheckConversion(0xFFFFFFFF, 0xFFFFFFFF, ScalarType.Long, ScalarType.UInt);
            CheckConversion(Negative(-128), Negative(-128), ScalarType.Int, ScalarType.SByte);
            CheckConversion(0x10FFFF, 0x10FFFF, ScalarType.UInt, ScalarType.Char);
            CheckConversionStays(256, ScalarType.Int, ScalarType.Byte);
            CheckConversionStays(Negative(-1), ScalarType.Int, ScalarType.UInt);
            CheckConversionStays(Negative(-1), ScalarType.SByte, ScalarType.ULong);
            CheckConversionStays(Negative(-129), ScalarType.Long, ScalarType.SByte);
            CheckConversionStays(1UL << 63, ScalarType.ULong, ScalarType.Long);
            CheckConversionStays(0x110000, ScalarType.Int, ScalarType.Char);
        }),
        ("folding: unchecked integer conversions", () =>
        {
            CheckConversion(0xFF, Negative(-1), ScalarType.Int, ScalarType.Byte, isUnchecked: true);
            CheckConversion(Negative(-128), 0x1280, ScalarType.Int, ScalarType.SByte, isUnchecked: true);
            CheckConversion(ulong.MaxValue, Negative(-1), ScalarType.Int, ScalarType.ULong, isUnchecked: true);
            CheckConversion(IntMinimum, 0x80000000, ScalarType.UInt, ScalarType.Int, isUnchecked: true);
            CheckConversion(0xFFFFFFFF, Negative(-1), ScalarType.Int, ScalarType.Char, isUnchecked: true);
            CheckConversion(5, 0x1_00000005, ScalarType.Long, ScalarType.Int, isUnchecked: true);
        }),
        ("folding: conversions of floating-point numbers", () =>
        {
            CheckConversion(Bits(9007199254740992.0), 9007199254740993, ScalarType.Long, ScalarType.Double);

            // Going by way of double would round this down.
            CheckConversion(Bits(1152921642045800448f), (1UL << 60) + (1UL << 36) + 1, ScalarType.Long, ScalarType.Float);
            CheckConversion(Bits((double)0.1f), Bits(0.1f), ScalarType.Float, ScalarType.Double);
            CheckConversion(Bits(0.1f), Bits(0.1), ScalarType.Double, ScalarType.Float);
            CheckConversion(Bits(float.PositiveInfinity), Bits(1e300), ScalarType.Double, ScalarType.Float);
            CheckConversion(Bits(-0f), Bits(-1e-300), ScalarType.Double, ScalarType.Float);
            CheckConversion(Negative(-2), Bits(-2.9), ScalarType.Double, ScalarType.Long);
            CheckConversion(LongMinimum, Bits(-9223372036854775808.0), ScalarType.Double, ScalarType.Long);
            CheckConversionStays(Bits(9223372036854775808.0), ScalarType.Double, ScalarType.Long);
            CheckConversionStays(Bits(-9223372036854777856.0), ScalarType.Double, ScalarType.Long);
        }),
        ("folding: scale", () =>
        {
            CheckResult(60, ScalarType.Long, Constant(0, 5, ScalarType.Long), new MirScale(1, 0, 12));
            CheckResult(Negative(-12), ScalarType.Long, Constant(0, Negative(-1), ScalarType.Long), new MirScale(1, 0, 12));
        }),
        ("folding: bounds checks", () =>
        {
            CheckBounds(true, 4, 5, ScalarType.Int);
            CheckBounds(false, 5, 5, ScalarType.Int);
            CheckBounds(true, 5, 5, ScalarType.Int, isInclusive: true);
            CheckBounds(false, 6, 5, ScalarType.Int, isInclusive: true);
            CheckBounds(false, Negative(-1), 5, ScalarType.Int);
            CheckBounds(false, Negative(-1), 5, ScalarType.Long);
            CheckBounds(true, 0xFFFFF000, 0xFFFFF800, ScalarType.UInt);
            CheckBounds(false, 1, 1, ScalarType.Bool);
        }),
        ("folding: a chain of instructions", () => CheckResult(42, ScalarType.Int,
            Constant(0, 40, ScalarType.Int), Constant(1, 1, ScalarType.Int), new MirBinary(2, MirBinaryOperator.Add, 0, 1, ScalarType.Int), new MirBinary(3, MirBinaryOperator.Add, 2, 1, ScalarType.Int))),
        ("folding: identities", () =>
        {
            foreach (var operation in new[]
            {
                MirBinaryOperator.Add, MirBinaryOperator.Subtract, MirBinaryOperator.Or, MirBinaryOperator.Xor,
                MirBinaryOperator.ShiftLeft, MirBinaryOperator.ShiftRight, MirBinaryOperator.Multiply, MirBinaryOperator.Divide,
            })
            {
                var isProduct = operation is MirBinaryOperator.Multiply or MirBinaryOperator.Divide;
                CheckIdentity(true, Constant(1, isProduct ? 1UL : 0UL, ScalarType.Int), new MirBinary(2, operation, 0, 1, ScalarType.Int));
                CheckIdentity(false, Constant(1, isProduct ? 0UL : 1UL, ScalarType.Int), new MirBinary(2, operation, 0, 1, ScalarType.Int));
                var isSymmetric = operation is MirBinaryOperator.Add or MirBinaryOperator.Or or MirBinaryOperator.Xor or MirBinaryOperator.Multiply;
                CheckIdentity(isSymmetric, Constant(1, isProduct ? 1UL : 0UL, ScalarType.Int), new MirBinary(2, operation, 1, 0, ScalarType.Int));
            }
            CheckIdentity(false, Constant(1, 0, ScalarType.Double), new MirBinary(2, MirBinaryOperator.Add, 0, 1, ScalarType.Double));
            CheckIdentity(false, Constant(1, Bits(1.0), ScalarType.Double), new MirBinary(2, MirBinaryOperator.Multiply, 0, 1, ScalarType.Double));
        }),
        ("folding: a chain of identities", () => CheckBlocks(1,
            [Block(0, [], new MirReturn([3]), Constant(1, 0, ScalarType.Int), new MirBinary(2, MirBinaryOperator.Add, 0, 1, ScalarType.Int), new MirBinary(3, MirBinaryOperator.Add, 2, 1, ScalarType.Int))],
            [Block(0, [], new MirReturn([0]), Constant(1, 0, ScalarType.Int))])),
        ("folding: a branch on a constant", () => CheckBlocks(0,
            [
                Block(0, [], new MirBranch(0, 1, 2), Constant(0, 1, ScalarType.Bool)),
                Block(1, [0], new MirGoto(3), new MirCall([1], "Get", [], AvaType.Int)),
                Block(2, [0], new MirGoto(3), Constant(2, 7, ScalarType.Int)),
                Block(3, [1, 2], new MirReturn([3]), new MirPhi(3, ScalarType.Int, new() { [1] = 1, [2] = 2 })),
            ],
            [
                Block(0, [], new MirGoto(1), Constant(0, 1, ScalarType.Bool)),
                Block(1, [0], new MirGoto(3), new MirCall([1], "Get", [], AvaType.Int)),
                Block(3, [1], new MirReturn([3]), new MirPhi(3, ScalarType.Int, new() { [1] = 1 })),
            ])),
        ("folding: a phi of the same constants", () => CheckBlocks(1, Diamond(5, 5, ScalarType.Int), [.. Diamond(5, 5, ScalarType.Int).SkipLast(1), Block(3, [1, 2], new MirReturn([3]), Constant(3, 5, ScalarType.Int))])),
        ("folding: a phi of different constants", () => CheckBlocks(1, Diamond(5, 6, ScalarType.Int), Diamond(5, 6, ScalarType.Int))),
        ("folding: a phi of zero and minus zero", () => CheckBlocks(1, Diamond(0, Bits(-0.0), ScalarType.Double), Diamond(0, Bits(-0.0), ScalarType.Double))),
        ("folding: a phi of references", () => CheckBlocks(1, Diamond(0, 0, ScalarType.Reference), Diamond(0, 0, ScalarType.Reference))),
        ("folding: both targets are the same", () => CheckBlocks(0,
            [Block(0, [], new MirBranch(0, 1, 1), Constant(0, 1, ScalarType.Bool)), Block(1, [0], new MirReturn([1]), new MirPhi(1, ScalarType.Bool, new() { [0] = 0 }))],
            [Block(0, [], new MirGoto(1), Constant(0, 1, ScalarType.Bool)), Block(1, [0], new MirReturn([1]), Constant(1, 1, ScalarType.Bool))])),
        ("folding: a constant that a loop only changes in a dead branch", () => CheckBlocks(1,
            [
                Block(0, [], new MirGoto(1), Constant(1, 1, ScalarType.Bool)),
                Block(1, [0, 4], new MirBranch(0, 2, 5), new MirPhi(2, ScalarType.Bool, new() { [0] = 1, [4] = 4 })),
                Block(2, [1], new MirBranch(2, 4, 3)),
                Block(3, [2], new MirGoto(4), Constant(3, 0, ScalarType.Bool)),
                Block(4, [2, 3], new MirGoto(1), new MirPhi(4, ScalarType.Bool, new() { [2] = 2, [3] = 3 })),
                Block(5, [1], new MirReturn([2])),
            ],
            [
                Block(0, [], new MirGoto(1), Constant(1, 1, ScalarType.Bool)),
                Block(1, [0, 4], new MirBranch(0, 2, 5), Constant(2, 1, ScalarType.Bool)),
                Block(2, [1], new MirGoto(4)),
                Block(4, [2], new MirGoto(1), Constant(4, 1, ScalarType.Bool)),
                Block(5, [1], new MirReturn([2])),
            ])),
        ("folding: a loop that counts", () => CheckUnchanged(0,
            Block(0, [], new MirGoto(1), Constant(0, 0, ScalarType.Int), Constant(1, 1, ScalarType.Int), Constant(2, 10, ScalarType.Int)),
            Block(1, [0, 2], new MirBranch(4, 2, 3), new MirPhi(3, ScalarType.Int, new() { [0] = 0, [2] = 5 }), new MirBinary(4, MirBinaryOperator.Less, 3, 2, ScalarType.Int)),
            Block(2, [1], new MirGoto(1), new MirBinary(5, MirBinaryOperator.Add, 3, 1, ScalarType.Int)),
            Block(3, [1], new MirReturn([3])))),
        ("folding: a loop that swaps", () => CheckUnchanged(1,
            Block(0, [], new MirGoto(1), Constant(1, 1, ScalarType.Int), Constant(2, 2, ScalarType.Int)),
            Block(1, [0, 2], new MirBranch(0, 2, 3), new MirPhi(3, ScalarType.Int, new() { [0] = 1, [2] = 4 }), new MirPhi(4, ScalarType.Int, new() { [0] = 2, [2] = 3 })),
            Block(2, [1], new MirGoto(1)),
            Block(3, [1], new MirReturn([3])))),
        ("folding: a loop without an end", () => CheckBlocks(0,
            [Block(0, [], new MirGoto(1), Constant(0, 1, ScalarType.Bool)), Block(1, [0, 1], new MirBranch(0, 1, 2)), Block(2, [1], new MirReturn([0]))],
            [Block(0, [], new MirGoto(1), Constant(0, 1, ScalarType.Bool)), Block(1, [0, 1], new MirGoto(1))])),
        ("folding: a branch to a pause stays", () => CheckUnchanged(0, [1], Pause(1))),
        ("folding: a pause that is not reached", () => CheckBlocks(0, [1], Pause(0),
            [Block(0, [], new MirGoto(2), Constant(0, 0, ScalarType.Bool)), Block(2, [0], new MirReturn([0]))])),

        .. IntegerTypes.Select(type => ($"folding: {type} as at run time", (Action)(() => CompareIntegers(type)))),
        .. IntegerTypes.Select(type => ($"folding: conversions of {type} as at run time", (Action)(() => CompareConversions(type)))),
        ("folding: double as at run time", () => CompareFloats("double", ["0.0", "(-0.0)", "0.1", "(-1.5)", "1e300", "1e-310", "(1e300 * 1e300)", "(0.0 / 0.0)"])),
        ("folding: float as at run time", () => CompareFloats("float", ["0f", "(-0f)", "0.1f", "(-1.5f)", "3e38f", "1e-40f", "(3e38f * 10f)", "(0f / 0f)"])),
        .. new[] { "int", "uint", "long", "ulong", "float", "double" }.Select(type => ($"comparisons: {type} in an array", (Action)(() => CompareInMemory(type)))),
        ("folding: loops as at run time", () => Program.AssertProgram("",
            "static int Main() { var debug = false; var step = 1; var sum = 0; for (var i = 0; i < 12; i += step) { if (debug) { step = 2; } sum += i; } while (true) { if (debug) { sum = 0; } if (sum > 66 - step) { break; } sum++; } return sum - 24; }", 42)),
        ("folding: async code", () => Program.AssertProgram("",
            "static async Task<int> Get(int x) { var debug = false; if (debug) { await Task.Delay(1); } var y = 20 + 1; if (!debug) { await Task.Delay(0); } return x + y; } static async Task<int> Main() { var a = 0; if (1 > 2) { a = await Get(1); } return a + await Get(21); }", 42)),
        .. new (string Body, string Message)[]
        {
            ("var x = 2147483647; var y = x + 1; return 0;", "integer overflow"),
            ("var x = 0U; var y = x - 1U; return 0;", "integer overflow"),
            ("var x = 9223372036854775807L; var y = x * 2L; return 0;", "integer overflow"),
            ("var x = 18446744073709551615UL; var y = x + 1UL; return 0;", "integer overflow"),
            ("var x = 100 + 156; var y = (byte)x; return 0;", "integer overflow"),
            ("var x = 55000 + 296; var y = (char)x; return 0;", "integer overflow"),
            ("var x = 10; var y = x % (x - 10); return 0;", "remainder by zero"),
            ("var x = 2147483648.0 * 2; var y = (int)x; return 0;", "integer overflow"),
            ("var x = 16; var y = 1 << (x + x); return 0;", "shift"),
            ("var a = new int[3]; return a[2 + 1];", "index out of range"),
            ("var x = 2147483647; if (x > 0) { x = x + 1; } return 1 % 0;", "integer overflow"),
        }.Select(item => ($"folding: still panics: {item.Body}", (Action)(() => Program.AssertProgramPanic("", $"static int Main() {{ {item.Body} }}", item.Message)))),
    ];

    private static ulong Negative(long value) => unchecked((ulong)value);

    private static ulong Bits(double value) => BitConverter.DoubleToUInt64Bits(value);

    private static ulong Bits(float value) => BitConverter.SingleToUInt32Bits(value);

    private static MirConstant Constant(int destination, ulong value, ScalarType type) => new(destination, value, type);

    private static MirBasicBlock Block(int id, int[] predecessors, MirTerminator terminator, params MirInstruction[] instructions) =>
        OptimizerTests.Block(id, predecessors, terminator, instructions);

    private static MirBasicBlock Block(int id, int[] predecessors, MirTerminator terminator, MirPhi phi, params MirInstruction[] instructions) =>
        Block(id, predecessors, terminator, instructions) with { Phis = [phi] };

    private static MirBasicBlock Block(int id, int[] predecessors, MirTerminator terminator, MirPhi first, MirPhi second) =>
        Block(id, predecessors, terminator) with { Phis = [first, second] };

    /// <summary>Two ways, chosen by a parameter, that end in a phi of two constants.</summary>
    private static MirBasicBlock[] Diamond(ulong left, ulong right, ScalarType type) =>
    [
        Block(0, [], new MirBranch(0, 1, 2)),
        Block(1, [0], new MirGoto(3), Constant(1, left, type)),
        Block(2, [0], new MirGoto(3), Constant(2, right, type)),
        Block(3, [1, 2], new MirReturn([3]), new MirPhi(3, type, new() { [1] = 1, [2] = 2 })),
    ];

    private static MirBasicBlock[] Pause(ulong condition) =>
    [
        Block(0, [], new MirBranch(0, 1, 2), Constant(0, condition, ScalarType.Bool)),
        Block(1, [0], new MirGoto(2)),
        Block(2, [0, 1], new MirReturn([0])),
    ];

    private static void CheckBinary(ulong expected, MirBinaryOperator operation, ulong left, ulong right, ScalarType type, bool isUnchecked = false) => CheckResult(
        expected, MirValues.IsComparison(operation) ? ScalarType.Bool : type, Constant(0, left, type), Constant(1, right, type), new MirBinary(2, operation, 0, 1, type, isUnchecked));

    private static void CheckBinaryStays(MirBinaryOperator operation, ulong left, ulong right, ScalarType type, bool isUnchecked = false) =>
        CheckStays(Constant(0, left, type), Constant(1, right, type), new MirBinary(2, operation, 0, 1, type, isUnchecked));

    private static void CheckShift(ulong expected, MirBinaryOperator operation, ulong left, ulong count, ScalarType type) =>
        CheckResult(expected, type, Constant(0, left, type), Constant(1, count, ScalarType.Int), new MirBinary(2, operation, 0, 1, type));

    private static void CheckConversion(ulong expected, ulong value, ScalarType source, ScalarType target, bool isUnchecked = false) =>
        CheckResult(expected, target, Constant(0, value, source), new MirConversion(1, 0, source, target, isUnchecked));

    private static void CheckConversionStays(ulong value, ScalarType source, ScalarType target) =>
        CheckStays(Constant(0, value, source), new MirConversion(1, 0, source, target));

    private static void CheckBounds(bool isRemoved, ulong index, ulong limit, ScalarType type, bool isInclusive = false)
    {
        var before = Block(0, [], new MirReturn([]), Constant(0, index, type), Constant(1, limit, type), new MirBoundsCheck(0, 1, type, isInclusive));
        CheckBlocks(0, [before], [isRemoved ? before with { Instructions = [.. before.Instructions.SkipLast(1)] } : before]);
    }

    /// <summary>Requires that the last instruction, a calculation with parameter 0, is replaced by the parameter, or that it stays.</summary>
    private static void CheckIdentity(bool isSame, MirConstant constant, MirBinary calculation)
    {
        var before = Block(0, [], new MirReturn([calculation.Destination]), constant, calculation);
        CheckBlocks(1, [before], [isSame ? Block(0, [], new MirReturn([0]), constant) : before]);
    }

    /// <summary>Requires that the last instruction becomes a constant.</summary>
    private static void CheckResult(ulong expected, ScalarType type, params MirInstruction[] instructions)
    {
        var result = Run(0, [], Block(0, [], new MirReturn([]), instructions))[0].Instructions[^1].Instruction;
        Assert.Equal<MirInstruction>(Constant(instructions.Length - 1, expected, type), result);
    }

    private static void CheckStays(params MirInstruction[] instructions) => CheckUnchanged(0, Block(0, [], new MirReturn([]), instructions));

    private static void CheckUnchanged(int parameterCount, params MirBasicBlock[] blocks) => CheckUnchanged(parameterCount, [], blocks);

    private static void CheckUnchanged(int parameterCount, int[] pauses, MirBasicBlock[] blocks) => CheckBlocks(parameterCount, pauses, blocks, blocks);

    private static void CheckBlocks(int parameterCount, MirBasicBlock[] blocks, MirBasicBlock[] expected) => CheckBlocks(parameterCount, [], blocks, expected);

    private static void CheckBlocks(int parameterCount, int[] pauses, MirBasicBlock[] blocks, MirBasicBlock[] expected) =>
        Assert.Equal(Describe(expected), Describe(Run(parameterCount, pauses, blocks)));

    private static IReadOnlyList<MirBasicBlock> Run(int parameterCount, int[] pauses, params MirBasicBlock[] blocks)
    {
        var context = new Optimizer.Context(pauses.ToHashSet(), parameterCount);
        Assert.Equal("", MirVerifier.FindProblem(blocks, context) ?? "");
        var result = ConstantFolding.Run(blocks, context);
        Assert.Equal("", MirVerifier.FindProblem(result, context) ?? "");
        return result;
    }

    private static string Describe(IEnumerable<MirBasicBlock> blocks) => string.Join('\n', blocks.Select(block =>
        $"{block.Id} after {string.Join(' ', block.Predecessors)}: " +
        string.Concat(block.Phis.Select(phi => $"{phi.Destination} = {phi.Type} phi {string.Join(' ', phi.Sources.Order(Comparer<KeyValuePair<int, int>>.Create((left, right) => left.Key - right.Key)))}; ")) +
        string.Concat(block.Instructions.Select(located => $"{located.Instruction}; ")) +
        (block.Terminator is MirReturn result ? $"return {string.Join(' ', result.Values)}" : block.Terminator.ToString())));

    private static void CompareIntegers(string type)
    {
        var (minimum, maximum) = RangeOf(type);
        BigInteger[] numbers = [minimum, minimum + 3, minimum.IsZero ? maximum / 2 + 1 : -1, 0, 1, 7, maximum];
        var values = new Values(type, [.. numbers.Select(number => LiteralOf(type, number))]);

        // Smaller types are calculated as int.
        var (lowest, highest) = type is "uint" or "long" or "ulong" ? (minimum, maximum) : RangeOf("int");
        var bits = type is "long" or "ulong" ? 64 : 32;
        int[] counts = [0, 1, 7, bits - 1];
        int[] largeCounts = [bits, bits + 3, -1];
        List<IEnumerable<string>> checks =
        [
            .. new[] { "+", "-", "*", "/", "%", "&", "|", "^", "==", "!=", "<", "<=", ">", ">=" }.Select(operation =>
                values.Pairs.Where(pair => IsAllowed(operation, numbers[pair.Left], numbers[pair.Right])).Select(pair => values.Compare($"{{0}} {operation} {{1}}", pair.Left, pair.Right))),
            .. new[] { "+", "-", "*" }.Select(operation => values.Pairs.Select(pair => values.Compare($"unchecked({{0}} {operation} {{1}})", pair.Left, pair.Right))),
            .. new[] { "<<", ">>" }.Select(operation => values.Indexes.SelectMany(index => counts.Select(count => values.Compare($"{{0}} {operation} {count}", index)))),
            .. new[] { "<<", ">>" }.Select(operation => values.Indexes.SelectMany(index => largeCounts.Select(count => values.Compare($"unchecked({{0}} {operation} ({count}))", index)))),
            values.Indexes.Select(index => values.Compare("~{0}", index)),
            values.Indexes.Where(index => type != "ulong" && -numbers[index] <= (type == "uint" ? long.MaxValue : highest)).Select(index => values.Compare("-{0}", index)),
        ];
        AssertAll(values, checks);

        bool IsAllowed(string operation, BigInteger left, BigInteger right)
        {
            if (operation is "/" or "%" && (right.IsZero || (left == lowest && right == -1)))
                return false;
            var result = operation switch
            {
                "+" => left + right,
                "-" => left - right,
                "*" => left * right,
                _ => 0,
            };
            return result >= lowest && result <= highest;
        }
    }

    private static void CompareFloats(string type, string[] literals)
    {
        var values = new Values(type, literals);
        var other = type == "float" ? "double" : "float";
        AssertAll(values,
        [
            .. new[] { "+", "-", "*", "/" }.Select(operation => values.Pairs.Select(pair => values.Compare($"{BitsOf(type)}({{0}} {operation} {{1}})", pair.Left, pair.Right))),
            .. new[] { "==", "!=", "<", "<=", ">", ">=" }.Select(operation => values.Pairs.Select(pair => values.Compare($"{{0}} {operation} {{1}}", pair.Left, pair.Right))),
            values.Indexes.Select(index => values.Compare($"{BitsOf(type)}(-{{0}})", index)),
            values.Indexes.Select(index => values.Compare($"{BitsOf(other)}(({other}){{0}})", index)),
            .. IntegerTypes.Select(target => values.Indexes.Select(index => values.Compare($"unchecked(({target}){{0}})", index))),
        ]);
    }

    /// <summary>The processor can compare with a number in memory, but only on one side. Both sides must give the same as registers.</summary>
    private static void CompareInMemory(string type)
    {
        var operators = new[] { "==", "!=", "<", "<=", ">", ">=" };
        var functions = operators.Select((operation, index) => $$"""
            static int Expected{{index}}({{type}} x, {{type}} y) { if (x {{operation}} y) { return 1; } return 0; }
            static bool Value{{index}}({{type}}[] a, {{type}} y) => a[0] {{operation}} y;
            static int Left{{index}}({{type}}[] a, {{type}} y) { if (a[0] {{operation}} y) { return 1; } return 0; }
            static int Right{{index}}({{type}} x, {{type}}[] a) { if (x {{operation}} a[1]) { return 1; } return 0; }
            static bool RightValue{{index}}({{type}} x, {{type}}[] a) => x {{operation}} a[1];
            static int Both{{index}}({{type}}[] a) { if (a[0] {{operation}} a[1]) { return 1; } return 0; }
            static int Constant{{index}}({{type}}[] a) { if (({{type}})1 {{operation}} a[1]) { return 1; } return 0; }
            static bool IsRight{{index}}({{type}} x, {{type}} y)
            {
                var a = new {{type}}[] { x, y };
                var expected = Expected{{index}}(x, y);
                return Left{{index}}(a, y) == expected && Right{{index}}(x, a) == expected && Both{{index}}(a) == expected &&
                    Value{{index}}(a, y) == (expected == 1) && RightValue{{index}}(x, a) == (expected == 1) && Constant{{index}}(a) == Expected{{index}}(({{type}})1, y);
            }
            """);
        var last = type switch { "double" => "0.0 / 0.0", "float" => "0f / 0f", _ => $"({type})3" };
        var checks = operators.Select((_, index) => $"if (!IsRight{index}(x, y)) {{ return {index + 1}; }}");
        Program.AssertProgram(string.Empty, $$"""
            {{string.Join('\n', functions)}}
            static int Main()
            {
                var numbers = new {{type}}[] { ({{type}})0, ({{type}})1, ({{type}})2, {{last}} };
                foreach (var x in numbers)
                {
                    foreach (var y in numbers)
                    {
                        {{string.Join('\n', checks)}}
                    }
                }
                return 0;
            }
            """, 0);
    }

    private static void CompareConversions(string type)
    {
        var (minimum, maximum) = RangeOf(type);
        BigInteger[] numbers =
        [
            .. new[] { minimum, -129, -128, -1, 0, 1, 127, 128, 255, 256, 32768, 65535, 65536, 16777217, maximum / 2 + 1, (BigInteger.One << 60) + (BigInteger.One << 36) + 1, maximum }
                .Where(number => number >= minimum && number <= maximum),
        ];
        var values = new Values(type, [.. numbers.Select(number => LiteralOf(type, number))]);
        AssertAll(values,
        [
            .. IntegerTypes.Select(target => values.Indexes.Select(index => values.Compare($"unchecked(({target}){{0}})", index))),
            .. IntegerTypes.Select(target => values.Indexes
                .Where(index => numbers[index] >= RangeOf(target).Minimum && numbers[index] <= RangeOf(target).Maximum)
                .Select(index => values.Compare($"({target}){{0}}", index))),
            .. new[] { "float", "double" }.Select(target => values.Indexes.Select(index => values.Compare($"{BitsOf(target)}(({target}){{0}})", index))),
        ]);
    }

    /// <summary>The function that shows everything about a number, such as the sign of zero.</summary>
    private static string BitsOf(string type) => type == "double" ? "BitsOfDouble" : "BitsOfFloat";

    private static readonly string[] IntegerTypes = ["sbyte", "byte", "short", "ushort", "int", "uint", "long", "ulong"];

    private static (BigInteger Minimum, BigInteger Maximum) RangeOf(string type) => type switch
    {
        "sbyte" => (sbyte.MinValue, sbyte.MaxValue),
        "byte" => (byte.MinValue, byte.MaxValue),
        "short" => (short.MinValue, short.MaxValue),
        "ushort" => (ushort.MinValue, ushort.MaxValue),
        "int" => (int.MinValue, int.MaxValue),
        "uint" => (uint.MinValue, uint.MaxValue),
        "long" => (long.MinValue, long.MaxValue),
        _ => (ulong.MinValue, ulong.MaxValue),
    };

    /// <summary>The minimum has no literal, because the number without its sign does not fit.</summary>
    private static string LiteralOf(string type, BigInteger number)
    {
        var suffix = type switch { "uint" => "U", "long" => "L", "ulong" => "UL", _ => "" };
        return number < 0 ? $"(({type})(-{-(number + 1)}{suffix} - 1{suffix}))" : $"(({type}){number}{suffix})";
    }

    /// <summary>Numbers that a program has both as constants and in an array 'a', where the compiler does not know them.</summary>
    private sealed record Values(string Type, string[] Literals)
    {
        public IEnumerable<int> Indexes => Enumerable.Range(0, Literals.Length);

        public IEnumerable<(int Left, int Right)> Pairs => Indexes.SelectMany(_ => Indexes, (left, right) => (left, right));

        /// <summary>Does a calculation in both ways.</summary>
        public string Compare(string calculation, params int[] operands) =>
            $"({Format(calculation, operands.Select(index => Literals[index]))}) == ({Format(calculation, operands.Select(index => $"a[{index}]"))})";

        private static string Format(string calculation, IEnumerable<string> operands) => string.Format(CultureInfo.InvariantCulture, calculation, [.. operands]);
    }

    /// <summary>Runs a program with a function for each list of checks. It returns the number of the first one that fails, counted from 1.</summary>
    private static void AssertAll(Values values, IReadOnlyList<IEnumerable<string>> checks)
    {
        const string bits = "struct DoubleBits { [Offset(0)] public double Number; [Offset(0)] public ulong Bits; } struct FloatBits { [Offset(0)] public float Number; [Offset(0)] public uint Bits; }";
        const string functions = "static unsafe ulong BitsOfDouble(double x) { var b = new DoubleBits(); b.Number = x; return b.Bits; } static unsafe uint BitsOfFloat(float x) { var b = new FloatBits(); b.Number = x; return b.Bits; }";
        var tests = checks.Select((list, index) =>
            $"static unsafe bool Test{index + 1}({values.Type}[] a) {{ {string.Concat(list.Select(check => $"if (!({check})) {{ return false; }} "))}return true; }}");
        var calls = checks.Select((_, index) => $"if (!Test{index + 1}(a)) {{ return {index + 1}; }}");
        Program.AssertProgram(bits, $"{functions} {string.Join('\n', tests)} static unsafe int Main() {{ var a = new {values.Type}[] {{ {string.Join(", ", values.Literals)} }}; {string.Join(' ', calls)} return 0; }}", 0);
    }
}
