using static Ava.Compiler.Tests.OptimizerTests;

namespace Ava.Compiler.Tests;

internal static class RangeChecksTests
{
    private const ulong MinusOne = ulong.MaxValue;

    private static readonly Optimizer.Context Context = new(new HashSet<int>(), 2);

    /// <summary>The length of the array in value 0.</summary>
    private static readonly MirAddress Length = new(0, null, 1, ArrayType.LengthOffset);

    // In these, values 0 and 1 are parameters. Value 0 is an array if its length is loaded.
    public static readonly (string Name, Action Body)[] All =
    [
        ("range checks: loop up to a length", () => AssertLoop("", Constant(2, 0), Less(5, 3, 4), Check(3, 4), Add(6, 3, 7))),
        ("range checks: a length that is loaded again in the loop", () => AssertLoop("", Constant(2, 0), Less(5, 3, 4), LoadLength(8), Check(3, 8), Add(6, 3, 7))),
        ("range checks: unsigned loop", () => AssertLoop("", Constant(2, 0, ScalarType.UInt), Less(5, 3, 4, ScalarType.UInt), Check(3, 4), Add(6, 3, 7, ScalarType.UInt))),
        ("range checks: a loop that starts at 1", () => AssertLoop("", Constant(2, 1), Less(5, 3, 4), Check(3, 4), Add(6, 3, 7))),
        ("range checks: a loop that starts below 0", () => AssertLoop("check 3 4", Constant(2, MinusOne), Less(5, 3, 4), Check(3, 4), Add(6, 3, 7))),
        ("range checks: a loop that starts anywhere", () => AssertLoop("check 1 4", Constant(2, 0), Less(5, 3, 4), Check(1, 4), Add(6, 3, 7))),
        ("range checks: a loop that goes one too far", () => AssertLoop(
            "check 3 4", Constant(2, 0), Binary(5, MirBinaryOperator.LessEqual, 3, 4), Check(3, 4), Add(6, 3, 7))),
        ("range checks: an inclusive limit", () => AssertLoop("6=Add", Constant(2, 0), Binary(5, MirBinaryOperator.LessEqual, 3, 4), Check(3, 4, isInclusive: true), Add(6, 3, 7))),
        ("range checks: a loop over the other side of the branch", () => AssertLoop(
            "check 3 4", Constant(2, 0), Binary(5, MirBinaryOperator.GreaterEqual, 3, 4), Check(3, 4), Add(6, 3, 7))),

        // The check of each round shows that the next index is at most the length.
        ("range checks: a loop until the length", () => AssertLoop("", Constant(2, 0), Binary(5, MirBinaryOperator.NotEqual, 3, 4), Check(3, 4), Add(6, 3, 7))),
        ("range checks: a loop from 1 until the length", () => AssertLoop("check 3 4", Constant(2, 1), Binary(5, MirBinaryOperator.NotEqual, 3, 4), Check(3, 4), Add(6, 3, 7))),

        // From 2147483646, the next one is negative.
        ("range checks: steps that wrap around", () => AssertLoop(
            "check 3 4", Constant(2, 0), Binary(5, MirBinaryOperator.NotEqual, 3, 1), Constant(9, 2), Less(10, 3, 4), Check(3, 4), Add(6, 3, 9, isUnchecked: true))),
        ("range checks: steps of 2", () => AssertLoop(
            "6=Add", Constant(2, 0), Less(5, 3, 4), Constant(9, 2), Check(3, 4), Add(6, 3, 9))),
        ("range checks: unchecked steps of 2", () => AssertLoop(
            "check 3 4", Constant(2, 0), Less(5, 3, 4), Constant(9, 2), Check(3, 4), Add(6, 3, 9, isUnchecked: true))),
        ("range checks: unchecked steps of 1 cannot wrap below the limit", () => AssertLoop(
            "", Constant(2, 0), Less(5, 3, 4), Check(3, 4), Add(6, 3, 7, isUnchecked: true))),
        ("range checks: steps by an unknown number", () => AssertLoop("check 3 4, 6=Add", Constant(2, 0), Less(5, 3, 4), Check(3, 4), Add(6, 3, 1))),
        ("range checks: an index after the step", () => AssertLoop("check 6 4", Constant(2, 0), Less(5, 3, 4), Add(6, 3, 7), Check(6, 4))),
        ("range checks: an array of the loop itself", () => AssertLoop(
            "check 3 9", Constant(2, 0), Less(5, 3, 4),
            new MirLoad(8, new MirAddress(0, null, 1, 16), ScalarType.Reference),
            new MirLoad(9, new MirAddress(8, null, 1, ArrayType.LengthOffset), ScalarType.Int, MirMemory.Fixed),
            Check(3, 9), Add(6, 3, 7))),
        ("range checks: a limit that is not fixed", () => AssertLoop(
            "check 3 9", Constant(2, 0), Less(5, 3, 4), new MirLoad(9, Length, ScalarType.Int), Check(3, 9), Add(6, 3, 7))),

        ("range checks: count down", () => AssertCountDown("", MirBinaryOperator.GreaterEqual, 1)),
        ("range checks: count down too far", () => AssertCountDown("check 5 2", MirBinaryOperator.GreaterEqual, 0, limit: MinusOne - 1)),
        ("range checks: count down from the length", () => AssertCountDown("check 5 2", MirBinaryOperator.GreaterEqual, 0)),
        ("range checks: a limit that changes in the loop", ChangingLimit),
        ("range checks: nested loops", NestedLoops),
        ("range checks: an inner loop that starts higher each time", GrowingStart),
        ("range checks: a pair swapped in each round", SwappedPhis),
        ("range checks: a condition about the last round", ConditionOfLastRound),
        ("range checks: a loop with two entries", TwoEntries),

        Straight("a second check", "check 1 0", Check(1, 0), Check(1, 0)),
        Straight("a wider second check", "check 1 0", Check(1, 0), Check(1, 0, isInclusive: true)),
        Straight("a narrower second check", "check 1 0, check 1 0", Check(1, 0, isInclusive: true), Check(1, 0)),
        Straight("a smaller constant", "check 2 0", Constant(2, 7), Constant(3, 6), Constant(4, 0), Check(2, 0), Check(3, 0), Check(4, 0)),
        Straight("a larger constant", "check 2 0, check 3 0", Constant(2, 7), Constant(3, 8), Check(2, 0), Check(3, 0)),
        Straight("a negative constant", "check 2 0, check 3 0", Constant(2, 7), Constant(3, MinusOne), Check(2, 0), Check(3, 0)),
        Straight("another index", "check 1 0, check 0 1", Check(1, 0), Check(0, 1)),
        Straight("a check of the other size", "check 1 0, check 4 5",
            Check(1, 0), Convert(4, 1, ScalarType.Int, ScalarType.Long), Convert(5, 1, ScalarType.Int, ScalarType.Long), Check(4, 5, type: ScalarType.Long)),
        Straight("a long index", "check 4 3", new MirLoad(2, Length, ScalarType.Int, MirMemory.Fixed), Convert(3, 2, ScalarType.Int, ScalarType.Long),
            new MirLoad(4, new MirAddress(0, null, 1, 24), ScalarType.Long),
            Check(4, 3, type: ScalarType.Long), Convert(5, 4, ScalarType.Long, ScalarType.Int), Check(5, 2)),
        Straight("a truncated index", "check 1 2",
            new MirLoad(2, Length, ScalarType.Int, MirMemory.Fixed), new MirLoad(3, new MirAddress(0, null, 1, 24), ScalarType.Long),
            Convert(4, 3, ScalarType.Long, ScalarType.Int, isUnchecked: true), Constant(5, 3), Check(1, 2), Check(1, 2)),
        Straight("a created array", "check 5 4", Constant(2, 8, ScalarType.Long), new MirAllocateArray(3, 2, 2),
            new MirLoad(4, new MirAddress(3, null, 1, ArrayType.LengthOffset), ScalarType.Int, MirMemory.Fixed), Constant(5, 8), Constant(6, 7), Check(6, 4), Check(5, 4)),
        Straight("a masked index", "check 7 5", Constant(2, 8, ScalarType.Long), new MirAllocateArray(4, 2, 2),
            new MirLoad(5, new MirAddress(4, null, 1, ArrayType.LengthOffset), ScalarType.Int, MirMemory.Fixed), Constant(3, 7), Constant(8, 15),
            Binary(6, MirBinaryOperator.And, 1, 3), Check(6, 5), Binary(7, MirBinaryOperator.And, 1, 8), Check(7, 5)),
        Straight("a remainder", "4=positive, check 4 2", new MirLoad(2, Length, ScalarType.Int, MirMemory.Fixed),
            Binary(3, MirBinaryOperator.Remainder, 1, 2, ScalarType.UInt), Check(3, 2), Binary(4, MirBinaryOperator.Remainder, 1, 2), Check(4, 2)),

        // The same register is a large number for one instruction and a negative one for the other.
        Straight("unsigned remainder", "4=positive, 3=Convert", Constant(2, 0x80000001, ScalarType.UInt),
            Binary(4, MirBinaryOperator.Remainder, 1, 2, ScalarType.UInt), Convert(3, 4, ScalarType.UInt, ScalarType.Int)),
        Straight("a shift count", "", Constant(2, 32), Constant(3, 31), Binary(4, MirBinaryOperator.And, 1, 3),
            new MirBoundsCheck(4, 2, ScalarType.Int, IsInclusive: false, PanicKind.ShiftCount)),
        Straight("a limit that is not a length can be negative", "check 1 0, check 2 0", Constant(2, 0),
            Check(1, 0) with { Kind = PanicKind.Overflow }, Check(2, 0) with { Kind = PanicKind.ShiftCount }),
        Straight("a constant that another type uses", "", Constant(2, MinusOne), Constant(3, 0x7FFFFFFF),
            Binary(4, MirBinaryOperator.And, 1, 3), new MirBoundsCheck(4, 2, ScalarType.UInt, IsInclusive: false, PanicKind.Overflow)),
        Straight("a character without surrogates", "",
            Constant(2, 9), Binary(3, MirBinaryOperator.And, 1, 2), Constant(4, 48), Add(5, 3, 4), Convert(6, 5, ScalarType.Int, ScalarType.Char),
            Constant(7, 0xE000, ScalarType.UInt), Binary(8, MirBinaryOperator.Subtract, 6, 7, ScalarType.UInt, isUnchecked: true),
            Constant(9, uint.MaxValue - 0x7FF, ScalarType.UInt), new MirBoundsCheck(8, 9, ScalarType.UInt, IsInclusive: false, PanicKind.Overflow)),
        Straight("a character that may be a surrogate", "6=Convert, check 8 9",
            Convert(6, 1, ScalarType.Int, ScalarType.Char),
            Constant(7, 0xE000, ScalarType.UInt), Binary(8, MirBinaryOperator.Subtract, 6, 7, ScalarType.UInt, isUnchecked: true),
            Constant(9, uint.MaxValue - 0x7FF, ScalarType.UInt), new MirBoundsCheck(8, 9, ScalarType.UInt, IsInclusive: false, PanicKind.Overflow)),

        Straight("arithmetic with small numbers", "3=positive",
            Constant(2, 1000), Binary(3, MirBinaryOperator.Remainder, 1, 2), Add(4, 3, 3), Binary(5, MirBinaryOperator.Multiply, 4, 2),
            Binary(6, MirBinaryOperator.Subtract, 5, 3), new MirUnary(7, MirUnaryOperator.Negate, 6, ScalarType.Int)),
        Straight("arithmetic at the limits", "", Constant(2, int.MaxValue), Constant(3, 1), Binary(4, MirBinaryOperator.And, 1, 2),
            Binary(5, MirBinaryOperator.Subtract, 3, 4), new MirUnary(6, MirUnaryOperator.Negate, 4, ScalarType.Int), Binary(7, MirBinaryOperator.Subtract, 6, 3)),
        Straight("arithmetic past the limits", "5=Add, 6=Subtract, 8=Multiply", Constant(2, int.MaxValue), Constant(3, 1), Binary(4, MirBinaryOperator.And, 1, 2),
            Add(5, 4, 3), Binary(6, MirBinaryOperator.Subtract, 3, 1), Constant(7, 2), Binary(8, MirBinaryOperator.Multiply, 4, 7)),
        Straight("arithmetic without signs", "4=Subtract", Constant(2, 255, ScalarType.UInt), Binary(3, MirBinaryOperator.And, 1, 2, ScalarType.UInt),
            Binary(4, MirBinaryOperator.Subtract, 3, 2, ScalarType.UInt), Binary(5, MirBinaryOperator.Subtract, 2, 3, ScalarType.UInt)),
        Straight("a product of large ulongs", "4=Multiply", new MirLoad(2, new MirAddress(0, null, 1, 16), ScalarType.ULong),
            new MirLoad(3, new MirAddress(0, null, 1, 24), ScalarType.ULong), Binary(4, MirBinaryOperator.Multiply, 2, 3, ScalarType.ULong)),
        Straight("arithmetic that wraps around", "6=Negate, check 4 7, check 9 5, check 9 1", Constant(2, int.MaxValue), Constant(3, 1), Binary(4, MirBinaryOperator.And, 1, 2),
            Add(5, 4, 3, isUnchecked: true), new MirUnary(6, MirUnaryOperator.Negate, 5, ScalarType.Int),
            Add(7, 4, 4, isUnchecked: true), Check(4, 7, isInclusive: true),
            Binary(9, MirBinaryOperator.Subtract, 1, 4, isUnchecked: true), Check(9, 5), Check(9, 1, isInclusive: true)),
        ("range checks: divisors that are positive in a loop", () => AssertLoop(
            "8=positive, 9=positive", Constant(2, 1), Less(5, 3, 4), Binary(8, MirBinaryOperator.Divide, 1, 3), Binary(9, MirBinaryOperator.Remainder, 1, 3), Add(6, 3, 7))),
        ("range checks: a divisor that can be 0", () => AssertLoop(
            "", Constant(2, 0), Less(5, 3, 4), Binary(8, MirBinaryOperator.Divide, 1, 3), Binary(9, MirBinaryOperator.Remainder, 1, 3), Add(6, 3, 7))),

        // Such a division can move out of the loop, to where nothing is known about the divisor.
        ("range checks: an unsigned division", () => AssertLoop(
            "9=positive", Constant(2, 1, ScalarType.UInt), Less(5, 3, 4, ScalarType.UInt), Binary(8, MirBinaryOperator.Divide, 1, 3, ScalarType.UInt),
            Binary(9, MirBinaryOperator.Remainder, 1, 3, ScalarType.UInt), Add(6, 3, 7, ScalarType.UInt))),
        ("range checks: a division that only runs if the divisor is not 0", () => Program.AssertProgram("",
            "static uint F(uint[] a, uint d, int n) { var sum = 0u; for (var i = 0; i < n; i++) { if (d > 0) { sum = sum + a[0] / d + a[0] % d; } } return sum; } " +
            "static int G(int[] a, int d, int n) { var sum = 0; for (var i = 0; i < n; i++) { if (d > 0) { sum = sum + a[0] / d + a[0] % d; } } return sum; } " +
            "static int Main() { var a = new uint[] { 9u }; var b = new int[] { 9 }; return (int)(F(a, 0u, 3) + F(a, 2u, 3)) + G(b, 0, 3) + G(b, 2, 3) + G(b, -1, 3) + 12; }", 42)),
        Straight("a remainder by a negative number", "6=Add", Constant(2, MinusOne - 7), Binary(3, MirBinaryOperator.Remainder, 1, 2),
            Constant(4, int.MaxValue - 7), Add(5, 3, 4), Constant(7, int.MaxValue - 6), Add(6, 3, 7)),
        Straight("a shift by more than the size", "6=Add", Constant(2, 1000), Constant(3, 32), Binary(4, MirBinaryOperator.ShiftRight, 2, 3, isUnchecked: true),
            Constant(5, int.MaxValue - 999), Add(6, 4, 5)),
        Straight("the negated minimum", "2=Negate", new MirUnary(2, MirUnaryOperator.Negate, 1, ScalarType.Int), new MirUnary(3, MirUnaryOperator.Negate, 2, ScalarType.Int)),
        Straight("a second addition", "3=Add", Constant(2, 5), Add(3, 1, 2), Add(4, 1, 2)),
        Straight("conversions", "7=Convert, 8=Convert", Constant(2, 255), Constant(3, 256), Binary(4, MirBinaryOperator.And, 1, 2),
            Convert(5, 4, ScalarType.Int, ScalarType.Byte), Convert(6, 4, ScalarType.Int, ScalarType.UInt),
            Convert(7, 1, ScalarType.Int, ScalarType.UInt), Convert(8, 4, ScalarType.Int, ScalarType.SByte), Convert(9, 7, ScalarType.UInt, ScalarType.Int)),
        Straight("the unused bits of a truncated number", "4=Convert", Convert(2, 1, ScalarType.Int, ScalarType.Byte, isUnchecked: true),
            Convert(3, 2, ScalarType.Byte, ScalarType.Short), Convert(4, 2, ScalarType.Byte, ScalarType.SByte)),

        ("range checks: what only one way shows", () => AssertResult(
            "check 1 0, check 1 0", Block(0, [], new MirBranch(2, 1, 2), Less(2, 1, 0)), Block(1, [0], new MirGoto(2), Check(1, 0)), Block(2, [0, 1], new MirReturn([]), Check(1, 0)))),
        ("range checks: what only one of two ways shows about a small index", () => AssertResult(
            "check 4 0", Block(0, [], new MirBranch(2, 2, 1), Constant(3, 7), Binary(4, MirBinaryOperator.And, 1, 3), Less(2, 4, 0)),
            Block(1, [0], new MirGoto(2), new MirSafepoint()), Block(2, [0, 1], new MirReturn([]), Check(4, 0)))),
        ("range checks: both conditions of an 'and'", () => AssertResult("", And(isTrue: true))),
        ("range checks: the other side of an 'and'", () => AssertResult("check 1 3", And(isTrue: false))),
        ("range checks: its own result does not change again", RunsAgain),
        ("range checks: a function without checks", () =>
        {
            MirBasicBlock[] blocks = [Block(0, [], new MirReturn([]), new MirSafepoint())];
            Assert.True(ReferenceEquals(blocks, RangeChecks.Run(blocks, Context)), "The blocks changed.");
        }),
        ("range checks: pauses stay", () =>
        {
            MirBasicBlock[] blocks = [Block(0, [], new MirBranch(1, 1, 2), Check(1, 0), Check(1, 0)), Block(1, [0], new MirGoto(2)), Block(2, [0, 1], new MirReturn([]), Check(1, 0))];
            var context = Context with { Pauses = new HashSet<int> { 1 } };
            var result = RangeChecks.Run(blocks, context);
            Assert.Equal("", MirVerifier.FindProblem(result, context) ?? "");
            Assert.Equal("check 1 0", Describe(result));
        }),
        ("range checks: a long function", LongFunction),
        ("range checks: random code", () => RandomMir.Compare(1, 1500)),

        Panics("a loop that goes one too far", "var a = new int[F(3)]; for (var i = 0; i <= a.Length; i++) { a[i] = i; }", "index out of range"),
        Panics("a loop that counts down too far", "var a = new int[F(3)]; for (var i = a.Length - 1; i >= -1; i--) { a[i] = i; }", "index out of range"),
        Panics("a loop from the length", "var a = new int[F(3)]; for (var i = a.Length; i >= 0; i--) { a[i] = i; }", "index out of range"),
        Panics("the neighbor", "var a = new int[F(3)]; for (var i = 0; i < a.Length; i++) { a[i + 1] = i; }", "index out of range"),
        Panics("another array", "var a = new int[F(3)]; var b = new int[F(2)]; for (var i = 0; i < a.Length; i++) { b[i] = i; }", "index out of range"),
        Panics("an array that the loop replaces", "var a = new int[F(3)]; var n = a.Length; for (var i = 0; i < n; i++) { a[i] = i; a = new int[F(1)]; }", "index out of range"),
        Panics("a sum in a loop", "var sum = 1; for (var i = 0; i < F(100); i++) { sum = sum * 2 + i; }", "integer overflow"),
        Panics("large steps", "for (var i = 1; i < F(2147483647); i += F(2000000000)) { }", "integer overflow"),
        Panics("an index of a table", "var a = new int[F(1599)]; for (var y = 0; y < 40; y++) { for (var x = 0; x < 40; x++) { a[y * 40 + x] = x; } }", "index out of range"),
        Panics("the wrong side of an 'or'", "var a = new int[F(3)]; var i = F(3); if (i < 0 || i >= a.Length) { a[i] = 1; }", "index out of range"),
        Panics("a slice", "var a = new int[F(5)]; var s = a[1..4]; for (var i = 0; i < a.Length; i++) { s[i] = i; }", "index out of range"),
        Panics("a long index", "var a = new int[F(5)]; for (var i = 0L; i <= F(5); i++) { a[i] = 1; }", "index out of range"),
        ("range checks: loops", () => Program.AssertProgram("", """
            static int F(int x) => x;
            static int Main()
            {
                var a = new int[F(20)];
                for (var i = 0; i < a.Length; i++) { a[i] = i; }
                var sum = 0;
                for (var i = a.Length - 1; i >= 0; i--) { sum += a[i]; }
                for (var i = 0; i + 1 < a.Length; i++) { sum += a[i + 1] - a[i]; }
                foreach (var x in a[5..10]) { sum -= x; }
                var i2 = 0;
                while (i2 < a.Length && a[i2] < 3) { i2++; }
                return sum - 132 - i2 + 3 - 0;
            }
            """, 42)),
    ];

