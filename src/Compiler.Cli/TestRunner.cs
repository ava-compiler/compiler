using System.Diagnostics;
using System.Globalization;
using Ava.Compiler;

namespace Ava.Cli;

/// <summary>Runs each test in a process of its own, so that a panic ends only that test (D203).</summary>
internal static class TestRunner
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(60);

    /// <returns>Whether every test passed.</returns>
    public static async Task<bool> Run(string program, IReadOnlyList<string> names, string? filter, TimeSpan timeout)
    {
        var chosen = names.Index().Where(test => filter is null || test.Item.Contains(filter, StringComparison.Ordinal)).ToArray();
        if (chosen.Length == 0)
            throw new CommandException($"No test's name contains '{filter}'.");
        var total = Stopwatch.StartNew();
        using var places = new SemaphoreSlim(Environment.ProcessorCount);
        var runs = chosen.Select(async test =>
        {
            await places.WaitAsync();
            try
            {
                return await RunOne(program, test.Index, timeout, []);
            }
            finally
            {
                places.Release();
            }
        }).ToArray();
        var failures = 0;
        foreach (var ((_, name), run) in chosen.Zip(runs))
        {
            var (problem, time) = await run;
            Console.WriteLine($"{(problem is null ? "PASS" : "FAIL")} {name} ({time.TotalMilliseconds.ToString("0", CultureInfo.InvariantCulture)} ms)");
            if (problem is null)
                continue;
            failures++;
            foreach (var line in problem.TrimEnd().Split('\n'))
                Console.WriteLine($"     {line}");
        }
        Console.WriteLine($"{chosen.Length - failures} of {chosen.Length} tests passed in {total.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture)} s");
        return failures == 0;
    }

    /// <summary>Runs one test or benchmark. The problem is null if there was none.</summary>
    internal static async Task<(string? Problem, TimeSpan Time)> RunOne(string program, int index, TimeSpan timeout, (string Name, string Value)[] environment,
        bool onFastCores = false)
    {
        var watch = Stopwatch.StartNew();
        var (exitCode, output, error) = await Toolchain.Capture(
            program, [], [("AVA_TEST", index.ToString(CultureInfo.InvariantCulture)), ("AVA_TRACE", "1"), .. environment], timeout, onFastCores);
        var time = watch.Elapsed;
        if (exitCode == 0)
            return (null, time);
        var problem = output + await DescribeTrace(program, error);
        if (exitCode is null)
            problem += $"Stopped because it still ran after {timeout.TotalSeconds} s.";
        else if (string.IsNullOrWhiteSpace(problem))
            problem = exitCode is > 128 and <= 128 + 64 ? $"Ended by signal {exitCode - 128}." : $"Exited with {exitCode}.";
        return (problem, time);
    }

    /// <summary>Replaces the addresses that a panic prints with the lines of the program that they belong to.</summary>
    private static async Task<string> DescribeTrace(string program, string error)
    {
        const string Prefix = "  at ava code 0x";
        var lines = error.Split('\n');

        // A return address belongs to the call before it.
        var addresses = lines
            .Where(line => TryParseAddress(line, out _))
            .Select(line => TryParseAddress(line, out var address) ? $"0x{address - 1:x}" : "")
            .ToArray();
        if (addresses.Length == 0)
            return error;

        // Calls that were replaced by the code of the function have no return address, but -i knows them.
        var (_, output, _) = await Toolchain.Capture("addr2line", ["-i", "-e", program, .. addresses]);
        var library = Path.Combine(AppContext.BaseDirectory, "library");
        var places = output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(place => place.IndexOf(" (discriminator ", StringComparison.Ordinal) is var end and >= 0 ? place[..end] : place)
            .Where(place => !place.StartsWith(library, StringComparison.Ordinal) && !place.StartsWith('?'))
            .Select(place => $"  at {place}")
            .ToArray();

        // The last line is where the test is declared, which may be the same as the one before.
        places = [.. places.Where((place, index) => index == 0 || place != places[index - 1])];
        return string.Join('\n', lines.Where(line => !TryParseAddress(line, out _) && line.Length != 0).Concat(places)) + "\n";

        static bool TryParseAddress(string line, out long address)
        {
            address = 0;
            return line.StartsWith(Prefix, StringComparison.Ordinal) &&
                long.TryParse(line.AsSpan(Prefix.Length), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out address);
        }
    }
}
