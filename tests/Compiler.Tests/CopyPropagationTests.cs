using static Ava.Compiler.Tests.OptimizerTests;
using static Ava.Compiler.Tests.Program;

namespace Ava.Compiler.Tests;

internal static class CopyPropagationTests
{
    private const string Data = "class Data(int value) { public int Value = value; } ";

    // The blocks of the tests get the values 0 to 3 as parameters. The first two are ints.
    private const int ParameterCount = 4;

    public static (string Name, Action Body)[] All =>
    [
        ("copies: phi with a single source", () => Check("0: if 1; 1: goto; 2: goto; 3: 11=Negate(0) return 11", Diamond(
            [Phi(10, (1, 0), (2, 0))], new MirReturn([11]), Negate(11, 10)))),
        ("copies: phi that merges values", () => CheckUnchanged(Diamond([Phi(10, (1, 0), (2, 1))], new MirReturn([10])))),
        ("copies: chain of phis and conversions", () => Check("0: if 1; 1: goto; 2: goto; 3: goto; 4: return 0",
        [
            .. Diamond([Phi(10, (1, 0), (2, 0))], new MirGoto(4), Convert(11, 10, ScalarType.Int, ScalarType.UInt, isUnchecked: true)),
            Block(4, [3], new MirReturn([13]), Convert(12, 11, ScalarType.UInt, ScalarType.Int, isUnchecked: true)) with { Phis = [Phi(13, (3, 11))] },
        ])),
        ("copies: every use", () => Check("0: if 1; 1: goto; 2: goto; 3: Store(0 0 0) BoundsCheck(0 1) 12=Call(0 1 0) if 0; 4: return 0; 5: return 12", [
            .. Diamond([Phi(10, (1, 0), (2, 0)), Phi(11, (1, 1), (2, 1))], new MirBranch(10, 4, 5),
                new MirStore(new MirAddress(10, 10, 1, 0), 10, ScalarType.Int),
                new MirBoundsCheck(10, 11, ScalarType.Int, IsInclusive: false),
                new MirCall([12], "F", [new MirArgument(AvaType.Int, [10]), new MirArgument(AvaType.Int, [11])], AvaType.Int, Hidden: 10)),
            Block(4, [3], new MirReturn([10])),
            Block(5, [3], new MirReturn([12])),
        ])),

        // Value 10 changes in the outer loop only, and value 0 in none.
        ("copies: nested loops", () => Check("0: goto; 1: 10=phi(0:0 3:14) if 1; 2: if 1; 3: 14=Negate(10) goto; 4: return 0,10", NestedLoops(
            [Phi(10, (0, 0), (3, 14)), Phi(11, (0, 0), (3, 13))],
            [Phi(12, (1, 10), (2, 12)), Phi(13, (1, 11), (2, 13))],
            new MirReturn([11, 10]),
            Negate(14, 12)))),
        // The inner phis only pass value 10 on, but are in one group with it, because it can stay the same in the outer loop.
        ("copies: group in a group", () => Check(
            "0: goto; 1: 10=phi(0:0 5:10 6:15) if 1; 2: if 1; 3: if 1; 4: if 1; 5: if 1; 6: 15=Negate(10) goto; 7: return 10",
            Block(0, [], new MirGoto(1)),
            Block(1, [0, 5, 6], new MirBranch(1, 2, 7)) with { Phis = [Phi(10, (0, 0), (5, 11), (6, 15))] },
            Block(2, [1, 4], new MirBranch(1, 3, 5)) with { Phis = [Phi(11, (1, 10), (4, 13))] },
            Block(3, [2, 4], new MirBranch(1, 4, 4)) with { Phis = [Phi(12, (2, 11), (4, 13))] },
            Block(4, [3], new MirBranch(1, 3, 2)) with { Phis = [Phi(13, (3, 12))] },
            Block(5, [2], new MirBranch(1, 1, 6)),
            Block(6, [5], new MirGoto(1), Negate(15, 11)),
            Block(7, [1], new MirReturn([10])))),
        ("copies: conversion in a loop", () => Check("0: goto; 1: if 1; 2: goto; 3: return 0", Loop(
            [Phi(10, (0, 0), (2, 11))], new MirReturn([10]), Convert(11, 10, ScalarType.Int, ScalarType.Int)))),
        ("copies: long chain", () => Assert.Equal(1, Propagate(LongChain(20_000)).SelectMany(block => MirValues.Uses(block.Terminator)).Distinct().Count())),

        ("copies: swapped phis", () => CheckUnchanged(Loop([Phi(10, (0, 0), (2, 11)), Phi(11, (0, 1), (2, 10))], new MirReturn([10, 11])))),

        ("copies: conversions that go", () =>
        {
            CheckConversion(true, ScalarType.Byte, ScalarType.Int);
            CheckConversion(true, ScalarType.SByte, ScalarType.Short);
            CheckConversion(true, ScalarType.Byte, ScalarType.Short, isUnchecked: true);
            CheckConversion(true, ScalarType.Char, ScalarType.UInt);
            CheckConversion(true, ScalarType.SByte, ScalarType.UInt, isUnchecked: true);
            CheckConversion(true, ScalarType.UInt, ScalarType.Int, isUnchecked: true);
            CheckConversion(true, ScalarType.Long, ScalarType.ULong, isUnchecked: true);
            CheckConversion(true, ScalarType.Double, ScalarType.Double);
        }),
        ("copies: conversions that stay", () =>
        {
            // These may panic.
            CheckConversion(false, ScalarType.Int, ScalarType.UInt);
            CheckConversion(false, ScalarType.UInt, ScalarType.Int);
            CheckConversion(false, ScalarType.Long, ScalarType.ULong);
            CheckConversion(false, ScalarType.Int, ScalarType.Byte);
            // These change the register.
            CheckConversion(false, ScalarType.Int, ScalarType.Byte, isUnchecked: true);
            CheckConversion(false, ScalarType.Byte, ScalarType.SByte, isUnchecked: true);
            CheckConversion(false, ScalarType.SByte, ScalarType.UShort, isUnchecked: true);
            CheckConversion(false, ScalarType.Int, ScalarType.Long);
            CheckConversion(false, ScalarType.UInt, ScalarType.ULong, isUnchecked: true);
            CheckConversion(false, ScalarType.Long, ScalarType.Int, isUnchecked: true);
            CheckConversion(false, ScalarType.Float, ScalarType.Double);
            CheckConversion(false, ScalarType.Long, ScalarType.Double);
        }),

        ("copies: overlay", () => Check("0: 11=Overlay(0 1) return 1,11", Block(0, [], new MirReturn([10, 11]), new MirOverlay(
            [(new Leaf(ScalarType.Int, 0), 0), (new Leaf(ScalarType.Int, 0), 1)],
            [(new Leaf(ScalarType.Int, 0), 10), (new Leaf(ScalarType.UInt, 0), 11)], 4)))),
        ("copies: overlay without other loads", () => Check("0: return 0,1", Block(0, [], new MirReturn([10, 11]), new MirOverlay(
            [(new Leaf(ScalarType.Int, 0), 0), (new Leaf(ScalarType.Int, 4), 1)],
            [(new Leaf(ScalarType.Int, 0), 10), (new Leaf(ScalarType.Int, 4), 11)], 8)))),
        ("copies: overlay whose bytes change", () => CheckUnchanged(Block(0, [], new MirReturn([10, 11]), new MirOverlay(
            [(new Leaf(ScalarType.Int, 0), 0), (new Leaf(ScalarType.Byte, 3), 1)],
            [(new Leaf(ScalarType.Int, 0), 10), (new Leaf(ScalarType.SByte, 8), 11)], 12)))),
        ("copies: pause", () =>
        {
            MirBasicBlock[] blocks =
            [
                Block(0, [], new MirBranch(1, 1, 2)),
                Block(1, [0], new MirGoto(2)),
                Block(2, [0, 1], new MirReturn([10])) with { Phis = [Phi(10, (0, 0), (1, 0))] },
            ];
            Assert.Equal("0: if 1; 1: goto; 2: return 0", Describe(Propagate(blocks, 1)));
        }),

        ("copies: program with nested loops", () => AssertProgram("",
            "static int F(int same, int outer) { var total = 0; for (var i = 0; i < 3; i++) { for (var j = 0; j < 3; j++) { var k = 0; while (k < 2) { k = k + 1; if (k == j) { continue; } total = total + same + outer; } } outer = outer + 1; } return total + same * 100 + outer; } static int Main() => F(1, 2) - 111;", 42)),
        ("copies: program that swaps", () => AssertProgram("",
            "static int Main() { var a = 1; var b = 2; var c = 3; for (var i = 0; i < 3; i++) { var t = a; a = b; b = c; c = t; for (var j = 0; j < 3; j++) { var u = a; a = b; b = u; } } return a * 100 + b * 10 + c - 279; }", 42)),
        ("copies: program with structs", () => AssertProgram("struct P { public int X; public byte Y; public P(int x, byte y) { X = x; Y = y; } }",
            "static P Move(P p, int by) { var q = p; for (var i = 0; i < by; i++) { if (i % 2 == 0) { q.X = q.X + p.Y; } } return q; } static int Main() { var p = new P(30, 4); var q = p; q = Move(q, 5); p.X = 0; if (p.Y != q.Y) { return 1; } return q.X + p.X; }", 42)),
        ("copies: program with conversions", () => AssertProgram("",
            "static int F(byte b, sbyte s, short h, uint u) { int x = b; int y = s; int z = h; long l = s; ulong w = u; for (var i = 0; i < 2; i++) { x = x + s; } if (y != -1 || z != -300 || l != -1L || w != 4000000000UL) { return 1; } return x; } static int Main() => F(44, (sbyte)(0 - 1), (short)(0 - 300), 4000000000u);", 42)),
        ("copies: conversion that panics", () => AssertProgramPanic("", "static int F(int x) { var u = (uint)x; return 42; } static int Main() => F(0 - 1);", "integer overflow")),
        ("copies: references across collections", () => AssertProgram(Data,
            "static int F(Data same, Data changing) { var other = same; var total = 0; for (var i = 0; i < 4; i++) { for (var j = 0; j < 3; j++) { var d = new Data(j); if (j == i) { changing = d; } total = total + same.Value; } var t = other; other = changing; changing = t; } return total + same.Value + other.Value + changing.Value; } static int Main() => F(new Data(3), new Data(5));", 42)),
        ("copies: async function", () => AssertProgram(Data,
            "static async Task<int> F(Data same, int number) { var data = same; var copy = number; var total = 0; for (var i = 0; i < 3; i++) { await Task.Delay(0); for (var j = 0; j < 2; j++) { if (j == 1) { await Task.Delay(0); } data = new Data(data.Value + 1); total = total + same.Value; } } return total + data.Value + copy; } static async Task<int> Main() => await F(new Data(4), 8);", 42)),
        ("copies: swap across pauses", () => AssertProgram(Data,
            "static async Task<int> Main() { var a = new Data(2); var b = new Data(4); for (var i = 0; i < 3; i++) { await Task.Delay(0); var t = a; a = b; b = t; } await Task.Delay(0); return a.Value * 10 + b.Value; }", 42)),
    ];

