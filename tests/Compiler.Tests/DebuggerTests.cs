using Ava.Cli;
using CliProgram = Ava.Cli.Program;

namespace Ava.Compiler.Tests;

/// <summary>Stops programs that were built with --debug in GDB, and compares what it shows. Nothing runs if GDB is missing.</summary>
internal static class DebuggerTests
{
    private const string Values = """
        using Ava.Collections;

        interface IShape { int Area(); }

        enum Color { Red, Green = 5, Blue }

        union Shape { Empty, Circle(double radius), Box(int size, string name) }

        struct Point(int x, int y) : IShape
        {
            public int X = x;
            public int Y = y;
            public int Area() => X * Y;
        }

        class Node(string name, Node? next) : IShape
        {
            public string Name = name;
            public Node? Next = next;
            public Color Color = Color.Green;
            public int Area() => Name.Length;
        }

        class Program
        {
            static readonly int limit = 7;

            static int Main()
            {
                var small = (sbyte)-42;
                var big = 18446744073709551615UL;
                var ratio = 1.5;
                var letter = 'é';
                var yes = true;
                var text = "héllo \"you\"";
                var nothing = "";
                var noNumbers = new int[0];
                var noAges = new Dictionary<string, int>();
                var numbers = new int[] { 1, 2, 3 };
                var slice = numbers[1..3];
                var point = new Point(3, 4);
                var boxed = (IShape)point;
                var node = new Node("b", new Node("a", null));
                IShape shape = node;
                var color = Color.Blue;
                var circle = Shape.Circle(2.5);
                var box = Shape.Box(3, "x");
                Shape empty = Shape.Empty;
                var tuple = (1, "two");
                Option<int> some = Some(5);
                Option<string> none = None;
                var list = new List<string>();
                list.Add("one");
                list.Add("two");
                var ages = new Dictionary<string, int>();
                ages["ann"] = 30;
                ages["bob"] = 41;
                ages.Remove("ann");
                var set = new HashSet<int>();
                set.Add(9);
                var shared = 1;
                (int) -> int add = x => { shared += x; return shared; };
                shared += limit;
                return add(34); // stop
            }
        }
        """;

    private const string Scopes = """
        class Box<T>(T value)
        {
            T value = value;

            public T Swap(T other)
            {
                var old = value;
                value = other;
                return old; // swap
            }
        }

        class Program
        {
            static async Task<int> Slow(string label, int factor)
            {
                var before = label + "!";
                var total = 0;
                for (var i = 1; i < 3; i++)
                {
                    var part = i * factor;
                    await Task.Delay(1);
                    total += part; // slow
                }
                return total + before.Length;
            }

            static int Find(Option<string> value)
            {
                if (value is Some(var text))
                {
                    return text.Length; // found
                }
                return 0;
            }

            static int Grow(string start)
            {
                var words = new string[] { start + "a", start + "b" };
                for (var i = 0; i < 2; i++)
                {
                    var part = start + i;
                    words[0] = words[0] + part; // grow
                }
                for (var i = 5; i < 6; i++)
                {
                    words[1] = words[1] + i;
                }
                return words[0].Length; // grown
            }

            static async Task<int> Main()
            {
                var size = Grow("x");
                var first = new Box<string>("old").Swap("new");
                var number = new Box<int>(1).Swap(2);
                return size + first.Length + number + Find(Some("abc")) + await Slow("go", 10);
            }
        }
        """;

    public static (string Name, Action Body)[] All => IsInstalled()
        ?
        [
            ("debugger: values of all kinds", () => Check(Values, ["stop"], [],
                """
                stop
                add = lambda = {shared = 8}
                shared = 8
                set = {9}
                ages = {["bob"] = 41}
                list = {"one", "two"}
                none = None
                some = Some(5)
                tuple = (1, "two")
                empty = Empty
                box = Box(3, "x")
                circle = Circle(2.5)
                color = Blue
                shape = Node = {Name = "b", Next = Node {...}, Color = Green}
                node = Node = {Name = "b", Next = Node {...}, Color = Green}
                boxed = {X = 3, Y = 4}
                point = {X = 3, Y = 4}
                slice = {2, 3}
                numbers = {1, 2, 3}
                noAges = {}
                noNumbers = {}
                nothing = ""
                text = "héllo \"you\""
                yes = true
                letter = 'é'
                ratio = 1.5
                big = 18446744073709551615
                small = -42
                """)),
            ("debugger: expressions", () => Check(Values, ["stop"], [],
                """
                stop
                $1 = 7
                $2 = Node = {Name = "a", Next = null, Color = Green}
                $3 = 5
                $4 = 3
                """, "print 'Program.limit'", "print node->Next", "print point.Y + 1", "print numbers->length")),
            .. new[] { false, true }.Select(moves => ($"debugger: scopes, type parameters, and 'await'{(moves ? ", moving objects" : "")}", (Action)(() => Check(
                Scopes, ["swap", "slow", "found", "grow", "grown"], moves ? [("AVA_GC_STRESS", "1"), ("AVA_GC_NURSERY", "1")] : [],
                """
                grow
                start = "x"
                part = "x0"
                i = 0
                words = {"xa", "xb"}
                grow
                start = "x"
                part = "x1"
                i = 1
                words = {"xax0", "xb"}
                grown
                start = "x"
                words = {"xax0x1", "xb5"}
                swap
                this = Box<string> = {value = "new"}
                other = "new"
                old = "old"
                swap
                this = Box<int> = {value = 2}
                other = 2
                old = 1
                found
                value = Some("abc")
                text = "abc"
                slow
                part = 10
                i = 1
                total = 0
                before = "go!"
                factor = 10
                label = "go"
                slow
                part = 20
                i = 2
                total = 10
                before = "go!"
                factor = 10
                label = "go"
                """)))),
            ("debugger: a function starts after its arguments are in their places, and calls lead back to Main", () => WithProgram(Scopes, isDebug: true, (folder, program) =>
                Assert.Equal(
                    """
                    start = "x"
                    #0  Program.Grow (start="x") at ./main.ava:39
                    #1  Program.Main.async () at ./main.ava:54
                    """,
                    string.Join('\n', RunGdb(program, [], ["break Program.Grow", "run", "info args", "backtrace 2"]).Skip(1).Take(3)
                        .Select(line => System.Text.RegularExpressions.Regex.Replace(line, "0x[0-9a-f]+ in ", "")))))),
            ("debugger: optimized programs still have functions and lines", () => WithProgram(Scopes, isDebug: false, (folder, program) =>
                Assert.Contains("Program.Grow () at ./main.ava:", string.Join('\n', RunGdb(program, [], ["break Program.Grow", "run", "backtrace 1"]))))),
        ]
        : [("debugger: skipped, because GDB is not installed", () => { })];

