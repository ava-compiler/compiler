using CliProgram = Ava.Cli.Program;
using static Ava.Compiler.Tests.Program;

namespace Ava.Compiler.Tests;

/// <summary>Files and the console, which are in Ava.IO (D245, D246, D251).</summary>
internal static class FileTests
{
    public static (string Name, Action Body)[] All =>
    [
        Runs("write and read text", "File.WriteText(P, \"é\\n\\0b\")?; File.WriteText(P, \"é\\0b\")?; var t = File.ReadText(P)?; File.Delete(P)?; if (t == \"é\\0b\" && !File.Exists(P)) { return Ok(42); } return Ok(1);"),
        // Sizes around those at which the array for the contents grows.
        Runs("bytes of every size", "foreach (var n in new int[] { 0, 1, 4094, 4095, 4096, 4097, 100000 }) { File.WriteBytes(P, new byte[n](i => (byte)(i % 251)))?; var b = File.ReadBytes(P)?; if (b.Length != n) { return Ok(1); } for (var i = 0; i < n; i++) { if (b[i] != i % 251) { return Ok(2); } } } File.Delete(P)?; return Ok(42);"),
        Runs("a file that does not know its size", "if (File.ReadText(\"/proc/self/status\")?.StartsWith(\"Name:\") && File.ReadText(\"/proc/self/smaps\")?.Length > 5000) { return Ok(42); } return Ok(1);"),
        Runs("in pieces", "using (var f = File.Open(P, FileMode.Write)?) { f.Write(\"abcd\".ToBytes()[1..3])?; f.Write(new byte[0][..])?; f.Write(\"ef\".ToBytes()[..])?; } using (var f = File.Open(P, FileMode.Append)?) { f.Write(\"g\".ToBytes()[..])?; } var b = new byte[4]; using var g = File.Open(P, FileMode.Read)?; var x = g.Read(b[1..])?; var y = g.Read(b[..2])?; var z = g.Read(b[..])?; File.Delete(P)?; if (x == 3 && y == 2 && z == 0 && b[0] == 'f' && b[1] == 'g' && b[2] == 'c' && b[3] == 'e') { return Ok(42); } return Ok(1);"),
        Runs("async", "(await File.WriteTextAsync(P, \"ab\"))?; using (var f = (await File.OpenAsync(P, FileMode.Append))?) { (await f.WriteAsync(\"cd\".ToBytes()[..]))?; } var t = File.ReadTextAsync(P); var u = File.ReadTextAsync(P); var b = new byte[3]; using (var f = (await File.OpenAsync(P, FileMode.Read))?) { if ((await f.ReadAsync(b[..]))? != 3 || b[2] != 'c') { return Ok(1); } } if ((await t)? + (await u)? != \"abcdabcd\" || (await File.ReadBytesAsync(P))?.Length != 4 || !await File.ExistsAsync(P)) { return Ok(2); } (await File.WriteBytesAsync(P, new byte[1](65)))?; if (File.ReadText(P)? != \"A\") { return Ok(3); } (await File.DeleteAsync(P))?; if (await File.ExistsAsync(P)) { return Ok(4); } return Ok(42);"),
        Runs("kinds of errors", "File.WriteText(P, \"\")?; var r = Kind(File.ReadText(P + \"x\")) == FileErrorKind.NotFound && Kind(File.Delete(P + \"x\")) == FileErrorKind.NotFound && Kind(File.Open(P, FileMode.CreateNew)) == FileErrorKind.AlreadyExists && Kind(File.ReadText(\"/\")) == FileErrorKind.IsDirectory && Kind(File.WriteText(\"/\", \"\")) == FileErrorKind.IsDirectory && Kind(File.WriteText(\"/dev/full\", \"a\")) == FileErrorKind.NoSpace && Kind(File.ReadText(P + \"/x\")) == FileErrorKind.Other && Kind(File.ReadText(\"a\\0b\")) == FileErrorKind.Other && !File.Exists(\"/\\0\") && File.Exists(\"/\"); File.WriteBytes(P, new byte[1](255))?; r = r && Kind(File.ReadText(P)) == FileErrorKind.NotText; File.Delete(P)?; if (r) { return Ok(42); } return Ok(1);"),
        Runs("closing twice", "var f = File.Open(P, FileMode.Write)?; f.Dispose(); f.Dispose(); File.Delete(P)?; return Ok(42);"),
        ("files: reading into nothing", () => AssertProgramPanic("using Ava.IO;", "static void Main() { if (File.Open(\"/dev/null\", FileMode.Read) is Ok(var f)) { f.Read(new byte[0][..]); } }", "cannot read into an empty slice")),
        ("files: use after closing", () => WithPath(path =>
            Assert.Contains("the file is closed", BuildAndRun(Source("var f = File.Open(P, FileMode.Write)?; f.Dispose(); f.Write(new byte[1][..])?; return Ok(1);", path)).Error))),
        ("files: error of Main", () => AssertProgramFailure("using Ava.IO;", "static Result<(), FileError> Main() { File.ReadText(\"/no/such\")?; return Ok(()); }", 1, "Error: /no/such: No such file or directory\n")),
        ("files: tasks go on", () => WithPath(path =>
        {
            Assert.Equal(0, Run("mkfifo", [path]).ExitCode);
            // Both sides wait for each other to open the pipe.
            var source = Source("var t = File.ReadTextAsync(P); File.WriteText(P, \"abc\")?; if ((await t)? != \"abc\") { return Ok(1); } var both = await TaskGroup.Open(async g => { var r = g.Run(() => File.ReadText(P)); var w = g.Run(() => File.WriteText(P, \"de\")); return (await r, await w); }); if (both.Item1? == \"de\") { return Ok(42); } return Ok(2);", path);
            foreach (var threads in new[] { "1", "4" })
                Assert.Equal(42, BuildAndRun(source, [("AVA_THREADS", threads)]).ExitCode);
        })),
        ("files: canceled while opening", () => WithPath(path =>
        {
            Assert.Equal(0, Run("mkfifo", [path]).ExitCode);
            // Opening it for both reading and writing lets the other one go on, which must then close its file.
            var source = Source("for (var i = 0; i < 30; i++) { var none = await TaskGroup.Open(async g => { var t = g.RunAsync(() => Use()); await Task.Delay(1); g.Cancel(); var both = 0; unsafe { both = OpenBoth(P, 2050); } var o = await t.Outcome(); unsafe { Close(both); } return o; }).Outcome(); } if (File.Exists(\"/proc/self/fd/30\")) { return Ok(1); } return Ok(42);", path,
                "[Import(\"open\")] static extern int OpenBoth(string p, int flags); [Import(\"close\")] static extern int Close(int f); static async Task<int> Use() { using var f = await File.OpenAsync(P, FileMode.Read) switch { Ok(var file) => file, Err(_) => panic() }; return 1; }");
            Assert.Equal(42, BuildAndRun(source).ExitCode);
        })),
        ("files: not shared by tasks", () => AssertProgramError("using Ava.IO;", "static async Task<Result<(), FileError>> Main() { var f = File.Open(\"x\", FileMode.Read)?; var t = f.ReadAsync(new byte[1][..]); (await t)?; return Ok(()); }", "sendable")),
        ("console: lines", () => WithPath(path =>
        {
            // The long lines do not fit into what is read at once. The last one has no end.
            string[] lines = ["a", "", "é", new string('x', 4095), new string('y', 4096), new string('z', 20000), "b\rc", " last"];
            var program = Build("while (Console.ReadLine()? is Some(var line)) { Console.Write(\"[\"); Console.Write(line); Console.WriteLine(\"]\"); } if (Console.ReadLine()? != None) { return Ok(1); } return Ok(42);", path);
            foreach (var end in new[] { "\n", "\r\n" })
            {
                File.WriteAllText(path + ".in", string.Join(end, lines));
                foreach (var stress in new[] { "0", "1" })
                {
                    Assert.Equal(42, Shell($"AVA_GC_STRESS={stress} {program} < {path}.in > {path}.out"));
                    Assert.Equal(string.Concat(lines.Select(line => $"[{line}]\n")), File.ReadAllText(path + ".out"));
                }
            }
            // One byte at a time.
            Assert.Equal(42, Shell($"(printf 'a'; sleep 0.05; printf 'b\\nc'; sleep 0.05; printf '\\n') | {program} > {path}.out"));
            Assert.Equal("[ab]\n[c]\n", File.ReadAllText(path + ".out"));
        })),
        ("console: a line that is not text", () => WithPath(path =>
        {
            File.WriteAllBytes(path + ".in", [0xFF, (byte)'\n', (byte)'a']);
            var program = Build("if (Kind(Console.ReadLine()) != FileErrorKind.NotText) { return Ok(1); } if (Console.ReadLine()? == Some(\"a\")) { return Ok(42); } return Ok(2);", path);
            Assert.Equal(42, Shell($"{program} < {path}.in"));
        })),
        ("console: error output", () => Assert.Equal((42, "a é\n"), BuildAndRun(Source("Console.WriteError(\"a é\"); return Ok(42);", "")))),
        ("console: lines of tasks stay whole", () => WithPath(path =>
        {
            var program = Build("await TaskGroup.Open(async g => { for (var i = 0; i < 200; i++) { var n = i; _ = g.Run(() => Console.WriteLine(\"line \" + n + \" end\")); } }); return Ok(42);", path);
            Assert.Equal(42, Shell($"{program} > {path}.out"));
            Assert.Equal(string.Concat(Enumerable.Range(0, 200).Select(i => $"line {i} end\n").Order(StringComparer.Ordinal)), string.Concat(File.ReadAllLines(path + ".out").Order(StringComparer.Ordinal).Select(line => line + "\n")));
        })),
        ("console: output that fails", () => WithPath(path =>
        {
            var program = Build("Console.WriteLine(\"a\"); return Ok(42);", path);
            Assert.Equal(134, Shell($"{program} > /dev/full 2> {path}.out"));
            Assert.Contains("cannot write to the console: No space left on device", File.ReadAllText(path + ".out"));
            // Without an output, the file must not take its place.
            program = Build("using var f = File.Open(P, FileMode.Write)?; Console.WriteLine(\"a\"); if (File.ReadText(P)? == \"\") { return Ok(42); } return Ok(1);", path);
            Assert.Equal(42, Shell($"{program} >&-"));
            Assert.Equal(42, Shell($"{program} <&- >&- 2>&-"));
        })),
    ];

