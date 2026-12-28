namespace Ava.Compiler.Tests;

internal static partial class Program
{
    // Each cleanup appends its digit, so the number shows what ran and in which order.
    private const string ResourceTypes = """
        class Log { public int Digits; public int Add(int digit) { Digits = Digits * 10 + digit; return Digits; } }
        class Item(Log log, int digit) : IDisposable { public readonly Log Log = log; public int Digit = digit; public void Dispose() { Log.Add(Digit); } }
        struct Slot : IDisposable { public Log Log; public int Digit; public Slot(Log log, int digit) { Log = log; Digit = digit; } public void Dispose() { Log.Add(Digit); } }

        """;

    // A property, because the order in which fields in different files are initialized is not defined.
    private static (string Name, Action Body)[] UsingTests =>
    [
        ("using block", () => AssertProgram(
            ResourceTypes,
            "static int Main() { var log = new Log(); using (var a = new Item(log, 2)) { log.Add(a.Digit + 2); } return log.Digits; }",
            42)),
        ("using declarations run in reverse", () => AssertProgram(
            ResourceTypes,
            "static void F(Log log) { using var a = new Item(log, 1); using Slot b = new Slot(log, 2); log.Add(9); using (IDisposable c = new Item(log, 3)) { log.Add(8); } log.Add(7); } static int Main() { var log = new Log(); F(log); if (log.Digits == 983721) { return 42; } return 1; }",
            42)),
        ("using declaration ends with its block", () => AssertProgram(
            ResourceTypes,
            "static int Main() { var log = new Log(); if (log.Digits == 0) { using var a = new Item(log, 4); } log.Add(2); return log.Digits; }",
            42)),
        ("using evaluates the result before cleanup", () => AssertProgram(
            ResourceTypes,
            "static int F(Log log) { log.Digits = 4; using var a = new Item(log, 2); return log.Digits; } static (int, string) G(Log log) { using (var b = new Slot(log, 1)) { return (log.Digits, \"s\"); } } static int Main() { var log = new Log(); var first = F(log); if (first == 4 && G(log) == (42, \"s\") && log.Digits == 421) { return 42; } return 1; }",
            42)),
        ("using in loops with break and continue", () => AssertProgram(
            ResourceTypes,
            """
            static int Main() {
                var log = new Log(); var i = 0;
                using (var outer = new Item(log, 9)) {
                    while (true) {
                        i = i + 1;
                        using var a = new Item(log, i);
                        if (i == 1) { continue; }
                        using (var b = new Item(log, 7)) {
                            if (i == 2) { continue; }
                            while (true) { using var c = new Slot(log, 5); break; }
                            if (i == 3) { break; }
                        }
                        log.Add(0);
                    }
                    log.Add(8);
                }
                if (log.Digits == 17257389) { return 42; }
                return 1;
            }
            """,
            42)),
        ("using with propagation", () => AssertProgram(
            ResourceTypes,
            """
            static Result<int, string> Get(int n) { if (n < 0) { return Err("negative"); } return Ok(n); }
            static Result<int, string> Sum(Log log, int a, int b) {
                using var x = new Item(log, Get(a)?);
                using (var y = new Slot(log, Get(b)?)) { log.Add(Get(a + b - 5)?); return Ok(Get(a)? + Get(b - 3)?); }
            }
            static Option<int> Half(Log log, Option<int> n) { using var x = new Item(log, 1); return Some(n? / 2); }
            static int Digits(int a, int b) { var log = new Log(); Sum(log, a, b); return log.Digits; }
            static int Main() {
                var log = new Log();
                if (Digits(0 - 1, 1) != 0 || Digits(1, 0 - 1) != 1 || Digits(1, 2) != 21 || Digits(3, 2) != 23 || Digits(3, 4) != 243) { return 1; }
                if (Sum(log, 3, 4) != Ok(4) || Sum(log, 1, 2) != Err("negative")) { return 2; }
                if (Half(log, None) != None || log.Digits != 243211) { return 3; }
                return Half(log, Some(84)) switch { Some(var x) => x, None => 4 };
            }
            """,
            42)),
        ("using with type parameters", () => AssertProgram(
            ResourceTypes + "class Pool<T> where T : IDisposable { () -> T make; public Pool(() -> T make) { this.make = make; } public int Run((T) -> int use) { () -> T open = make; using var item = open(); return use(item); } } interface INamed { void Dispose(); } class Both(Log log) : IDisposable, INamed { Log log = log; public void Dispose() { log.Add(6); } }",
            """
            static T Use<T>(T item, Log log) where T : IDisposable { using (var x = item) { log.Add(0); return x; } }
            static void Two<T>(T item) where T : IDisposable, INamed { using var x = item; }
            static int Main() {
                var log = new Log(); log.Add(1);
                Use(new Item(log, 2), log); Use(new Slot(log, 3), log); Use<IDisposable>(new Item(log, 4), log);
                Two(new Both(log));
                var sum = new Pool<Slot>(() => new Slot(log, 5)).Run(s => s.Digit) + new Pool<Item>(() => new Item(log, 7)).Run(s => s.Digit);
                if (log.Digits == 1020304657 && sum == 12) { return 42; }
                return 1;
            }
            """,
            42)),
        ("using in and around lambdas", () => AssertProgram(
            ResourceTypes,
            """
            static R With<R>(Log log, (Item) -> R body) { using var x = new Item(log, 1); return body(x); }
            static int Main() {
                var log = new Log();
                var n = With(log, x => { using (var y = new Item(x.Log, 2)) { () -> int f = () => x.Digit + y.Digit; if (f() == 3) { return f(); } } return 0; });
                () -> Option<int> g = () => { using var z = new Slot(log, 3); return Some(NoneOf()?); };
                if (g() != None || n != 3 || log.Digits != 213) { return 1; }
                using (var item = new Item(log, 4)) { () -> void h = () => { log.Digits = item.Digit; }; h(); }
                return log.Digits - 2;
            }
            static Option<int> NoneOf() => None;
            """,
            42)),
        ("using of derived classes and inherited interfaces", () => AssertProgram(
            ResourceTypes + "interface IFile : IDisposable { int Read(); } abstract class Base(Log log) : IFile { protected readonly Log log = log; public abstract int Read(); public virtual void Dispose() { log.Add(2); } } class Plain(Log log) : Base(log) { public override int Read() => 40; } class Fancy(Log log) : Base(log) { public override int Read() => 1; public override void Dispose() { log.Add(3); base.Dispose(); } }",
            "static int F(IFile file) { using var f = file; return f.Read(); } static int Main() { var log = new Log(); var sum = F(new Plain(log)); using (Base b = new Fancy(log)) { sum = sum + b.Read() + 1; } if (log.Digits == 232) { return sum; } return 1; }",
            42)),
        ("using in constructors and accessors", () => AssertProgram(
            ResourceTypes + "class A { public Log Log = new Log(); public int X; public A(bool early) { using var i = new Item(Log, 1); X = 40; if (early) { return; } X = 1; } public int Y { get { using var i = new Item(Log, 2); return Log.Digits; } } } struct S { public int V; public S(Log log) { using var i = new Slot(log, 3); V = log.Digits; return; } }",
            "static int Main() { var a = new A(true); var y = a.Y; var s = new S(a.Log); if (y == 1 && a.Log.Digits == 123 && s.V == 12) { return a.X + 2; } return 1; }",
            42)),
        ("using keeps results alive while cleanup allocates", () => AssertProgram(
            NodeType + "class Churn : IDisposable { public void Dispose() { var i = 0; while (i < 300) { var x = new Node[] { new Node(i, null) }; i = i + 1; } } }",
            "static (Node, Node[]) F(int n) { using var a = new Churn(); using var b = new Churn(); return (new Node(n, new Node(n + 1, null)), new Node[2](i => new Node(i, null))); } static int Main() { var i = 0; while (i < 5) { using var c = new Churn(); var (a, b) = F(i); var next = a.Next; if (next == null || a.Value + next.Value != 2 * i + 1 || b[1].Value != 1) { return 1; } i = i + 1; } return 42; }",
            42)),
        ("using a checked nullable", () => AssertProgram(
            ResourceTypes,
            "static void F(Item? maybe) { if (maybe == null) { return; } using var item = maybe; item.Log.Add(4); } static int Main() { var log = new Log(); F(null); F(new Item(log, 2)); return log.Digits; }",
            42)),
        ("using runs no cleanup after a panic", () => AssertProgramPanic(
            "class A : IDisposable { public void Dispose() { var x = 1 % 0; } }", "static int Main() { using var a = new A(); panic(); }", "Ava panic\n")),
        ("using that never finishes acquiring", () => AssertProgramPanic(
            ResourceTypes, "static int Main() { using var a = new Item(new Log(), panic()); return 0; }", "Ava panic\n")),
        ("using return that panics", () => AssertProgramPanic(
            "class A : IDisposable { public void Dispose() { var x = 1 % 0; } }", "static int Main() { using (var a = new A()) { return panic(); } }", "Ava panic\n")),
        ("using assigns on every path", () => AssertProgram(
            ResourceTypes, "static int Main() { int x; using (var a = new Item(new Log(), 1)) { x = 42; } return x; }", 42)),
        ("using a fresh resource name again", () => AssertProgram(
            ResourceTypes, "static int Main() { var log = new Log(); using (var a = new Item(log, 4)) { } using (var a = new Item(log, 2)) { a.Digit = 2; } return log.Digits; }", 42)),
        ("using without IDisposable diagnostic", () => AssertProgramError(
            "class A { public void Dispose() { } }", "static int Main() { using var a = new A(); return 0; }", "'using' needs a type that implements 'IDisposable', which 'A' does not")),
        ("using an unconstrained type parameter diagnostic", () => AssertProgramError("", "static void F<T>(T x) { using var a = x; } static int Main() => 0;", "which 'T' does not")),
        ("using a nullable diagnostic", () => AssertProgramError(ResourceTypes, "static void F(Item? x) { using var a = x; } static int Main() => 0;", "'a' of type 'Item?' might be null")),
        ("assigning a resource diagnostic", () => AssertProgramError(ResourceTypes, "static void F(Item x) { using (var a = x) { a = x; } } static int Main() => 0;", "Variable 'a' belongs to a 'using'")),
        ("assigning a resource in a lambda diagnostic", () => AssertProgramError(ResourceTypes, "static void F(Item x) { using var a = x; () -> void f = () => a = x; } static int Main() => 0;", "Variable 'a' belongs to a 'using'")),
        ("assigning a resource by destructuring diagnostic", () => AssertProgramError(ResourceTypes, "static void F(Item x) { using var a = x; (a, _) = (x, 1); } static int Main() => 0;", "Variable 'a' belongs to a 'using'")),
        ("assigning a field of a struct resource diagnostic", () => AssertProgramError(ResourceTypes, "static void F(Slot x) { using var a = x; a.Digit = 1; } static int Main() => 0;", "Variable 'a' belongs to a 'using'")),
        ("using a resource after its block diagnostic", () => AssertProgramError(ResourceTypes, "static int F(Item x) { using (var a = x) { } return a.Digit; } static int Main() => 0;", "Unknown variable 'a'")),
        ("using without a value diagnostic", () => AssertProgramError(ResourceTypes, "static int Main() { using Item a; return 0; }", "Expected '=' and the resource to use")),
        ("using an expression diagnostic", () => AssertProgramError(ResourceTypes, "static int Main() { using (new Item(new Log(), 1)) { } return 0; }", "Expected 'var' or a type")),
        ("using body misses a return diagnostic", () => AssertProgramError(ResourceTypes, "static int F(Item x) { using (var a = x) { } } static int Main() => 0;", "does not return on every path")),
        ("using loop forgets null checks diagnostic", () => AssertProgramError(
            ResourceTypes + NodeType, "static void F(Node? n, Item x) { if (n == null) { return; } while (true) { var v = n.Value; using (var a = x) { n = n.Next; } } } static int Main() => 0;", "might be null")),
        ("own IDisposable diagnostic", () => AssertProgramError("interface IDisposable { void Dispose(); } class A : IDisposable { public void Dispose() { } }", "static int Main() { using var a = new A(); return 0; }", "Ava.IDisposable")),
    ];
}