    private static bool IsInstalled()
    {
        try
        {
            return Toolchain.Capture("gdb", ["--version"]).GetAwaiter().GetResult().ExitCode == 0;
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or CommandException)
        {
            return false;
        }
    }

    /// <summary>
    /// Stops wherever a line ends with a comment that is one of the given places. The text has the place for each stop, then
    /// the variables, or what the commands show instead.
    /// </summary>
    private static void Check(string source, string[] places, (string Name, string Value)[] environment, string expected, params string[] commands) =>
        WithProgram(source, isDebug: true, (folder, program) =>
        {
            var lines = source.Split('\n');
            var script = new List<string>();
            foreach (var place in places)
                script.Add($"break main.ava:{Array.FindIndex(lines, line => line.TrimEnd().EndsWith($"// {place}", StringComparison.Ordinal)) + 1}");
            script.Add("run");
            var stops = expected.Split('\n').Count(line => places.Contains(line));
            for (var stop = 0; stop < stops; stop++)
                script.AddRange([.. commands.Length == 0 ? ["info args", "info locals"] : commands, "continue"]);

            // GDB shows the line of each stop after its number.
            var output = RunGdb(program, environment, script)
                .Where(line => line is not ("No arguments." or "No locals."))
                .Select(line => char.IsAsciiDigit(line[0]) && line.Contains("// ", StringComparison.Ordinal) ? line[(line.IndexOf("// ", StringComparison.Ordinal) + 3)..] : line)
                .ToArray();
            Assert.Equal(expected.ReplaceLineEndings("\n"), string.Join('\n', output));
        });

    /// <summary>The lines that GDB writes, without those about breakpoints, threads, and the end of the program.</summary>
    private static string[] RunGdb(string program, (string Name, string Value)[] environment, IReadOnlyList<string> commands)
    {
        var script = Path.Combine(Path.GetDirectoryName(CliProgram.RuntimePath)!, "ava_gdb.py");
        string[] all = ["set pagination off", "set width 0", "set debuginfod enabled off", "set print thread-events off", "set print inferior-events off", .. commands];
        var (_, output, error) = Toolchain.Capture("env",
        [
            "LC_ALL=C.UTF-8", .. environment.Select(item => $"{item.Name}={item.Value}"), "gdb", "-nx", "-batch", "-x", script, "-d", Path.GetDirectoryName(program)!,
            .. all.SelectMany(command => new[] { "-ex", command }), program,
        ]).GetAwaiter().GetResult();

        // It cannot always turn off that programs start at random addresses, for example in a container.
        var problems = error.Split('\n').Where(line => line.Length != 0 && !line.Contains("address space randomization", StringComparison.Ordinal));
        Assert.Equal("", string.Join('\n', problems));
        return [.. output.Split('\n').Where(line => line.Length != 0 && line[0] != '[' &&
            !line.StartsWith("Breakpoint ", StringComparison.Ordinal) && !line.StartsWith("Thread ", StringComparison.Ordinal) &&
            !line.StartsWith("Using host", StringComparison.Ordinal))];
    }

    private static void WithProgram(string source, bool isDebug, Action<string, string> check) => ProjectTests.InFolder(folder =>
    {
        var path = Path.Combine(folder, "main.ava");
        var program = Path.Combine(folder, "main");
        File.WriteAllText(path, source);
        Assert.Equal(0, CliProgram.Main(["build", path, "-o", program, .. isDebug ? ["--debug"] : Array.Empty<string>()]).GetAwaiter().GetResult());
        check(folder, program);
    });
}
