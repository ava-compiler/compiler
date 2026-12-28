using System.Text.RegularExpressions;
using static Ava.Compiler.Tests.OptimizerTests;

namespace Ava.Compiler.Tests;

internal static class DeadCodeTests
{
    private static readonly MirAddress Address = new(0, null, 1, 8);

    // In these, value 0 is a parameter.
    public static readonly (string Name, Action Body)[] All =
    [
        Removes("a chain", "",
            new MirConstant(1, 1, ScalarType.Int),
            Binary(2, MirBinaryOperator.Less, 0, 1),
            new MirUnary(3, MirUnaryOperator.Not, 2, ScalarType.Bool)),
        Removes("a chain, but not what a call uses", "1 2",
            new MirConstant(1, 1, ScalarType.Int),
            Binary(2, MirBinaryOperator.Xor, 0, 1),
            Binary(3, MirBinaryOperator.And, 2, 1),
            new MirCall([4], "F", [new MirArgument(AvaType.Int, [2])], AvaType.Int)),
        Removes("loads, addresses, and overlays", "",
            new MirSymbolAddress(1, "S", ScalarType.Long),
            new MirScale(2, 0, 12),
            new MirLoad(3, new MirAddress(1, 2, 1, 0), ScalarType.Int),
            new MirLoad(4, Address, ScalarType.Int),
            new MirOverlay([(new Leaf(ScalarType.Int, 0), 4)], [(new Leaf(ScalarType.UInt, 0), 5)], 4)),
        Removes("arithmetic that cannot panic", "",
            Binary(1, MirBinaryOperator.Add, 0, 0, isUnchecked: true),
            Binary(2, MirBinaryOperator.ShiftLeft, 0, 0),
            Binary(3, MirBinaryOperator.Add, 0, 0, ScalarType.Double),
            Binary(4, MirBinaryOperator.Divide, 0, 0, ScalarType.Double),
            new MirUnary(5, MirUnaryOperator.Negate, 0, ScalarType.Double),
            new MirUnary(6, MirUnaryOperator.Negate, 0, ScalarType.Int, IsUnchecked: true)),
        Removes("division that cannot panic", "",
            new MirConstant(1, 0, ScalarType.Int),
            new MirConstant(2, 7, ScalarType.Int),
            Binary(3, MirBinaryOperator.Divide, 0, 0, ScalarType.UInt),
            Binary(4, MirBinaryOperator.Divide, 0, 1),
            Binary(5, MirBinaryOperator.Divide, 0, 2),
            Binary(6, MirBinaryOperator.Remainder, 0, 2),
            Binary(7, MirBinaryOperator.Remainder, 0, 2, ScalarType.ULong)),
        Removes("conversions that cannot panic", "",
            new MirConversion(1, 0, ScalarType.Int, ScalarType.Long),
            new MirConversion(2, 0, ScalarType.Byte, ScalarType.Int),
            new MirConversion(3, 0, ScalarType.Int, ScalarType.Byte, IsUnchecked: true),
            new MirConversion(4, 0, ScalarType.Double, ScalarType.Long)),

        Keeps("checked arithmetic",
            Binary(1, MirBinaryOperator.Add, 0, 0),
            Binary(2, MirBinaryOperator.Subtract, 0, 0, ScalarType.ULong),
            Binary(3, MirBinaryOperator.Multiply, 0, 0),
            new MirUnary(4, MirUnaryOperator.Negate, 0, ScalarType.Int)),
        Keeps("division that can panic",
            new MirConstant(1, 0, ScalarType.Int),
            new MirConstant(2, ulong.MaxValue, ScalarType.Int),
            new MirConstant(3, uint.MaxValue, ScalarType.Int),
            Binary(4, MirBinaryOperator.Divide, 0, 0),
            Binary(5, MirBinaryOperator.Divide, 0, 2),
            Binary(6, MirBinaryOperator.Divide, 0, 3),
            Binary(7, MirBinaryOperator.Remainder, 0, 0, ScalarType.UInt),
            Binary(8, MirBinaryOperator.Remainder, 0, 1),
            Binary(9, MirBinaryOperator.Remainder, 0, 2)),
        Keeps("conversions that can panic",
            new MirConversion(1, 0, ScalarType.Long, ScalarType.Int),
            new MirConversion(2, 0, ScalarType.Int, ScalarType.UInt),
            new MirConversion(3, 0, ScalarType.UInt, ScalarType.Int)),
        Keeps("effects",
            new MirSafepoint(),
            new MirBoundsCheck(0, 0, ScalarType.Int, IsInclusive: false),
            new MirStore(Address, 0, ScalarType.Int),
            new MirCall([1], "F", [], AvaType.Int),
            new MirAllocateObject(2, new BoxType(AvaType.Int), 0),
            new MirAllocateArray(3, 0, 0)),
        ("dead code: panic stays", () => AssertUnchanged([Block(0, [], new MirUnreachable(), new MirPanic())])),

        ("dead code: phis in a loop that only need each other", () => AssertResult(
            "0: goto 1 | 1 [0 1]: MirSafepoint; branch 0 1 2 | 2 [1]: return",
            Block(0, [], new MirGoto(1), new MirConstant(1, 1, ScalarType.Int)),
            Block(1, [0, 1], new MirBranch(0, 1, 2), new MirSafepoint(), Binary(4, MirBinaryOperator.Xor, 2, 1), Binary(5, MirBinaryOperator.And, 3, 2))
                with { Phis = [Phi(2, (0, 1), (1, 5)), Phi(3, (0, 1), (1, 4))] },
            Block(2, [1], new MirReturn([])))),
        ("dead code: phis in a loop that the result needs", () => AssertUnchanged([
            Block(0, [], new MirGoto(1), new MirConstant(1, 1, ScalarType.Int)),
            Block(1, [0, 1], new MirBranch(0, 1, 2), new MirSafepoint(), Binary(4, MirBinaryOperator.Xor, 2, 1)) with { Phis = [Phi(2, (0, 1), (1, 4))] },
            Block(2, [1], new MirReturn([2]))])),
        ("dead code: endless loop stays", () => AssertResult(
            "0: branch 0 2 3 | 2 [0 2]: goto 2 | 3 [0]: return",
            Block(0, [], new MirBranch(0, 1, 3)), Block(1, [0, 2], new MirGoto(2)), Block(2, [1], new MirGoto(1)), Block(3, [0], new MirReturn([])))),

        ("dead code: join a chain", () => AssertResult(
            "0: MirSafepoint MirSafepoint; return 0",
            Block(0, [], new MirGoto(2), new MirSafepoint()),
            Block(1, [2], new MirReturn([2])) with { Phis = [Phi(2, (2, 1))] },
            Block(2, [0], new MirGoto(1), new MirSafepoint()) with { Phis = [Phi(1, (0, 0))] })),
        ("dead code: join renames the predecessor", () => AssertResult(
            "0: MirSafepoint MirSafepoint; branch 0 2 3 | 2 [0]: MirSafepoint; goto 3 | 3 [0 2] 2=(0:0 2:1): return 2",
            Block(0, [], new MirGoto(1), new MirConstant(1, 1, ScalarType.Int), new MirSafepoint()),
            Block(1, [0], new MirBranch(0, 2, 3), new MirSafepoint()),
            Block(2, [1], new MirGoto(3), new MirSafepoint()),
            Block(3, [1, 2], new MirReturn([2])) with { Phis = [Phi(2, (1, 0), (2, 1))] })),
        ("dead code: join a loop into one block", () => AssertResult(
            "0: goto 1 | 1 [0 1] 1=(0:0 1:2): MirSafepoint MirBinary MirSafepoint; branch 0 1 3 | 3 [1]: return 2",
            Block(0, [], new MirGoto(1)),
            Block(1, [0, 2], new MirGoto(2), new MirSafepoint(), Binary(2, MirBinaryOperator.Xor, 1, 0)) with { Phis = [Phi(1, (0, 0), (2, 2))] },
            Block(2, [1], new MirBranch(0, 1, 3), new MirSafepoint()),
            Block(3, [2], new MirReturn([2])))),
        ("dead code: join keeps source offsets", JoinKeepsOffsets),

        ("dead code: skip an empty block with several predecessors", () => AssertResult(
            "0: branch 0 1 2 | 1 [0]: MirSafepoint; goto 4 | 2 [0]: branch 0 4 5 | 4 [1 2 5]: return | 5 [2]: MirSafepoint; goto 4",
            Block(0, [], new MirBranch(0, 1, 2)),
            Block(1, [0], new MirGoto(3), new MirSafepoint()),
            Block(2, [0], new MirBranch(0, 3, 5)),
            Block(3, [1, 2], new MirGoto(4)),
            Block(4, [3, 5], new MirReturn([])),
            Block(5, [2], new MirGoto(4), new MirSafepoint()))),
        ("dead code: skip an empty block before a phi", () => AssertResult(
            "0: branch 0 1 3 | 1 [0]: MirSafepoint; goto 3 | 3 [0 1] 2=(0:0 1:1): return 2", PhiAfter(new MirSafepoint()))),
        ("dead code: only one of two empty blocks can be skipped", () => AssertResult(
            "0: branch 0 3 2 | 2 [0]: goto 3 | 3 [0 2] 2=(0:1 2:0): return 2", PhiAfter())),
        ("dead code: a branch between empty blocks goes with its condition", () => AssertResult(
            "0: return 0",
            Block(0, [], new MirBranch(1, 1, 2), Binary(1, MirBinaryOperator.Less, 0, 0)),
            Block(1, [0], new MirGoto(3)),
            Block(2, [0], new MirGoto(3)),
            Block(3, [1, 2], new MirReturn([2])) with { Phis = [Phi(2, (1, 0), (2, 0))] })),
        ("dead code: phis would need moves for each predecessor", () => AssertUnchanged([
            Block(0, [], new MirBranch(0, 1, 2)),
            Block(1, [0], new MirGoto(3), new MirSafepoint()),
            Block(2, [0], new MirBranch(0, 3, 4), new MirSafepoint()),
            Block(3, [1, 2], new MirGoto(5)),
            Block(4, [2], new MirGoto(5), new MirSafepoint(), new MirConstant(1, 1, ScalarType.Int)),
            Block(5, [3, 4], new MirReturn([2])) with { Phis = [Phi(2, (3, 0), (4, 1))] }])),
        ("dead code: pauses stay", () => AssertUnchanged([
            Block(0, [], new MirBranch(0, 1, 2)),
            Block(1, [0], new MirGoto(2)),
            Block(2, [0, 1], new MirGoto(3)),
            Block(3, [2, 3], new MirGoto(3), new MirSafepoint())], pause: 1)),
        ("dead code: the block after a pause stays even without other predecessors", () => AssertUnchanged([
            Block(0, [], new MirBranch(0, 1, 2)), Block(1, [0], new MirGoto(3)), Block(2, [0], new MirReturn([])), Block(3, [1], new MirReturn([]))], pause: 1)),
        ("dead code: the block before a pause can be joined", () => AssertResult(
            "0: MirSafepoint; branch 0 2 3 | 2 [0]: goto 3 | 3 [0 2]: return", pause: 2,
            Block(0, [], new MirGoto(1), new MirSafepoint()), Block(1, [0], new MirBranch(0, 2, 3)), Block(2, [1], new MirGoto(3)), Block(3, [1, 2], new MirReturn([])))),

        Panics("addition", "var max = 2147483647; var unused = max + F(1);", "integer overflow"),
        Panics("negation", "var unused = -F(-2147483647 - 1);", "integer overflow"),
        Panics("conversion", "var unused = (byte)F(256);", "integer overflow"),
        Panics("division", "var unused = F(-2147483647 - 1) / F(-1);", "integer overflow"),
        Panics("remainder", "var unused = 1 % F(0);", "remainder by zero"),
        Panics("element", "var a = new int[3]; var unused = a[F(3)];", "index out of range"),
        Panics("array length", "var unused = new int[F(-1)];", "array"),
        Panics("in a loop", "for (var i = 2147483000; i > 0; i = i + F(1)) { }", "integer overflow"),
        ("dead code: unused division by zero does not panic", () => Program.AssertProgram(
            "", "static int F(int x) => x; static int Main() { var unused = F(1) / F(0); return 42; }", 42)),
        ("dead code: unused values, loads, and branches", () => Program.AssertProgram(
            "struct P { public int X; public long Y; } class C { public P Value = new P(); public int[] Items = new int[4](7); }",
            "static int F(C c, bool b) { var p = c.Value; var n = c.Items[2]; var m = 0L; if (b) { if (n == 7) { m = 1L; } else { } } while (n > 0) { n--; if (b) { continue; } } return 42; } static int Main() => F(new C(), true) + F(new C(), false) - 42;", 42)),
        ("dead code: async function", () => Program.AssertProgram(
            "", "static async Task<int> F(int x) { var unused = x & 3; for (var i = 0; i < 3; i++) { if (x == 100) { } else { await Task.Delay(0); } x = x + 1; } await Task.Delay(0); return x; } static async Task<int> Main() { var a = F(39); await F(1); return await a; }", 42)),
        ("dead code: lines", Lines),
    ];