    private static (string, Action) Straight(string name, string left, params MirInstruction[] instructions) =>
        ($"range checks: {name}", () => AssertResult(left, Block(0, [], new MirReturn([]), instructions)));

    private static (string, Action) Panics(string name, string body, string message) => ($"range checks: {name} panics", () =>
        Program.AssertProgramPanic("", $"static int F(int x) => x; static int Main() {{ {body} return 42; }}", message));

    private static MirConstant Constant(int destination, ulong value, ScalarType type = ScalarType.Int) => new(destination, value, type);

    private static MirBinary Binary(
        int destination, MirBinaryOperator operation, int left, int right, ScalarType type = ScalarType.Int, bool isUnchecked = false) =>
        new(destination, operation, left, right, type, isUnchecked);

    private static MirBinary Add(int destination, int left, int right, ScalarType type = ScalarType.Int, bool isUnchecked = false) =>
        Binary(destination, MirBinaryOperator.Add, left, right, type, isUnchecked);

    private static MirBinary Less(int destination, int left, int right, ScalarType type = ScalarType.Int) =>
        Binary(destination, MirBinaryOperator.Less, left, right, type);

    private static MirBoundsCheck Check(int index, int limit, bool isInclusive = false, ScalarType type = ScalarType.Int) =>
        new(index, limit, type, isInclusive);

