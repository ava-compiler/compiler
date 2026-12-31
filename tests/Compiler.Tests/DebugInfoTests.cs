using Ava.Cli;

namespace Ava.Compiler.Tests;

/// <summary>What addr2line says about code that is in place of calls. The code is written by hand, so that it does not depend on what is inlined.</summary>
internal static class DebugInfoTests
{
    /// <summary>The code of <see cref="WithProgram"/> comes from this. Get stands for a function of the library.</summary>
    private const string Source = """
        class Program
        {
            static int Main()
            {
                return Outer(1);
            }
            static int Outer(int index)
            {
                return Inner(index) + 1;
            }
            static int Inner(int index)
            {
                Get(index);
                return Touch();
            }
            static int Touch()
            {
                return panic();
            }
            static void Get(int index) { }
        }
        """;

    public static (string Name, Action Body)[] All =>
    [
        ("inlined calls: addr2line shows the whole chain", () => WithProgram(1, (_, program) =>
        {
            // All but the first are out of line, where the entries of a call and of the one around it cover the same code.
            const string Outer = "Ava_Program_Outer main.ava:9, Ava_Program_Main main.ava:5";
            const string Inner = $"Ava_Program_Inner main.ava:14, {Outer}";
            Assert.Equal(
                $"""
                Ava_Program_Touch: {Inner}
                ava_safepoint: {Inner}
                ava_safepoint: Ava_Program_Main main.ava:5
                ava_panic_overflow: {Outer}
                ava_panic_index_out_of_range: Get {Library}:1, Ava_Program_Inner main.ava:13, {Outer}
                """,
                DescribeCalls(program, "Ava_Program_Main"));
        })),
        ("inlined calls: the function itself is there too", () => WithProgram(1, (_, program) =>
            Assert.Equal("Ava_Program_Touch: Ava_Program_Inner main.ava:14", DescribeCalls(program, "Ava_Program_Inner")))),
        ("inlined calls: the trace of a panic in a called function", () => CheckTrace(1, "Ava panic", 18, 14, 9, 5)),
        ("inlined calls: the trace of a panic in inlined library code", () => CheckTrace(3, "Ava panic: index out of range", 13, 9, 5)),
        ("inlined calls: names tell instances with the same positions apart", () =>
        {
            var locations = new InlinedLocations();
            Assert.Equal(("B", "A", "B"), (FunctionOf(locations.Add(7, 3, "B")), FunctionOf(locations.Add(7, 3, "A")), FunctionOf(locations.Add(7, 3, "B"))));

            string FunctionOf(int location) => locations.CallOf(location)!.Value.Function;
        }),
        ("inlined calls: readelf has no warnings", () => WithProgram(1, (folder, _) =>
        {
            // The program itself also has debug information of the C library.
            var (exitCode, output, error) = RunTool("readelf", "--debug-dump=info,abbrev,decodedline", Path.Combine(folder, "program.o"));
            Assert.Equal((0, ""), (exitCode, error));
            Assert.Contains("DW_TAG_inlined_subroutine", output);
            Assert.Contains("Warning", output, negate: true);
        })),
        ("names: as in the source", () => WithBuilt(StackSource, RegisterAllocator.AllRegisters, program =>
        {
            var output = RunTool("readelf", "--debug-dump=info", program).Output;
            foreach (var name in new[] { "Shapes.Program.Main", "Shapes.Square.Area.get", "Shapes.Square.new", "Shapes.Pair<int>.Swap", "Shapes.Pair<T>.Swap", "Shapes.Program.Count<int>", "Shapes.Program.Sum.lambda", "Ava_1_Shapes_Program_Main" })
                Assert.Contains($": {name}\n", output);
        })),
        .. new[] { RegisterAllocator.AllRegisters, [PhysicalRegister.Rsi, PhysicalRegister.Rbx], [] }.SelectMany(registers => new[] { false, true }.Select(moves => (
            $"stack: every instruction leads to its caller, {registers.Count} registers{(moves ? ", moving objects" : "")}", (Action)(() => CheckStack(registers, moves))))),
    ];

