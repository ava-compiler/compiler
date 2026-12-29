using System.Text.RegularExpressions;
using static Ava.Compiler.Tests.OptimizerTests;
using static Ava.Compiler.Tests.Program;

namespace Ava.Compiler.Tests;

internal static class DevirtualizationTests
{
    private const string Shapes = """
        interface IThing { }
        interface IShape : IThing { int Area(); }
        class Square(int side) : IShape { int side = side; public int Area() => side * side; }
        class Box(int size) : IShape { int size = size; public int Area() => size; }
        struct Dot : IShape { public int N; public Dot(int n) { N = n; } public int Area() => N; }
        abstract class Animal : IThing { public abstract int Legs(); public virtual int Eyes() => 2; }
        class Dog : Animal { public override int Legs() => 4; }
        class Spider : Animal { public override int Legs() => 8; public override int Eyes() => base.Eyes() + 6; }
        interface INamed<T> { T Get(); int Count(T other); }
        class Named<T>(T value) : INamed<T> { T value = value; public T Get() => value; public int Count(T other) { var a = new T[3](other); return a.Length; } }

        """;

    private static readonly ProgramFacts Facts = new(
        new Dictionary<string, IReadOnlyDictionary<int, DispatchTarget>>
        {
            ["Row"] = new Dictionary<int, DispatchTarget> { [5] = new("F", null), [6] = new("G", "Dictionary") },
            ["OnlyF"] = new Dictionary<int, DispatchTarget> { [5] = new("F", null), [6] = new("F", null) },
            ["OnlyG"] = new Dictionary<int, DispatchTarget> { [5] = new("G", "Dictionary") },
            ["Shared"] = new Dictionary<int, DispatchTarget> { [5] = new("G", "Dictionary"), [6] = new("G", "Other") },
            ["Empty"] = new Dictionary<int, DispatchTarget>(),
        },
        new Dictionary<string, IReadOnlyList<DictionarySlot>>
        {
            ["Dictionary"] = [new(6, null), new(0, "Row"), new(0, "Other")],
            ["Other"] = [new(5, null)],
        },
        new Dictionary<string, IReadOnlySet<int>> { ["Test"] = new HashSet<int> { 5 }, ["Never"] = new HashSet<int>() },
        new HashSet<string> { "Unshared" });

