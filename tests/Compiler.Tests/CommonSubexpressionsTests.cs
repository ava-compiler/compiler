using static Ava.Compiler.Tests.OptimizerTests;

namespace Ava.Compiler.Tests;

internal static class CommonSubexpressionsTests
{
    // In these, values 0 and 1 are ints, and 2 and 3 are references.
    public static readonly (string Name, Action Body)[] All =
    [
        Leaves("the same calculation", "4 5 7", Add(4, 0, 1), Not(5, 4), Add(6, 0, 1), Not(7, 0)),
        Leaves("a calculation with a result that was known", "4 5", Add(4, 0, 1), Not(5, 4), Add(6, 0, 1), Not(7, 6)),
        Leaves("swapped operands", "4 6 7", Add(4, 0, 1), Add(5, 1, 0), Subtract(6, 0, 1), Subtract(7, 1, 0)),
        Leaves("swapped floating-point operands", "4 5", Add(4, 0, 1) with { OperandType = ScalarType.Double }, Add(5, 1, 0) with { OperandType = ScalarType.Double }),
        Leaves("equal constants", "6", Constant(4, 7), Constant(5, 7), Add(6, 0, 4), Add(7, 0, 5)),
        Leaves("other types", "4 5", Add(4, 0, 1), Add(5, 0, 1) with { OperandType = ScalarType.UInt }),
        Leaves("a check that passed makes one without it useless", "4", Add(4, 0, 1), Add(5, 0, 1) with { IsUnchecked = true }),
        Leaves("a check after a calculation without it", "4 5", Add(4, 0, 1) with { IsUnchecked = true }, Add(5, 0, 1)),
        Leaves("the same bounds check", "check check", Check(0, 1), Check(0, 1), Check(1, 0)),
        Leaves("an inclusive bounds check", "check check", Check(0, 1) with { IsInclusive = true }, Check(0, 1)),

        Leaves("loads", "4", Load(4, 2, 0), Load(5, 2, 0)),
        Leaves("loads of other places", "4 5 6 7", Load(4, 2, 0), Load(5, 3, 0), Load(6, 2, 1), Load(7, 2, 0) with { Type = ScalarType.UInt }),
        Leaves("loads around a store", "4 store 5", Load(4, 2, 0), Store(3, 1, 0), Load(5, 2, 0)),
        Leaves("loads around a store of a reference", "4 store", Load(4, 2, 0), Store(3, 1, 2) with { Type = ScalarType.Reference }, Load(5, 2, 0)),
        Leaves("loads around a static store", "4 store", Load(4, 2, 0), Store(3, 1, 0) with { IsStatic = true, Memory = MirMemory.Fixed }, Load(5, 2, 0)),
        Leaves("loads around a call", "4 call 5", Load(4, 2, 0), Call(), Load(5, 2, 0)),
        Leaves("loads around a safepoint", "4 MirSafepoint", Load(4, 2, 0), new MirSafepoint(), Load(5, 2, 0)),
        Leaves("fixed loads around a call", "4 store call", Load(4, 2, 0) with { Memory = MirMemory.Fixed }, Store(2, 0, 0), Call(), Load(5, 2, 0) with { Memory = MirMemory.Fixed }),
        Leaves("shared loads", "4 5", Load(4, 2, 0) with { Memory = MirMemory.Shared }, Load(5, 2, 0) with { Memory = MirMemory.Shared }),
        Leaves("loads around a shared load", "4 5 6", Load(4, 2, 0), Load(5, 3, 0) with { Memory = MirMemory.Shared }, Load(6, 2, 0)),
        Leaves("loads around a shared store", "4 store 5", Load(4, 2, 0), Store(3, 1, 0) with { Memory = MirMemory.Shared }, Load(5, 2, 0)),
        Leaves("a load of what was stored", "store 5", Store(2, 0, 1), Load(4, 2, 0), Not(5, 4)),
        Leaves("a load of what was stored before another store", "store store 4", Store(2, 0, 1), Store(3, 0, 1), Load(4, 2, 0)),
        Leaves("a load of another type than was stored", "store 4", Store(2, 0, 1), Load(4, 2, 0) with { Type = ScalarType.UInt }),

        ("common subexpressions: only one of two paths", () => AssertBlocks("| 4 | | 5",
            Block(0, [], new MirBranch(0, 1, 2)), Block(1, [0], new MirGoto(3), Add(4, 0, 1)), Block(2, [0], new MirGoto(3)), Block(3, [1, 2], new MirReturn([5]), Add(5, 0, 1)))),
        ("common subexpressions: a store on one of two paths", () => AssertBlocks("4 6 | store | | 5",
            Block(0, [], new MirBranch(0, 1, 2), Load(4, 2, 0), Load(6, 2, 0) with { Type = ScalarType.Reference }),
            Block(1, [0], new MirGoto(3), Store(3, 0, 1)),
            Block(2, [0], new MirGoto(3)),
            Block(3, [1, 2], new MirReturn([5]), Load(5, 2, 0), Load(7, 2, 0) with { Type = ScalarType.Reference }))),
        ("common subexpressions: a loop that stores", () => AssertBlocks("4 | 5 | store | 7",
            Block(0, [], new MirGoto(1), Load(4, 2, 0)),
            Block(1, [0, 2], new MirBranch(0, 2, 3), Load(5, 2, 0)),
            Block(2, [1], new MirGoto(1), Load(6, 2, 0), Store(3, 0, 1)),
            Block(3, [1], new MirReturn([7]), Load(8, 2, 0), Not(7, 8)))),
        ("common subexpressions: a loop that does not store", () => AssertBlocks("4 | | 7",
            Block(0, [], new MirGoto(1), Load(4, 2, 0)),
            Block(1, [0, 1], new MirBranch(0, 1, 2), Load(5, 2, 0)),
            Block(2, [1], new MirReturn([7]), Load(6, 2, 0), Not(7, 6)))),
        ("common subexpressions: a pause", () => AssertBlocks("4 5 | | 7",
            new HashSet<int> { 1 },
            Block(0, [], new MirBranch(0, 1, 2), Load(4, 2, 0), Add(5, 0, 1)),
            Block(1, [0], new MirGoto(2)),
            Block(2, [0, 1], new MirReturn([7]), Load(7, 2, 0), Add(8, 0, 1)))),

        Runs("fields of the same class", "class P { public int X; public int Y; public int Z; }",
            "static int F(P a, P b) { a.X = 1; a.Y = 2; b.X = 10; b.Y = a.X; a.Z = b.Z; return a.X + a.Y + b.X + b.Y; } static int Main() { var p = new P(); return F(p, p) * F(new P(), new P()) - 518; }", 42),
        Runs("elements of the same array", "",
            "static int F(int[] a, int[] b, int i, int j) { a[i] = 1; b[j] = 40; var x = a[i]; b[i] = 2; return x + a[i]; } static int Main() { var a = new int[3]; return F(a, a, 1, 1); }", 42),
        Runs("a struct in a class", "struct S { public int A; public int B; } class C { public S First; public S Second; }",
            "static int F(C c, C d) { c.First.B = 1; d.Second.A = 5; d.First = new S(); return c.First.B + c.Second.A; } static int Main() { var c = new C(); return F(c, c) + 37; }", 42),
        Runs("what a method changes", "class C { public int N; public void Add(int depth) { if (depth > 0) { Add(depth - 1); } N++; } }",
            "static int Main() { var c = new C(); c.N = 1; var before = c.N; c.Add(39); return before + c.N; }", 42),
        Runs("what another task changes", "class C { public int N; }",
            "static async Task Change(C c) { await Task.Delay(0); c.N = c.N + 41; } static async Task<int> Main() { var c = new C(); var before = c.N; await Change(c); return before + c.N + 1; }", 42),
        Runs("small numbers that are stored", "class C { public sbyte A; public byte B; }",
            "static int F(C c, int n) { unsafe { c.A = unchecked((sbyte)n); c.B = unchecked((byte)n); } return c.A + c.B; } static int Main() => F(new C(), 200) - 102;", 200 - 56 - 102),
    ];

