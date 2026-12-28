using System.Text.RegularExpressions;
using Ava.Cli;
using static Ava.Compiler.Tests.ProjectTests;

namespace Ava.Compiler.Tests;

/// <summary>'ava bench' (D260).</summary>
internal static class BenchmarkTests
{
    public static (string Name, Action Body)[] All =>
    [
        ("ava bench: measures, saves, and compares", () => InProject("", folder =>
        {
            Write(folder, "src/Program.ava", "class Program { static int Main() { panic(); } }");
            // This would not compile, but belongs to 'ava test'.
            Write(folder, "tests/T.ava", "class T { [Test] static void F() => nonsense; }");
            Write(folder, "benchmarks/B.ava", """
                class B {
                    [Bench] static async Task<int> Waits() { await Task.Delay(5); return 1; }
                    [Bench] static byte[] Allocates() => new byte[1000];
                    [Bench] static void Starts() { _ = Later(); }
                    static async Task Later() { await Task.Delay(0); }
                }
                """);
            var (exitCode, output, error) = RunAva(null, folder, "bench", "--save");
            Assert.Equal((0, ""), (exitCode, error), output + error);
            Assert.True(Regex.IsMatch(output, @"^Benchmark +Time +Varies +Memory\nB\.Waits +[5-9]\.\d\d ms +±\d+\.\d% +.*\nB\.Allocates +\S+ (ns|us) +±\S+ +1\.0[12] KB\nB\.Starts .*\nSaved to compare later runs with\n$"), output);

            // Another place, a shorter time, more memory, and one that was not there.
            Write(folder, "benchmarks/B.ava", """
                class A { [Bench] static void New() { } }
                class B {
                    [Bench] static byte[] Allocates() => new byte[1000];
                    [Bench] static async Task<int[]> Waits() { await Task.Delay(1); return new int[5000]; }
                }
                """);
            (exitCode, output, error) = RunAva(null, folder, "bench");
            Assert.Equal((0, ""), (exitCode, error), output + error);
            Assert.True(Regex.IsMatch(output, @"^Benchmark +Time +Varies +Memory  Compared to saved\nA\.New [^\n]* B\nB\.Allocates [^\n]*\nB\.Waits [^\n]*  -[78]\d\.\d% time, memory was \d+ B\n$"), output);

            CheckFiles(folder, "ava.jsonc", "benchmarks/B.ava", "build/app.benchmarks", "build/app.benchmarks.saved", "build/app.benchmarks.saved.names", "src/Program.ava", "tests/T.ava");
            Check(RunAva(null, folder, "clean").ExitCode, 0);
            CheckFiles(folder, "ava.jsonc", "benchmarks/B.ava", "src/Program.ava", "tests/T.ava");
        })),
        ("ava bench: failures", () => InProject("", folder =>
        {
            Write(folder, "src/B.ava", """
                readonly class Bad : IError { public string Message() => "it broke"; }
                class B {
                    [Import("exit")] static extern void Exit(int code);
                    [Bench] static void Panics() { panic(); }
                    [Bench] static Result<int, Bad> Fails() => Err(new Bad());
                    [Bench] static async Task Canceled() { await TaskGroup.Open(async g => { g.Cancel(); var t = g.RunAsync(() => Task.Delay(1)); await t; }); }
                    [Bench] static void Ends() { unsafe { Exit(0); } }
                }
                """);
            var (exitCode, output, _) = RunAva(null, folder, "bench", "--save");
            Assert.Equal(1, exitCode);
            Assert.Contains("FAIL B.Panics\n", output);
            Assert.Contains("src/B.ava:4\n", output);
            Assert.Contains("FAIL B.Fails\n     Error: it broke\n", output);
            Assert.Contains("FAIL B.Canceled\n     Error: the benchmark was canceled\n", output);
            Assert.Contains("FAIL B.Ends\n     It ended the program before it could be measured.\n", output);
            Assert.True(!File.Exists(Path.Combine(folder, "build/app.benchmarks.saved")), "A failed run was saved.");
            Check(RunAva(null, folder, "bench", "Nope"), 1, "", "No benchmark's name contains 'Nope'.\n");
        })),
        ("ava bench: what can be one", () => InProject("", folder =>
        {
            Write(folder, "src/B.ava", "class B { }");
            Check(RunAva(null, folder, "bench"), 0, "There are no benchmarks. A benchmark is a static function with [Bench].\n");
            foreach (var function in new[] { "void F() { }", "static void F(int x) { }", "static void F<T>() { }", "static unsafe void F() { }" })
            {
                Write(folder, "src/B.ava", $"class B {{ [Bench] {function} }}");
                foreach (var command in new[] { "bench", "test" })
                    Assert.Contains("A benchmark must be a static function without parameters", RunAva(null, folder, command).Error);
            }
            Write(folder, "src/B.ava", "class B { [Bench] static Result<(), int> F() => Ok(()); }");
            Assert.Contains("The error type 'int' of 'F' must implement 'IError'", RunAva(null, folder, "bench").Error);
        })),
        ("ava bench: fast cores", () =>
        {
            Assert.Equal("0 1", string.Join(' ', FastCores.ChooseFastest([(0, 4500), (1, 4400), (2, 3600), (3, 2500)])));
            Assert.Equal("4 5", string.Join(' ', FastCores.ChooseFastest([(4, 2500), (5, 2500)])));
            Assert.Equal("0 1", string.Join(' ', FastCores.ChooseFastest([(0, 4500), (1, 0)])));
        }),
        ("ava bench: changes", () =>
        {
            Assert.Equal("-10.0% time", Compare([90, 180, 95], [100, 200, 100]));
            Assert.Equal("+50.0% time", Compare([150, 160, 101], [100, 100, 100]));
            Assert.Equal("about the same", Compare([90, 80, 101], [100, 100, 100]));
            Assert.Equal("about the same", Compare([99.5, 99.4, 90], [100, 100, 100]));
            Assert.Equal("", Compare([90, 80, 70], [100, 100]));
            Assert.Equal("about the same, memory was 100 B", BenchmarkRunner.Compare([new(1, 0)], [new(1, 100)]));
            Assert.Equal("about the same", BenchmarkRunner.Compare([new(1, 100.4)], [new(1, 100)]));
            Assert.Equal("0.64 ns 9.99 ns 10.0 ns 999 ns 1.00 us 100 us 1.50 s", string.Join(' ', new[] { 0.64, 9.99, 9.996, 999.4, 999.6, 99960, 1.5e9 }.Select(BenchmarkRunner.FormatTime)));
            Assert.Equal("0 B 1.00 KB 12.8 KB 2.00 GB", string.Join(' ', new[] { 0, 1000, 12800, 2e9 }.Select(BenchmarkRunner.FormatBytes)));

            static string Compare(double[] now, double[] old) =>
                BenchmarkRunner.Compare([.. now.Select(time => new Measurement(time, 0))], [.. old.Select(time => new Measurement(time, 0))]);
        }),
    ];
}