    // In the functions built by hand, value 0 is a parameter that refers to an object.
    public static readonly (string Name, Action Body)[] All =
    [
        Gives("slots of a dictionary", "1=Dictionary 2=6 3=Row 4=Other 5=5",
            Label(1, "Dictionary"), Load(2, 1), Load(3, 1, 8), Load(4, 1, 16), Load(5, 4)),
        Gives("the header of a new object", "1=6 2=object 3=6", Number(1, 6), Allocate(2, 1), Load(3, 2)),
        Gives("the header of a new array", "1=6 2=array 3=6", Number(1, 6), new MirAllocateArray(2, 1, 1), Load(3, 2)),
        Gives("the header of a new object of a type that is not known", "1=[0+8] 2=object 3=copy 1", Load(1, 0, 8), Allocate(2, 1), Load(3, 2)),
        Gives("the header of a string", "1=Text 2=3", new MirSymbolAddress(1, "Text", ScalarType.Reference), Load(2, 1)),
        Gives("a type test that succeeds", "1=5 2=Test 3=1", Number(1, 5), Label(2, "Test"), LoadBool(3, 2, 1)),
        Gives("a type test that fails", "1=6 2=Test 3=0", Number(1, 6), Label(2, "Test"), LoadBool(3, 2, 1)),
        Gives("a type test that nothing passes", "1=[0+0] 2=Never 3=0", Load(1, 0), Label(2, "Never"), LoadBool(3, 2, 1)),
        Gives("a call with a known type", "1=5 2=Row 3=[2+1*8+0] 4=F(0)", Number(1, 5), Label(2, "Row"), LoadEntry(3, 2, 1), Call(4, 3)),
        Gives("a call that needs a dictionary", "1=6 2=Row 3=[2+1*8+0] 5=Dictionary 4=G(0) with 5",
            Number(1, 6), Label(2, "Row"), LoadEntry(3, 2, 1), Call(4, 3)),
        Gives("a call that always reaches the same function", "1=[0+0] 2=OnlyF 3=[2+1*8+0] 4=F(0)",
            Load(1, 0), Label(2, "OnlyF"), LoadEntry(3, 2, 1), Call(4, 3)),
        Gives("a call that always reaches the same function with a dictionary", "1=[0+0] 2=OnlyG 3=[2+1*8+0] 5=Dictionary 4=G(0) with 5",
            Load(1, 0), Label(2, "OnlyG"), LoadEntry(3, 2, 1), Call(4, 3)),
        Gives("everything from a dictionary", "1=Dictionary 2=6 3=object 4=Row 5=6 6=[4+5*8+0] 8=Dictionary 7=G(3) with 8",
            Label(1, "Dictionary"), Load(2, 1), Allocate(3, 2), Load(4, 1, 8), Load(5, 3), LoadEntry(6, 4, 5), Call(7, 6, 3)),
        Gives("a call of a function that ignores its dictionary", "1=Dictionary 2=Unshared(0)", Label(1, "Dictionary"), CallWith(2, "Unshared", 1)),

        Keeps("a call with a dictionary", Label(1, "Dictionary"), CallWith(2, "F", 1)),
        Keeps("loads from objects", Load(1, 0), Load(2, 0, 8), Number(3, 5), Allocate(4, 3), Load(5, 4, 8)),
        Keeps("a call with an unknown type", Load(1, 0), Label(2, "Row"), LoadEntry(3, 2, 1), Call(4, 3)),
        Keeps("a call of shared code with different dictionaries", Load(1, 0), Label(2, "Shared"), LoadEntry(3, 2, 1), Call(4, 3)),
        Keeps("a call without any target", Load(1, 0), Label(2, "Empty"), LoadEntry(3, 2, 1), Call(4, 3)),
        Keeps("a call after a type test that fails", Number(1, 9), Label(2, "Row"), LoadEntry(3, 2, 1), Call(4, 3)),
        Keeps("a type test of an unknown type", Load(1, 0), Label(2, "Test"), LoadBool(3, 2, 1)),
        Keeps("other static data", Label(1, "Static"), Load(2, 1)),
        Keeps("direct calls", new MirCall([1], "F", [new MirArgument(AvaType.String, [0])], AvaType.Int)),

        ("devirtualization: objects of one type from two paths", () => CheckMerged("5", Number(3, 5), Number(5, 5))),
        ("devirtualization: objects of two types from two paths", () => CheckMerged("[7+0]", Number(3, 5), Number(5, 6))),
        ("devirtualization: a block that is listed before what it depends on", () =>
        {
            MirBasicBlock[] blocks =
            [
                Block(0, [], new MirGoto(2), Number(1, 5)),
                Block(1, [2], new MirReturn([]), Load(3, 2)),
                Block(2, [0], new MirGoto(1), Allocate(2, 1)),
            ];
            Assert.Equal("1=5 | 3=5 | 2=object", Describe(Run(Function(blocks))));
        }),
        ("devirtualization: a loop that replaces an object", () =>
        {
            MirBasicBlock[] blocks =
            [
                Block(0, [], new MirGoto(1), Number(1, 5), Allocate(2, 1)),
                Block(1, [0, 1], new MirGoto(1), Load(4, 3), Allocate(5, 1)) with
                {
                    Phis = [new MirPhi(3, ScalarType.Reference, new() { [0] = 2, [1] = 5 })],
                },
            ];
            Assert.Equal("1=5 2=object | 4=[3+0] 5=object", Describe(Run(Function(blocks))));
        }),
        ("devirtualization: a pause stays", () =>
        {
            var function = Function(
                Block(0, [], new MirBranch(1, 1, 2), new MirConstant(1, 1, ScalarType.Bool), Number(2, 5), Allocate(3, 2)),
                Block(1, [0], new MirGoto(2)),
                Block(2, [0, 1], new MirReturn([]), Load(4, 3))) with { Pauses = new HashSet<int> { 1 } };
            var result = Run(function);
            Assert.Equal("1=1 2=5 3=object |  | 4=5", Describe(result));
            Assert.True(result.Pauses.SetEquals([1]), "The pause is gone.");
        }),

        // These have only one possible target, or the object is created next to the call.
        CallsDirectly("interface with one class", "static int F(IShape s) => s.Area(); static int Main() => F(new Square(6)) + 6;"),
        CallsDirectly("interface with one struct", "static int F(IShape s) => s.Area(); static int Main() => F((IShape)new Dot(42));"),
        CallsDirectly("override in the only class", "static int F(Animal a) => a.Legs() * 10 + a.Eyes(); static int Main() => F(new Dog());"),
        CallsDirectly("method that no class overrides", "static int F(Animal a) => a.Legs(); static int Main() => F(new Dog()) + 38;"),
        CallsDirectly("known class", "static int F() { IShape s = new Square(6); IShape b = new Box(6); return s.Area() + b.Area(); } static int Main() => F();"),
        CallsDirectly("known box", "static int F() { var d = (IShape)new Dot(40); IShape b = new Box(2); return d.Area() + b.Area(); } static int Main() => F();"),
        CallsDirectly("known closure", "static int F() { var y = 2; (int) -> int f = x => x + y; (int) -> int g = x => x * 2; return f(g(20)); } static int Main() => F();"),
        CallsDirectly("only closure", "static int F((int) -> int f) => f(40); static int Main() { var y = 2; return F(x => x + y); }"),
        CallsDirectly("same class on both paths", "static int F(bool b) { new Box(1).Area(); IShape s; if (b) { s = new Square(6); } else { s = new Square(2); } return s.Area(); } static int Main() { IShape b = new Box(2); return F(true) + F(false) + b.Area(); }"),
        CallsDirectly("shared code of an interface", "static int F(INamed<string> n) => n.Get().Length + n.Count(\"\"); static int Main() => F(new Named<string>(\"abc\")) + 36;"),
        CallsDirectly("generic code for one class",
            "static int F<T>(T s, int n) where T : IShape { if (n > 0) { return F(s, n - 1); } return s.Area(); } static int Main() { IShape b = new Box(6); IShape d = (IShape)new Dot(1); return F(new Square(6), 1) + b.Area(); }"),
        CallsDirectly("generic code for a struct and a class",
            "static int F<T>(T s, int n) where T : IShape { if (n > 0) { return F(s, n - 1); } return s.Area(); } static int Main() { IShape b = new Box(1); return F(new Square(6), 1) + F(new Dot(5), 1) + b.Area(); }"),

        // These reach different functions from the same call.
        // A function that calls itself keeps its own code, which does not know the types that Main passes.
        CallsThroughRow("interface", "static int F(IShape s, int n) { if (n > 0) { return F(s, n - 1); } return s.Area(); } static int Main() => F(new Square(5), 1) + F(new Box(10), 1) + F((IShape)new Dot(7), 1);"),
        CallsThroughRow("abstract and virtual methods with a base call", "static int F(Animal a, int n) { if (n > 0) { return F(a, n - 1); } return a.Legs() + a.Eyes(); } static int Main() => F(new Dog(), 1) + F(new Spider(), 1) + 20;"),
        CallsThroughRow("closures", "static int F((int) -> int f, int n) { if (n > 0) { return F(f, n - 1); } return f(10); } static int Main() => F(x => x + 2, 1) + F(x => x * 3, 1);"),
        CallsThroughRow("shared code with different dictionaries",
            "static int F<T>(INamed<T> n, T other, int times) { if (times > 0) { return F(n, other, times - 1); } var a = new T[2](n.Get()); return n.Count(other) + a.Length; } static int Main() { INamed<string> s = new Named<string>(\"a\"); return F(s, \"b\", 1) + F(new Named<Dog>(new Dog()), new Dog(), 1) + G(s) + G(new Other()); } static int G(INamed<string> n) => n.Get().Length * 15 + n.Count(\"\");",
            "class Other : INamed<string> { public string Get() => \"x\"; public int Count(string other) => -1; }"),
        CallsThroughRow("generic code that classes share",
            "static int F<T>(T s, int n) where T : IShape { if (n > 0) { return F(s, n - 1); } return s.Area(); } static int Main() => F(new Square(6), 1) + F(new Box(6), 1);"),
        CallsThroughRow("generic code for one abstract class",
            "static int F<T>(T a, int n) where T : IEyes { if (n > 0) { return F(a, n - 1); } return a.See(); } static int Main() { Seeing a = new Bat(); Seeing b = new Owl(); return F(a, 1) + F(b, 1); }",
            "interface IEyes { int See(); } abstract class Seeing : IEyes { public abstract int See(); } class Bat : Seeing { public override int See() => 2; } class Owl : Seeing { public override int See() => 40; }"),

        // Each of these generic functions and types is used with one type only, but by code that others share.
        Runs("generic code for one class in code that is shared", """
            static int Outer<T, U>(T first, U second, int n) where T : IShape, IEquatable
            {
                if (n > 0) { return Outer(first, second, n - 1); }
                var kept = new Keeper<T>(first);
                return kept.Count(first) + Inner(first, 2) + new Keeper<U>(second).Count(second) - 3;
            }
            static int Inner<T>(T shape, int n) where T : IShape
            {
                if (n > 0) { return Inner(shape, n - 1); }
                (int) -> int add = x => shape.Area() + x + Sizes<T>.Size;
                return add(1);
            }
            static int Main() => Outer(new Square(3), new Dog(), 1) + Outer(new Square(4), new Spider(), 1) + new Box(1).Area() + 4;
            """, """
            class Sizes<T> { public static readonly int Size = 2; }
            class Keeper<T>(T value)
            {
                T value = value;
                public T Get() => value;
                public int Count(T other) { var items = new T[3](other); items[0] = value; return items.Length; }
            }
            """),
        Runs("comparing objects and strings in generic code for one type", """
            static int Same<T>(T[] items, T wanted, int n) where T : IEquatable
            {
                if (n == items.Length) { return 0; }
                if (items[n] == wanted && items[n].GetHashCode() == wanted.GetHashCode()) { return Same(items, wanted, n + 1) + 1; }
                return Same(items, wanted, n + 1);
            }
            static int Texts<T>(T[] items, T wanted, int n) where T : IEquatable
            {
                if (n == items.Length) { return 0; }
                if (items[n] == wanted && items[n].GetHashCode() == wanted.GetHashCode()) { return Texts(items, wanted, n + 1) + 1; }
                return Texts(items, wanted, n + 1);
            }
            static int Main()
            {
                var a = new Square(1); var b = new Square(1);
                return Same(new Square[] { a, b, a }, a, 0) * 10 + Texts(new string[] { "x1", "x" + 1.ToString(), "y" }, "x1", 0) * 11;
            }
            """),
        Runs("a paused function for one class", """
            static async Task<int> F<T>(T shape, int n) where T : IShape
            {
                var kept = new T[1](shape);
                var sum = 0;
                for (var i = 0; i < n; i++)
                {
                    await Task.Delay(0);
                    var garbage = new int[20000];
                    sum += kept[0].Area() + garbage[i];
                }
                return sum;
            }
            static async Task<int> Main() => await F(new Square(1), 40) + new Box(2).Area();
            """),
        Runs("type tests of a known object", """
            static int Kind(IThing x) => x switch { Square s => 1, Dot d => d.N, IShape s => 4, Dog d => 8, Animal a => 16, _ => 100 };
            static int Main() {
                IThing a = new Square(1); IThing b = (IThing)new Dot(2); IThing c = new Dog(); IThing d = new Box(1);
                var known = 0;
                if (a is Square) { known += 1; }
                if (b is Dot x) { known += x.N; }
                if (b is IShape) { known += 3; }
                if (c is IShape) { known += 100; }
                if (c is Animal y) { known += y.Legs(); }
                if (d is Square) { known += 100; }
                return known + Kind(a) + Kind(b) + Kind(c) + Kind(d) + Kind(new Spider()) + 1;
            }
            """),
        Runs("call after a type test that fails", """
            static int F() { IThing x = new Dog(); if (x is IShape s) { return s.Area(); } return 40; }
            static int Main() { IShape a = new Square(1); IShape b = new Box(1); return F() + a.Area() + b.Area(); }
            """),
        Runs("collections in recursion through an interface", """
            static int Main() { INode n = new Leaf(); for (var i = 0; i < 40; i++) { n = new Inner(n); } return n.Sum(0) + 2; }
            """, "interface INode { int Sum(int depth); } class Leaf : INode { public int Sum(int depth) => 0; } class Inner(INode next) : INode { INode next = next; public int Sum(int depth) { var kept = new int[100]; kept[depth] = 1; return next.Sum(depth + 1) + kept[depth]; } }"),
        Runs("known objects across a pause", """
            static async Task<int> F() {
                IShape s = new Square(6); IShape b = new Box(2); (int) -> int f = x => x + 1;
                await Task.Delay(0);
                var area = s.Area();
                await Task.Delay(1);
                return area + b.Area() + f(3);
            }
            static async Task<int> G<T>(INamed<T> n, T other) { await Task.Delay(0); return n.Count(other); }
            static async Task<int> Main() => await F() + await G(new Named<string>("a"), "b") + await G(new Named<Dog>(new Dog()), new Dog()) - 6;
            """),
    ];

