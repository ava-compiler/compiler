using System.Diagnostics;
using System.Globalization;
using Ava.Cli;

namespace Ava.Compiler.Benchmarks;

/// <summary>
/// Measures the compiler itself: the time and the memory of its parts, a whole 'ava build', and the size of what it makes.
///
/// Like 'ava bench', this saves the program and not its times, which can be 20% apart from hour to hour. The saved
/// compiler runs in turns with the new one, and both compile the programs of this version of the repository.
/// </summary>
internal static class Program
{
    private const string FileName = "Compiler.Benchmarks.dll";
    private const string Usage = """
        usage: dotnet benchmarks/compiler/bin/Release/net10.0/Compiler.Benchmarks.dll [--save <folder> | --compare <folder>]

        --save       Copy this build of the compiler to a folder, without measuring
        --compare    Measure the build in a folder too, and show the difference
        """;

    private const int Rounds = 5;

    /// <summary>Smaller differences of times are never called a change.</summary>
    private const double SmallestChange = 0.01;

    /// <summary>The smallest program, and one that uses much of the library.</summary>
    private static readonly string[] coldPrograms = [Path.Combine("examples", "Return42.ava"), Path.Combine("benchmarks", "Collections.ava")];

    private static async Task<int> Main(string[] args)
    {
        using var signals = Children.StopOnSignals();
        try
        {
            switch (args)
            {
                case ["measure", var root]:
                    await Measurement.Print(root);
                    return 0;
                case ["--save", var folder]:
                    Copy(AppContext.BaseDirectory, folder);
                    return 0;
                case []:
                    await Run(null);
                    return 0;
                case ["--compare", var folder] when File.Exists(Path.Combine(folder, FileName)):
                    await Run(Path.GetFullPath(folder));
                    return 0;
                default:
                    Console.Error.WriteLine(Usage);
                    return 2;
            }
        }
        catch (CommandException exception)
        {
            Console.Error.WriteLine(exception.Message);
            return exception.ExitCode;
        }
    }

    private static async Task Run(string? savedFolder)
    {
        var root = FindRoot();
        var (runs, savedRuns) = (new List<Measurement>(), new List<Measurement>());
        for (var round = 0; round < Rounds; round++)
        {
            // Neither is always the first.
            if (round % 2 == 1)
                await MeasureSaved();
            runs.Add(await Measure(AppContext.BaseDirectory, root));
            if (round % 2 == 0)
                await MeasureSaved();
        }

        var phases = runs[0].Milliseconds.Keys.Select(key => key.Phase).Distinct();
        var rows = new List<string[]> { new[] { "Part, for all programs", "Time", "", "Memory", "" } };
        foreach (var phase in phases.Prepend(null))
        {
            rows.Add(
            [
                phase ?? "all of the compiler",
                .. DescribeTime(run => run.Milliseconds.Where(item => phase is null ? Measurement.IsCompiler(item.Key.Phase) : item.Key.Phase == phase).Sum(item => item.Value)),
                .. phase is null || Measurement.IsCompiler(phase) ? DescribeBytes(run => run.Bytes.Where(item => phase is null || item.Key.Phase == phase).Sum(item => item.Value)) : ["", ""],
            ]);
        }
        Print(rows);

        var parts = runs[0].Sizes.Keys.Select(key => key.Part).Distinct().ToArray();
        rows = [["Program", "Compiler", "", .. parts.SelectMany(part => new[] { part, "" })]];
        foreach (var program in runs[0].Hashes.Keys.Append(null))
        {
            rows.Add(
            [
                program ?? "all",
                .. DescribeTime(run => run.Milliseconds.Where(item => IsChosen(item.Key.Program) && Measurement.IsCompiler(item.Key.Phase)).Sum(item => item.Value)),
                .. parts.SelectMany(part => DescribeBytes(run => run.Sizes.Where(item => IsChosen(item.Key.Program) && item.Key.Part == part).Sum(item => item.Value))),
            ]);

            bool IsChosen(string name) => program is null || name == program;
        }
        Print(rows);
        if (savedFolder is not null)
        {
            var different = runs[0].Hashes.Where(item => savedRuns[0].Hashes.GetValueOrDefault(item.Key) != item.Value).Select(item => item.Key).ToArray();
            Console.WriteLine(different.Length == 0 ? "All assembly is the same" : $"The assembly is different for {string.Join(", ", different)}");
        }

        async Task MeasureSaved()
        {
            if (savedFolder is not null)
                savedRuns.Add(await Measure(savedFolder, root));
        }

        string[] DescribeTime(Func<Measurement, double> select)
        {
            var times = runs.Select(select).ToArray();
            var ratios = savedRuns.Select(select).Zip(times, (old, time) => time / old).ToArray();
            var isChange = ratios.All(ratio => ratio < 1) || ratios.All(ratio => ratio > 1);
            return [BenchmarkRunner.FormatTime(Measurement.Median(times) * 1e6), ratios.Length != 0 && isChange ? DescribeChange(Measurement.Median(ratios), SmallestChange) : ""];
        }

        string[] DescribeBytes(Func<Measurement, double> select)
        {
            var bytes = Measurement.Median(runs.Select(select));
            return [BenchmarkRunner.FormatBytes(bytes), savedRuns.Count == 0 ? "" : DescribeChange(bytes / Measurement.Median(savedRuns.Select(select)), 0.0005)];
        }
    }

