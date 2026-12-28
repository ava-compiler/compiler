using System.Numerics;

namespace Ava.Compiler;

/// <summary>
/// Numbers for dividing by a constant with a multiplication, which is several times faster (Granlund and Montgomery,
/// "Division by Invariant Integers using Multiplication"). The divisor must be larger than 1 and no power of two.
/// </summary>
internal static class ConstantDivision
{
    /// <summary>
    /// For ints. The quotient is the product with the factor, shifted right with its sign, plus one if the number is
    /// negative. The product fits in 64 bits, because the factor is below 2^32.
    /// </summary>
    public static (long Factor, int Shift) ForInt(int divisor)
    {
        var shift = 31 + LengthOf((ulong)divisor);
        return ((long)((Int128.One << shift) / divisor) + 1, shift);
    }

    /// <summary>For uints. The quotient is the upper half of the 128 bits of the product.</summary>
    public static ulong ForUInt(uint divisor) => ulong.MaxValue / divisor + 1;

    /// <summary>For ulongs. The quotient is the upper half of the product, shifted right.</summary>
    /// <param name="maximum">The largest number to divide.</param>
    /// <returns>
    /// If one bit of the factor is missing, half of what is left of the number without that upper half must be added to it
    /// before the shift.
    /// </returns>
    public static (ulong Factor, int Shift, bool IsBitMissing) ForULong(ulong divisor, ulong maximum)
    {
        var length = LengthOf(divisor);
        var factor = (UInt128.One << 63 + length) / divisor + 1;

        // How much too large the factor is adds up to less than one for all numbers.
        var excess = factor * divisor - (UInt128.One << 63 + length);
        if (excess * maximum < UInt128.One << 63 + length)
            return ((ulong)factor, length - 1, false);

        // 2^(64 + length) does not fit if the length is 64.
        var (quotient, rest) = UInt128.DivRem(UInt128.One << 63 + length, divisor);
        factor = quotient * 2 + (rest * 2 >= divisor ? 1u : 0u) + 1;
        return (unchecked((ulong)factor), length - 1, true);
    }

    /// <summary>The number of bits of the power of two that comes next.</summary>
    private static int LengthOf(ulong divisor) => 64 - BitOperations.LeadingZeroCount(divisor);
}