    private static MirSymbolAddress Label(int destination, string label) => new(destination, label, ScalarType.Long);

    private static MirConstant Number(int destination, ulong value) => new(destination, value, ScalarType.Long);

    private static MirLoad Load(int destination, int start, int displacement = 0) => new(destination, new MirAddress(start, null, 1, displacement), ScalarType.Long);

    private static MirLoad LoadEntry(int destination, int row, int typeIndex) => new(destination, new MirAddress(row, typeIndex, 8, 0), ScalarType.Long);

    private static MirLoad LoadBool(int destination, int test, int typeIndex) => new(destination, new MirAddress(test, typeIndex, 1, 0), ScalarType.Bool);

    private static MirAllocateObject Allocate(int destination, int typeIndex) => new(destination, new BoxType(AvaType.Int), typeIndex);

    private static MirCall Call(int destination, int address, int self = 0) =>
        new([destination], null, [new MirArgument(AvaType.String, [self])], AvaType.Int, address);

    private static MirCall CallWith(int destination, string symbol, int dictionary) =>
        new([destination], symbol, [new MirArgument(AvaType.String, [0])], AvaType.Int, dictionary);

    private static MirFunction Function(params MirBasicBlock[] blocks) => new("Test", [AvaType.String], null, AvaType.Unit, blocks, 0);