    /// <summary>Has every kind of function and call, and ends with an overflow.</summary>
    private const string StackSource = """
        namespace Shapes;

        interface IShape { int Area { get; } }

        interface ISwap { int Swap(int times); }

        class Square(int side) : IShape
        {
            int side = side;
            public int Area => side * side;
        }

        struct Small(int size) : IShape
        {
            int size = size;
            public int Area => size;
        }

        class Pair<T>(T first, T second) : ISwap
        {
            T first = first;
            T second = second;

            public int Swap(int times)
            {
                for (var i = 0; i < times; i++)
                {
                    var old = first;
                    first = second;
                    second = old;
                }
                return times;
            }
        }

        struct Large(long a, long b, double c, long d)
        {
            public long A = a;
            public long B = b;
            public double C = c;
            public long D = d;
        }

        class Program
        {
            [Import("start_checks")]
            static extern void StartChecks();

            [Import("abs")]
            static extern int Abs(int value);

            static Large Make(long a, long b, long c, long d, long e, long f, long g, double h) =>
                new Large(a + g, b * c, h * 2.0, d + e + f);

            static int Depth(int n) => n switch { 0 => 0, _ => Depth(n - 1) + Depth(n / 3) + 1 };

            static int Count<T>(Slice<T> values) => values.Length switch { 0 => 0, _ => Count(values[1..values.Length]) + 1 };

            static int Sum(int[] values, int factor)
            {
                (int) -> int add = x => x * factor + values.Length;
                var sum = 0;
                foreach (var value in values)
                {
                    sum += add(value);
                }
                return sum;
            }

            static int Total(IShape[] shapes)
            {
                var total = 0;
                foreach (var shape in shapes)
                {
                    total += shape.Area;
                }
                return total;
            }

            static int SwapAll(ISwap[] pairs)
            {
                var total = 0;
                foreach (var pair in pairs)
                {
                    total += pair.Swap(3);
                }
                return total;
            }

            static unsafe int Main()
            {
                StartChecks();
                return Run(0) + Run(2147483647);
            }

            static unsafe int Run(int last)
            {
                var text = "";
                var total = 0;
                for (var i = 1; i < 4; i++)
                {
                    var large = Make(i, 2, 3, 4, 5, 6, 7, 1.5);
                    text = text + large.A.ToString() + " ";
                    total += Total(new IShape[] { new Square(i), (IShape)new Small(i) }) + Depth(5) + Sum(new int[] { 1, 2, i }, i) + Abs(-i);
                    total += SwapAll(new ISwap[] { new Pair<int>(1, 2), new Pair<string>("a", text) }) + Count<int>((new int[2])[0..2]);
                }
                return last - text.Length + total;
            }
        }
        """;

    private static void CheckStack(IReadOnlyList<PhysicalRegister> registers, bool moves) => WithBuilt(StackSource, registers, program =>
    {
        (string, string)[] environment = moves ? [("AVA_GC_STRESS", "1"), ("AVA_GC_NURSERY", "1"), ("AVA_UNWIND_MOVES", "1")] : [];
        var (exitCode, output, error) = RunTool("env", [.. environment.Select(item => $"{item.Item1}={item.Item2}"), program]);
        Assert.Equal((0, ""), (exitCode, error));
        var counts = output.Split(' ').Select(int.Parse).ToArray();
        Assert.True(counts[0] > 1000 && counts[1] > 20 && counts[2] > 5, $"Only checked {output}");
    });

    /// <summary>Builds a program that calls start_checks of unwind.c. The unwinder of the C library only knows .eh_frame.</summary>
    private static void WithBuilt(string source, IReadOnlyList<PhysicalRegister> registers, Action<string> check) => ProjectTests.InFolder(folder =>
    {
        var assembly = AvaCompiler.CompileToAssembly(source, "main.ava", registers);
        Assert.Contains(".cfi_sections .debug_frame\n", assembly);
        var path = Path.Combine(folder, "program.s");
        File.WriteAllText(path, assembly.Replace(".cfi_sections .debug_frame", ".cfi_sections .eh_frame", StringComparison.Ordinal));
        var program = Path.Combine(folder, "program");
        Assert.Equal(0, Program.BuildNative(program, path, Path.Combine(AppContext.BaseDirectory, "unwind.c")));
        check(program);
    });

    private static string Library => Path.GetFileName(Compiler.Library.Installed.Files[0].Name);

    private static void CheckTrace(int index, string message, params int[] lines) => WithProgram(index, (folder, program) =>
    {
        var (problem, _) = TestRunner.RunOne(program, 0, TimeSpan.FromSeconds(60), []).GetAwaiter().GetResult();
        Assert.Equal($"{message}\n{string.Concat(lines.Select(line => $"  at {folder}/main.ava:{line}\n"))}", problem ?? "");
    });

