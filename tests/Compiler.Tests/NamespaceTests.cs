using System.Diagnostics;
using CliProgram = Ava.Cli.Program;

namespace Ava.Compiler.Tests;

/// <summary>Programs of several files, namespaces, and 'using' for them (D20, D189, D191).</summary>
internal static class NamespaceTests
{
    private const string Body = """
        namespace Game.Physics;
        public class Body(int mass)
        {
            public static readonly int Limit = 40;
            public readonly int Mass = mass;
            public static int Double(int x) => x * 2;
        }
        public enum Kind { Solid, Gas }
        public interface IShape { int Area(); }
        public class Square : IShape { public int Side; public int Area() => Side * Side; }
        public class Box<T>(T value) { public T Value = value; public static Box<T> Create(T value) => new Box<T>(value); }
        """;

    public static (string Name, Action Body)[] All =>
    [
        ("types in another file", () => Returns42("class A { public static int F() => B.G() + 1; }", "class B { public static int G() => 41; }", MainOf("A.F()"))),
        ("the file with Main first", () => Returns42(MainOf("A.F()"), "class A { public static int F() => 42; }")),
        ("base class and interface in other files", () => Returns42(
            "class C : B, I { public override int F() => base.F() + 2; }", "abstract class A { public abstract int F(); }",
            "class B : A { public override int F() => 40; }", "interface I { int F(); }", MainOf("G(new C())", "static int G(I i) => i.F();"))),
        ("static fields initialized across files", () => Returns42(
            "class A { public static readonly int X = B.Y + 1; }", "class B { public static readonly int Y = 41; }", MainOf("A.X"))),
        ("lambdas at the same place in two files", () => Returns42(
            "class A { public static () -> int F() { return () => 40; } }", "class B { public static () -> int F() { return () => 2; } }", MainOf("A.F()() + B.F()()"))),
        ("tasks in one file only", () => Returns42(
            "class A { public static async Task<int> F() { await Task.Delay(1); return 42; } }", "class Program { static async Task<int> Main() => await A.F(); }")),

        ("using a namespace", () => Returns42(Body, "using Game.Physics; " + MainOf("new Body(2).Mass + Body.Limit"))),
        ("using after the namespace", () => Returns42(Body, "namespace Other; using Game.Physics; " + MainOf("new Body(2).Mass + Body.Limit"))),
        ("the same namespace in two files", () => Returns42(Body, "namespace Game.Physics; " + MainOf("Body.Double(21)"))),
        ("an outer namespace", () => Returns42("namespace Game; class A { public static int F() => 42; }", "namespace Game.Physics; " + MainOf("A.F()"))),
        ("types without a namespace", () => Returns42("class A { public static int F() => 42; }", "namespace Game; " + MainOf("A.F()"))),
        ("an inner type wins over an outer and an imported one", () => Returns42(
            "namespace X; public class A { public static int F() => 1; }", "class A { public static int F() => 2; }",
            "namespace Game; class A { public static int F() => 42; }", "namespace Game; using X; " + MainOf("A.F()"))),
        ("full names", () => Returns42(Body, MainOf(
            "new Game.Physics.Body(1).Mass + Game.Physics.Body.Limit + F(new Game.Physics.Square())  + 1",
            "static int F(Game.Physics.IShape s) => s.Area();"))),
        ("names that start in an outer namespace", () => Returns42(Body, "namespace Game.Core; " + MainOf("Physics.Body.Double(21)"))),
        ("full names in every place for a type", () => Returns42(Body, """
            class Heavy(int mass) : Game.Physics.Body(mass) { }
            class Program
            {
                static T Same<T>(T x) where T : Game.Physics.IShape => x;
                static int Main()
                {
                    Game.Physics.Body? a = new Heavy(30);
                    Game.Physics.Body[] all = new Game.Physics.Body[] { new Heavy(1) };
                    var box = Game.Physics.Box<int>.Create(3);
                    (Game.Physics.Kind) -> int f = (Game.Physics.Kind k) => k switch { Game.Physics.Kind.Gas => 5, Game.Physics.Kind.Solid => 6 };
                    var s = new Game.Physics.Square();
                    s.Side = 1;
                    if (a is Game.Physics.Body b && a is Game.Physics.Body { Mass: 30 })
                    {
                        return b.Mass + all[0].Mass + box.Value + f(Game.Physics.Kind.Gas) + (int)Game.Physics.Kind.Gas + Same<Game.Physics.Square>(s).Area() + 1;
                    }
                    return 1;
                }
            }
            """)),
        ("type pattern with a full name", () => Returns42(Body, MainOf(
            "F(new Game.Physics.Square()) + F(new Other())",
            "static int F(Game.Physics.IShape s) { if (s is Game.Physics.Square) { return 40; } return 2; }", "class Other : Game.Physics.IShape { public int Area() => 0; } "))),
        ("enum patterns with an imported enum", () => Returns42(Body, "using Game.Physics; " + MainOf(
            "F(Kind.Gas)", "static int F(Kind k) => k switch { Kind.Gas => 42, Kind.Solid => 1 };"))),
        ("short name of a type", () => Returns42(Body, "using B = Game.Physics.Body; " + MainOf("new B(2).Mass + B.Limit"))),
        ("short name of a generic type", () => Returns42(Body, "using B = Game.Physics.Box; " + MainOf("B<int>.Create(40).Value + new B<int>(2).Value"))),
        ("short name of a namespace", () => Returns42(Body, "using P = Game.Physics; " + MainOf("P.Body.Limit + new P.Body(2).Mass"))),
        ("short name settles which type is meant", () => Returns42(
            "namespace X; public class A { public static int F() => 42; }", "namespace Y; public class A { }", "using X; using Y; using A = X.A; " + MainOf("A.F()"))),
        ("a variable hides a namespace", () => Returns42(
            "namespace Game; public class Body { }", "class A { public int Body = 42; } " + MainOf("F(new A())", "static int F(A Game) => Game.Body;"))),
        ("a type hides a namespace", () => Returns42(
            "namespace X.Game; public class Body { public static readonly int V = 1; }", "namespace X; class Holder { public int V = 42; }",
            "namespace X.Y; class Game { public static readonly Item Body = new Item(); } readonly class Item { public readonly int V = 42; }", "namespace X.Y; " + MainOf("Game.Body.V"))),
        ("'namespace' as an ordinary name", () => Returns42(MainOf("namespace(42)", "static int namespace(int x) => x;"))),
        ("types with the same name have separate code", () => Returns42(
            "namespace A_B; public class C { public static int F() => 1; }", "namespace A.B; public class C { public static int F() => 40; }",
            "class A_B_C { public static int F() => 1; }", MainOf("A.B.C.F() + A_B.C.F() + A_B_C.F()"))),

        // The library.
        ("library type by its full name", () => Returns42(MainOf("new Ava.Threading.AtomicInt(42).Load()"))),
        ("library namespace without need", () => Returns42("using Ava; " + MainOf("42"))),
        ("a program's own types win over the library's", () => Returns42(
            "interface IDisposable { int F(); } class Task { public static int G() => 40; } class A : IDisposable { public int F() => 2; }",
            MainOf("Task.G() + new A().F()"))),
        ("the library does not use a program's types", () => Returns42(
            "class Task { } class TaskGroup { } class Channel { } class AtomicInt { } class IError { }",
            "class Program { static async Ava.Task<int> Main() { await Ava.Task.Delay(1); return 42; } }")),
        ("an own type wins over an imported one of the library", () => Returns42(
            "using Ava.Memory; class Arena { public static int F() => 42; } " + MainOf("Arena.F()"))),
        ("library namespace not imported", () => Rejects("Unknown type 'Channel'. To use 'Ava.Threading.Channel', add 'using Ava.Threading;'.", 0, MainOf("new Channel<int>(1) is null"))),
        ("library type not imported before a dot", () => Rejects("add 'using Ava.Memory;'", 0, MainOf("Memory.Missing"))),
        ("namespace of the library", () => Rejects("The namespace 'Ava.Mine' belongs to the standard library", 0, "namespace Ava.Mine; " + MainOf("42"))),
        ("namespace that only starts like the library's", () => Returns42("namespace Avalanche; " + MainOf("42"))),

        ("file with only a comment", () => Returns42("// Nothing yet.", MainOf("42"), "")),

        // Errors.
        ("unknown type in a namespace", () => Rejects("'Game' is a namespace, and it has no type with this name", 1, Body, MainOf("Game.Missing.F()"))),
        ("type of another namespace", () => Rejects("Unknown type 'Body'. To use 'Game.Physics.Body', add 'using Game.Physics;'.", 1, Body, MainOf("new Body(1).Mass"))),
        ("using is only for its own file", () => Rejects("Unknown type 'Body'", 2, Body, "using Game.Physics; class A { Body? b; }", "class B { Body? b; } " + MainOf("42"))),
        ("a parent namespace imports nothing below it", () => Rejects("Unknown type 'Body'", 1, Body, "using Game; " + MainOf("new Body(1).Mass"))),
        ("ambiguous name", () => Rejects("'A' could be 'X.A' or 'Y.A'", 2, "namespace X; public class A { }", "namespace Y; public class A { }", "using X; using Y; " + MainOf("new A().X"))),
        ("unknown namespace", () => Rejects("There is no namespace 'Gmae'", 1, Body, "using Gmae; " + MainOf("42"))),
        ("short name for nothing", () => Rejects("There is no namespace or type 'Game.X'", 1, Body, "using X = Game.X; " + MainOf("42"))),
        ("using a type", () => Rejects("'Game.Physics.Body' is a type, not a namespace", 1, Body, "using Game.Physics.Body; " + MainOf("42"))),
        ("repeated short name", () => Rejects("The short name 'P' is already declared", 1, Body, "using P = Game; using P = Game.Physics; " + MainOf("42"))),
        ("reserved short name", () => Rejects("'Slice' is reserved", 1, Body, "using Slice = Game; " + MainOf("42"))),
        ("repeated type in two files", () => Rejects("Type 'Game.Physics.Body' is already declared", 1, Body, "namespace Game.Physics; class Body { } " + MainOf("42"))),
        ("type named like a namespace", () => Rejects("'Game' is also the name of a namespace", 1, Body, "class Game { } " + MainOf("42"))),
        ("two namespaces in a file", () => Rejects("only one namespace", 0, "namespace A; namespace B; " + MainOf("42"))),
        ("namespace with braces", () => Rejects("has no braces", 0, "namespace A { }")),
        ("namespace after a type", () => Rejects("'namespace' must come before", 0, MainOf("42") + " namespace A;")),
        ("using after a type", () => Rejects("'using' must come before", 0, MainOf("42") + " using A;")),
        ("two files with Main", () => Rejects("only one static Main", 1, MainOf("1"), "class Other { static int Main() => 2; }")),
        ("same names are shown in full", () => Rejects("'Y.A', found 'X.A'", 2, "namespace X; public class A { }", "namespace Y; public class A { }", MainOf("F(new X.A())", "static int F(Y.A a) => 1;"))),
        ("error of the lexer in the second file", () => Rejects("", 1, MainOf("42"), "class A { # }")),
        ("error at the end of the first file", () => Rejects("Expected '}'", 0, "class A {", MainOf("42"))),
        ("error at the start of the second file", () => Rejects("Expected 'class'", 1, MainOf("42"), "int")),
        ("command line with several files", CommandLine),
    ];