    /// <summary>Block 0 goes to 1 or 2, and both go to 3.</summary>
    private static MirBasicBlock[] Diamond(MirPhi[] phis, MirTerminator terminator, params MirInstruction[] instructions) =>
    [
        Block(0, [], new MirBranch(1, 1, 2)),
        Block(1, [0], new MirGoto(3)),
        Block(2, [0], new MirGoto(3)),
        Block(3, [1, 2], terminator, instructions) with { Phis = phis },
    ];

    /// <summary>Block 1 is the header, 2 the body with the instructions, and 3 comes after the loop.</summary>
    private static MirBasicBlock[] Loop(MirPhi[] phis, MirTerminator terminator, params MirInstruction[] body) =>
    [
        Block(0, [], new MirGoto(1)),
        Block(1, [0, 2], new MirBranch(1, 2, 3)) with { Phis = phis },
        Block(2, [1], new MirGoto(1), body),
        Block(3, [1], terminator),
    ];

    /// <summary>Block 1 is the header of the outer loop and 2 is the entire inner one. The instructions are in 3, and 4 comes after the loops.</summary>
    private static MirBasicBlock[] NestedLoops(MirPhi[] outer, MirPhi[] inner, MirTerminator terminator, params MirInstruction[] instructions) =>
    [
        Block(0, [], new MirGoto(1)),
        Block(1, [0, 3], new MirBranch(1, 2, 4)) with { Phis = outer },
        Block(2, [1, 2], new MirBranch(1, 2, 3)) with { Phis = inner },
        Block(3, [2], new MirGoto(1), instructions),
        Block(4, [1], terminator),
    ];