    private static (string, Action) Runs(string name, string body) => ($"files: {name}", () => WithPath(path => Assert.Equal((42, ""), BuildAndRun(Source(body, path)))));

    internal static string Source(string body, string path, string members = "") => $$"""
        using Ava.IO;
        class Program {
            static readonly string P = "{{path}}";
            {{members}}
            static FileErrorKind Kind<T>(Result<T, FileError> r) => r switch { Err(var e) => e.Kind, Ok(_) => panic() };
            static async Task<Result<int, FileError>> Check() { {{body}} }
            static async Task<int> Main() {
                var result = await Check();
                if (result is Err(var e)) { Console.WriteError(e.Message()); }
                return result switch { Ok(var code) => code, Err(_) => 1 };
            }
        }
        """;

    /// <summary>Passes the path of a file that does not exist yet, in a directory of its own.</summary>
    internal static void WithPath(Action<string> action)
    {
        var directory = Directory.CreateTempSubdirectory("ava-files-");
        try
        {
            action(Path.Combine(directory.FullName, "file"));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>Returns the path of the program.</summary>
    internal static string Build(string body, string path)
    {
        File.WriteAllText(path + ".ava", Source(body, path));
        Assert.Equal(0, CliProgram.Main(["build", path + ".ava", "-o", path + ".exe"]).GetAwaiter().GetResult(), "Build failed.");
        return path + ".exe";
    }

    internal static int Shell(string command) => Run("sh", ["-c", command]).ExitCode;
}
