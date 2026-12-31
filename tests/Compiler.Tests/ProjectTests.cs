using System.Diagnostics;
using System.Text.RegularExpressions;
using Ava.Cli;
using static Ava.Compiler.Tests.Program;

namespace Ava.Compiler.Tests;

/// <summary>The command line: projects, their files, and 'ava test' (D199, D202, D203).</summary>
internal static class ProjectTests
{
    private const string Main42 = "class Program { static int Main() => 42; }";
    private const string NoProject = "There is no 'ava.jsonc' in this folder or those around it. Name the source files, or create a project with 'ava new'.\n";
    private const string LinkMessage = "'link' must be a list of names of C libraries, as in [\"m\"], and not of files. Give those to 'ava build'.";
    private const string NameMessage = "must be a name of letters, digits, '-', and '_' that starts with a letter, or an address that ends with one.";
    private const string TestMessage = "A test must be a static function without parameters or type parameters that is not 'extern' or 'unsafe'";
    private const string Bad = "readonly class Bad : IError { public string Message() => \"it broke\"; } ";

    public static (string Name, Action Body)[] All =>
    [
        ("new: a program", () => InFolder(folder =>
        {
            var project = Path.Combine(folder, "app");
            Check(Ava(folder, "new", "app"), 0, $"Created '{project}'. In it, run 'ava run' or 'ava test'.\n");
            Check(Ava(project, "build"), 0, $"{project}/build/app\n");
            Check(Ava(project, "run"), 0);
            CheckTests(Ava(project, "test"), 0, "PASS ProgramTests.Adds\n1 of 1 tests passed\n");
        })),
        ("build: --debug says how to start the debugger", () => InFolder(folder =>
        {
            var project = Path.Combine(folder, "it's an app");
            Check(Ava(folder, "new", "app"), 0, $"Created '{folder}/app'. In it, run 'ava run' or 'ava test'.\n");
            Directory.Move(Path.Combine(folder, "app"), project);
            var quoted = $"'{folder}/it'\\''s an app";
            var (exitCode, output, _) = Ava(project, "build", "--debug");
            var script = Regex.Match(output, "gdb -x (.*/runtime/ava_gdb.py) -d").Groups[1].Value;
            Check(exitCode, 0);
            Assert.Equal($"{project}/build/app\nTo debug it: gdb -x {script} -d {quoted}' {quoted}/build/app'\n", output);
            Assert.True(File.Exists(script), "The script is missing.");
            Check(Ava(project, "run", "--debug"), 0);
            Check(Ava(project, "test", "--debug").ExitCode, 2);
        })),
        ("build: without 'as' and 'cc'", () => InFolder(folder =>
        {
            // Both are looked for in PATH, and so is 'dotnet', which gets a link.
            Write(folder, "a.ava", "class Program { static int Main() => 42; }");
            Directory.CreateDirectory(Path.Combine(folder, "bin"));
            var program = RunShell(folder, "ln -s \"$(command -v \"$1\")\" bin/ && ln -s \"$(command -v env)\" bin/ && PATH=\"$PWD/bin\" && export PATH && \"$@\" build a.ava", Command);
            Check(program.ExitCode, 1);
            Assert.Contains("error: 'as' was not found.", program.Error);
        })),
        ("installation: files are written once", () => InFolder(folder =>
        {
            (string, byte[])[] files = [("library/a.ava", [1]), ("runtime/b", [2, 3])];
            var targets = new string[8];
            Parallel.For(0, targets.Length, index => targets[index] = Installation.Unpack(files, folder));
            Assert.Equal(1, targets.Distinct().Count());
            CheckFiles(folder, $"{Path.GetRelativePath(folder, targets[0])}/library/a.ava", $"{Path.GetRelativePath(folder, targets[0])}/runtime/b");

            // Other files must not get in the way of those of another version.
            Assert.True(Installation.Unpack([("library/a.ava", [2]), ("runtime/b", [2, 3])], folder) != targets[0], "The folder is the same.");
        })),
        ("new: a library", () => InFolder(folder =>
        {
            var project = Path.Combine(folder, "my-ava-lib");
            Check(Ava(folder, "new", "my-ava-lib", "--library"), 0, $"Created '{project}'. In it, run 'ava build' or 'ava test'.\n");
            Assert.Contains("namespace MyAvaLib;", File.ReadAllText(Path.Combine(project, "src/Calculator.ava")));
            Check(Ava(project, "build"), 0, "my-ava-lib: no errors\n");
            Check(Ava(project, "run"), 1, "", "A library cannot be run. Its tests can, with 'ava test'.\n");
            CheckTests(Ava(project, "test"), 0, "PASS MyAvaLib.Tests.CalculatorTests.Adds\n1 of 1 tests passed\n");
        })),
        ("new: a library named like Ava's namespace", () => InFolder(folder =>
        {
            Check(Ava(folder, "new", "--library", "ava").ExitCode, 0);
            CheckTests(Ava(Path.Combine(folder, "ava"), "test"), 0, "PASS AvaLibrary.Tests.CalculatorTests.Adds\n1 of 1 tests passed\n");
        })),
        ("new: an empty folder", () => InFolder(folder =>
        {
            Directory.CreateDirectory(Path.Combine(folder, "app"));
            Check(Ava(folder, "new", "app").ExitCode, 0);
            Assert.True(File.Exists(Path.Combine(folder, "app/ava.jsonc")), "There is no project file.");
        })),
        ("new: a folder that is not empty", () => InFolder(folder =>
        {
            Write(folder, "app/notes.txt", "mine");
            Check(Ava(folder, "new", "app"), 1, "", $"'{folder}/app' already exists and is not empty.\n");
            CheckFiles(folder, "app/notes.txt");
        })),
        ("new: a file of that name", () => InFolder(folder =>
        {
            Write(folder, "app", "mine");
            Check(Ava(folder, "new", "app"), 1, "", $"'{folder}/app' already exists and is not empty.\n");
        })),
        BadName("1app"),
        BadName("_app"),
        BadName("my app"),
        BadName("a/b"),
        BadName("a.b"),
        BadName(".."),
        BadName("caf\u00e9"),
        BadName(""),

        ("project: found from a subfolder", () => InProject("", folder =>
        {
            Write(folder, "src/a/b/More.ava", "class More { public static int F() => 40; }");
            Write(folder, "src/Program.ava", "class Program { static int Main() => More.F() + 2; }");
            var inner = Path.Combine(folder, "src/a/b");
            Check(Ava(inner, "build"), 0, $"{folder}/build/app\n");
            Check(Ava(inner, "run"), 42);
        })),
        ("project: the nearest one wins", () => InProject("", folder =>
        {
            Write(folder, "src/Program.ava", Main42);
            Write(folder, "inner/ava.jsonc", "{ \"name\": \"inner\", \"version\": \"0.1.0\" }");
            Write(folder, "inner/src/Program.ava", "class Program { static int Main() => 7; }");
            Check(Ava(Path.Combine(folder, "inner"), "run"), 7);
        })),
        ("project: the program is named after the end of an address", () => InFolder(folder =>
        {
            Write(folder, "ava.jsonc", "{ \"name\": \"example.org/me/tool\", \"version\": \"0.1.0\" }");
            Write(folder, "src/Program.ava", Main42);
            Check(Ava(folder, "build"), 0, $"{folder}/build/tool\n");
        })),
        ("project: none", () => InFolder(folder =>
        {
            foreach (var command in new[] { "build", "run", "test", "clean" })
                Check(Ava(folder, command), 1, "", NoProject);
        })),
        ("project: no sources", () => InProject("", folder =>
        {
            // Tests alone are not enough.
            Write(folder, "tests/ATests.ava", "class ATests { [Test] static void F() { } }");
            foreach (var command in new[] { "build", "run", "test" })
                Check(Ava(folder, command), 1, "", $"There are no '.ava' files in '{folder}/src'.\n");
        })),
        ("project: hidden files are not sources", () => InProject("", folder =>
        {
            Write(folder, "src/Program.ava", Main42);
            Write(folder, "src/.#Program.ava", "this is not Ava");
            Write(folder, "src/.old/Program.ava", "this is not Ava");
            Check(Ava(folder, "run"), 42);
        })),
        ("project: an error in a source", () => InProject("", folder =>
        {
            Write(folder, "src/Program.ava", "class Program\n{\n    static int Main() => x;\n}\n");
            foreach (var command in new[] { "build", "run", "test" })
            {
                var result = Ava(folder, command);
                Assert.Equal(1, result.ExitCode);
                Assert.Contains($"{folder}/src/Program.ava:3:26: error: ", result.Error);
            }
        })),
        ("project: tests are not part of the program", () => InProject("", folder =>
        {
            Write(folder, "src/Program.ava", Main42);
            Write(folder, "tests/Broken.ava", "this is not Ava");
            Check(Ava(folder, "run"), 42);
            Assert.Contains($"{folder}/tests/Broken.ava:1:1: error: ", Ava(folder, "test").Error);
        })),

        ("build: output", () => InProject("", folder =>
        {
            Write(folder, "src/Program.ava", Main42);
            Check(Ava(folder, "build", "-o", "other"), 0, $"{folder}/other\n");
            Assert.Equal(42, Run(Path.Combine(folder, "other")).ExitCode);
            Assert.True(!Directory.Exists(Path.Combine(folder, "build")), "'build' was created.");

            // The output belongs to the current folder and not to the project.
            Check(Ava(Path.Combine(folder, "src"), "build", "-o", "other"), 0, $"{folder}/src/other\n");
        })),
        ("build: single files", () => InFolder(folder =>
        {
            Write(folder, "first.ava", "class Program { static int Main() => A.F(); }");
            Write(folder, "second.ava", "class A { public static int F() => 42; }");
            Check(Ava(folder, "build", "first.ava", "second.ava"), 0, $"{folder}/first\n");
            Assert.Equal(42, Run(Path.Combine(folder, "first")).ExitCode);
            Check(Ava(folder, "build", "-o", "x", "first.ava", "second.ava"), 0, $"{folder}/x\n");
            Assert.Equal(42, Run(Path.Combine(folder, "x")).ExitCode);
        })),
        ("run: exit code of a project", () => InProject("", folder =>
        {
            Write(folder, "src/Program.ava", Main42);
            Check(Ava(folder, "run"), 42);
        })),
        ("run: exit code of a single file", () => InFolder(folder =>
        {
            Write(folder, "one.ava", Main42);
            Check(Ava(folder, "run", "one.ava"), 42);
            CheckFiles(folder, "one.ava");
        })),
        ("run: a panic", () => InFolder(folder =>
        {
            Write(folder, "one.ava", "class Program { static void Main() { panic(); } }");
            Check(Ava(folder, "run", "one.ava"), 134, "", "Ava panic\n");
        })),
        ("run: a file that does not exist", () => InFolder(folder =>
        {
            var result = Ava(folder, "run", "none.ava");
            Assert.Equal(1, result.ExitCode);
            Assert.Contains($"'{folder}/none.ava'", result.Error);
        })),

        Accepted("comments and trailing commas", """
            // A project.
            {
              "name": "app", /* its name */
              "version": "0.1.0",
              "link": ["m",],
            }
            """),
        Accepted("every field", Fields("\"kind\": \"program\", \"ava\": \"^0.1\", \"link\": [], \"dependencies\": {}, \"replace\": {}")),
        Accepted("an exact version of Ava", Fields("\"ava\": \"0.1.0\"")),

        Invalid("a word that is not JSON", "{\n  \"name\": oops\n}", 2, 11),
        Invalid("an empty file", "", 1, 1),
        Invalid("a column after a letter of two bytes", "{ \"name\": \"\u00e9\", oops }", 1, 16),
        Refused("half of a character", "{ \"name\": \"\\ud800\", \"version\": \"0.1.0\" }", "A text contains half of a character ('\\ud800' to '\\udfff')."),
        Refused("not an object", "[]", "The file must contain an object in braces."),
        Refused("an unknown field", Fields("\"nmae\": \"b\""), "There is no field 'nmae'. The fields are name, version, kind, ava, link, dependencies, replace."),
        Refused("a repeated field", Fields("\"name\": \"b\""), "'name' is repeated."),
        Accepted("names of C libraries", Fields("\"link\": [\"m\", \":libm.so.6\"]")),
        .. new[] { "", ":../x.o", "/x", "a/b", "m,-x", "m -x", "-x", ":", "m\\n" }.Select(name =>
            Refused($"'{name}' as a C library", Fields($"\"link\": [\"{name}\"]"), LinkMessage)),
        Refused("no name", "{ \"version\": \"0.1.0\" }", "'name' is missing."),
        Refused("no version", "{ \"name\": \"app\" }", "'version' is missing."),
        Refused("a name that is a number", "{ \"name\": 1, \"version\": \"0.1.0\" }", "'name' must be a text in quotes."),
        Refused("a version that is null", "{ \"name\": \"app\", \"version\": null }", "'version' must be a text in quotes."),
        Refused("a kind that is a bool", Fields("\"kind\": true"), "'kind' must be a text in quotes."),
        Refused("a range that is a number", Fields("\"ava\": 0.1"), "'ava' must be a text in quotes."),
        Refused("a bad name", "{ \"name\": \"1app\", \"version\": \"0.1.0\" }", $"'1app' {NameMessage}"),
        Refused("an address without a name", "{ \"name\": \"example.org/\", \"version\": \"0.1.0\" }", $"'example.org/' {NameMessage}"),
        Refused("a version of two numbers", "{ \"name\": \"app\", \"version\": \"0.1\" }", "'version' must have three numbers, as in \"0.1.0\", not \"0.1\"."),
        Refused("a version that is a range", "{ \"name\": \"app\", \"version\": \"^0.1.0\" }", "'version' must have three numbers, as in \"0.1.0\", not \"^0.1.0\"."),
        Refused("an unknown kind", Fields("\"kind\": \"exe\""), "'kind' must be \"program\" or \"library\", not \"exe\"."),
        Refused("a bad range", Fields("\"ava\": \"0.1\""), "'ava' must be a version such as \"0.1.0\", or \"^0.1\" for all that are compatible with it, not \"0.1\"."),
        Refused("another version of Ava", Fields("\"ava\": \"^99.1\""), $"This project needs Ava ^99.1, but this is Ava {AvaCompiler.Version}."),
        Refused("a link that is a text", Fields("\"link\": \"m\""), LinkMessage),
        Refused("a link with a number", Fields("\"link\": [\"m\", 1]"), LinkMessage),
        Refused("a link with an empty name", Fields("\"link\": [\"\"]"), LinkMessage),
        Refused("dependency without an address", Fields("\"dependencies\": { \"a\": \"^1.0\" }"), $"'a' in 'dependencies' is not a package. {PackageAddress.Explanation}"),
        Refused("dependency without a version", Fields("\"dependencies\": { \"x.org/a\": \"new\" }"), "The version of 'x.org/a' must be a text such as \"1.2.0\", or \"^1.2\" for all that are compatible with it, or all digits of a commit."),
        Refused("the same dependency twice", Fields("\"dependencies\": { \"x.org/a\": \"^1.0\", \"https://x.org/a.git\": \"^1.0\" }"), "'https://x.org/a' is repeated in 'dependencies'."),
        Refused("dependencies in a list", Fields("\"dependencies\": []"), "'dependencies' must contain an object in braces."),
        Refused("replace without a folder", Fields("\"replace\": { \"ava/core\": \"../a\" }"), "'ava/core' in 'replace' must have a folder, as in { \"path\": \"../my-package\" }."),

        Range("^0.1", "0.1.0 0.1.9", "0.0.9 0.2.0 1.1.0"),
        Range("^0.1.2", "0.1.2 0.1.3", "0.1.1 0.2.2"),
        Range("^0.0.3", "0.0.3", "0.0.2 0.0.4 0.1.0 1.0.3"),
        Range("^1.2", "1.2.0 1.2.5 1.10.0", "1.1.9 2.0.0 2.2.0 0.2.0"),
        Range("^1", "1.0.0 1.9.9", "0.9.9 2.0.0"),
        Range("^0", "0.0.0 0.9.1", "1.0.0"),
        Range("^0.0", "0.0.0 0.0.7", "0.1.0 1.0.0"),
        Range("^0.0.0", "0.0.0", "0.0.1"),
        Range("1.2.3", "1.2.3", "1.2.2 1.2.4 1.3.3 2.2.3"),
        Range("0.0.0", "0.0.0", "0.0.1"),
        ("version range: not valid", () =>
        {
            foreach (var text in new[]
                { "", "^", "1", "1.2", "1.2.3.4", "^1.2.3.4", "01.2.3", "1.02.3", "^0.01", "00.0.0", "1..3", "1.2.", ".1.2", "1.2.x", "1.2.-3", "1.2.+3", " 1.2.3", "1.2.3 ", "^ 1.2", "^^1.2", "~1.2", "v1.2.3", "1,2,3", "2147483648.0.0" })
                Assert.True(!VersionRange.TryParse(text, out _), $"'{text}' must not be valid.");
        }),

        ("link: a C library", () => InProject("\"link\": [\"m\"]", folder =>
        {
            // Sets how libm rounds, to 'upward', which has this number on x86-64.
            Write(folder, "src/Program.ava", """
                class Program
                {
                    [Import("fesetround")] static extern int SetRounding(int mode);
                    [Import("fegetround")] static extern int GetRounding();
                    static int Main() { unsafe { return SetRounding(2048) + GetRounding() / 2048 + 41; } }
                }
                """);
            Check(Ava(folder, "run"), 42);
            Write(folder, "tests/ATests.ava", "using Ava.Testing; class ATests { [Import(\"fegetround\")] static extern int F(); [Test] static void G() { unsafe { Assert.Equal(0, F()); } } }");
            CheckTests(Ava(folder, "test"), 0, "PASS ATests.G\n1 of 1 tests passed\n");
        })),
        ("link: a library that does not exist", () => InProject("\"link\": [\"ava_no_such_library\"]", folder =>
        {
            Write(folder, "src/Program.ava", Main42);
            var result = Ava(folder, "build");
            Assert.Equal(1, result.ExitCode);
            Assert.Contains("ava_no_such_library", result.Error);
            Assert.Contains("error: 'cc' failed\n", result.Error);
        })),
        ("link: arguments add to the project", () => InProject("", folder =>
        {
            Write(folder, "src/Program.ava", "class Program { [Import(\"twice\")] static extern int Twice(int x); static int Main() { unsafe { return Twice(21); } } }");
            Write(folder, "twice.c", "int twice(int x) { return 2 * x; }");
            Directory.CreateDirectory(Path.Combine(folder, "lib"));
            var code = Path.Combine(folder, "twice.o");
            Assert.Equal(0, Run("cc", ["-c", Path.Combine(folder, "twice.c"), "-o", code]).ExitCode);
            Assert.Equal(0, Run("ar", ["rcs", Path.Combine(folder, "lib/libtwice.a"), code]).ExitCode);
            Check(Ava(folder, "run", "twice.o"), 42);
            Check(Ava(folder, "run", "lib/libtwice.a"), 42);
            Check(Ava(folder, "run", "-L", "lib", "-l", "twice"), 42);
            Check(Ava(folder, "run", "-Llib", "-ltwice"), 42);
        })),

        ("clean: everything that was built", () => InProject("", folder =>
        {
            Write(folder, "src/Program.ava", Main42 + " class ATests { [Test] static void F() { } }");
            Check(Ava(folder, "build").ExitCode, 0);
            Check(Ava(folder, "test").ExitCode, 0);
            CheckFiles(folder, "ava.jsonc", "build/app", "build/app.tests", "src/Program.ava");
            Check(Ava(folder, "clean"), 0);
            CheckFiles(folder, "ava.jsonc", "src/Program.ava");
            Assert.True(!Directory.Exists(Path.Combine(folder, "build")), "'build' still exists.");
        })),
        ("clean: nothing was built", () => InProject("", folder => Check(Ava(folder, "clean"), 0))),
        ("build: does not replace a source", () => InProject("", folder =>
        {
            Write(folder, "src/Program.ava", Main42);
            foreach (var arguments in new string[][] { ["src/Program.ava"], [] })
            {
                Check(Ava(folder, ["build", .. arguments, "-o", "src/../src/Program.ava"]), 1, "",
                    $"error: '{folder}/src/Program.ava' is one of the files to build from, so the program cannot be written there\n");
            }
            Assert.Equal(Main42, File.ReadAllText(Path.Combine(folder, "src/Program.ava")));
        })),
        ("run: leaves nothing behind after an error", () => InProject("", folder =>
        {
            Write(folder, "src/Program.ava", "class Program { }");
            Check(Ava(folder, "run").ExitCode, 1);
            CheckFiles(folder, "ava.jsonc", "src/Program.ava");
            Assert.True(!Directory.Exists(Path.Combine(folder, "build")), "There is an empty build folder.");
        })),
        ("library: errors that show only when code is generated", () => InProject("\"kind\": \"library\"", folder =>
        {
            Write(folder, "src/A.ava", "namespace L; public class A { public static readonly int X = A.Y; public static readonly int Y = A.X; }");
            Assert.Contains("depends on itself", Ava(folder, "build").Error);
            Write(folder, "src/A.ava", "namespace L; public class A { static void G<T>(int n) { if (n > 0) { G<(T, T)>(n - 1); } } public static void H() { G<int>(3); } }");
            Assert.Contains("endlessly many instantiations", Ava(folder, "build").Error);
        })),
        ("project: hidden files and links to folders", () => InProject("", folder =>
        {
            Write(folder, "src/Program.ava", Main42);
            File.CreateSymbolicLink(Path.Combine(folder, "src/.#Program.ava"), "nowhere");
            Directory.CreateSymbolicLink(Path.Combine(folder, "src/up"), "..");
            Check(Ava(folder, "run"), 42);
        })),
        ("test: a program that goes on in the background", () => InProject("", folder =>
        {
            Write(folder, "tests/T.ava", "class T { [Import(\"system\")] static extern int System(string s); [Test] static void F() { unsafe { System(\"sleep 30 &\"); } } }");
            Write(folder, "src/Program.ava", Main42);
            var watch = Stopwatch.StartNew();
            CheckTests(Ava(folder, "test"), 0, "PASS T.F\n1 of 1 tests passed\n");
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(25), "This waited for the other program.");
        })),
        ("test: no input", () => InProject("", folder =>
        {
            Write(folder, "tests/T.ava", "class T { [Import(\"getchar\"), Blocking] static extern int Read(); [Test] static void F() { unsafe { Ava.Testing.Assert.Equal(-1, Read()); } } }");
            Write(folder, "src/Program.ava", Main42);
            CheckTests(Ava(folder, "test"), 0, "PASS T.F\n1 of 1 tests passed\n");
        })),
        ("test: output without end", () => InProject("", folder =>
        {
            Write(folder, "tests/T.ava", "class T { [Import(\"puts\")] static extern int Put(string s); [Test] static void F() { var i = 0; while (i < 100000) { unsafe { Put(\"0123456789\"); } i = i + 1; } Fail(); } static void Fail() { exit(3); } [Import(\"exit\")] static extern void Exit(int code); static void exit(int code) { unsafe { Exit(code); } } }");
            Write(folder, "src/Program.ava", Main42);
            var result = Ava(folder, "test");
            Check(result.ExitCode, 1);
            Assert.Contains("characters are left out", result.Output);
            Assert.True(result.Output.Length < 500_000, $"This printed {result.Output.Length} characters.");
        })),
        ("test: output that looks like an address", () => InProject("", folder =>
        {
            Write(folder, "tests/T.ava", "class T { [Import(\"perror\")] static extern void Print(string s); [Test] static void F() { unsafe { Print(\"  at ava code 0xzz\"); } panic(); } }");
            Write(folder, "src/Program.ava", Main42);
            var output = Ava(folder, "test").Output;
            Assert.Contains("at ava code 0xzz", output);
            Assert.Contains("tests/T.ava:1", output);
        })),
        ("test: a folder with a space", () => InFolder(folder =>
        {
            Write(folder, "a b/ava.jsonc", Fields(""));
            Write(folder, "a b/src/Program.ava", "class Program { static int Main() => 0; [Test] static void F() { panic(); } }");
            Assert.Contains($"  at {folder}/a b/src/Program.ava:1\n", Ava(Path.Combine(folder, "a b"), "test").Output);
        })),
        ("test: canceled", () => InProject("", folder =>
        {
            Write(folder, "src/Program.ava", $"{Main42} class T {{ static async Task<int> Slow() {{ await Task.Delay(1000); return 1; }} [Test] static async Task F() {{ await TaskGroup.Open(async group => {{ group.Cancel(); await group.RunAsync(() => Slow()); }}); }} }}");
            CheckTests(Ava(folder, "test"), 1, "FAIL T.F\n     Error: the test was canceled\n0 of 1 tests passed\n");
        })),
        ("run: stopped by a signal", () => InProject("", folder =>
        {
            Write(folder, "src/Program.ava", "class Program { [Import(\"getppid\")] static extern int Parent(); [Import(\"kill\")] static extern int Kill(int process, int signal); [Import(\"sleep\"), Blocking] static extern int Sleep(int seconds); static int Main() { unsafe { Kill(Parent(), 15); Sleep(30); } return 0; } }");
            var watch = Stopwatch.StartNew();
            Check(Ava(folder, "run"), 143, "", "Stopped.\n");
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(25), "The program went on.");
        })),
        ("clean: keeps other files", () => InProject("", folder =>
        {
            Write(folder, "src/Program.ava", Main42);
            Write(folder, "build/notes.txt", "mine");
            Write(folder, "build/app.old", "mine");
            Check(Ava(folder, "build").ExitCode, 0);
            Check(Ava(folder, "clean"), 0);
            CheckFiles(folder, "ava.jsonc", "build/app.old", "build/notes.txt", "src/Program.ava");
        })),

        ("clean: a project for another version of Ava", () => InProject("\"ava\": \"^99.1\"", folder =>
        {
            Write(folder, "build/app", "old");
            Check(Ava(folder, "clean"), 0);
            CheckFiles(folder, "ava.jsonc");
        })),

        ("library: only checked", () => InProject("\"kind\": \"library\"", folder =>
        {
            Write(folder, "src/A.ava", "namespace A; public class B { public static int F() => 1; }");
            Check(Ava(folder, "build"), 0, "app: no errors\n");
            Check(Ava(folder, "build", "-o", "x"), 1, "", "A library has no program to write to '-o'.\n");
            CheckFiles(folder, "ava.jsonc", "src/A.ava");
            Write(folder, "src/A.ava", "namespace A;\npublic class B { static int F() => \"a\"; }");
            var result = Ava(folder, "build");
            Assert.Equal(1, result.ExitCode);
            Assert.Contains($"{folder}/src/A.ava:2:", result.Error);
        })),

        Usage("no command", "a command is missing"),
        Usage("an unknown command", "unexpected argument 'biuld'", "biuld"),
        Usage("new without a name", "'new' needs one name", "new"),
        Usage("new with two names", "'new' needs one name", "new", "a", "b"),
        Usage("new with an unknown option", "'new' needs one name", "new", "--program"),
        Usage("build with an unknown file", "unexpected argument 'a.txt'", "build", "a.txt"),
        Usage("build with an unknown option", "unexpected argument '--fast'", "build", "--fast"),
        Usage("build without the output's name", "unexpected argument '-o'", "build", "a.ava", "-o"),
        Usage("build with an empty output", "'-o' needs a path", "build", "-o", ""),
        Usage("build with two outputs", "unexpected argument '-o'", "build", "-o", "a", "-o", "b"),
        Usage("run with an output", "unexpected argument '-o'", "run", "-o", "a"),
        Usage("run without the library's name", "unexpected argument '-l'", "run", "-l"),
        Usage("clean with an argument", "unexpected argument 'all'", "clean", "all"),
        Usage("version with an argument", "unexpected argument 'x'", "version", "x"),
        Usage("test with two texts", "unexpected argument 'b'", "test", "a", "b"),
        Usage("test with an unknown option", "unexpected argument '--all'", "test", "--all"),
        Usage("timeout without a number", "'--timeout' needs a number of seconds from 1 to 86400", "test", "--timeout"),
        Usage("timeout of zero", "'--timeout' needs a number of seconds from 1 to 86400", "test", "--timeout", "0"),
        Usage("timeout that is too long", "'--timeout' needs a number of seconds from 1 to 86400", "test", "--timeout", "86401"),
        Usage("timeout that is negative", "'--timeout' needs a number of seconds from 1 to 86400", "test", "--timeout", "-1"),
        ("usage: help and version", () => InFolder(folder =>
        {
            Check(Ava(folder, "version"), 0, $"Ava {AvaCompiler.Version}\n");
            foreach (var command in new[] { "help", "--help", "-h" })
            {
                var result = Ava(folder, command);
                Assert.Equal(0, result.ExitCode);
                Assert.Contains("usage: ava <command>", result.Output);
            }
        })),

        ("ava test: in src and tests, without Main", () => InProject("", folder =>
        {
            Write(folder, "src/A.ava", "using Ava.Testing; class A { public static int F() => 42; [Test] static void Inside() => Assert.Equal(42, F()); }");
            Write(folder, "tests/deep/ATests.ava", "namespace Checks; using Ava.Testing; class ATests { [Test] static void Outside() { Assert.Equal(42, A.F()); Assert.True(A.F() > 1); } }");
            CheckTests(Ava(folder, "test"), 0, "PASS A.Inside\nPASS Checks.ATests.Outside\n2 of 2 tests passed\n");
            Assert.Contains("Program must contain 'static int Main()'", Ava(folder, "build").Error);
        })),
        ("ava test: Main does not run", () => InProject("", folder =>
        {
            Write(folder, "src/Program.ava", "class Program { static int Main() { panic(); } [Test] static void F() { } }");
            CheckTests(Ava(folder, "test"), 0, "PASS Program.F\n1 of 1 tests passed\n");
        })),
        ("ava test: no tests", () => InProject("", folder =>
        {
            Write(folder, "src/Program.ava", Main42);
            Check(Ava(folder, "test"), 0, "There are no tests. A test is a static function with [Test].\n");
        })),
        ("ava test: Assert.Equal fails", () => FailsAt("Assert.Equal failed: the values differ", """
            using Ava.Testing;
            class ATests
            {
                [Test]
                static void F()
                {
                    Assert.Equal("a", "a");
                    Assert.Equal(1, 2);
                }
            }
            """, 8)),
        ("ava test: Assert.True fails", () => FailsAt("Assert.True failed: the value is false", """
            using Ava.Testing;
            class ATests
            {
                [Test]
                static void F()
                {
                    Assert.True(true);
                    Assert.True(1 > 2);
                }
            }
            """, 8)),
        ("ava test: a panic in a called function", () => FailsAt("Ava panic: index out of range", """
            class ATests
            {
                static int Get(int[] all, int index)
                {
                    return all[index];
                }

                [Test]
                static void F()
                {
                    var x = Get(new int[2], 2);
                }
            }
            """, 5, 11)),
        ("ava test: an async test fails", () => FailsAt("Assert.Equal failed: the values differ", """
            using Ava.Testing;
            class ATests
            {
                [Test]
                static async Task F()
                {
                    await Task.Delay(1);
                    Assert.Equal(1, 2);
                }
            }
            """, 8)),
        ("ava test: results and tasks", () => InProject("", folder =>
        {
            Write(folder, "src/A.ava", Bad + """
                class A
                {
                    [Test] static Result<(), Bad> Good() => Ok(());
                    [Test] static Result<(), Bad> Fails() => Err(new Bad());
                    [Test] static async Task Waits() { await Task.Delay(1); }
                    [Test] static async Task<Result<(), Bad>> WaitsAndFails() { await Task.Delay(1); return Err(new Bad()); }
                }
                """);
            CheckTests(Ava(folder, "test"), 1, """
                PASS A.Good
                FAIL A.Fails
                     Error: it broke
                PASS A.Waits
                FAIL A.WaitsAndFails
                     Error: it broke
                2 of 4 tests passed

                """);
        })),
        ("ava test: a failure does not stop the others", () => InProject("", folder =>
        {
            Write(folder, "src/A.ava", "class A { [Test] static void First() { panic(); } [Test] static void Second() { } }");
            var result = Ava(folder, "test");
            Assert.Equal(1, result.ExitCode);
            Assert.Contains("FAIL A.First", result.Output);
            Assert.Contains("PASS A.Second", result.Output);
            Assert.Contains("1 of 2 tests passed", result.Output);
        })),
        ("ava test: a test that exits", () => InProject("", folder =>
        {
            Write(folder, "src/A.ava", "class A { [Import(\"exit\")] static extern void Exit(int code); [Test] static void F() { unsafe { Exit(3); } } }");
            CheckTests(Ava(folder, "test"), 1, "FAIL A.F\n     Exited with 3.\n0 of 1 tests passed\n");
        })),
        ("ava test: timeout", () => InProject("", folder =>
        {
            Write(folder, "src/A.ava", "class A { [Test] static void F() { while (true) { } } }");
            CheckTests(Ava(folder, "test", "--timeout", "1"), 1, "FAIL A.F\n     Stopped because it still ran after 1 s.\n0 of 1 tests passed\n");
        })),
        ("ava test: filter", () => InProject("", folder =>
        {
            Write(folder, "src/A.ava", "class A { [Test] static void Adds() { } [Test] static void Fails() { panic(); } } class B { [Test] static void Adds() { } }");
            CheckTests(Ava(folder, "test", "Adds"), 0, "PASS A.Adds\nPASS B.Adds\n2 of 2 tests passed\n");
            CheckTests(Ava(folder, "test", "B.", "--timeout", "50"), 0, "PASS B.Adds\n1 of 1 tests passed\n");
            Check(Ava(folder, "test", "adds"), 1, "", "No test's name contains 'adds'.\n");
        })),

        BadTest("parameters", "[Test] static void F(int x) { }", TestMessage),
        BadTest("int result", "[Test] static int F() => 1;", TestMessage),
        BadTest("task with an int", "[Test] static async Task<int> F() => 1;", TestMessage),
        BadTest("result with a value", "[Test] static Result<int, Bad> F() => Ok(1);", TestMessage),
        BadTest("not static", "[Test] void F() { }", TestMessage),
        BadTest("generic", "[Test] static void F<T>() { }", TestMessage),
        BadTest("in a generic class", "} class B<T> { [Test] static void F() { }", TestMessage),
        BadTest("extern", "[Test, Import(\"abort\")] static extern void F();", TestMessage),
        BadTest("unsafe", "[Test] static unsafe void F() { }", TestMessage),
        BadTest("on a class", "} [Test] class B {", "[Test] is for a function, not for a class."),
        BadTest("on a struct", "} [Test] struct B {", "[Test] is for a function, not for a struct."),
        BadTest("arguments", "[Test(\"adds\")] static void F() { }", "This must be [Test], without arguments."),
        BadTest("repeated", "[Test, Test] static void F() { }", "[Test] is repeated."),
        ("[Test] error: an error without a message", () => Assert.Contains("must implement", Assert.Throws<CompilationException>(
            () => AvaCompiler.CompileTests(Sources("class A { [Test] static Result<(), int> F() => Err(1); }"))).Message)),
        ("[Test] error: where it is", () => InProject("", folder =>
        {
            Write(folder, "src/Program.ava", Main42);
            Write(folder, "tests/ATests.ava", "class ATests\n{\n    [Test] static int F() => 1;\n}\n");
            var result = Ava(folder, "test");
            Assert.Equal(1, result.ExitCode);
            Assert.Contains($"{folder}/tests/ATests.ava:3:", result.Error);
            Assert.Contains($"error: {TestMessage}", result.Error);
        })),
    ];

    private static (string, Action) BadName(string name) => ($"new: bad name '{name}'", () => InFolder(folder =>
    {
        Check(Ava(folder, "new", name), 1, "", $"'{name}' must consist of letters, digits, '-', and '_', and start with a letter.\n");
        CheckFiles(folder);
    }));

    /// <summary>A project file with a name, a version, and these fields.</summary>
    private static string Fields(string fields) => $"{{ \"name\": \"app\", \"version\": \"0.1.0\"{(fields.Length == 0 ? "" : $", {fields}")} }}";

    private static (string, Action) Accepted(string name, string json) => ($"ava.jsonc: {name}", () => InFolder(folder =>
    {
        Write(folder, "ava.jsonc", json);
        Write(folder, "src/Program.ava", Main42);
        Check(Ava(folder, "run"), 42);
    }));

    private static (string, Action) Refused(string name, string json, string message) => ($"ava.jsonc error: {name}", () => InFolder(folder =>
    {
        Write(folder, "ava.jsonc", json);
        Check(Ava(folder, "build"), 1, "", $"{folder}/ava.jsonc: error: {message}\n");
    }));

    private static (string, Action) Invalid(string name, string json, int line, int column) => ($"ava.jsonc error: {name}", () => InFolder(folder =>
    {
        Write(folder, "ava.jsonc", json);
        Check(Ava(folder, "build"), 1, "", $"{folder}/ava.jsonc:{line}:{column}: error: This is not valid JSON.\n");
    }));

    /// <param name="inside">Versions in the range, with spaces between them.</param>
    /// <param name="outside">Versions that are not.</param>
    private static (string, Action) Range(string text, string inside, string outside) => ($"version range: {text}", () =>
    {
        Assert.True(VersionRange.TryParse(text, out var range), $"'{text}' must be valid.");
        foreach (var version in inside.Split(' '))
            Assert.True(range.Contains(Version.Parse(version)), $"'{text}' must contain {version}.");
        foreach (var version in outside.Split(' '))
            Assert.True(!range.Contains(Version.Parse(version)), $"'{text}' must not contain {version}.");
    });

    private static (string, Action) Usage(string name, string problem, params string[] arguments) => ($"usage: {name}", () => InFolder(folder =>
    {
        var result = Ava(folder, arguments);
        Assert.Equal(2, result.ExitCode);
        Assert.Equal("", result.Output);
        Assert.True(result.Error.StartsWith($"error: {problem}\nusage: ava <command>\n", StringComparison.Ordinal), $"Unexpected error:\n{result.Error}");
        CheckFiles(folder);
    }));

    /// <summary>Every command refuses such a test, and not only 'ava test'.</summary>
    private static (string, Action) BadTest(string name, string members, string message) => ($"[Test] error: {name}", () =>
    {
        var text = $"{Bad} class A {{ {members} }} {Main42}";
        Assert.Contains(message, Assert.Throws<CompilationException>(() => AvaCompiler.CompileTests(Sources(text))).Message);
        Assert.Contains(message, Assert.Throws<CompilationException>(() => AvaCompiler.CompileToAssembly(Sources(text))).Message);
    });

    private static SourceSet Sources(string text) => new([new SourceText("main.ava", text)]);

    /// <summary>Runs the only test of this file, which must fail with this message and these lines, the innermost first.</summary>
    private static void FailsAt(string message, string source, params int[] lines) => InProject("", folder =>
    {
        Write(folder, "src/Program.ava", Main42);
        Write(folder, "tests/ATests.ava", source);
        var result = Ava(folder, "test");
        Assert.Equal(1, result.ExitCode);
        var places = string.Concat(lines.Select(line => $"       at {folder}/tests/ATests.ava:{line}\n"));
        Assert.Contains($"FAIL ATests.F\n     {message}\n{places}", WithoutTimes(result.Output));
        Assert.Contains("0 of 1 tests passed", result.Output);
    });

    internal static void InFolder(Action<string> body)
    {
        var folder = Directory.CreateTempSubdirectory("ava-tests-").FullName;
        try
        {
            body(folder);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>A folder with a project named 'app' that has these fields too, and no sources yet.</summary>
    internal static void InProject(string fields, Action<string> body) => InFolder(folder =>
    {
        Write(folder, "ava.jsonc", Fields(fields));
        body(folder);
    });

    internal static void Write(string folder, string path, string text)
    {
        var target = Path.Combine(folder, path);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllText(target, text);
    }

    /// <summary>
    /// Starts the 'ava' that the tests of the command line and the conformance suite use. With the variable AVA_COMMAND,
    /// that is the one of a release instead of the one that was built with the tests.
    /// </summary>
    internal static string[] Command => ReleasedCommand is { } command ? [command] : ["dotnet", Path.Combine(AppContext.BaseDirectory, "ava.dll")];

    internal static string? ReleasedCommand { get; } = Environment.GetEnvironmentVariable("AVA_COMMAND");

    /// <summary>Runs the command line in a process of its own, because it depends on the current folder.</summary>
    private static (int ExitCode, string Output, string Error) Ava(string folder, params string[] arguments) => RunAva(null, folder, arguments);

    /// <param name="home">The home folder, or null for the one that there is.</param>
    internal static (int ExitCode, string Output, string Error) RunAva(string? home, string folder, params string[] arguments)
    {
        // Tests that panic must not leave core dumps.
        return RunShell(folder, "ulimit -c 0; exec \"$@\"", [.. Command, .. arguments], home);
    }

    private static (int ExitCode, string Output, string Error) RunShell(string folder, string script, string[] arguments, string? home = null)
    {
        var startInfo = new ProcessStartInfo("sh", ["-c", script, "sh", .. arguments])
        {
            WorkingDirectory = folder,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        if (home is not null)
            startInfo.Environment["HOME"] = home;
        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not start 'sh'.");
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output, error.GetAwaiter().GetResult());
    }

    internal static void Check(int actual, int expected) => Assert.Equal(expected, actual);

    internal static void Check((int ExitCode, string Output, string Error) actual, int exitCode, string output = "", string error = "") =>
        Assert.Equal((exitCode, output, error), actual);

    /// <summary>Compares what 'ava test' prints, but not how long the tests took.</summary>
    internal static void CheckTests((int ExitCode, string Output, string Error) actual, int exitCode, string output) =>
        Check((actual.ExitCode, WithoutTimes(actual.Output), actual.Error), exitCode, output);

    private static string WithoutTimes(string output) => Regex.Replace(output, @" \(\d+ ms\)$| in \d+\.\d s$", "", RegexOptions.Multiline);

    /// <summary>Requires that the folder has these files and no others.</summary>
    internal static void CheckFiles(string folder, params string[] paths) => Assert.Equal(
        string.Join(' ', paths),
        string.Join(' ', Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Select(path => Path.GetRelativePath(folder, path)).Order(StringComparer.Ordinal)));
}