    private static (string, Action) Removes(string name, string left, params MirInstruction[] instructions) => ($"dead code: remove {name}", () =>
    {
        var result = Run([Block(0, [], new MirReturn([]), instructions)]);
        var constantsAndResults = result[0].Instructions.Where(located => located.Instruction is not MirCall)
            .SelectMany(located => MirValues.Definitions(located.Instruction)).Select(definition => definition.Value);
        Assert.Equal(left, string.Join(' ', constantsAndResults));
    });

    private static (string, Action) Keeps(string name, params MirInstruction[] instructions) =>
        ($"dead code: keep {name}", () => AssertUnchanged([Block(0, [], new MirReturn([]), instructions)]));

    private static (string, Action) Panics(string name, string body, string message) => ($"dead code: unused {name} panics", () =>
        Program.AssertProgramPanic("", $"static int F(int x) => x; static int Main() {{ {body} return 42; }}", message));

    private static MirBinary Binary(
        int destination, MirBinaryOperator operation, int left, int right, ScalarType type = ScalarType.Int, bool isUnchecked = false) =>
        new(destination, operation, left, right, type, isUnchecked);

    private static MirPhi Phi(int destination, params (int Block, int Value)[] sources) =>
        new(destination, ScalarType.Int, sources.ToDictionary(source => source.Block, source => source.Value));