    /// <summary>Builds a program as if the calls of Outer, Inner, and Get were inlined in Main, and that of Get also in Inner.</summary>
    /// <param name="index">Up to 2, or the check in Get panics.</param>
    private static void WithProgram(int index, Action<string, string> check) => ProjectTests.InFolder(folder =>
    {
        var sources = new SourceSet([new SourceText(Path.Combine(folder, "main.ava"), Source)]);
        var compiled = Instantiator.Instantiate(Binder.Bind(
            [AvaCompiler.Parse(sources.Files[0], 0), .. sources.Library.Parsed], new HashSet<Package>(), CompilationMode.Program));

        var locations = new InlinedLocations();
        var main = Position("return Outer");
        var outer = locations.Add(Position("return Inner"), main, "Ava_Program_Outer");
        var inner = locations.Add(Position("return Touch"), outer, "Ava_Program_Inner");
        var get = locations.Add(sources.StartOf(1), locations.Add(Position("Get(index);"), outer, "Ava_Program_Inner"), "Get");
        var touch = new MirCall([3], "Ava_Program_Touch", [], AvaType.Int);
        MirFunction[] functions =
        [
            Function("Ava_Program_Main", Position("static int Main"), new MirReturn([2]), main,
                (new MirConstant(0, (ulong)index, ScalarType.Int), main),
                (new MirConstant(1, 3, ScalarType.Int), main),
                (new MirSafepoint(), inner),
                (new MirBinary(2, MirBinaryOperator.Add, 0, 1, ScalarType.Int), outer),
                (new MirBoundsCheck(0, 1, ScalarType.Int, IsInclusive: false), get),
                (touch, inner),
                (new MirSafepoint(), main)),
            Function("Ava_Program_Inner", Position("static int Inner"), new MirReturn([3]), Position("return Touch"), (touch, Position("return Touch"))),
            Function("Ava_Program_Touch", Position("static int Touch"), new MirUnreachable(), Position("return panic"), (new MirPanic(), Position("return panic"))),
        ];
        var program = compiled with
        {
            Functions = [.. compiled.Functions.Where(function => !function.Symbol.StartsWith("Ava_Program_", StringComparison.Ordinal)), .. functions],
            Locations = locations,
            EntryPointSymbol = "Ava_Program_Main",
        };

        var assembly = Path.Combine(folder, "program.s");
        var executable = Path.Combine(folder, "program");
        File.WriteAllText(assembly, X86AssemblyEmitter.Emit(program, sources, RegisterAllocator.AllRegisters));
        Assert.Equal((0, "", ""), RunTool("as", "-o", $"{executable}.o", assembly));
        Assert.Equal(0, Program.BuildNative(executable, $"{executable}.o"));
        check(folder, executable);
    });

    private static int Position(string text) => Source.IndexOf(text, StringComparison.Ordinal);

    private static MirFunction Function(
        string symbol, int position, MirTerminator terminator, int terminatorLocation, params (MirInstruction Instruction, int Location)[] instructions) =>
        new(symbol, [], null, AvaType.Int,
            [new MirBasicBlock(0, [], [.. instructions.Select(item => new LocatedMirInstruction(item.Instruction, item.Location))], [], terminator, terminatorLocation)],
            position);

    /// <summary>One line for each call instruction of a function: what it calls, and where it is, the innermost place first.</summary>
    private static string DescribeCalls(string program, string function)
    {
        var listing = RunTool("objdump", "-d", "--no-show-raw-insn", $"--disassemble={function}", program).Output;
        return string.Join('\n', listing.Split('\n').Where(line => line.Contains("call ", StringComparison.Ordinal)).Select(line =>
        {
            var places = RunTool("addr2line", "-i", "-f", "-s", "-e", program, $"0x{line[..line.IndexOf(':')].Trim()}").Output;
            var chain = places.TrimEnd().Split('\n').Chunk(2).Select(place => string.Join(' ', place));
            return $"{line[(line.IndexOf('<') + 1)..line.IndexOf('>')]}: {string.Join(", ", chain)}";
        }));
    }

    private static (int ExitCode, string Output, string Error) RunTool(string name, params string[] arguments)
    {
        var (exitCode, output, error) = Toolchain.Capture(name, arguments).GetAwaiter().GetResult();
        return (exitCode ?? -1, output, error);
    }
}
