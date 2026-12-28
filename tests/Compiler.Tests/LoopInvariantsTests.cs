using static Ava.Compiler.Tests.CommonSubexpressionsTests;
using static Ava.Compiler.Tests.OptimizerTests;

namespace Ava.Compiler.Tests;

internal static class LoopInvariantsTests
{
    // In these, values 0 and 1 are ints, and 2 and 3 are references.
    public static readonly (string Name, Action Body)[] All =
    [
        Moves("a calculation", "4 5 | | 6", [Not(4, 0)], [Not(5, 4), Add(6, 0, 1)]),
        Moves("arithmetic without a check", "4 | |", [], [Add(4, 0, 1) with { IsUnchecked = true }]),
        Moves("what a call gives", "| | call 5", [], [new MirCall([4], "F", [], AvaType.Int), Not(5, 4)]),
        Moves("a division", "| | 4", [], [new MirBinary(4, MirBinaryOperator.Remainder, 0, 1, ScalarType.UInt)]),
        Moves("a bounds check", "| check | check", [Check(0, 1)], [Check(1, 0)]),
        Moves("only constants", "| | call", [], [Constant(4, 1), CommonSubexpressionsTests.Call()]),
        Moves("a constant along with its use", "5 | | call", [], [Constant(4, 1), new MirBinary(5, MirBinaryOperator.Xor, 0, 4, ScalarType.Int), CommonSubexpressionsTests.Call()]),

        Moves("a length in the header", "4 | | store call", [Length(4)], [Store(2, 0, 0), CommonSubexpressionsTests.Call()]),
        Moves("a length in the body", "| | 4", [], [Length(4)]),
        Moves("a length in the body of an array that the header uses", "4 6 | 5 |", [Length(4), Load(5, 2, 4)], [Length(6)]),
        Moves("a type index in the header, which a call follows", "4 | call |", [TypeIndex(4), CommonSubexpressionsTests.Call()], []),
        Moves("a type index in the body", "| | 4", [], [TypeIndex(4)]),
        Moves("a field in the header", "4 | |", [Field(4)], []),
        Moves("a field in the header that the loop stores to", "| 4 | store", [Field(4)], [Store(2, 0, 0)]),
        Moves("a field in the header of a loop with a call", "| 4 | call", [Field(4)], [CommonSubexpressionsTests.Call()]),
        Moves("a shared field", "| 4 |", [Field(4) with { Memory = MirMemory.Shared }], []),
        Moves("a field of a loop with a shared load", "| 4 | 5", [Field(4)], [Field(5) with { Memory = MirMemory.Shared }]),
        Moves("an element", "| 4 |", [Load(4, 2, 0)], []),
        Moves("a static field in the body", "4 5 | |", [], [new MirSymbolAddress(4, "S", ScalarType.Long), new MirLoad(5, new MirAddress(4, null, 1, 0), ScalarType.Int, MirMemory.Fixed)]),

        ("loop invariants: out of two loops", () => AssertBlocks("4 5 | | call | | |",
            Block(0, [], new MirGoto(1)),
            Block(1, [0, 4], new MirBranch(0, 2, 5)),
            Block(2, [1], new MirGoto(3), Call(6)),
            Block(3, [2, 3], new MirBranch(0, 3, 4), Not(4, 0), Not(5, 4)),
            Block(4, [3], new MirGoto(1)),
            Block(5, [1], new MirReturn([])))),
        ("loop invariants: out of the inner loop only", () => AssertBlocks("| | call 4 | | |",
            Block(0, [], new MirGoto(1)),
            Block(1, [0, 4], new MirBranch(0, 2, 5)),
            Block(2, [1], new MirGoto(3), Call(6)),
            Block(3, [2, 3], new MirBranch(0, 3, 4), Not(4, 6)),
            Block(4, [3], new MirGoto(1)),
            Block(5, [1], new MirReturn([])))),
        ("loop invariants: a loop with two ways in", () =>
        {
            MirBasicBlock[] blocks =
            [
                Block(0, [], new MirBranch(0, 1, 2)),
                Block(1, [0], new MirGoto(3)),
                Block(2, [0], new MirBranch(1, 3, 4)),
                Block(3, [1, 2, 3], new MirBranch(4, 3, 4), Not(6, 1)) with
                {
                    Phis = [new MirPhi(4, ScalarType.Int, new() { [1] = 0, [2] = 1, [3] = 6 }), new MirPhi(5, ScalarType.Int, new() { [1] = 0, [2] = 0, [3] = 4 })],
                },
                Block(4, [2, 3], new MirReturn([])),
            ];
            AssertBlocks("| | | 6 | |", blocks);
            var result = LoopInvariants.Run(blocks, new Optimizer.Context(new HashSet<int>(), 4));
            Assert.Equal("5 7 1:0 2:1", $"{result[3].Id} {string.Join(' ', result[3].Phis.Select(phi => $"{phi.Destination} {string.Join(' ', phi.Sources.Select(source => $"{source.Key}:{source.Value}"))}"))}");
            Assert.Equal("3:6 5:7, 3:4 5:0", string.Join(", ", result[4].Phis.Select(phi => string.Join(' ', phi.Sources.Select(source => $"{source.Key}:{source.Value}")))));
        }),
        ("loop invariants: a loop that pauses", () => Assert.Equal("| 4 | |", Describe(LoopInvariants.Run, new Optimizer.Context(new HashSet<int> { 2 }, 4),
            [Block(0, [], new MirGoto(1)), Block(1, [0, 2], new MirBranch(0, 2, 3), Not(4, 0)), Block(2, [1], new MirGoto(1)), Block(3, [1], new MirReturn([]))]))),

        // The next ones read from null, or from the wrong place, if a load moves out of its branch.
        Runs("a field after a null check", "class C { public int N = 14; }",
            "static int F(C? c, int n) { var sum = 0; for (var i = 0; i < n; i++) { if (c != null) { sum = sum + c.N; } } return sum; } static int Main() => F(null, 5) + F(new C(), 3);", 42),
        Runs("a length after a null check", "",
            "static int F(int[]? a, int n) { var sum = 0; for (var i = 0; i < n; i++) { if (a != null) { sum = sum + a.Length; } } return sum; } static int Main() => F(null, 5) + F(new int[14], 3);", 42),
        Runs("what is in an option", "class C { public int N = 14; }",
            "static int F(Option<C> c, int n) { var sum = 0; for (var i = 0; i < n; i++) { if (c is Some(var some)) { sum = sum + some.N; } } return sum; } static int Main() => F(None, 5) + F(Some(new C()), 3);", 42),
        Runs("a reference in a derived class", "class A { public int N = 1; } class B : A { public string Text = \"0123456789\"; } class D : A { public long Number = 81985529216486895L; }",
            "static int F(A a, int n) { var sum = a.N; for (var i = 0; i < n; i++) { if (a is B b) { var more = new int[i]; sum = sum + b.Text.Length + more.Length; } } return sum + a.N; } static int Main() => F(new D(), 5) + F(new A(), 5) + F(new B(), 3) + 3;", 42),
        Runs("a field that a loop changes through another name", "class C { public int N; public int M; }",
            "static int F(C a, C b) { var i = 0; while (i < a.N) { b.N = b.N - 1; a.M = a.M + 2; i++; } return a.M; } static int Main() { var c = new C(); c.N = 42; return F(c, c); }", 42),
        Runs("a list that grows", "",
            "static int Main() { var list = new List<int>(); list.Add(1); for (var i = 0; i < list.Count; i++) { if (list.Count < 42) { list.Add(list[i] + 1); } } return list.Count; }", 42, "using Ava.Collections; "),
        Runs("objects that move during the loop", "class Node { public int[] Items = new int[3](i => i * 7); }",
            "static int F(Node n) { var sum = 0; for (var i = 0; i < n.Items.Length; i++) { var other = new Node(); sum = sum + n.Items[i] + other.Items[i]; } return sum; } static int Main() => F(new Node());", 42),
    ];

