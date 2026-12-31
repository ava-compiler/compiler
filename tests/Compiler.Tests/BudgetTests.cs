using Ava.Compiler.Benchmarks;

namespace Ava.Compiler.Tests;

/// <summary>The limit that does not depend on the computer. 'benchmarks/check.sh' checks the others.</summary>
internal static class BudgetTests
{
    public static (string Name, Action Body)[] All =>
    [
        ("budgets: size of the machine code", () =>
        {
            var size = Measurement.MeasureCode(Measurement.FindRoot()).GetAwaiter().GetResult();
            Assert.True(size <= Budgets.MachineCode, $"All benchmarks and examples have {size} bytes of machine code, and may have {Budgets.MachineCode}. " +
                "'benchmarks/compiler' with '--compare' shows which ones grew. If it is worth it, raise the limit in Budgets.cs.");
        }),
        ("budgets: the best run counts", () =>
        {
            Check([(30, 5), (9, 20)], [9, 5], runs: 2);
            Check([(9, 5)], [9, 5], runs: 1);
            Check([(11, 5), (12, 4)], [11, 4], runs: 5);
        }),
    ];

    /// <summary>Both limits are 10. The last run repeats.</summary>
    private static void Check((double First, double Second)[] results, double[] best, int runs)
    {
        var count = 0;
        var found = Budgets.FindBest([10, 10], () =>
        {
            var (first, second) = results[Math.Min(count++, results.Length - 1)];
            return Task.FromResult(new[] { first, second });
        }).GetAwaiter().GetResult();
        Assert.True(found.SequenceEqual(best) && count == runs, $"The best were {string.Join(" and ", found)} after {count} runs.");
    }
}
