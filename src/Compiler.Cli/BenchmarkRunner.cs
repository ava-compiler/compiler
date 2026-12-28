using System.Globalization;

namespace Ava.Cli;

/// <summary>What one call of a benchmark takes.</summary>
/// <param name="Bytes">How much memory it allocates.</param>
internal readonly record struct Measurement(double Nanoseconds, double Bytes);

/// <summary>
/// Measures each benchmark in several processes, because two processes with the same program often differ more than
/// two measurements in one. The benchmarks take turns, so that something else that uses the computer for a while
/// does not slow down all runs of the same one.
///
/// What is saved is the program and not its times: processors change their speed all the time, so that times from
/// another hour can be 20% apart without any change. The saved program is measured again, in turns with the new one.
/// </summary>
internal static class BenchmarkRunner
{
    private const int Rounds = 7;

    /// <summary>Differences below this are never called a change.</summary>
    private const double SmallestChange = 0.01;

    /// <summary>One benchmark, and where it is in the saved program, or -1.</summary>
    private sealed record Benchmark(string Name, int Index, int SavedIndex)
    {
        public List<Measurement> Runs { get; } = [];
        public List<Measurement> SavedRuns { get; } = [];
        public string? Problem { get; set; }
    }

    /// <returns>Whether every benchmark could be measured.</returns>
    public static async Task<bool> Run(string program, IReadOnlyList<string> names, string? filter, TimeSpan timeout, string savedProgram, bool save)
    {
        var savedNames = savedProgram + ".names";
        var saved = File.Exists(savedProgram) && File.Exists(savedNames) ? File.ReadAllLines(savedNames) : [];
        var benchmarks = names.Index()
            .Where(item => filter is null || item.Item.Contains(filter, StringComparison.Ordinal))
            .Select(item => new Benchmark(item.Item, item.Index, Array.IndexOf(saved, item.Item)))
            .ToArray();
        if (benchmarks.Length == 0)
            throw new CommandException($"No benchmark's name contains '{filter}'.");
        var directory = Directory.CreateTempSubdirectory("ava-").FullName;
        try
        {
            for (var round = 0; round < Rounds; round++)
            {
                foreach (var benchmark in benchmarks.Where(benchmark => benchmark.Problem is null))
                {
                    ShowProgress($"round {round + 1} of {Rounds}: {benchmark.Name}");

                    // Neither program is always the first.
                    if (round % 2 == 1)
                        await MeasureSaved(benchmark);
                    (var run, benchmark.Problem) = await Measure(program, benchmark.Index, timeout, directory);
                    benchmark.Runs.Add(run);
                    if (round % 2 == 0)
                        await MeasureSaved(benchmark);
                }
            }
        }
        finally
        {
            ShowProgress("");
            Directory.Delete(directory, recursive: true);
        }

        Print([.. benchmarks.Where(benchmark => benchmark.Problem is null)], saved.Length != 0);
        var failed = benchmarks.Where(benchmark => benchmark.Problem is not null).ToArray();
        foreach (var benchmark in failed)
        {
            Console.WriteLine($"FAIL {benchmark.Name}");
            foreach (var line in benchmark.Problem!.TrimEnd().Split('\n'))
                Console.WriteLine($"     {line}");
        }
        if (save && failed.Length == 0)
        {
            File.Copy(program, savedProgram, overwrite: true);
            File.WriteAllLines(savedNames, names);
            Console.WriteLine("Saved to compare later runs with");
        }
        return failed.Length == 0;

        async Task MeasureSaved(Benchmark benchmark)
        {
            // If the saved one fails, there is nothing to compare with.
            if (benchmark.SavedIndex >= 0 && await Measure(savedProgram, benchmark.SavedIndex, timeout, directory) is { Problem: null } result)
                benchmark.SavedRuns.Add(result.Run);
        }
    }

    private static async Task<(Measurement Run, string? Problem)> Measure(string program, int index, TimeSpan timeout, string directory)
    {
        var output = Path.Combine(directory, "result");
        File.Delete(output);
        var (problem, _) = await TestRunner.RunOne(program, index, timeout, [("AVA_BENCHMARK", output)], onFastCores: true);
        if (problem is not null)
            return (default, problem);
        return File.Exists(output) && Parse(File.ReadAllText(output)) is { } run ? (run, null) : (default, "It ended the program before it could be measured.");
    }