    private static (string, Action) Leaves(string name, string expected, params MirInstruction[] instructions) => ($"common subexpressions: {name}", () =>
        AssertBlocks(expected, Block(0, [], new MirReturn([]), instructions)));

    private static (string, Action) Runs(string name, string types, string members, int expected) =>
        ($"common subexpressions: {name}", () => Program.AssertProgram(types, members, expected));

    internal static MirBinary Add(int destination, int left, int right) => new(destination, MirBinaryOperator.Add, left, right, ScalarType.Int);
    internal static MirBinary Subtract(int destination, int left, int right) => new(destination, MirBinaryOperator.Subtract, left, right, ScalarType.Int);
    internal static MirUnary Not(int destination, int operand) => new(destination, MirUnaryOperator.Not, operand, ScalarType.Int);
    internal static MirConstant Constant(int destination, ulong value) => new(destination, value, ScalarType.Int);
    internal static MirBoundsCheck Check(int index, int limit) => new(index, limit, ScalarType.Int, IsInclusive: false);
    internal static MirCall Call() => new([], "F", [], AvaType.Unit);

    /// <summary>Loads the element at an index.</summary>
    internal static MirLoad Load(int destination, int array, int index) => new(destination, new MirAddress(array, index, 4, ArrayType.ElementsOffset), ScalarType.Int);
    internal static MirStore Store(int array, int index, int value) => new(new MirAddress(array, index, 4, ArrayType.ElementsOffset), value, ScalarType.Int);

    private static void AssertBlocks(string expected, params MirBasicBlock[] blocks) => AssertBlocks(expected, new HashSet<int>(), blocks);

    private static void AssertBlocks(string expected, HashSet<int> pauses, params MirBasicBlock[] blocks) =>
        Assert.Equal(expected, Describe(CommonSubexpressions.Run, new Optimizer.Context(pauses, 4), blocks));

    /// <summary>Runs a pass and lists the instructions in each block by what they define, without constants.</summary>
    internal static string Describe(
        Func<IReadOnlyList<MirBasicBlock>, Optimizer.Context, IReadOnlyList<MirBasicBlock>> pass, Optimizer.Context context, MirBasicBlock[] blocks)
    {
        Assert.Equal("", MirVerifier.FindProblem(blocks, context) ?? "");
        var result = pass(blocks, context);
        Assert.Equal("", MirVerifier.FindProblem(result, context) ?? "");
        var text = string.Join(" | ", result.Select(block => string.Join(' ', block.Instructions
            .Select(located => located.Instruction)
            .Where(instruction => instruction is not MirConstant)
            .Select(instruction => instruction switch
            {
                MirStore => "store",
                MirBoundsCheck => "check",
                MirCall => "call",
                _ => MirValues.Definitions(instruction).Select(definition => definition.Value.ToString()).SingleOrDefault() ?? instruction.GetType().Name,
            }))));
        return string.Join(' ', text.Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }
}