    /// <summary>Two ways to a phi, of which the first one does something and the second one does not.</summary>
    private static MirBasicBlock[] PhiAfter(params MirInstruction[] first) =>
    [
        Block(0, [], new MirBranch(0, 1, 2), new MirConstant(1, 1, ScalarType.Int)),
        Block(1, [0], new MirGoto(3), first),
        Block(2, [0], new MirGoto(3)),
        Block(3, [1, 2], new MirReturn([2])) with { Phis = [Phi(2, (1, 1), (2, 0))] },
    ];

    private static void JoinKeepsOffsets()
    {
        MirBasicBlock[] blocks =
        [
            Block(0, [], new MirGoto(1)) with { Instructions = [new(new MirSafepoint(), 10)], TerminatorOffset = 11 },
            Block(1, [0], new MirReturn([])) with { Instructions = [new(new MirSafepoint(), 20)], TerminatorOffset = 21 },
        ];
        var joined = Run(blocks).Single();
        Assert.Equal("10 20 21", $"{string.Join(' ', joined.Instructions.Select(located => located.SourceOffset))} {joined.TerminatorOffset}");
    }

    /// <summary>What is left of joined and skipped blocks belongs to the lines it was written on.</summary>
    private static void Lines()
    {
        var assembly = AvaCompiler.CompileToAssembly("""
            class Program {
                static int F(int x) {
                    var unused = x & 1;
                    if (x == 1) {
                    }
                    while (true) {
                        x = x + 2;
                        if (x > 9) {
                            break;
                        }
                    }
                    return x;
                }
                static int Main() => F(1);
            }
            """);
        var function = assembly[assembly.IndexOf("\nAva_Program_F:", StringComparison.Ordinal)..];
        function = function[..function.IndexOf(".size", StringComparison.Ordinal)];
        var lines = Regex.Matches(function, @"\.loc \d+ (\d+)").Select(match => match.Groups[1].Value);
        // The jump of the 'break' has no code. All that is left of the empty 'if' is the move of 'x' into the loop. The end is the panic and the safepoint call, which are out of line.
        Assert.Equal("2 4 6 7 8 12 8 6 7", string.Join(' ', lines));
    }

