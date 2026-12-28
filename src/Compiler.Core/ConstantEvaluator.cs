using System.Numerics;

namespace Ava.Compiler;

/// <summary>
/// Calculates what the generated code would for constant operands. Constants have the form of
/// <see cref="MirConstant"/>, extended to 64 bits by the sign of their type. An operand can come from a constant of
/// another type with the same register contents, so the instruction that uses it decides what it means.
/// </summary>
internal static class ConstantEvaluator
{
    /// <summary>
    /// Returns null if an operand is not constant, if the instruction would panic, and if the result is not
    /// certain to be the same.
    /// </summary>
    /// <param name="valueOf">The constant that an operand is, or null.</param>
    public static ulong? Evaluate(MirInstruction instruction, Func<int, ulong?> valueOf) => instruction switch
    {
        MirConstant constant => Normalize(constant.Value, constant.Type),
        MirUnary unary when valueOf(unary.Operand) is ulong operand => EvaluateUnary(unary, operand),
        MirConversion conversion when valueOf(conversion.Operand) is ulong operand => EvaluateConversion(conversion, operand),
        MirScale scale when valueOf(scale.Index) is ulong index => unchecked(index * (ulong)scale.Factor),
        MirBinary binary when valueOf(binary.Left) is ulong left && valueOf(binary.Right) is ulong right => EvaluateBinary(binary, left, right),
        _ => null,
    };

    /// <summary>Whether an index is certainly inside. Comparing without signs rejects negative ones, as in the generated code.</summary>
    public static bool Succeeds(MirBoundsCheck check, ulong index, ulong limit)
    {
        if (!check.Type.Is64Bit())
            (index, limit) = (unchecked((uint)index), unchecked((uint)limit));
        return check.IsInclusive ? index <= limit : index < limit;
    }

    /// <summary>
    /// Extends a constant as its type requires. The upper bits of one smaller than 64 bits mean nothing, and not all
    /// have the same ones.
    /// </summary>
    public static ulong Normalize(ulong value, ScalarType type) => type switch
    {
        ScalarType.Float => unchecked((uint)value),
        ScalarType.Double or ScalarType.Reference => value,
        _ => unchecked((ulong)ToInteger(value, type)),
    };

    private static ulong? EvaluateUnary(MirUnary unary, ulong operand)
    {
        var type = unary.OperandType;
        if (unary.Operator == MirUnaryOperator.Not)
            return type == ScalarType.Bool ? operand ^ 1 : null;
        if (type.IsFloat()) // Only the sign changes, also that of zero and of what is not a number.
            return Normalize(operand ^ (type == ScalarType.Double ? 1UL << 63 : 1UL << 31), type);
        return type.IsInteger() ? FromInteger(-ToInteger(operand, type), type, unary.IsUnchecked) : null;
    }

    private static ulong? EvaluateBinary(MirBinary binary, ulong left, ulong right)
    {
        var (operation, type) = (binary.Operator, binary.OperandType);
        if (type == ScalarType.Reference && (left != 0 || right != 0))
            return null;
        return type switch
        {
            ScalarType.Double => EvaluateFloat(operation, BitConverter.UInt64BitsToDouble(left), BitConverter.UInt64BitsToDouble(right), BitConverter.DoubleToUInt64Bits),
            ScalarType.Float => EvaluateFloat(operation, ToFloat(left), ToFloat(right), value => BitConverter.SingleToUInt32Bits(value)),
            _ when MirValues.IsComparison(operation) => Compare(operation, ToInteger(left, type), ToInteger(right, type)),
            ScalarType.Reference => null,
            _ => EvaluateInteger(binary, ToInteger(left, type), ToInteger(right, type)),
        };
    }

    private static ulong? EvaluateInteger(MirBinary binary, Int128 left, Int128 right)
    {
        var type = binary.OperandType;

        // The processor ignores the upper bits of a count.
        var count = (int)(right & (type.Is64Bit() ? 63 : 31));
        return binary.Operator switch
        {
            MirBinaryOperator.Add => FromInteger(left + right, type, binary.IsUnchecked),

            // The product of two large ulongs wraps around to a negative number, which is also outside the range.
            MirBinaryOperator.Multiply => FromInteger(unchecked(left * right), type, binary.IsUnchecked),
            MirBinaryOperator.Subtract => FromInteger(left - right, type, binary.IsUnchecked),
            MirBinaryOperator.Divide or MirBinaryOperator.Remainder when right == 0 => null,
            MirBinaryOperator.Divide => FromInteger(left / right, type, isUnchecked: false),

            // The minimum has no remainder for -1, because the quotient does not fit.
            MirBinaryOperator.Remainder => FromInteger(left / right, type, isUnchecked: false) is null ? null : FromInteger(left % right, type, isUnchecked: false),
            MirBinaryOperator.And => FromInteger(left & right, type, isUnchecked: true),
            MirBinaryOperator.Or => FromInteger(left | right, type, isUnchecked: true),
            MirBinaryOperator.Xor => FromInteger(left ^ right, type, isUnchecked: true),
            MirBinaryOperator.ShiftLeft => FromInteger(left << count, type, isUnchecked: true),
            MirBinaryOperator.ShiftRight => FromInteger(left >> count, type, isUnchecked: true),
            _ => null,
        };
    }