    private static MirConversion Convert(int destination, int operand, ScalarType source, ScalarType target, bool isUnchecked = false) =>
        new(destination, operand, source, target, isUnchecked);

    private static MirLoad LoadLength(int destination) => new(destination, Length, ScalarType.Int, MirMemory.Fixed);

    private static MirPhi Phi(int destination, params (int Block, int Value)[] sources) =>
        new(destination, ScalarType.Int, sources.ToDictionary(source => source.Block, source => source.Value));

    /// <summary>
    /// A loop in which value 3 starts with value 2 and goes on with value 6, while the condition in value 5 is true.
    /// Value 4 is the length of the array, and value 7 is 1.
    /// </summary>
    private static void AssertLoop(string left, MirConstant start, MirBinary condition, params MirInstruction[] body) => AssertResult(
        left,
        Block(0, [], new MirGoto(1), start, Constant(7, 1)),
        Block(1, [0, 2], new MirBranch(5, 2, 3), LoadLength(4), condition) with { Phis = [Phi(3, (0, 2), (2, 6)) with { Type = start.Type }] },
        Block(2, [1], new MirGoto(1), body),
        Block(3, [1], new MirReturn([])));

    /// <summary>A loop that starts with the length of an array minus a number and goes down to a limit.</summary>
    private static void AssertCountDown(string left, MirBinaryOperator condition, ulong distance, ulong limit = 0) => AssertResult(
        left,
        Block(0, [], new MirGoto(1), LoadLength(2), Constant(3, distance), Binary(4, MirBinaryOperator.Subtract, 2, 3), Constant(6, limit), Constant(9, 1)),
        Block(1, [0, 2], new MirBranch(7, 2, 3), Binary(7, condition, 5, 6)) with { Phis = [Phi(5, (0, 4), (2, 8))] },
        Block(2, [1], new MirGoto(1), Check(5, 2), Binary(8, MirBinaryOperator.Subtract, 5, 9)),
        Block(3, [1], new MirReturn([])));