    private static MirBasicBlock[] LongChain(int length) =>
    [
        Block(0, [], new MirGoto(1)),
        .. Enumerable.Range(1, length).Select(id =>
            Block(id, [id - 1], id == length ? new MirReturn([ParameterCount + id]) : new MirGoto(id + 1)) with
            {
                Phis = [Phi(ParameterCount + id, (id - 1, id == 1 ? 0 : ParameterCount + id - 1))],
            }),
    ];

    private static MirPhi Phi(int destination, params (int Block, int Value)[] sources) =>
        new(destination, ScalarType.Int, sources.ToDictionary(source => source.Block, source => source.Value));

    private static MirUnary Negate(int destination, int operand) => new(destination, MirUnaryOperator.Negate, operand, ScalarType.Int);

    private static MirConversion Convert(int destination, int operand, ScalarType source, ScalarType target, bool isUnchecked = false) =>
        new(destination, operand, source, target, isUnchecked);

    private static void CheckConversion(bool isCopy, ScalarType source, ScalarType target, bool isUnchecked = false)
    {
        var block = Block(0, [], new MirReturn([10]), Convert(10, 2, source, target, isUnchecked));
        Assert.Equal(isCopy ? "0: return 2" : "0: 10=Conversion(2) return 10", Describe(Propagate([block])), $"{source} to {target}");
    }

