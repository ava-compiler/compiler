using System.Text.RegularExpressions;
using static Ava.Compiler.Tests.OptimizerTests;

namespace Ava.Compiler.Tests;

internal static class DeadStoresTests
{
    // Values 0 to 9 are parameters: objects, indexes, or what is stored, as each test needs.
    private const int ParameterCount = 10;

    private const string Node = "class Node(int value) { public int Value = value; public Node? Next = null; public Node? Other; } ";

    public static readonly (string Name, Action Body)[] All =
    [
        // Overwritten. The numbers are the places of the instructions that go.
        Check("overwritten", "0", Store(0, 16, 1), Store(0, 16, 2)),
        Check("overwritten twice", "0 1", Store(0, 16, 1), Store(0, 16, 2), Store(0, 16, 1)),
        Check("overwritten by a larger one", "0 1", Store(0, 16, 1), Store(0, 20, 1), Store(0, 16, 2, ScalarType.Long)),
        Check("overwritten in part", "", Store(0, 16, 1, ScalarType.Long), Store(0, 16, 2)),
        Check("overwritten with an offset", "", Store(0, 16, 1), Store(0, 18, 2)),
        Check("another field", "", Store(0, 16, 1), Store(0, 20, 2)),
        Check("another object", "", Store(0, 16, 1), Store(3, 16, 2)),
        Check("overwritten element", "0", Store(0, 16, 1, index: 4), Store(0, 16, 2, index: 4)),
        Check("another element", "", Store(0, 16, 1, index: 4), Store(0, 16, 2, index: 5)),
        Check("another element size", "", Store(0, 16, 1, index: 4, scale: 4), Store(0, 16, 2, index: 4, scale: 8)),
        Check("read before", "", Store(0, 16, 1), Load(20, 0, 16), Store(0, 16, 2)),
        Check("read in part", "", Store(0, 16, 1, ScalarType.Long), Load(20, 0, 23, ScalarType.Byte), Store(0, 16, 2, ScalarType.Long)),
        Check("read through another base", "", Store(0, 16, 1), Load(20, 3, 16), Store(0, 16, 2)),
        Check("read through another index", "", Store(0, 16, 1, index: 4), Load(20, 0, 16, index: 5), Store(0, 16, 2, index: 4)),
        Check("read without the index", "", Store(0, 16, 1, index: 4), Load(20, 0, 24), Store(0, 16, 2, index: 4)),
        Check("read of another field", "0", Store(0, 16, 1), Load(20, 0, 20), Load(21, 3, 12), Store(0, 16, 2)),
        Check("read of another field of the same element", "0", Store(0, 16, 1, index: 4, scale: 8), Load(20, 3, 20, index: 4, scale: 8), Store(0, 16, 2, index: 4, scale: 8)),
        Check("read of what is fixed", "0", Store(0, 16, 1), new MirLoad(20, new(3, null, 1, 12), ScalarType.Int, MirMemory.Fixed), Store(0, 16, 2)),
        Check("read of a part that is not overwritten", "0",
            Store(0, 16, 1), Load(20, 0, 20), Store(0, 16, 2, ScalarType.Long)),
        Check("read of a new object", "1", Allocate(20), Store(0, 16, 1), Load(21, 20, 16), Store(0, 16, 2)),
        Check("read through a value that may be the new object", "", Allocate(20), Store(20, 16, 1), Load(21, 0, 24, ScalarType.Reference), Load(22, 21, 16), Store(20, 16, 2)),
        Check("read of an older object", "1", Allocate(20), Store(20, 16, 1), Load(21, 0, 16), Store(20, 16, 2)),
        Check("overwritten after a check, a safepoint, and allocations", "0",
            Store(0, 16, 1, ScalarType.Reference), new MirBoundsCheck(1, 2, ScalarType.Int, false), new MirSafepoint(), Allocate(20),
            new MirAllocateArray(21, 1, 2), Store(0, 16, 2, ScalarType.Reference)),
        Check("overwritten after a call", "", Store(0, 16, 1), Call(), Store(0, 16, 2)),
        Check("overwritten after a shared store", "", Store(0, 16, 1), Store(3, 16, 1) with { Memory = MirMemory.Shared }, Store(0, 16, 2)),
        Check("overwritten after a shared load", "", Store(0, 16, 1), Load(20, 3, 16) with { Memory = MirMemory.Shared }, Store(0, 16, 2)),
        Check("overwritten shared memory", "", Shared(Store(0, 16, 1)), Shared(Store(0, 16, 1)), Shared(Store(0, 16, 2))),
        Check("overwritten static data", "", Static(Store(0, 16, 1)), Static(Store(0, 16, 1)), Static(Store(0, 16, 2))),

        // Zero in new objects.
        Check("zero in a new object", "1 2", Allocate(20), Store(20, 16, 10), Store(20, 24, 11, ScalarType.Reference)),
        Check("zero in a new array", "1 2 3", new MirAllocateArray(20, 1, 2), Store(20, 16, 10), Store(20, 4000, 10), Store(20, 16, 10, index: 4)),
        Check("zero next to other values", "2 4", new MirAllocateArray(20, 1, 2), Store(20, 20, 1), Store(20, 16, 10), Store(20, 28, 1), Store(20, 24, 10), Load(21, 20, 20), Store(20, 20, 10)),
        Check("zero where another value may be", "", new MirAllocateArray(20, 1, 2), Store(20, 16, 1, index: 4), Store(20, 16, 10), Store(20, 16, 10, index: 5)),
        Check("zero over part of another value", "", Allocate(20), Store(20, 16, 1), Load(21, 20, 16), Store(20, 16, 10, ScalarType.Long)),
        Check("zero in an object that a call got", "", Allocate(20), Call(), Store(20, 16, 10)),
        Check("zero in a new object after a store to an older one", "3", Allocate(20), Store(0, 16, 1), Store(3, 16, 1, index: 4), Store(20, 16, 10)),
        Check("zero in a new object that another value may be", "", Allocate(20), Load(21, 0, 24, ScalarType.Reference), Store(21, 16, 1), Store(20, 16, 10)),
        Check("zero in an object that is not new", "", Store(0, 16, 10)),
        Check("negative zero in a new object", "", Allocate(20), Store(20, 16, 12, ScalarType.Double)),
        Check("low bytes of a constant", "1 3", Allocate(20), Store(20, 16, 13, ScalarType.Byte), Store(20, 20, 13), Store(20, 24, 10)),
        Check("other values in a new object", "", Allocate(20), Store(20, 16, 1), Store(20, 20, 14)),

        // Repeated values.
        Check("stored value", "2", Store(0, 16, 1), Load(20, 3, 16), Store(0, 16, 1)),
        Check("loaded value", "1", Load(20, 0, 16), Store(0, 16, 20)),
        Check("equal constants", "2", Store(0, 16, 14), Load(20, 3, 16), Store(0, 16, 15)),
        Check("zero again", "2", Store(0, 16, 10, ScalarType.Long), Load(20, 3, 16), Store(0, 16, 10)),
        Check("part of a stored value", "", Store(0, 16, 1, ScalarType.Long), Load(20, 3, 16), Store(0, 16, 1)),
        Check("loaded value elsewhere", "", Load(20, 0, 16), Store(0, 20, 20), Store(3, 16, 20)),
        Check("loaded value after a store that may change it", "", Load(20, 0, 16), Store(3, 16, 1), Store(0, 16, 20)),
        Check("loaded value after a store to another field", "2", Load(20, 0, 16), Store(3, 20, 1), Store(0, 16, 20)),
        Check("loaded value after a call", "", Load(20, 0, 16), Call(), Store(0, 16, 20)),
        Check("loaded element after a store to another", "", Load(20, 0, 16, index: 4), Store(0, 16, 1, index: 5), Store(0, 16, 20, index: 4)),
        Check("loaded shared value", "", Shared(Load(20, 0, 16)), Shared(Store(0, 16, 20)), Store(0, 16, 20)),
        // Only one of two that make each other useless can go.
        Check("overwritten with the same value", "0", Store(0, 16, 1), Store(0, 16, 1)),
        Check("values that change back", "1 2", Load(20, 0, 16), Store(0, 16, 1), Store(0, 16, 20)),

        ("dead stores: overwritten in the next block", () => AssertRemoved("0:0",
            Block(0, [], new MirGoto(1), Store(0, 16, 1)), Block(1, [0], new MirReturn([]), Store(0, 16, 2)))),
        ("dead stores: overwritten on one path", () => AssertRemoved("",
            Block(0, [], new MirBranch(9, 1, 2), Store(0, 16, 1)), Block(1, [0], new MirGoto(2), Store(0, 16, 2)), Block(2, [0, 1], new MirReturn([])))),
        ("dead stores: overwritten where paths meet", () => AssertRemoved("1:0 2:0",
            Block(0, [], new MirBranch(9, 1, 2)), Block(1, [0], new MirGoto(3), Store(0, 16, 1)), Block(2, [0], new MirGoto(3), Store(0, 16, 2)),
            Block(3, [1, 2], new MirReturn([]), Store(0, 16, 3)))),
        ("dead stores: not read again", () => AssertRemoved("", Block(0, [], new MirReturn([]), Store(0, 16, 1)))),
        ("dead stores: loop that overwrites its own store", () => AssertRemoved("",
            Block(0, [], new MirGoto(1)), Block(1, [0, 1], new MirBranch(9, 1, 2), Load(20, 0, 16), Store(0, 16, 1)), Block(2, [1], new MirReturn([])))),
        ("dead stores: overwritten after a loop", () => AssertRemoved("",
            Block(0, [], new MirGoto(1), Store(0, 16, 1)), Block(1, [0, 1], new MirBranch(9, 1, 2)), Block(2, [1], new MirReturn([]), Store(0, 16, 2)))),
        ("dead stores: endless loop", () => AssertRemoved("",
            Block(0, [], new MirGoto(1), Store(0, 16, 1)), Block(1, [0, 1], new MirGoto(1), new MirSafepoint()))),
        ("dead stores: object of each round of a loop", () => AssertRemoved("1:3",
            Block(0, [], new MirGoto(1)),
            Block(1, [0, 1], new MirBranch(9, 1, 2), Allocate(20), Load(21, 20, 16), Store(20, 16, 1), Store(20, 24, 10)),
            Block(2, [1], new MirReturn([])))),
        ("dead stores: zero after a loop that fills", () => AssertRemoved("",
            Block(0, [], new MirGoto(1), Allocate(20)),
            Block(1, [0, 1], new MirBranch(9, 1, 2), Store(20, 16, 1)),
            Block(2, [1], new MirReturn([]), Store(20, 16, 10)))),
        ("dead stores: zero on both sides of a branch", () => AssertRemoved("1:0 2:0",
            Block(0, [], new MirBranch(9, 1, 2), Allocate(20)), Block(1, [0], new MirGoto(3), Store(20, 16, 10)), Block(2, [0], new MirGoto(3), Store(20, 20, 10)),
            Block(3, [1, 2], new MirReturn([])))),
        ("dead stores: zero where a path stored something else", () => AssertRemoved("",
            Block(0, [], new MirBranch(9, 1, 2), Allocate(20)), Block(1, [0], new MirGoto(2), Store(20, 16, 1), Load(21, 20, 16)), Block(2, [0, 1], new MirReturn([]), Store(20, 16, 10)))),
        ("dead stores: a pause", () => AssertRemoved("", pause: 1,
            Block(0, [], new MirBranch(9, 1, 2), Allocate(20), Store(0, 16, 1)),
            Block(1, [0], new MirGoto(3), Store(20, 16, 10), Store(0, 16, 1)),
            Block(2, [0], new MirGoto(3)),
            Block(3, [1, 2], new MirReturn([])))),
        ("dead stores: many places", ManyPlaces),

        ("dead stores: part of the compiler", UsedByCompiler),
        ("dead stores: new objects with zeros", () => Program.AssertProgram(
            "class C { public int A = 0; public long B = 0L; public C? Next = null; public bool D = false; public double E = 0.0; public int F = 7; public double G = -0.0; }",
            "static int Main() { var sum = 0; for (var i = 0; i < 20; i++) { var c = new C(); if (c.A == 0 && c.B == 0L && c.Next == null && !c.D && c.E == 0.0 && c.F == 7 && 1.0 / c.G < 0.0) { sum++; } c.A = 0; c.F = 0; c.Next = c; c.Next = null; if (c.F == 0 && c.Next == null) { sum++; } } return sum + 2; }", 42)),
        ("dead stores: array literals with zeros", () => Program.AssertProgram(
            "", "static int Main() { var sum = 0; for (var i = 0; i < 20; i++) { var a = new int[] { 0, i, 0, 1, 0 }; var b = new string?[] { null, \"b\", null }; sum += a[0] + a[2] + a[3] + a[4]; if (b[0] == null && b[1] != null && b[2] == null) { sum++; } a[1] = 0; sum += a[1]; } return sum + 2; }", 42)),
        ("dead stores: objects filled while memory is collected", () => Program.AssertProgram(
            Node, """
            static void Fill(Node a, Node old) { a.Next = old; a.Next = new Node(3); a.Other = a.Next; a.Next = new Node(4); a.Other = a.Other; }
            static int ValueOf(Node? n) { if (n == null) { return 0; } return n.Value; }
            static int Main() {
                var keep = new Node(0);
                var sum = 0;
                for (var i = 0; i < 200; i++) {
                    var a = new Node(1);
                    Fill(a, keep);
                    Fill(keep, a);
                    keep.Next = a;
                    a.Next = null;
                    a.Next = new Node(5);
                    var n = keep.Next;
                    if (n != null && ValueOf(n.Next) == 5 && ValueOf(n.Other) == 3 && ValueOf(keep.Other) == 3) { sum++; }
                }
                return sum - 158;
            }
            """, 42)),
        ("dead stores: the same object in two variables", () => Program.AssertProgram(
            Node, "static int F(Node a, Node b) { a.Value = 1; b.Value = 40; a.Value = a.Value + 1; b.Value = b.Value; a.Value = b.Value + 1; return b.Value; } static int Main() { var a = new Node(0); return F(a, a) + F(a, new Node(0)) - 40; }", 42)),
        ("dead stores: same element", () => Program.AssertProgram(
            "", "static int F(int[] a, int i, int j) { a[i] = 1; a[j] = 41; a[i] = a[i] + 1; return a[j]; } static int Main() => F(new int[3], 1, 1) + F(new int[3], 0, 2) - 41;", 42)),
        ("dead stores: a panic before the overwrite", () => Program.AssertProgramPanic(
            Node, "static void F(Node a, int[] b, int i) { a.Value = 1; b[i] = 2; a.Value = 3; } static int Main() { F(new Node(0), new int[2], 2); return 42; }", "index out of range")),
        ("dead stores: async function", () => Program.AssertProgram(
            Node, "static async Task<int> F(Node a) { a.Value = 1; await Task.Delay(0); var seen = a.Value; a.Value = 0; a.Value = 41; await Task.Delay(0); a.Value = a.Value; return seen + a.Value; } static async Task<int> Main() => await F(new Node(0));", 42)),
    ];

