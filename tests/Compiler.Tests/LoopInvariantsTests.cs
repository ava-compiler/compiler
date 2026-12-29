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
        Moves("checks at the start, and others", "check 4 | MirSafepoint | check 5", [new MirSafepoint(), Check(0, 1), Add(4, 0, 1)], [Check(1, 0), Add(5, 1, 0)]),
        Moves("a check after a store", "| store 4 |", [Store(2, 0, 0), Add(4, 0, 1)], []),
        Moves("a check after a check that stays", "5 | 4 check 6 |", [Load(4, 2, 0), Not(5, 0), Check(4, 1), Add(6, 0, 1)], []),
        Moves("only constants", "| | call", [], [Constant(4, 1), CommonSubexpressionsTests.Call()]),
        Moves("a constant along with its use", "5 | | call", [], [Constant(4, 1), new MirBinary(5, MirBinaryOperator.Xor, 0, 4, ScalarType.Int), CommonSubexpressionsTests.Call()]),

        Moves("a length in the header", "4 | | store call", [Length(4)], [Store(2, 0, 0), CommonSubexpressionsTests.Call()]),
        Moves("a length in the body", "| | 4", [], [Length(4)]),
        Moves("a length in the body of an array that the header uses", "4 6 | 5 |", [Length(4), Load(5, 2, 4)], [Length(6)]),
        Moves("a length in the body of an array parameter", "4 | |", [], [Length(4)], arrays: [2]),
        Moves("a length in the body of another parameter", "| | 4", [], [Length(4)], arrays: [3]),
        Moves("a type index in the body of an array parameter", "| | 4", [], [TypeIndex(4)], arrays: [2]),
        ("loop invariants: lengths of arrays from other places", () => AssertBlocks("call 5 7 9 | | call |",
            Block(0, [], new MirGoto(1), new MirCall([4], "F", [], new ArrayType(AvaType.Int)), Array(5) with { Memory = MirMemory.Shared }),
            Block(1, [0, 2], new MirBranch(0, 2, 3)),
            Block(2, [1], new MirGoto(1), CommonSubexpressionsTests.Call(), LengthOf(7, 4), LengthOf(9, 5)),
            Block(3, [1], new MirReturn([])))),
        ("loop invariants: lengths of arrays that take each other's place", () => AssertBlocks("4 5 | | 8 9 | | | |", ArraysThatSwap(isOtherArray: true))),
        ("loop invariants: a length of what may not be an array", () => AssertBlocks("4 5 | | | | 8 9 | |", ArraysThatSwap(isOtherArray: false))),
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

        Runs("lengths of parameters, results, and swapped arrays", "",
            "static int[] Make(int n) => new int[n](i => i); static int F(int[] a, int[]? b, int n) { var c = Make(n); var d = new int[n]; for (var r = 0; r < 3; r++) { for (var i = 0; i < n; i++) { d[i] = c[i] + a[i]; if (b != null) { d[i] = d[i] + b.Length; } } (c, d) = (d, c); } return c[n - 1]; } " +
            "static int Main() => F(new int[] { 1, 2, 3 }, null, 3) + F(new int[] { 1, 2 }, new int[7], 2) + 3;", 11 + 28 + 3),
        Runs("no array and no pass", "",
            "static int F(int[]? a, bool isKnown, int n) { var sum = 0; while (n > 0) { if (isKnown && a != null) { sum = sum + a.Length; } n--; } return sum; } static int Main() => F(null, true, 4) + F(null, false, 4) + F(new int[21], true, 2);", 42),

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

    private static MirLoad Length(int destination) => LengthOf(destination, 2);
    private static MirLoad LengthOf(int destination, int array) => new(destination, new MirAddress(array, null, 1, ArrayType.LengthOffset), ScalarType.Int, MirMemory.Fixed);
    private static MirLoad Array(int destination) => new(destination, new MirAddress(3, null, 1, 16), ScalarType.Reference, IsArray: true);
    private static MirLoad TypeIndex(int destination) => new(destination, new MirAddress(2, null, 1, 0), ScalarType.Long, MirMemory.Fixed);
    private static MirLoad Field(int destination) => new(destination, new MirAddress(2, null, 1, 8), ScalarType.Int);
    private static MirCall Call(int destination) => new([destination], "F", [], AvaType.Int);

    /// <summary>Gives what is then in the block before a loop, in its header, and in its body.</summary>
    private static (string, Action) Moves(string name, string expected, MirInstruction[] header, MirInstruction[] body, int[]? arrays = null) => ($"loop invariants: {name}", () => AssertBlocks(
        expected + " |",
        arrays ?? [],
        Block(0, [], new MirGoto(1)),
        Block(1, [0, 2], new MirBranch(0, 2, 3), header),
        Block(2, [1], new MirGoto(1), body),
        Block(3, [1], new MirReturn([]))));

    private static (string, Action) Runs(string name, string types, string members, int expected, string usings = "") =>
        ($"loop invariants: {name}", () => Program.AssertProgram(usings + types, members, expected));

    /// <summary>The outer loop swaps two references, and the inner one reads their lengths if it gets to its body.</summary>
    private static MirBasicBlock[] ArraysThatSwap(bool isOtherArray) =>
    [
        Block(0, [], new MirGoto(1), Array(4), Array(5) with { IsArray = isOtherArray }),
        Block(1, [0, 5], new MirBranch(0, 2, 6)) with
        {
            Phis = [new MirPhi(6, ScalarType.Reference, new() { [0] = 4, [5] = 7 }), new MirPhi(7, ScalarType.Reference, new() { [0] = 5, [5] = 6 })],
        },
        Block(2, [1], new MirGoto(3)),
        Block(3, [2, 4], new MirBranch(0, 4, 5)),
        Block(4, [3], new MirGoto(3), LengthOf(8, 6), LengthOf(9, 7)),
        Block(5, [3], new MirGoto(1)),
        Block(6, [1], new MirReturn([])),
    ];

    private static void AssertBlocks(string expected, params MirBasicBlock[] blocks) => AssertBlocks(expected, [], blocks);

    private static void AssertBlocks(string expected, int[] arrays, params MirBasicBlock[] blocks) =>
        Assert.Equal(expected, Describe(LoopInvariants.Run, new Optimizer.Context(new HashSet<int>(), 4) { Arrays = arrays }, blocks));
}
