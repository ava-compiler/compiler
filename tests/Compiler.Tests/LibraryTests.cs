using System.Text.RegularExpressions;
using static Ava.Compiler.Tests.Program;

namespace Ava.Compiler.Tests;

/// <summary>Library packages, what they share, and the types that the compiler finds through markers (D190, D197, D198).</summary>
internal static class LibraryTests
{
    private const string Core = """
        namespace Mine;
        [Language("Option")] public union Maybe<T> { None, Some(T value) }
        [Language("Result")] public union Either<T, E> { Err(E error), Ok(T value) }
        [Language("Error")] public readonly interface IProblem { string Message(); }
        [Language("Disposable")] public interface ICloseable { void Dispose(); }

        """;
    private const string Shared = """
        namespace Lib;
        public class A
        {
            internal int X = 1;
            internal int F() => 1;
            internal static readonly int S = 1;
            internal A(int x) => X = x;
            public static A Create() => new A(3);
            public int Y { get; internal set; }
            public int Sum() => new Hidden().V + X;
        }
        class Hidden { public int V = 39; }
        class Hints { public static int Twice(this int x) => x * 2; }
        public class More { internal static int Thrice(this int x) => x * 3; }
        """;

    public static (string Name, Action Body)[] All =>
    [
        ("library: another core library", () => Assert.Equal(42, Run(Core, """
            using Mine;
            class Resource : ICloseable { int[] log; public Resource(int[] log) { this.log = log; } public void Dispose() { log[0] = log[0] + 1; } }
            readonly class Bad : IProblem { public string Message() => "bad"; }
            union Option { Other, Any }
            class Program
            {
                static Maybe<int> Half(int x) { if (x % 2 == 0) { return Some(x / 2); } return None; }
                static Maybe<int> Quarter(int x) => Half(Half(x)?);
                static Either<int, Bad> Find(int x) => Quarter(x) switch { Some(var y) => Ok(y), None => Err(new Bad()) };
                static Either<(), Bad> Main()
                {
                    var log = new int[1]; using (var r = new Resource(log)) { }
                    if (Find(8)? + log[0] == 3 && Option.Any == Any) { exit(Find(164)? + 1); }
                    return Err(new Bad());
                }
                [Import("exit")] static extern void Leave(int code);
                static void exit(int code) { unsafe { Leave(code); } }
            }
            """))),
        ("library: none at all", () => Assert.Equal(42, Run("", "class Program { static int Main() => 42; }"))),
        ("library: type that it does not have", () =>
        {
            Fails("", "class Program { static async int Main() => 42; }", "An async function must return");
            Fails("", "class C { } class Program { static int Main() { using (var c = new C()) { } return 1; } }", "marked with [Language(\"Disposable\")], and no package has one");
            Fails("", "class Program { static int F<T>(() -> T f) => 1; static int Main() => F(async () => 1); }", "marked with [Language(\"Task\")], and no package has one");
        }),
        ("library: a program can declare what is missing", () => Assert.Equal(42, Run("", """
            [Language("Option")] union Maybe<T> { Some(T value), None }
            class Program
            {
                static Maybe<int> F() => Some(41);
                static Maybe<int> G() => Some(F()? + 1);
                static int Main() => G() switch { Some(var x) => x, None => 1 };
            }
            """))),
        ("library: what packages share", () =>
        {
            Assert.Equal(42, Run(Shared, "using Lib; class Hidden { } class Program { static int Main() { new Hidden(); return A.Create().Sum(); } }"));
            const string Program = "using Lib; class Program {{ static int Main() {{ var a = A.Create(); var i = 1; {0} return 1; }} }}";
            Rejects("a.X = 1;", "Field 'X' of 'A' is internal.");
            Rejects("a.F();", "Function 'F' of 'A' is internal.");
            Rejects("i = A.S;", "Field 'S' of 'A' is internal.");
            Rejects("a.Y = 1;", "The setter of property 'Y' of 'A' is internal.");
            Rejects("new A(1);", "Every constructor of 'A' is internal or private.");
            Rejects("new Hidden();", "'Hidden'");
            Rejects("i.Twice();", "has no method 'Twice'");
            Rejects("i.Thrice();", "has no method 'Thrice'");

            static void Rejects(string statement, string message) => Fails(Shared, string.Format(null, Program, statement), message);
        }),
        ("library: extension beside an internal member", () => Assert.Equal(42, Run(Shared,
            "using Lib; class E { public static int F(this A a) => 40; public static int X(this A a) { get => 2; } } class Program { static int Main() => A.Create().F() + A.Create().X; }"))),
        ("library: types of the program do not get into it", () => Assert.Equal(42, Run(
            "namespace N.M; public class U { public static int G() => T.F(); } public class T { public static int F() => 40; }",
            "namespace N; public class T { public static int F() => 2; } class Program { static int Main() => M.U.G() + T.F(); }"))),
        ("library: tasks of another name", () =>
        {
            // Files use tasks too, so both packages need the other name.
            var files = new[] { "tasks", "std" }.SelectMany(name =>
            {
                var package = new Package($"ava/{name}") { NeedsNamespaces = true };
                return Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "library", name, "src"), "*.ava", SearchOption.AllDirectories).Order(StringComparer.Ordinal).Select(path => new SourceText(
                    path, Regex.Replace(File.ReadAllText(path), @"\bTask(Group)?\b", "Job$1").Replace("[Language(\"Job\")]", "[Language(\"Task\")]", StringComparison.Ordinal)) { Package = package });
            }).ToArray();
            var library = Library.Installed.With(files, "");

            // Nothing in this program but the call says that there are tasks, so Main must still wait for them.
            const string Program = "class Program { static int Main() { var t = JobGroup.Open(g => g.Run(() => VALUE)); return 42; } }";
            Assert.True(Run(library, Program.Replace("VALUE", "1 % 0", StringComparison.Ordinal)) != 42, "The task did not run.");
            Assert.Equal(42, Run(library, Program.Replace("VALUE", "1", StringComparison.Ordinal)));
        }),
        ("library: the scheduler is only in programs that can start tasks", () =>
        {
            Assert.True(HasScheduler("class Program { static async Task Main() { await Task.Delay(0); } }"), "async Main");
            Assert.True(!HasScheduler("class Program { static int Main() => 42; }"), "no tasks");
            Assert.True(!HasScheduler("class Channel { public int Task = 42; } class Program { static int Main() => new Channel().Task; }"), "other names");
            Assert.True(!HasScheduler("class Program { [Import(\"getpid\"), Blocking] static extern int F(); static int Main() { unsafe { return F(); } } }"), "blocking call");

            static bool HasScheduler(string program) => AvaCompiler.CompileToAssembly(program).Contains("Scheduler_RunNext:", StringComparison.Ordinal);
        }),
        ("library: the compiler does not name its types", () =>
        {
            var types = Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "library"), "*.ava", SearchOption.AllDirectories)
                .SelectMany(path => Regex.Matches(File.ReadAllText(path), @"^[a-z ]*\b(?:class|struct|union|interface|enum) (\w+)", RegexOptions.Multiline))
                .Select(match => match.Groups[1].Value).ToHashSet();
            Assert.True(types.Contains("Task") && types.Contains("Dictionary") && types.Contains("Option"), "Did not find the library.");
            var sources = Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "compiler"), "*.cs");
            Assert.True(sources.Length > 20, "Did not find the compiler.");

            // LanguageTypes.cs has the names that [Language] can give to types, whatever the types are called.
            foreach (var path in sources.Where(path => Path.GetFileName(path) != "LanguageTypes.cs"))
            {
                var code = string.Join('\n', File.ReadLines(path).Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));
                foreach (Match text in Regex.Matches(code, "\"(\\w+)\""))
                    Assert.True(!types.Contains(text.Groups[1].Value), $"{Path.GetFileName(path)} knows the library's type {text.Value}.");
            }
        }),
        ("library: the installed one has no errors", () =>
        {
            // Programs do not look for errors in what they do not use of it. Everything is looked at in packages from elsewhere.
            const string Program = "class Program { static int Main() => 42; }";
            AvaCompiler.Check(new SourceSet([new SourceText("main.ava", Program)], new Library(Library.Installed.Files)));
            Assert.Equal(3, Library.Installed.Checked.Count);
            Assert.Equal(3, Library.Installed.With([new SourceText("a.ava", "namespace A;") { Package = new Package("a") }], "").Checked.Count);
            Assert.Equal(0, Library.Installed.With([], "ava/std").Checked.Count);
        }),
        ("library: needs a namespace", () => Fails("public class T { }", "class Program { static int Main() => 1; }", "The files of a package need a 'namespace'")),
        ("library: message about a file in it", () =>
        {
            var sources = new SourceSet([new SourceText("main.ava", "class Program { static int Main() => 42; }")], CreateLibrary("namespace Lib;\npublic class A { int x = true; }"));
            var exception = Assert.Throws<CompilationException>(() => AvaCompiler.CompileToAssembly(sources));
            var (file, line, column) = sources.Locate(exception.Offset);
            Assert.Equal("lib.ava:2:26", $"{sources.AllFiles[file].Name}:{line}:{column}");
        }),
        ("library: internal members inside a program", () => Assert.Equal(42, BuildAndRun([
            "namespace N; class A { internal int X = 40; internal int P { get; internal set; } = 2; }", "using N; class Program { static int Main() => new A().X + new A().P; }"]).ExitCode)),
        ("library: internal member for an interface", () => AssertProgramError("interface I { int F(); } class A : I { internal int F() => 1; }", "static int Main() => 0;", "this must be 'public int F()'")),
        ("library: internal parts of the installed one", () =>
        {
            AssertProgramError("", "static async Task<int> F() => 1; static int Main() { var t = F(); t.Stop(); return 0; }", "is internal");
            AssertProgramError("", "static int Main() { Scheduler.CurrentGroup(); return 0; }", "'Scheduler'");
            AssertProgram("class Scheduler { public int V = 42; } class Timer { } class Runtime { }", "static async Task<int> Main() { await Task.Delay(1); new Timer(); return new Scheduler().V; }", 42);
        }),

        Marker("of an unknown name", "[Language(\"Opt\")] union O { A }", "[Language(\"name\")], where the name is Option, Result"),
        Marker("of a struct", "[Language(\"Option\")] struct S { }", "[Language] is for a class or interface or union, not for a struct."),
        Marker("used twice", "[Language(\"Option\")] union O<T> { Some(T value), None }", "'Ava.Option' is already marked"),
        Shape("Option", "union O<T> { Some(T value) }"),
        Shape("Option", "union O<T> { Some(int value), None }"),
        Shape("Result", "union R<T, E> { Ok(E value), Err(T value) }"),
        Shape("Error", "interface I { int Message(); }"),
        Shape("Disposable", "interface I { void Dispose(); void More(); }"),
        Shape("Task", "sealed class T<A> { }"),
        Shape("Scheduler", "class S { }"),

        ("atomic: fields", () => AssertProgram(
            "unsafe class C { int a = 1; long b = 2; public C Next() { a = a + 1; return this; } public int Run() { var old = Atomic.Exchange(a, 5); if (!Atomic.CompareExchange(this.b, 2, 30) || Atomic.CompareExchange(b, 2, 1)) { return 0; } var c = new C(); if (Atomic.Exchange(c.Next().a, 7) != 2) { return 0; } return old + a + (int)b + 6; } }",
            "static int Main() => new C().Run();", 42)),
        ("atomic: field of a generic class", () => AssertProgram(
            "class B<T>(T first) { public T First = first; public int N = 1; } class D<T>(T first, T second) : B<T>(first) { public T Second = second; public long M = 1L; }",
            "static int F<T>(T x) { unsafe { var d = new D<T>(x, x); Atomic.Exchange(d.N, 20); Atomic.Exchange(d.M, 1); return d.N + (int)d.M; } } static int Main() => F(1L) + F((1, \"a\", 2));", 42)),
        ("atomic: a type of that name", () => AssertProgram("class Atomic { public static int Exchange(int x, int y) => x + y; }", "static int Main() => Atomic.Exchange(40, 2);", 42)),
        Atomic("safe code", "int x; void F() { Atomic.Exchange(x, 1); }", "can only be used in unsafe code"),
        Atomic("local variable", "unsafe void F() { var y = 1; Atomic.Exchange(y, 1); }", "must be a field of an object"),
        Atomic("readonly field", "readonly int x = 1; unsafe void F() { Atomic.Exchange(x, 1); }", "must be a field of an object"),
        Atomic("static field", "static readonly int x = 1; unsafe void F() { Atomic.Exchange(x, 1); }", "must be a field of an object"),
        Atomic("other type", "bool x; unsafe void F() { Atomic.Exchange(x, true); }", "has type 'int' or 'long'"),
        Atomic("wrong value", "int x; unsafe void F() { Atomic.Exchange(x, 1L); }", "Expected 'int', found 'long'"),
        Atomic("wrong count", "int x; unsafe void F() { Atomic.CompareExchange(x, 1); }", "This must be 'Atomic.CompareExchange(field, expected, value)'"),
        Atomic("unknown operation", "int x; unsafe void F() { Atomic.Add(x, 1); }", "only the functions 'Exchange' and 'CompareExchange'"),

        ("direct: runtime function", () => AssertProgram("", "[Import(\"ava_clock\"), Direct] static extern long Clock(); static int Main() { unsafe { if (Clock() > 0) { return 42; } return 1; } }", 42)),
        ("direct: other function", () => AssertProgramError("", "[Import(\"getpid\"), Direct] static extern int F(); static int Main() => 0;", "[Direct] is only for functions of the runtime")),
        ("direct: blocking function", () => AssertProgramError("", "[Import(\"ava_clock\"), Direct, Blocking] static extern int F(); static int Main() => 0;", "[Direct] is only for functions of the runtime")),
        ("direct: small number", () => AssertProgramError("", "[Import(\"ava_x\"), Direct] static extern byte F(); static int Main() => 0;", "cannot return a number of less than 32 bits")),
        ("direct: function without import", () => AssertProgramError("", "[Direct] static int F() => 1; static int Main() => 0;", "[Direct]")),
        ("unsafe class: all code in it", () => AssertProgram(
            "using Ava.Memory; unsafe class C { int* p = (int*)Memory.Allocate(8L); int v = sizeof(int); public C() { p[0] = 38; } public int Run() { () -> int f = () => p[0] + v; Memory.Free(null); return f(); } } unsafe struct S { public int F() => sizeof(long); }",
            "static int Main() => new C().Run() + new S().F() - 8;", 42)),
        ("unsafe class: not its callers", () => AssertProgramError("unsafe class C { public static unsafe int F() => 1; }", "static int Main() => C.F();", "can only be used in unsafe code")),
        ("unsafe class: not an interface", () => AssertProgramError("unsafe interface I { }", "static int Main() => 0;", "Only a class or a struct can be 'unsafe'")),
        ("unsafe class: callers learn what a hidden task shares", () => AssertProgramError(
            "class Box { public int V; } unsafe class C { static async Task Later(Box b) { b.V = 1; } public static (Task, int) Start(Box b) => (Later(b), 0); }",
            "static async Task Main() { var b = new Box(); (var t, _) = C.Start(b); await t; }", "shares a 'Box'")),
        ("unsafe class: a hidden task that shares nothing", () => AssertProgram(
            "unsafe class C { static async Task<int> Later(int x) => x; public static (Task<int>, int) Start(int x) => (Later(x), 2); }",
            "static async Task<int> Main() { (var t, var y) = C.Start(40); return await t + y; }", 42)),
        ("unsafe class: callers learn what a task shares", () => AssertProgramError(
            "class Box { public int V; } unsafe class C { static async Task<int> Later(Box b) => b.V; public static Task<int> Start(Box b) => Later(b); }",
            "static async Task<int> Main() { var b = new Box(); var t = C.Start(b); return await t; }", "shares a 'Box'")),
    ];

    private static (string, Action) Marker(string name, string types, string message) =>
        ($"marker {name}", () => AssertProgramError(types, "static int Main() => 0;", message));

    private static (string, Action) Shape(string marker, string type) =>
        ($"marker '{marker}' on '{type}'", () => Fails("", $"[Language(\"{marker}\")] {type} class Program {{ static int Main() => 0; }}", $"A type with [Language(\"{marker}\")] must be"));

    private static (string, Action) Atomic(string name, string members, string message) =>
        ($"atomic error: {name}", () => AssertProgramError($"class C {{ {members} }}", "static int Main() => 0;", message));

    private static Library CreateLibrary(string text) => new(text.Length == 0 ? [] : [new SourceText("lib.ava", text) { Package = new Package("ava/lib") { NeedsNamespaces = true } }]);

    private static void Fails(string library, string program, string message)
    {
        var sources = new SourceSet([new SourceText("main.ava", program)], CreateLibrary(library));
        Assert.Contains(message, Assert.Throws<CompilationException>(() => AvaCompiler.CompileToAssembly(sources)).Message);
    }

    /// <summary>Runs a program that is compiled with only this library, and returns its exit code.</summary>
    private static int Run(string library, string program) => Run(CreateLibrary(library), program);

    private static int Run(Library library, string program)
    {
        var directory = Path.Combine(Path.GetTempPath(), $"ava-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var assemblyPath = Path.Combine(directory, "program.s");
            var executablePath = Path.Combine(directory, "program");
            File.WriteAllText(assemblyPath, AvaCompiler.CompileToAssembly(new SourceSet([new SourceText("main.ava", program)], library)));
            Assert.Equal(0, BuildNative(executablePath, assemblyPath), "Native build failed.");
            return Program.Run(executablePath, [], [("AVA_GC_STRESS", "1")]).ExitCode;
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