    private static IReadOnlyList<MirBasicBlock> Run(IReadOnlyList<MirBasicBlock> blocks, int? pause = null)
    {
        var context = new Optimizer.Context(pause is int id ? new HashSet<int> { id } : [], 1);
        Assert.Equal("", MirVerifier.FindProblem(blocks, context) ?? "");
        var before = Describe(blocks);
        var result = DeadCode.Run(blocks, context);
        Assert.Equal("", MirVerifier.FindProblem(result, context) ?? "");
        Assert.Equal(before, Describe(blocks));
        return result;
    }

    private static void AssertUnchanged(MirBasicBlock[] blocks, int? pause = null) =>
        Assert.True(ReferenceEquals(blocks, Run(blocks, pause)), "The blocks changed.");

    private static void AssertResult(string expected, params MirBasicBlock[] blocks) => Assert.Equal(expected, Describe(Run(blocks)));

    private static void AssertResult(string expected, int pause, params MirBasicBlock[] blocks) => Assert.Equal(expected, Describe(Run(blocks, pause)));

    /// <summary>Constants are left out, because they generate no code of their own.</summary>
    private static string Describe(IReadOnlyList<MirBasicBlock> blocks) => string.Join(" | ", blocks.Select(block =>
    {
        var predecessors = block.Predecessors.Count == 0 ? "" : $" [{string.Join(' ', block.Predecessors.Order())}]";
        var phis = string.Concat(block.Phis.Select(phi =>
            $" {phi.Destination}=({string.Join(' ', phi.Sources.OrderBy(source => source.Key).Select(source => $"{source.Key}:{source.Value}"))})"));
        var instructions = string.Join(' ', block.Instructions.Where(located => located.Instruction is not MirConstant).Select(located => located.Instruction.GetType().Name));
        var end = block.Terminator switch
        {
            MirGoto jump => $"goto {jump.Target}",
            MirBranch branch => $"branch {branch.Condition} {branch.TrueTarget} {branch.FalseTarget}",
            MirReturn returned => $"return {string.Join(' ', returned.Values)}".TrimEnd(),
            _ => "unreachable",
        };
        return $"{block.Id}{predecessors}{phis}: {(instructions.Length == 0 ? "" : $"{instructions}; ")}{end}";
    }));
}