    /// <summary>The next index is below the old limit, but the new one can be 0.</summary>
    private static void ChangingLimit() => AssertResult(
        "check 3 4",
        Block(0, [], new MirGoto(1), Constant(2, 0), Constant(7, 1), Constant(9, 10)),
        Block(1, [0, 1], new MirBranch(5, 1, 2), Check(3, 4, isInclusive: true), Add(6, 3, 7), Less(5, 6, 4), Binary(8, MirBinaryOperator.And, 4, 1))
            with { Phis = [Phi(3, (0, 2), (1, 6)), Phi(4, (0, 9), (1, 8))] },
        Block(2, [1], new MirReturn([])));

    /// <summary>The index is 'row * 40 + column' in an array of 1600. One more would be too much.</summary>
    private static void NestedLoops() => AssertResult(
        "check 15 5",
        Block(0, [], new MirGoto(1), Constant(2, 0), Constant(3, 40), Constant(4, 1600, ScalarType.Long), Constant(6, 1),
            new MirAllocateArray(7, 4, 4), new MirLoad(5, new MirAddress(7, null, 1, ArrayType.LengthOffset), ScalarType.Int, MirMemory.Fixed)),
        Block(1, [0, 4], new MirBranch(9, 2, 5), Less(9, 8, 3)) with { Phis = [Phi(8, (0, 2), (4, 16))] },
        Block(2, [1, 3], new MirBranch(11, 3, 4), Less(11, 10, 3)) with { Phis = [Phi(10, (1, 2), (3, 14))] },
        Block(3, [2], new MirGoto(2), Binary(12, MirBinaryOperator.Multiply, 8, 3), Add(13, 12, 10), Check(13, 5), Add(14, 10, 6), Add(15, 13, 6), Check(15, 5)),
        Block(4, [2], new MirGoto(1), Add(16, 8, 6)),
        Block(5, [1], new MirReturn([])));