    private static MirFunction Run(MirFunction function)
    {
        var context = new Optimizer.Context(function.Pauses, function.ParameterCount);
        Assert.Equal("", MirVerifier.FindProblem(function.Blocks, context) ?? "");
        var before = Describe(function);
        var result = Devirtualization.Run(function, Facts);
        Assert.Equal("", MirVerifier.FindProblem(result.Blocks, context) ?? "");
        Assert.Equal(before, Describe(function));
        Assert.True(ReferenceEquals(result, Devirtualization.Run(result, Facts)), "A second run changed something.");
        return result;
    }

    private static (string, Action) Gives(string name, string expected, params MirInstruction[] instructions) =>
        ($"devirtualization: {name}", () => Assert.Equal(expected, Describe(Run(Function(Block(0, [], new MirReturn([]), instructions))))));

    private static (string, Action) Keeps(string name, params MirInstruction[] instructions) => ($"devirtualization keeps: {name}", () =>
    {
        var function = Function(Block(0, [], new MirReturn([]), instructions));
        Assert.True(ReferenceEquals(function, Run(function)), "The function changed.");
    });

    /// <summary>Loads the type index of an object that one of two paths created.</summary>
    private static void CheckMerged(string expected, MirConstant left, MirConstant right)
    {
        var result = Run(Function(
            Block(0, [], new MirBranch(1, 1, 2), new MirConstant(1, 1, ScalarType.Bool)),
            Block(1, [0], new MirGoto(3), left, Allocate(4, 3)),
            Block(2, [0], new MirGoto(3), right, Allocate(6, 5)),
            Block(3, [1, 2], new MirReturn([]), Load(8, 7)) with { Phis = [new MirPhi(7, ScalarType.Reference, new() { [1] = 4, [2] = 6 })] }));
        Assert.Equal($"8={expected}", Describe(result).Split(" | ")[3]);
    }