    private static void Check(string expected, params MirBasicBlock[] blocks) => Assert.Equal(expected, Describe(Propagate(blocks)));

    private static void CheckUnchanged(params MirBasicBlock[] blocks) =>
        Assert.True(ReferenceEquals(blocks, Propagate(blocks)), "The pass changed blocks that have no copies.");

    private static IReadOnlyList<MirBasicBlock> Propagate(MirBasicBlock[] blocks, params int[] pauses)
    {
        var context = new Optimizer.Context(pauses.ToHashSet(), ParameterCount);
        Assert.Equal("", MirVerifier.FindProblem(blocks, context) ?? "");
        var result = CopyPropagation.Run(blocks, context);
        Assert.Equal("", MirVerifier.FindProblem(result, context) ?? "");
        return result;
    }

    /// <summary>What each block defines and uses.</summary>
    private static string Describe(IReadOnlyList<MirBasicBlock> blocks) => string.Join("; ", blocks.Select(block => string.Join(' ', (string[])
    [
        $"{block.Id}:",
        .. block.Phis.Select(phi => $"{phi.Destination}=phi({string.Join(' ', phi.Sources.Select(source => $"{source.Key}:{source.Value}"))})"),
        .. block.Instructions.Select(located => Describe(located.Instruction)),
        block.Terminator switch
        {
            MirGoto => "goto",
            MirBranch branch => $"if {branch.Condition}",
            MirReturn result => $"return {string.Join(',', result.Values)}",
            _ => "unreachable",
        },
    ])));

    private static string Describe(MirInstruction instruction)
    {
        var results = string.Join(' ', MirValues.Definitions(instruction).Select(definition => definition.Value));
        var name = instruction is MirUnary unary ? $"{unary.Operator}" : instruction.GetType().Name["Mir".Length..];
        return $"{results}{(results == "" ? "" : "=")}{name}({string.Join(' ', MirValues.Uses(instruction))})";
    }
}
