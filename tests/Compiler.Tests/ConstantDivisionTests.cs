using System.Numerics;

namespace Ava.Compiler.Tests;

/// <summary>Tests dividing by constants, which multiplies instead.</summary>
internal static class ConstantDivisionTests
{
    public static readonly (string Name, Action Body)[] All =
    [
        ("constant division: factors for ints", () =>
        {
            foreach (var divisor in Numbers(31).Select(number => (int)number))
            {
                var (factor, shift) = ConstantDivision.ForInt(divisor);
                foreach (var size in NumbersAround((ulong)divisor, 1UL << 31))
                {
                    foreach (var number in new[] { unchecked((int)size), unchecked((int)-(long)size) })
                        Assert.Equal(number / divisor, (int)(checked(number * factor) >> shift) + (number < 0 ? 1 : 0), $"{number} / {divisor}");
                }
            }
        }),
        ("constant division: factors for uints", () =>
        {
            foreach (var divisor in Numbers(32).Select(number => (uint)number))
            {
                foreach (var number in NumbersAround(divisor, uint.MaxValue))
                    Assert.Equal(number / divisor, Math.BigMul(number, ConstantDivision.ForUInt(divisor), out _), $"{number} / {divisor}");
            }
        }),
        ("constant division: factors for ulongs", () => CheckULongs(ulong.MaxValue, 64)),
        ("constant division: factors for longs", () => CheckULongs(1UL << 63, 63)),
        Compare("int", ["1", "2", "3", "5", "7", "8", "10", "100", "641", "1000", "4096", "1000000007", "1073741824", "2147483646", "2147483647", "-1", "-3", "-8"],
            ["0", "1", "2", "7", "9", "10", "99", "4095", "4096", "1073741824", "2147483646", "2147483647", "-1", "-2", "-7", "-8", "-9", "-100", "-4097", "-2147483647", "-2147483647 - 1"], skipMinimumByMinusOne: true),
        Compare("uint", ["1u", "2u", "3u", "7u", "10u", "641u", "4096u", "2147483647u", "2147483648u", "2147483649u", "4294967295u"],
            ["0u", "1u", "6u", "7u", "4095u", "4096u", "2147483647u", "2147483648u", "4294967294u", "4294967295u"]),
        Compare("long", ["1L", "2L", "3L", "7L", "10L", "1000L", "4096L", "86400000L", "4294967296L", "6148914691236517205L", "4611686018427387904L", "9223372036854775807L", "-1L", "-7L"],
            ["0L", "1L", "6L", "7L", "4096L", "4294967295L", "4294967296L", "9223372036854775806L", "9223372036854775807L", "-1L", "-7L", "-8L", "-4097L", "-9223372036854775807L", "-9223372036854775807L - 1L"],
            skipMinimumByMinusOne: true),
        Compare("ulong", ["1UL", "2UL", "3UL", "7UL", "10UL", "641UL", "4294967296UL", "9223372036854775807UL", "9223372036854775808UL", "9223372036854775809UL", "18446744073709551615UL"],
            ["0UL", "1UL", "6UL", "7UL", "10UL", "4294967295UL", "4294967296UL", "9223372036854775807UL", "9223372036854775808UL", "18446744073709551614UL", "18446744073709551615UL"]),
        ("constant division: no division is left", () =>
        {
            var code = AvaCompiler.CompileToAssembly(Program.WrapClass("static int F(int[] a) => a[0] / 10 + a[0] % 10; static int Main() => F(new int[] { 42 });"));
            var start = code.IndexOf("\nAva_", StringComparison.Ordinal);
            Assert.True(start >= 0, "There is no function.");
            Assert.True(!code[start..].Contains("idiv"), "A division is left.");
        }),
    ];

    /// <summary>Divides by constants, and by the same numbers from memory, which really divides.</summary>
    private static (string, Action) Compare(string type, string[] divisors, string[] numbers, bool skipMinimumByMinusOne = false) => ($"constant division: {type}", () =>
    {
        var checks = divisors.Select((divisor, index) =>
        {
            var condition = skipMinimumByMinusOne && divisor.StartsWith("-1", StringComparison.Ordinal) && divisor.Length <= 3 ? "n != low && " : "";
            return $"static int F{index}({type} n, {type} d, {type} low) {{ if ({condition}(n / {divisor} != n / d || n % {divisor} != n % d)) {{ return {index + 1}; }} return 0; }} ";
        });
        var calls = divisors.Select((_, index) => $"if (F{index}(n, d[{index}], low) != 0) {{ return {index + 1}; }} ");
        var low = numbers[^1];
        Program.AssertProgram("", $"{string.Concat(checks)} static int Main() {{ var low = {low}; var d = new {type}[] {{ {string.Join(", ", divisors)} }}; " +
            $"var all = new {type}[] {{ {string.Join(", ", numbers)} }}; for (var i = 0; i < all.Length; i++) {{ var n = all[i]; {string.Concat(calls)} }} return 42; }}", 42);
    });

    private static void CheckULongs(ulong maximum, int bits)
    {
        foreach (var divisor in Numbers(bits))
        {
            var (factor, shift, isBitMissing) = ConstantDivision.ForULong(divisor, maximum);
            foreach (var number in NumbersAround(divisor, maximum))
            {
                var upper = Math.BigMul(number, factor, out _);
                var result = (isBitMissing ? (number - upper >> 1) + upper : upper) >> shift;
                Assert.Equal(number / divisor, result, $"{number} / {divisor}");
            }
        }
    }

    /// <summary>Divisors of up to that many bits that are not a power of two.</summary>
    private static IEnumerable<ulong> Numbers(int bits)
    {
        var random = new Random(1);
        var near = Enumerable.Range(1, bits).SelectMany(bit => new[] { (UInt128.One << bit) - 1, (UInt128.One << bit) + 1 });
        return Enumerable.Range(3, 1000).Select(number => (UInt128)number)
            .Concat(near)
            .Concat(Enumerable.Range(0, 20000).Select(_ => (UInt128)((ulong)random.NextInt64(long.MinValue, long.MaxValue) >> random.Next(64 - bits, 62))))
            .Where(number => number > 2 && number < UInt128.One << bits && !UInt128.IsPow2(number))
            .Select(number => (ulong)number);
    }

    /// <summary>Where a quotient changes is where a factor that is too inexact fails first.</summary>
    private static IEnumerable<ulong> NumbersAround(ulong divisor, ulong maximum)
    {
        var last = maximum / divisor * divisor;
        return new UInt128[] { 0, 1, divisor - 1, divisor, (UInt128)divisor + 1, last - 1, last, (UInt128)last + 1, maximum - 1, maximum, maximum / 2 / divisor * divisor - 1 }
            .Where(number => number <= maximum).Select(number => (ulong)number);
    }
}