    /// <summary>Which NaN an operation gives depends on the processor, so none is calculated here.</summary>
    private static ulong? EvaluateFloat<T>(MirBinaryOperator operation, T left, T right, Func<T, ulong> toBits) where T : IFloatingPointIeee754<T>
    {
        if (MirValues.IsComparison(operation))
            return Compare(operation, left, right);
        var result = operation switch
        {
            MirBinaryOperator.Add => left + right,
            MirBinaryOperator.Subtract => left - right,
            MirBinaryOperator.Multiply => left * right,
            MirBinaryOperator.Divide => left / right,
            _ => T.NaN,
        };
        return T.IsNaN(result) ? null : toBits(result);
    }

    private static ulong Compare<T>(MirBinaryOperator operation, T left, T right) where T : IComparisonOperators<T, T, bool>
    {
        var result = operation switch
        {
            MirBinaryOperator.Equal => left == right,
            MirBinaryOperator.NotEqual => left != right,
            MirBinaryOperator.Less => left < right,
            MirBinaryOperator.LessEqual => left <= right,
            MirBinaryOperator.Greater => left > right,
            _ => left >= right,
        };
        return result ? 1UL : 0UL;
    }

    private static ulong? EvaluateConversion(MirConversion conversion, ulong operand)
    {
        var (source, target) = (conversion.SourceType, conversion.TargetType);
        if (source.IsFloat())
        {
            var number = source == ScalarType.Double ? BitConverter.UInt64BitsToDouble(operand) : ToFloat(operand);
            return target switch
            {
                _ when double.IsNaN(number) => null,
                ScalarType.Double => BitConverter.DoubleToUInt64Bits(number),
                ScalarType.Float => BitConverter.SingleToUInt32Bits((float)number),
                ScalarType.Long when number is >= long.MinValue and < -(double)long.MinValue => unchecked((ulong)(long)number),
                _ => null,
            };
        }
        if (target.IsFloat())
        {
            var number = unchecked((long)operand);
            return source != ScalarType.Long ? null
                : target == ScalarType.Double ? BitConverter.DoubleToUInt64Bits(number)
                : BitConverter.SingleToUInt32Bits(number);
        }
        if (!source.IsInteger() || !target.IsInteger())
            return null;
        var value = ToInteger(operand, source);
        if (conversion.IsUnchecked)
            return FromInteger(KeepLowBytes(value, target), target, isUnchecked: true);
        var (minimum, maximum) = target.IntegerRange();
        return value >= minimum && value <= maximum ? unchecked((ulong)value) : null;
    }

    private static Int128 KeepLowBytes(Int128 value, ScalarType type) => type switch
    {
        ScalarType.SByte => unchecked((sbyte)value),
        ScalarType.Byte => unchecked((byte)value),
        ScalarType.Short => unchecked((short)value),
        ScalarType.UShort => unchecked((ushort)value),
        _ => ToInteger(unchecked((ulong)value), type),
    };

    /// <summary>The number in a register, which has at least 32 bits.</summary>
    private static Int128 ToInteger(ulong value, ScalarType type) => (type.Is64Bit(), type.IsUnsigned()) switch
    {
        (true, true) => value,
        (true, false) => unchecked((long)value),
        (false, true) => unchecked((uint)value),
        (false, false) => unchecked((int)value),
    };

    /// <summary>
    /// Returns null if the number does not fit. Calculations with small types use 32 bits, and what they give
    /// outside the range of the type is left to the generated code.
    /// </summary>
    private static ulong? FromInteger(Int128 value, ScalarType type, bool isUnchecked)
    {
        if (isUnchecked)
            value = ToInteger(unchecked((ulong)value), type);
        var (minimum, maximum) = type switch
        {
            ScalarType.Bool => (0, 1),
            ScalarType.Char => (0, uint.MaxValue), // An unchecked conversion keeps all bits.
            _ => type.IntegerRange(),
        };
        return value >= minimum && value <= maximum ? unchecked((ulong)value) : null;
    }

    private static float ToFloat(ulong bits) => BitConverter.UInt32BitsToSingle(unchecked((uint)bits));
}
