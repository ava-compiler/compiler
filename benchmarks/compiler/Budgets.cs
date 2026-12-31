using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Ava.Cli;

namespace Ava.Compiler.Benchmarks;

/// <summary>
/// Limits that programs and the compiler must keep to (D270, D271). They find large mistakes. Small ones show when
/// comparing with a saved version.
///
/// Times and pauses are for an Intel Core Ultra 5 125H, and about 1.5 times what it needed at first.
/// </summary>
internal static partial class Budgets
{
    /// <summary>Of the machine code of all programs that <see cref="Measurement"/> compiles, in bytes. The tests check it.</summary>
    public const long MachineCode = 127_000;

    private const int Runs = 5;

    private static readonly (string Program, double Milliseconds, double Pause, double Mebibytes)[] programs =
    [
        ("Allocation", 1300, 1, 20),
        ("BinaryTrees", 750, 200, 180),
        ("Collections", 1900, 4, 115),
        ("Compaction", 5200, 280, 305),
        ("Tasks", 800, 50, 65),
        ("Threads", 1300, 16, 125),
    ];

    private static readonly (string Name, double Limit, string Unit, Func<Measurement, double> Select)[] compiler =
    [
        ("compiler, all programs", 1400, "ms", run => run.Milliseconds.Where(item => Measurement.IsCompiler(item.Key.Phase)).Sum(item => item.Value)),
        ("ava build Return42.ava", 1100, "ms", run => run.Milliseconds[("", "'ava build' Return42.ava")]),
        ("ava build Collections.ava", 1700, "ms", run => run.Milliseconds[("", "'ava build' Collections.ava")]),
        ("machine code, all programs", MachineCode / 1000.0, "KB", run => run.Sizes.Where(item => item.Key.Part == "code").Sum(item => item.Value) / 1000),
        ("Return42, file", 61, "KB", run => run.Sizes[("Return42", "file")] / 1000),
    ];

    /// <summary>Whether everything keeps to its limits. Prints the best of the runs.</summary>
    /// <param name="measure">Measures the compiler once.</param>
    public static async Task<bool> Check(string root, Func<Task<Measurement>> measure)
    {
        var isGood = await Check([.. compiler.Select(limit => (limit.Name, limit.Limit, limit.Unit))], async () =>
        {
            var run = await measure();
            return [.. compiler.Select(limit => limit.Select(run))];
        });

        var directory = Directory.CreateTempSubdirectory("ava-").FullName;
        try
        {
            foreach (var (name, milliseconds, pause, mebibytes) in programs)
            {
                var path = Path.Combine(directory, name);
                await Run("dotnet", Path.Combine(AppContext.BaseDirectory, "ava.dll"), "build", Path.Combine(root, "benchmarks", $"{name}.ava"), "-o", path);
                isGood &= await Check([(name, milliseconds, "ms"), ($"{name}, longest pause", pause, "ms"), ($"{name}, memory", mebibytes, "MiB")], () => MeasureProgram(path));
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
        Console.WriteLine(isGood ? "Everything is within its limits." : "Some limits are exceeded.");
        return isGood;
    }

    private static async Task<bool> Check((string Name, double Limit, string Unit)[] limits, Func<Task<double[]>> measure)
    {
        var best = await FindBest([.. limits.Select(limit => limit.Limit)], measure);
        var isGood = true;
        foreach (var (index, (name, limit, unit)) in limits.Index())
        {
            var isKept = best[index] <= limit;
            isGood &= isKept;
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{(isKept ? "ok  " : "FAIL")}  {name,-28} {best[index],8:0.0} of {limit,6:0} {unit}"));
        }
        return isGood;
    }

    /// <summary>
    /// Other programs can only make a run worse, so the best one counts for each limit. That is why no more runs are
    /// needed once all limits were kept.
    /// </summary>
    internal static async Task<double[]> FindBest(double[] limits, Func<Task<double[]>> measure)
    {
        var best = Enumerable.Repeat(double.PositiveInfinity, limits.Length).ToArray();
        for (var run = 0; run < Runs && !best.Zip(limits).All(item => item.First <= item.Second); run++)
            best = [.. best.Zip(await measure(), Math.Min)];
        return best;
    }

    private static async Task<double[]> MeasureProgram(string path)
    {
        var time = Stopwatch.StartNew();
        var statistics = await Run(path);
        var elapsed = time.Elapsed.TotalMilliseconds;
        return [elapsed, Read(LongestPause()), Read(MostMemory())];

        double Read(Regex pattern) => pattern.Match(statistics) is { Success: true } match
            ? double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture)
            : throw new CommandException($"error: '{path}' did not print its statistics\n{statistics}");
    }

    /// <summary>Returns what the program printed as errors.</summary>
    private static async Task<string> Run(string program, params string[] arguments)
    {
        var (exitCode, output, error) = await Toolchain.Capture(program, arguments, [("AVA_GC_STATS", "1")], onFastCores: true);
        return exitCode == 0 ? error : throw new CommandException($"error: '{program} {string.Join(' ', arguments)}' failed\n{output}{error}");
    }

    [GeneratedRegex(@"([\d.]+) longest\n")]
    private static partial Regex LongestPause();

    [GeneratedRegex(@"([\d.]+) MiB most memory")]
    private static partial Regex MostMemory();
}