    private static (string, Action) Check(string name, string removed, params MirInstruction[] instructions) => ($"dead stores: {name}", () =>
        AssertRemoved(string.Join(' ', removed.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(index => $"0:{index}")), Block(0, [], new MirReturn([]), instructions)));

    private static MirStore Store(int target, int offset, int value, ScalarType type = ScalarType.Int, int? index = null, int scale = 4) =>
        new(new MirAddress(target, index, index is null ? 1 : scale, offset), value, type);

    private static MirLoad Load(int destination, int source, int offset, ScalarType type = ScalarType.Int, int? index = null, int scale = 4) =>
        new(destination, new MirAddress(source, index, index is null ? 1 : scale, offset), type);

    private static MirStore Shared(MirStore store) => store with { Memory = MirMemory.Shared };

    private static MirLoad Shared(MirLoad load) => load with { Memory = MirMemory.Shared };

    private static MirStore Static(MirStore store) => store with { IsStatic = true, Memory = MirMemory.Fixed };

    private static MirCall Call() => new([], "F", [], AvaType.Unit);

    /// <summary>An object with 16 bytes of fields.</summary>
    private static MirAllocateObject Allocate(int destination) => new(destination, new BoxType(new TupleType([AvaType.Long, AvaType.Long])), 9);

    private static void AssertRemoved(string expected, params MirBasicBlock[] blocks) => AssertRemoved(expected, null, blocks);

