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
    ];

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