    /// <summary>Reads the calls in a batch, the number of batches, the bytes that all of them allocated, and the time of one batch.</summary>
    private static Measurement? Parse(string text)
    {
        var parts = text.Split(' ');
        var numbers = new long[4];
        for (var index = 0; index < numbers.Length; index++)
        {
            if (parts.Length != numbers.Length || !long.TryParse(parts[index], NumberStyles.None, CultureInfo.InvariantCulture, out numbers[index]))
                return null;
        }
        return numbers[0] == 0 || numbers[1] == 0 ? null : new((double)numbers[3] / numbers[0], (double)numbers[2] / numbers[0] / numbers[1]);
    }

    /// <summary>It only is a change if the new one was faster in every round, or slower in every round.</summary>
    /// <param name="runs">The runs of the new program, each made next to the one of the saved program at the same place.</param>
    internal static string Compare(IReadOnlyList<Measurement> runs, IReadOnlyList<Measurement> saved)
    {
        if (saved.Count != runs.Count)
            return "";
        var ratios = runs.Zip(saved, (run, old) => run.Nanoseconds / old.Nanoseconds).ToArray();
        var change = Median(ratios) - 1;
        var isChange = (ratios.All(ratio => ratio < 1) || ratios.All(ratio => ratio > 1)) && Math.Abs(change) >= SmallestChange;
        var text = isChange ? $"{(change < 0 ? "-" : "+")}{Percent(Math.Abs(change))} time" : "about the same";
        var (bytes, savedBytes) = (Median(runs.Select(run => run.Bytes)), Median(saved.Select(run => run.Bytes)));
        var difference = Math.Abs(bytes - savedBytes);
        return difference >= 1 && difference >= savedBytes * SmallestChange ? $"{text}, memory was {FormatBytes(savedBytes)}" : text;
    }

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToArray();
        return sorted[sorted.Length / 2];
    }

    private static void Print(IReadOnlyList<Benchmark> benchmarks, bool compares)
    {
        if (benchmarks.Count == 0)
            return;
        var rows = new List<string[]> { new[] { "Benchmark", "Time", "Varies", "Memory", compares ? "Compared to saved" : "" } };
        foreach (var benchmark in benchmarks)
        {
            var times = benchmark.Runs.Select(run => run.Nanoseconds).Order().ToArray();
            var time = Median(times);
            // The fastest and the slowest one do not count, because something else may have used the computer.
            rows.Add([benchmark.Name, FormatTime(time), $"±{Percent((times[^2] - times[1]) / 2 / time)}", FormatBytes(Median(benchmark.Runs.Select(run => run.Bytes))), Compare(benchmark.Runs, benchmark.SavedRuns)]);
        }
        var widths = Enumerable.Range(0, 5).Select(column => rows.Max(row => row[column].Length)).ToArray();
        foreach (var row in rows)
            Console.WriteLine($"{row[0].PadRight(widths[0])}  {row[1].PadLeft(widths[1])}  {row[2].PadLeft(widths[2])}  {row[3].PadLeft(widths[3])}  {row[4]}".TrimEnd());
    }

    /// <summary>Replaces the line in a terminal that says what is being done.</summary>
    private static void ShowProgress(string text)
    {
        if (!Console.IsErrorRedirected)
            Console.Error.Write($"\r\u001b[K{text}");
    }

    internal static string FormatTime(double nanoseconds) => nanoseconds switch
    {
        < 999.5 => $"{Digits(nanoseconds)} ns",
        < 999.5e3 => $"{Digits(nanoseconds / 1e3)} us",
        < 999.5e6 => $"{Digits(nanoseconds / 1e6)} ms",
        _ => $"{Digits(nanoseconds / 1e9)} s",
    };

    internal static string FormatBytes(double bytes) => bytes switch
    {
        < 999.5 => $"{Math.Round(bytes).ToString("0", CultureInfo.InvariantCulture)} B",
        < 999.5e3 => $"{Digits(bytes / 1e3)} KB",
        < 999.5e6 => $"{Digits(bytes / 1e6)} MB",
        _ => $"{Digits(bytes / 1e9)} GB",
    };

    /// <summary>Three digits that count.</summary>
    private static string Digits(double value) =>
        value.ToString(value < 9.995 ? "0.00" : value < 99.95 ? "0.0" : "0", CultureInfo.InvariantCulture);

    private static string Percent(double part) => (part * 100).ToString("0.0", CultureInfo.InvariantCulture) + "%";
}