    /// <summary>Checks which instructions go, each written as its block and its place there.</summary>
    private static void AssertRemoved(string expected, int? pause, params MirBasicBlock[] blocks)
    {
        // Constants for all tests, in a block of their own so that they do not count.
        blocks =
        [
            Block(100, [], new MirGoto(0),
                new MirConstant(10, 0, ScalarType.Long),
                new MirConstant(11, 0, ScalarType.Reference),
                new MirConstant(12, 1UL << 63, ScalarType.Double),
                new MirConstant(13, 0x700, ScalarType.Int),
                new MirConstant(14, 7, ScalarType.Int),
                new MirConstant(15, 7, ScalarType.Long)),
            blocks[0] with { Predecessors = [100, .. blocks[0].Predecessors] },
            .. blocks[1..],
        ];
        var context = new Optimizer.Context(pause is int id ? new HashSet<int> { id } : [], ParameterCount);
        Assert.Equal("", MirVerifier.FindProblem(blocks, context) ?? "");
        var result = DeadStores.Run(blocks, context);
        Assert.Equal("", MirVerifier.FindProblem(result, context) ?? "");
        var left = result.SelectMany(block => block.Instructions).Select(located => located.Instruction).ToHashSet<MirInstruction>(ReferenceEqualityComparer.Instance);
        Assert.Equal(expected, string.Join(' ', blocks.SelectMany(block => block.Instructions.Index()
            .Where(item => !left.Contains(item.Item.Instruction)).Select(item => $"{block.Id}:{item.Index}"))));
        if (expected.Length == 0)
            Assert.True(ReferenceEquals(blocks, result), "The blocks changed.");
    }