    /// <summary>The inner loop goes down from the length the first time, and then from one more each time.</summary>
    private static void GrowingStart() => AssertResult(
        "check 5 4, 8=Add",
        Block(0, [], new MirGoto(1), Constant(2, 0), Constant(7, 1), LoadLength(4)),
        Block(1, [0, 4], new MirGoto(2)) with { Phis = [Phi(3, (0, 4), (4, 8))] },
        Block(2, [1, 3], new MirBranch(6, 3, 4), Binary(6, MirBinaryOperator.GreaterEqual, 5, 2)) with { Phis = [Phi(5, (1, 3), (3, 9))] },
        Block(3, [2], new MirGoto(2), Check(5, 4, isInclusive: true), Binary(9, MirBinaryOperator.Subtract, 5, 7)),
        Block(4, [2], new MirBranch(1, 1, 5), Add(8, 3, 7)),
        Block(5, [4], new MirReturn([])));

    /// <summary>Phis get their values at the same time, so what is known about one does not hold for its old value.</summary>
    private static void SwappedPhis() => AssertResult(
        "check 4 5",
        Block(0, [], new MirGoto(1), Constant(2, 0), Constant(3, 10)),
        Block(1, [0, 1], new MirBranch(1, 1, 2), Check(4, 5)) with { Phis = [Phi(4, (0, 2), (1, 5)), Phi(5, (0, 3), (1, 4))] },
        Block(2, [1], new MirReturn([])));