    private static string Describe(MirFunction function) =>
        string.Join(" | ", function.Blocks.Select(block => string.Join(' ', block.Instructions.Select(located => Describe(located.Instruction)))));

    private static string Describe(MirInstruction instruction) => instruction switch
    {
        MirConstant constant => $"{constant.Destination}={constant.Value}",
        MirSymbolAddress address => $"{address.Destination}={address.Symbol}",
        MirAllocateObject allocation => $"{allocation.Destination}=object",
        MirAllocateArray allocation => $"{allocation.Destination}=array",
        MirConversion conversion => $"{conversion.Destination}=copy {conversion.Operand}",
        MirLoad { Address: var address } load =>
            $"{load.Destination}=[{address.Base}+{(address.Index is int index ? $"{index}*{address.Scale}+" : "")}{address.Displacement}]",
        MirCall call =>
            $"{call.Destinations[0]}={call.Symbol ?? "row"}({string.Join(' ', call.Arguments.SelectMany(argument => argument.Values))}){(call.Hidden is int hidden ? $" with {hidden}" : "")}",
        _ => throw new InvalidOperationException($"Unexpected {instruction.GetType().Name}."),
    };

    private static (string, Action) Runs(string name, string members, string types = "") =>
        ($"devirtualization: {name}", () => AssertProgram(Shapes + types, members, 42));

    /// <summary>Requires that the program has no indirect call.</summary>
    private static (string, Action) CallsDirectly(string name, string members) => ($"devirtualization calls directly: {name}", () =>
    {
        AssertProgram(Shapes, members, 42);
        Assert.Equal(0, CountIndirectCalls("", members));
    });

    /// <summary>Requires that the program still has one.</summary>
    private static (string, Action) CallsThroughRow(string name, string members, string types = "") => ($"devirtualization calls through a row: {name}", () =>
    {
        AssertProgram(Shapes + types, members, 42);
        Assert.True(CountIndirectCalls(types, members) != 0, "All calls became direct.");
    });

    private static int CountIndirectCalls(string types, string members)
    {
        var assembly = AvaCompiler.CompileToAssembly($"{Shapes}{types} class Program {{ {members} }}");
        var functions = Regex.Matches(assembly, @"^Ava_Program_\w+:.*?\.size", RegexOptions.Multiline | RegexOptions.Singleline);
        Assert.True(functions.Count != 0, "There is no code.");
        return functions.Sum(function => Regex.Count(function.Value, "call r10"));
    }
}