    /// <summary>Forgets the oldest places, but never what makes it wrong to remove a store.</summary>
    private static void ManyPlaces()
    {
        var count = 200;
        var fill = Enumerable.Range(0, count).Select(index => Store(20, 16 + 4 * index, index % 2 == 0 ? 1 : 10));
        var zeros = string.Join(' ', Enumerable.Range(0, count).Where(index => index % 2 != 0).Select(index => $"0:{index + 1}"));
        AssertRemoved(zeros, Block(0, [], new MirReturn([]), [new MirAllocateArray(20, 1, 2), .. fill]));

        // Too many others are in between.
        var others = Enumerable.Range(1, count).Select(index => Store(0, 16 + 4 * index, 1));
        AssertRemoved("", Block(0, [], new MirReturn([]), [Store(0, 16, 1), .. others, Store(0, 16, 2)]));
    }

    private static void UsedByCompiler()
    {
        var assembly = AvaCompiler.CompileToAssembly(
            "class C { public int A; } class Program { static C F(int n) { if (n > 50) { return F(n - 1); } var c = new C(); c.A = 0; c.A = 5; c.A = 7; c.A = 7; return c; } static int Main() => F(60).A; }");
        Assert.Equal(1, Regex.Count(assembly[assembly.IndexOf("\nAva_Program_F:", StringComparison.Ordinal)..].Split(".size")[0], @"mov DWORD PTR \[\w+ ?\+ ?16\]"));
    }
}