    /// <summary>The condition is that of the index in the round before, which block 5 does not have any more.</summary>
    private static void ConditionOfLastRound() => AssertResult(
        "7=Add, check 5 6",
        Block(0, [], new MirGoto(1), Constant(2, 0), Constant(3, 0, ScalarType.Bool), Constant(4, 1), LoadLength(6)),
        Block(1, [0, 2], new MirBranch(1, 3, 2)) with { Phis = [Phi(5, (0, 2), (2, 7)), Phi(8, (0, 3), (2, 9)) with { Type = ScalarType.Bool }] },
        Block(2, [1], new MirGoto(1), Less(9, 5, 6), Add(7, 5, 4)),
        Block(3, [1], new MirBranch(8, 4, 5)),
        Block(4, [3], new MirReturn([]), Check(5, 6)),
        Block(5, [3], new MirReturn([])));

    private static void TwoEntries() => AssertResult(
        "check 4 6, 5=Add",
        Block(0, [], new MirBranch(1, 1, 2), Constant(2, 0), Constant(3, 1), LoadLength(6)),
        Block(1, [0, 2], new MirBranch(7, 2, 3), Check(4, 6), Less(7, 4, 6)) with { Phis = [Phi(4, (0, 2), (2, 5))] },
        Block(2, [0, 1], new MirGoto(1), Add(5, 8, 3)) with { Phis = [Phi(8, (0, 1), (1, 4))] },
        Block(3, [1], new MirReturn([])));

