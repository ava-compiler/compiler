using System.Text.RegularExpressions;

namespace Ava.Compiler.Tests;

/// <summary>Tests which multiplications stay in loops, and that programs panic where they did before.</summary>
internal static class LoopInversionTests
{
    private const string Grid = "class Grid(int width, int height) { public int Width = width; public int Height = height; public int[] Cells = new int[width * height](i => i); } ";

    public static readonly (string Name, Action Body)[] All =
    [
        Multiplies("a row of a table", 0, "for (var x = 0; x < w; x++) { sum = sum + g.Cells[y * w + x]; }"),
        Multiplies("a row of a table in an object", 0, "for (var x = 0; x < g.Width; x++) { sum = sum + g.Cells[y * g.Width + x]; }"),
        Multiplies("a loop that continues", 0, "for (var x = 0; x < w; x++) { var i = y * w + x; if (i == 2) { continue; } sum = sum + g.Cells[i]; }"),
        Multiplies("a loop that breaks", 0, "for (var x = 0; x < w; x++) { var i = y * w + x; if (i == 7) { break; } sum = sum + g.Cells[i]; }"),
        Multiplies("the limit of a loop", 0, "for (var x = 0; x < y * w; x++) { sum = sum + 1; }"),
        Multiplies("a column of a table", 1, "for (var x = 0; x < w; x++) { sum = sum + g.Cells[x * w + y]; }"),
        Multiplies("after a store", 1, "for (var x = 0; x < w; x++) { g.Cells[x] = 1; sum = sum + y * w; }"),
        Multiplies("on one way only", 1, "for (var x = 0; x < w; x++) { if (x == 2) { sum = sum + y * w; } }"),

        Runs("sums of tables", Grid,
            "static int F(Grid g) { var sum = 0; for (var y = 0; y < g.Height; y++) { for (var x = 0; x < g.Width; x++) { var i = y * g.Width + x; if (x == 1) { continue; } if (y == 2) { break; } sum = sum + g.Cells[i]; } } return sum; } " +
            "static int Main() => F(new Grid(4, 3)) + F(new Grid(0, 3)) + F(new Grid(3, 0)) + 20;", 0 + 2 + 3 + 4 + 6 + 7 + 20),
        Runs("a value that the next pass uses", "",
            "static int F(int a, int b, int n) { var last = 0; var next = 1; var i = 0; while (i < n) { var x = a * b + i; last = next; next = x; i++; } return last * 100 + next * 10 + i; } static int Main() => F(1, 2, 3) - 300 - 1 + F(5, 5, 0) - 10 + F(1, 1, 1) - 111;", 42),
        Runs("a loop without passes does not panic", "",
            "static int F(int a, int b, int n) { var sum = 0; for (var i = 0; i < n; i++) { sum = sum + a * b; } return sum; } static int Main() => F(2000000000, 2, 0) + F(21, 2, 1);", 42),
        ("loop inversion: a loop with a pass panics", () => Program.AssertProgramPanic("",
            "static int F(int a, int b, int n) { var sum = 0; for (var i = 0; i < n; i++) { sum = sum + a * b; } return sum; } static int Main() => F(2000000000, 2, 1);", "integer overflow")),
        ("loop inversion: the first of two panics", () => Program.AssertProgramPanic("",
            "static int F(int[] a, int b, int n) { var sum = 0; for (var i = 0; i < n; i++) { sum = sum + a[n] * (b * 2); } return sum; } static int Main() => F(new int[1], 2000000000, 1);", "index out of range")),
        ("loop inversion: output before a panic", () => Program.AssertProgramPanic("",
            "static int F(int a, int b, int n) { var sum = 0; for (var i = 0; i < n; i++) { if (sum == 0) { panic(); } sum = sum + a * b; } return sum; } static int Main() => F(2000000000, 2, 1);", "Ava panic")),
        Runs("an async loop", "",
            "static async Task<int> F(int a, int b, int n) { var sum = 0; for (var i = 0; i < n; i++) { sum = sum + a * b; await Task.Delay(0); } return sum; } static async Task<int> Main() => await F(7, 2, 3);", 42),
    ];

    private static (string, Action) Runs(string name, string types, string members, int expected) =>
        ($"loop inversion: {name}", () => Program.AssertProgram(types, members, expected));

    /// <summary>Counts the multiplications that are between the start and the end of a loop.</summary>
    private static (string, Action) Multiplies(string name, int expected, string loop) => ($"loop inversion: {name}", () =>
    {
        var code = AvaCompiler.CompileToAssembly(
            Grid + $"class Program {{ static int F(Grid g, int y, int w) {{ if (y > 50) {{ return F(g, y - 1, w); }} var sum = 0; {loop} return sum; }} static int Main() => F(new Grid(3, 2), 60, 3); }}");
        var lines = code[code.IndexOf("\nAva_Program_F:", StringComparison.Ordinal)..].Split(".size")[0].Split('\n');
        var labels = lines.Index().Where(line => line.Item.EndsWith(':')).ToDictionary(line => line.Item[..^1], line => line.Index);
        var inLoops = lines.Index()
            .Select(line => (End: line.Index, Start: Regex.Match(line.Item, @"^\s+j\w+ (\S+)$") is { Success: true } jump ? labels.GetValueOrDefault(jump.Groups[1].Value, int.MaxValue) : int.MaxValue))
            .Where(loop => loop.Start < loop.End && !lines[loop.Start].Contains("_resume", StringComparison.Ordinal))
            .SelectMany(loop => Enumerable.Range(loop.Start, loop.End - loop.Start)).Distinct();
        Assert.Equal(expected, inLoops.Count(line => lines[line].TrimStart().StartsWith("imul", StringComparison.Ordinal)));
    });
}
