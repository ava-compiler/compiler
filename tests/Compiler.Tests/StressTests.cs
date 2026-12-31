using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Ava.Compiler.Tests;

/// <summary>
/// Runs the programs in tests/stress, which get a seed and an amount of work, with changing settings. Most mistakes in the
/// scheduler only matter if a thread stops for a moment at the wrong place. So some builds have a library that stops at
/// random wherever a thread lets go of a lock or changes a state.
/// </summary>
internal static class StressTests
{
    private static readonly TimeSpan LongestTime = TimeSpan.FromSeconds(100);

    /// <summary>The programs, and how much work each does in about a second.</summary>
    private static readonly (string Name, int Work)[] Programs = [("heap", 15000), ("tasks", 15), ("cancellation", 1500), ("descriptors", 5000), ("pinning", 1000)];

    public static readonly (string Name, Action Body)[] All =
    [
        .. Programs.Select(program => ($"stress: {program.Name}", (Action)(() =>
        {
            using var build = new Build(program.Name);
            for (var seed = 0; seed < Settings.KindCount; seed++)
            {
                var problem = build.FindProblem(new Settings(seed), program.Work / 5);
                Assert.True(problem is null, $"seed {seed}: {problem}");
            }
        }))),
    ];

    /// <summary>'stress 0 60' runs for 60 s from seed 0. 'stress 0 60 heap' runs only that program.</summary>
    public static int RunLong(string[] arguments)
    {
        var first = int.Parse(arguments[0]);
        var end = TimeSpan.FromSeconds(int.Parse(arguments[1]));
        var programs = Programs.Where(program => arguments.Length < 3 || program.Name == arguments[2]).ToArray();
        var builds = programs.AsParallel().AsOrdered().Select(program => new Build(program.Name)).ToArray();
        var problems = new ConcurrentBag<string>();
        var time = Stopwatch.StartNew();
        var next = first - 1;
        Parallel.For(0, Math.Max(1, Environment.ProcessorCount / 4), _ =>
        {
            while (time.Elapsed < end)
            {
                var seed = Interlocked.Increment(ref next);
                var index = seed % programs.Length;
                var settings = new Settings(seed / programs.Length);
                if (builds[index].FindProblem(settings, programs[index].Work) is { } problem)
                {
                    problems.Add(problem);
                    Console.WriteLine($"{programs[index].Name}, {settings}: {problem}");
                }
            }
        });
        foreach (var build in builds)
            build.Dispose();
        Console.WriteLine($"{next - first + 1} runs, {problems.Count} problems");
        return problems.IsEmpty ? 0 : 1;
    }

    /// <summary>How to run a program, all of it chosen by the seed.</summary>
    private sealed record Settings(int Seed)
    {
        private static readonly string[] Threads = ["1", "2", "3", "8", "40"];

        /// <summary>So many seeds in a row have every number of threads both with and without pauses.</summary>
        public const int KindCount = 10;

        public bool HasPauses => Seed % 2 == 1;
        public bool CollectsAlways => Seed % 7 == 3;

        public (string Name, string Value)[] Environment =>
        [
            ("AVA_THREADS", Threads[Seed % Threads.Length]),
            .. Seed % 3 != 0 ? [("AVA_GC_NURSERY", "1")] : Array.Empty<(string, string)>(),
            .. Seed % 4 == 0 ? [("AVA_GC_HEAP_LIMIT", "160")] : Array.Empty<(string, string)>(),
            .. CollectsAlways ? [("AVA_GC_STRESS", "1")] : Array.Empty<(string, string)>(),
        ];

        public override string ToString() => $"seed {Seed}, pauses: {HasPauses}, {string.Join(" ", Environment.Select(setting => $"{setting.Name}={setting.Value}"))}";
    }

    /// <summary>A program, built with and without pauses.</summary>
    private sealed class Build : IDisposable
    {
        private readonly string directory = Directory.CreateTempSubdirectory("ava-stress-").FullName;

        public Build(string name)
        {
            var source = new SourceText($"{name}.ava", File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "stress", $"{name}.ava")));
            Compile(new SourceSet([source]), "normal");
            Compile(new SourceSet([source], library: CreateLibraryWithPauses(Path.Combine(directory, "library"))), "pauses");
        }

        private void Compile(SourceSet sources, string name)
        {
            var assembly = Path.Combine(directory, $"{name}.s");
            File.WriteAllText(assembly, AvaCompiler.CompileToAssembly(sources));
            Assert.Equal(0, Program.BuildNative(Path.Combine(directory, name), assembly), "Native build failed.");
        }

        public string? FindProblem(Settings settings, int work)
        {
            var start = new ProcessStartInfo(Path.Combine(directory, settings.HasPauses ? "pauses" : "normal"))
            {
                RedirectStandardError = true,
                ArgumentList = { $"{settings.Seed}", $"{(settings.CollectsAlways ? work / 200 + 1 : work)}" },
            };
            foreach (var (name, value) in settings.Environment)
                start.Environment[name] = value;
            using var process = Process.Start(start)!;
            var error = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(LongestTime))
            {
                process.Kill();
                return "does not end";
            }
            return process.ExitCode == 42 ? null : $"exit code {process.ExitCode} {error.Result.Trim()}";
        }

        public void Dispose() => Directory.Delete(directory, recursive: true);
    }

    private static Library CreateLibraryWithPauses(string target)
    {
        var original = Path.Combine(AppContext.BaseDirectory, "library");
        var count = 0;
        foreach (var path in Directory.GetFiles(original, "*", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(path);
            var relative = Path.GetRelativePath(original, path);
            if (relative.StartsWith(Path.Combine("tasks", "src"), StringComparison.Ordinal))
            {
                text = Regex.Replace(text, @"^( +)(Exit\(\);|ExitInOrder\(\);|ExchangeState\(.*\);)$", Add("$1$2\n$1Pauses.Pause();"), RegexOptions.Multiline);
                text = Regex.Replace(text, @"^( +)(Enter\(\);|if \(.*ChangeState\(.*|next\.work\.Wake\(.*)$", Add("$1Pauses.Pause();\n$1$2"), RegexOptions.Multiline);
            }
            var copy = Path.Combine(target, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.WriteAllText(copy, text);
        }
        Assert.True(count >= 40, $"Only {count} places for pauses were found.");
        File.WriteAllText(Path.Combine(target, "tasks", "src", "Pauses.ava"), """
            namespace Ava;

            internal unsafe sealed class Pauses
            {
                Pauses() { }

                // Stops in one of 16 cases, for up to a tenth of a millisecond or so.
                internal static void Pause()
                {
                    var time = Runtime.Clock() / 16L;
                    if (time % 16L == 0L)
                    {
                        var left = time / 16L % 64L;
                        while (left > 0L)
                        {
                            Runtime.Spin(0);
                            left = left - 1L;
                        }
                    }
                }
            }
            """);
        return Library.Load(target);

        MatchEvaluator Add(string replacement) => match =>
        {
            count++;
            return match.Result(replacement);
        };
    }
}