    /// <summary>What 'i >= 0 && i &lt; length' becomes, with a check of the index after it.</summary>
    private static MirBasicBlock[] And(bool isTrue) =>
    [
        Block(0, [], new MirBranch(5, 1, 2), Constant(4, 0), Binary(5, MirBinaryOperator.GreaterEqual, 1, 4)),
        Block(1, [0], new MirGoto(3), LoadLength(6), Less(7, 1, 6)),
        Block(2, [0], new MirGoto(3), Constant(8, 0, ScalarType.Bool)),
        Block(3, [1, 2], isTrue ? new MirBranch(9, 4, 5) : new MirBranch(9, 5, 4)) with { Phis = [Phi(9, (1, 7), (2, 8)) with { Type = ScalarType.Bool }] },
        Block(4, [3], new MirReturn([]), LoadLength(3), Check(1, 3)),
        Block(5, [3], new MirReturn([])),
    ];

    private static void RunsAgain()
    {
        MirBasicBlock[] blocks =
        [
            Block(0, [], new MirGoto(1), Constant(2, 0), Constant(7, 1)),
            Block(1, [0, 2], new MirBranch(5, 2, 3), LoadLength(4), Less(5, 3, 4)) with { Phis = [Phi(3, (0, 2), (2, 6))] },
            Block(2, [1], new MirGoto(1), Check(3, 4), Check(1, 4), Add(6, 3, 7)),
            Block(3, [1], new MirReturn([])),
        ];
        var once = Run(blocks);
        Assert.Equal("check 1 4", Describe(once));
        Assert.Equal("check 1 4", Describe(Run(once)));
    }