    private static MirLoad Length(int destination) => new(destination, new MirAddress(2, null, 1, ArrayType.LengthOffset), ScalarType.Int, MirMemory.Fixed);
    private static MirLoad TypeIndex(int destination) => new(destination, new MirAddress(2, null, 1, 0), ScalarType.Long, MirMemory.Fixed);
    private static MirLoad Field(int destination) => new(destination, new MirAddress(2, null, 1, 8), ScalarType.Int);
    private static MirCall Call(int destination) => new([destination], "F", [], AvaType.Int);

    /// <summary>Gives what is then in the block before a loop, in its header, and in its body.</summary>
    private static (string, Action) Moves(string name, string expected, MirInstruction[] header, MirInstruction[] body) => ($"loop invariants: {name}", () => AssertBlocks(
        expected + " |",
        Block(0, [], new MirGoto(1)),
        Block(1, [0, 2], new MirBranch(0, 2, 3), header),
        Block(2, [1], new MirGoto(1), body),
        Block(3, [1], new MirReturn([]))));

    private static (string, Action) Runs(string name, string types, string members, int expected, string usings = "") =>
        ($"loop invariants: {name}", () => Program.AssertProgram(usings + types, members, expected));

    private static void AssertBlocks(string expected, params MirBasicBlock[] blocks) =>
        Assert.Equal(expected, Describe(LoopInvariants.Run, new Optimizer.Context(new HashSet<int>(), 4), blocks));
}