    private static string DescribeChange(double ratio, double smallest) =>
        Math.Abs(ratio - 1) < smallest || !double.IsFinite(ratio) ? "" : ((ratio - 1) * 100).ToString("+0.0;-0.0", CultureInfo.InvariantCulture) + "%";

    private static async Task<Measurement> Measure(string folder, string root)
    {
        var result = Measurement.Parse(await RunDotnet([Path.Combine(folder, FileName), "measure", root], ("DOTNET_TieredCompilation", "0")));
        var output = Path.Combine(Directory.CreateTempSubdirectory("ava-").FullName, "program");
        try
        {
            foreach (var program in coldPrograms)
            {
                var time = Stopwatch.StartNew();
                await RunDotnet([Path.Combine(folder, "ava.dll"), "build", Path.Combine(root, program), "-o", output]);
                result.Milliseconds.Add(("", $"'ava build' {Path.GetFileName(program)}"), time.Elapsed.TotalMilliseconds);
            }
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(output)!, recursive: true);
        }
        return result;
    }

    private static async Task<string> RunDotnet(string[] arguments, params (string Name, string Value)[] environment)
    {
        var (exitCode, output, error) = await Toolchain.Capture("dotnet", arguments, environment, onFastCores: true);
        return exitCode == 0 ? output : throw new CommandException($"error: 'dotnet {string.Join(' ', arguments)}' failed\n{output}{error}");
    }

    private static string FindRoot()
    {
        for (var directory = AppContext.BaseDirectory; directory is not null; directory = Path.GetDirectoryName(directory))
        {
            if (File.Exists(Path.Combine(directory, "Ava.sln")))
                return directory;
        }
        throw new CommandException("error: Run this from where it was built, because it needs the programs of the repository.");
    }

    private static void Copy(string from, string to)
    {
        foreach (var path in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, path));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(path, target, overwrite: true);
        }
    }

    private static void Print(IReadOnlyList<string[]> rows)
    {
        var widths = Enumerable.Range(0, rows[0].Length).Select(column => rows.Max(row => row[column].Length)).ToArray();
        foreach (var row in rows)
        {
            var cells = row.Select((cell, column) => column == 0 ? cell.PadRight(widths[column]) : (widths[column] == 0 ? "" : "  ") + cell.PadLeft(widths[column]));
            Console.WriteLine(string.Concat(cells).TrimEnd());
        }
        Console.WriteLine();
    }
}