    /// <summary>Thousands of blocks in a row, each inside the one before it, and a loop around the last one.</summary>
    private static void LongFunction()
    {
        const int Count = 5000;
        var blocks = new List<MirBasicBlock> { Block(0, [], new MirGoto(2), Constant(2, 0), Constant(3, 1), LoadLength(4)), Block(1, [], new MirReturn([])) };
        for (var id = 2; id < Count; id++)
            blocks.Add(Block(id, [id == 2 ? 0 : id - 1], new MirBranch(id + 10, id + 1, 1), Less(id + 10, 1, 4)));
        blocks.Add(Block(Count, [Count - 1, Count], new MirBranch(9, Count, 1), Add(6, 5, 3), Check(5, 4), Less(9, 6, 4)) with { Phis = [Phi(5, (Count - 1, 2), (Count, 6))] });
        blocks[1] = blocks[1] with { Predecessors = [.. Enumerable.Range(2, Count - 1)] };

        // The array may be empty, so the first check stays, and the others are the same instruction.
        Assert.Equal("check 5 4", Describe(Run(blocks)));
    }

    private static IReadOnlyList<MirBasicBlock> Run(IReadOnlyList<MirBasicBlock> blocks)
    {
        Assert.Equal("", MirVerifier.FindProblem(blocks, Context) ?? "");
        var result = RangeChecks.Run(blocks, Context);
        Assert.Equal("", MirVerifier.FindProblem(result, Context) ?? "");
        return result;
    }

    private static void AssertResult(string expected, params MirBasicBlock[] blocks) => Assert.Equal(expected, Describe(Run(blocks)));

    /// <summary>The checks that are left. Those that never panic, such as conversions to larger types, do not count.</summary>
    private static string Describe(IReadOnlyList<MirBasicBlock> blocks) => string.Join(", ", blocks
        .SelectMany(block => block.Instructions)
        .Select(located => located.Instruction switch
        {
            MirBoundsCheck check => $"check {check.Index} {check.Limit}",
            MirUnary { Operator: MirUnaryOperator.Negate, IsUnchecked: false } unary => $"{unary.Destination}=Negate",
            MirBinary { Operator: MirBinaryOperator.Add or MirBinaryOperator.Subtract or MirBinaryOperator.Multiply, IsUnchecked: false } binary =>
                $"{binary.Destination}={binary.Operator}",
            MirBinary { Operator: MirBinaryOperator.Divide or MirBinaryOperator.Remainder, IsUnchecked: true } binary => $"{binary.Destination}=positive",
            MirConversion { IsUnchecked: false } conversion when CanPanic(conversion) => $"{conversion.Destination}=Convert",
            _ => null,
        })
        .OfType<string>());

    private static bool CanPanic(MirConversion conversion)
    {
        var (source, target) = (conversion.SourceType.IntegerRange(), conversion.TargetType.IntegerRange());
        return source.Minimum < target.Minimum || source.Maximum > target.Maximum;
    }
}