    private static string MainOf(string result, string members = "", string types = "") =>
        $"{types}class Program {{ {members} static int Main() {{ return {result}; }} }}";

    private static void Returns42(params string[] files)
    {
        var (exitCode, error) = Program.BuildAndRun(files);
        Assert.Equal(42, exitCode, $"Expected 42, got {exitCode}. {error}");
    }

    /// <param name="file">The index of the file that the error must be in.</param>
    private static void Rejects(string message, int file, params string[] files)
    {
        var sources = new SourceSet(files.Select((text, index) => new SourceText($"{index}.ava", text)).ToArray());
        var exception = Assert.Throws<CompilationException>(() => AvaCompiler.CompileToAssembly(sources));
        Assert.Contains(message, exception.Message);
        Assert.Equal(file, sources.Locate(exception.Offset).File, exception.Message);
    }

    /// <summary>Errors name the right file and line, and so does the debug information.</summary>
    private static void CommandLine()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"ava-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var first = Path.Combine(directory, "first.ava");
            var second = Path.Combine(directory, "second.ava");
            var program = Path.Combine(directory, "program");
            File.WriteAllText(first, MainOf("A.F(42)"));
            File.WriteAllText(second, "class A\n{\n    public static int F(int x)\n    {\n        if (x < 0) { return F(x + 1); } return x;\n    }\n}\n");
            Assert.Equal(0, CliProgram.Main(["build", first, second, first, "-o", program]).GetAwaiter().GetResult(), "Native build failed.");
            Assert.Equal(42, Program.Run(program).ExitCode);
            var lines = Execute("objdump", "-d", "-l", "--disassemble=Ava_A_F", program);
            Assert.Contains("./second.ava:5", lines);

            File.WriteAllText(second, "class A\n{\n    int x = y;\n    public static int F(int x) => x;\n}\n");
            var cli = Path.Combine(AppContext.BaseDirectory, "ava.dll");
            Assert.Contains($"{second}:3:13: error: Unknown variable 'y'.", Execute("dotnet", cli, "build", first, second, "-o", program));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string Execute(string fileName, params string[] arguments)
    {
        var startInfo = new ProcessStartInfo(fileName, arguments) { RedirectStandardOutput = true, RedirectStandardError = true };
        using var process = Process.Start(startInfo)!;
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return output + error.Result;
    }
}
