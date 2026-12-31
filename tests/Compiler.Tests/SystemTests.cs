using CliProgram = Ava.Cli.Program;
using System.Globalization;
using static Ava.Compiler.Tests.FileTests;
using static Ava.Compiler.Tests.Program;

namespace Ava.Compiler.Tests;

/// <summary>Arguments, the environment, directories, paths, and time (D254 to D258).</summary>
internal static class SystemTests
{
    public static (string Name, Action Body)[] All =>
    [
        ("arguments: every kind of Main", () => WithPath(path =>
        {
            foreach (var main in new[]
            {
                "static int Main(string[] args) { return Count(args); }",
                "static async Task<int> Main(string[] args) { await Task.Delay(1); return Count(args); }",
                "static Result<(), FileError> Main(string[] args) { if (Count(args) == 42) { return Ok(()); } return Err(File.ReadText(\"/no\") switch { Err(var e) => e, Ok(_) => panic() }); }",
            })
            {
                var program = BuildSource("using Ava.IO; class Program { static int Count(string[] a) { if (a.Length == 4 && a[0] == \"é x\" && a[1] == \"\" && a[2] == \"-n\" && a[3] == \"--\") { return 42; } return a.Length; } " + main + " }", path);
                var expected = main.Contains("Result", StringComparison.Ordinal) ? 0 : 42;
                foreach (var stress in new[] { "0", "1" })
                    Assert.Equal(expected, Shell($"AVA_GC_STRESS={stress} {program} 'é x' '' -n --"));
                Assert.Equal(expected == 0 ? 1 : 0, Shell(program));
            }
        })),
        ("arguments: not text", () => WithPath(path =>
        {
            var program = BuildSource("class Program { static int Main(string[] args) => 42; }", path);
            Assert.Equal(1, Shell($"{program} a \"$(printf '\\377')\" 2> {path}.out"));
            Assert.Equal("Error: argument 2 is not valid UTF-8\n", File.ReadAllText(path + ".out"));
        })),
        ("arguments: ava run", () => WithPath(path =>
        {
            File.WriteAllText(path + ".ava", "class Program { static int Main(string[] args) { if (args.Length == 2 && args[0] == \"-o\" && args[1] == \"--\") { return 42; } return args.Length; } }");
            Assert.Equal(42, Run(ProjectTests.Command[0], [.. ProjectTests.Command[1..], "run", path + ".ava", "--", "-o", "--"]).ExitCode);
            Assert.Equal(0, Run(ProjectTests.Command[0], [.. ProjectTests.Command[1..], "run", path + ".ava", "--"]).ExitCode);
        })),
        ("arguments: other parameters", () =>
        {
            AssertProgramError("", "static int Main(string[] a, int b) => 0;", "only one of type 'string[]'");
            AssertProgramError("", "static int Main(int[] a) => 0;", "only one of type 'string[]'");
        }),
        ("environment", () => Assert.Equal((42, ""), BuildAndRun(
            "using Ava.IO; class Program { static int Main() { if (Environment.Get(\"AVA_A\") == Some(\"é=1\") && Environment.Get(\"AVA_B\") == Some(\"\") && Environment.Get(\"AVA_C\") == None && Environment.Get(\"AVA_A\\0\") == None && Environment.Get(\"\") == None) { return 42; } return 1; } }",
            [("AVA_A", "é=1"), ("AVA_B", "")], stress: false))),
        Runs("list a directory", """
            Directory.Create(P)?; Directory.Create(P + "/b")?; File.WriteText(P + "/é", "")?; File.WriteText(P + "/a", "")?; File.WriteText(P + "/.x", "")?; File.WriteText(P + "/ab", "")?;
            unsafe { Link("/nowhere", P + "/link"); }
            var text = "";
            foreach (var e in Directory.List(P)?) { text += e.Name + (int)e.Kind + " "; }
            var isSame = (await Directory.ListAsync(P))?.Length == 6;
            Directory.DeleteAll(P)?;
            if (text == ".x0 a0 ab0 b1 link2 é0 " && isSame) { return Ok(42); } Console.WriteError(text); return Ok(1);
            """),
        // The directories outside must survive, although links lead there.
        Runs("delete a tree", """
            var out = P + "-out";
            Directory.Create(out)?; File.WriteText(out + "/keep", "k")?;
            Directory.Create(P + "/a/b/c/")?; Directory.Create(P + "/a/b/c")?;
            for (var i = 0; i < 300; i++) { File.WriteText(P + "/a/" + i, "")?; }
            unsafe { Link(out, P + "/a/link"); Link(out, P + "-link"); }
            var kept = Kind(Directory.Delete(P)) == FileErrorKind.NotEmpty && Directory.DeleteAll(P + "-link") is Err(_) && Directory.DeleteAll(P + "-link/") is Err(_)
                && Directory.DeleteAll(P + "/a/0") is Err(_) && Directory.DeleteAll(P + "/a/..") is Err(_) && Directory.DeleteAll(P + "/a/.") is Err(_) && Kind(Directory.DeleteAll("")) == FileErrorKind.NotFound && File.Exists(P + "/a/0");
            (await Directory.DeleteAllAsync(P))?;
            var good = kept && !File.Exists(P) && File.ReadText(out + "/keep")? == "k" && Directory.Exists(P + "-link") && !Directory.Exists(out + "/keep");
            File.Delete(P + "-link")?; Directory.DeleteAll(out)?;
            if (good && Kind(Directory.DeleteAll(P)) == FileErrorKind.NotFound && Kind(Directory.List(P)) == FileErrorKind.NotFound) { return Ok(42); } return Ok(1);
            """),
        Runs("create a directory", """
            File.WriteText(P, "")?;
            var good = Kind(Directory.Create(P)) == FileErrorKind.AlreadyExists && Kind(Directory.Create(P + "/x/y")) == FileErrorKind.Other && Kind(Directory.Create("")) == FileErrorKind.NotFound && Directory.Create("/") is Ok(_) && Directory.Create("a\0b") is Err(_);
            File.Delete(P)?; Directory.Create(P)?; Directory.Delete(P)?;
            if (good && !Directory.Exists(P)) { return Ok(42); } return Ok(1);
            """),
        Runs("move and copy", """
            var q = P + "-2";
            File.WriteBytes(P, new byte[600000](i => (byte)(i % 251)))?; unsafe { Chmod(P, 488U); }
            File.Copy(P, q)?;
            var b = File.ReadBytes(q)?; var good = b.Length == 600000 && b[599999] == 599999 % 251;
            unsafe { good = good && Access(q, 1) == 0; }
            good = good && Kind(File.Copy(P, q)) == FileErrorKind.AlreadyExists && Kind(File.Move(P, q)) == FileErrorKind.AlreadyExists && Kind(File.Copy(P, P)) == FileErrorKind.AlreadyExists;
            File.Delete(q)?; (await File.MoveAsync(P, q))?;
            good = good && !File.Exists(P) && File.ReadBytes(q)?.Length == 600000 && Kind(File.Move(P, q + "x")) == FileErrorKind.NotFound && Kind(File.Copy("/", P)) == FileErrorKind.IsDirectory && !File.Exists(P);
            File.Delete(q)?; Directory.Create(P)?; File.Move(P, q)?; good = good && Directory.Exists(q); Directory.Delete(q)?;
            if (good) { return Ok(42); } return Ok(1);
            """),
        ("system: move to another disk", () => WithPath(path =>
        {
            // Usually, /dev/shm is another file system than the temporary directory. If not, this is an ordinary move.
            var other = $"/dev/shm/ava-test-{Guid.NewGuid():N}";
            var source = Source($"File.WriteText(P, \"abc\")?; File.Move(P, \"{other}\")?; if (!File.Exists(P) && File.ReadText(\"{other}\")? == \"abc\") {{ File.Delete(\"{other}\")?; return Ok(42); }} return Ok(1);", path);
            Assert.Equal((42, ""), BuildAndRun(source, stress: false));
        })),
        ("system: paths", () =>
        {
            (string Path, string Name, string Extension, string Parent)[] paths =
            [
                ("/a/b/c.txt", "c.txt", ".txt", "/a/b"), ("a/b", "b", "", "a"), ("a", "a", "", ""), ("/a", "a", "", "/"), ("/", "", "", ""), ("", "", "", ""),
                ("a/b//", "b", "", "a"), ("a//b", "b", "", "a"), ("//a", "a", "", "/"), (".profile", ".profile", "", ""), ("x.tar.gz", "x.tar.gz", ".gz", ""), ("a.", "a.", "", ""), ("a.b/c", "c", "", "a.b"), ("é.ü", "é.ü", ".ü", ""),
            ];
            (string Left, string Right, string Joined)[] joined = [("a", "b", "a/b"), ("a/", "b", "a/b"), ("a", "/b", "a/b"), ("a/", "//b", "a/b"), ("", "b", "b"), ("a", "", "a"), ("/", "b", "/b"), ("", "/b", "/b")];
            var conditions = paths.Select(p => $"Path.Name(\"{p.Path}\") == \"{p.Name}\" && Path.Extension(\"{p.Path}\") == \"{p.Extension}\" && Path.Parent(\"{p.Path}\") == \"{p.Parent}\"")
                .Concat(joined.Select(j => $"Path.Join(\"{j.Left}\", \"{j.Right}\") == \"{j.Joined}\"")).ToArray();
            Check("using Ava.IO;", conditions);
        }),
        ("time: dates as in .NET", () =>
        {
            var random = new Random(1);
            var first = DateTimeOffset.MinValue.ToUnixTimeMilliseconds();
            var last = DateTimeOffset.MaxValue.ToUnixTimeMilliseconds();
            // Around the ends of years and the leap days, and anywhere.
            var times = new[] { 1600, 1700, 1900, 1969, 1970, 2000, 2024, 2100 }
                .SelectMany(year => new[] { new DateTimeOffset(year, 1, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(year, 3, 1, 0, 0, 0, TimeSpan.Zero) })
                .SelectMany(time => new[] { -1L, 0, 1 }.Select(offset => time.ToUnixTimeMilliseconds() + offset))
                .Append(first).Append(last).Concat(Enumerable.Range(0, 200).Select(_ => random.NextInt64(first, last)));
            Check("using Ava.Time;", times.Select(time =>
            {
                var date = DateTimeOffset.FromUnixTimeMilliseconds(time);
                return $"DateTime.FromUnixMilliseconds({time}L).ToString() == \"{date.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture)}\" && DateTime.FromUnixMilliseconds({time}L).Year == {date.Year}";
            }).ToArray());
        }),
        ("time: now", () => AssertProgram("using Ava.Time;", $"static async Task<int> Main() {{ var w = new Stopwatch(); var d = DateTime.Now(); await Task.Delay(20); var n = DateTime.FromUnixMilliseconds(d.UnixMilliseconds); var far = DateTime.FromUnixMilliseconds(-9223372036854775807L - 1); if (w.Milliseconds >= 20 && w.Nanoseconds > 20000000L && w.Milliseconds < 20000 && n == d && d.UnixMilliseconds > {DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}L && d.Year < 2200 && far.Year < -292000000 && far.ToString().StartsWith(\"-\")) {{ return 42; }} return 1; }}", 42)),
    ];

    private static (string, Action) Runs(string name, string body) => ($"system: {name}", () => WithPath(path => Assert.Equal((42, ""), BuildAndRun(Source(body, path,
        "[Import(\"symlink\")] static extern int Link(string to, string path); [Import(\"chmod\")] static extern int Chmod(string path, uint mode); [Import(\"access\")] static extern int Access(string path, int mode);")))));

    private static string BuildSource(string source, string path)
    {
        File.WriteAllText(path + ".ava", source);
        Assert.Equal(0, CliProgram.Main(["build", path + ".ava", "-o", path + ".exe"]).GetAwaiter().GetResult(), "Build failed.");
        return path + ".exe";
    }

    /// <summary>Runs a program that checks the conditions, and names the first that is wrong.</summary>
    private static void Check(string imports, string[] conditions)
    {
        var checks = string.Concat(conditions.Select((condition, index) => $"static bool F{index}() => {condition}; "));
        var calls = string.Concat(conditions.Select((_, index) => $"if (!F{index}()) {{ Console.WriteError(\"{index}\"); return 1; }} "));
        var (exitCode, error) = BuildAndRun($"{imports} using Ava.IO; class Program {{ {checks} static int Main() {{ {calls} return 42; }} }}".Replace("using Ava.IO; using Ava.IO;", "using Ava.IO;", StringComparison.Ordinal), stress: false);
        Assert.True(exitCode == 42, int.TryParse(error, out var wrong) ? conditions[wrong] : error);
    }
}
