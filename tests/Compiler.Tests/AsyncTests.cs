using static Ava.Compiler.Tests.Program;

namespace Ava.Compiler.Tests;

internal static class AsyncTests
{
    // Programs call Fail if something is wrong, and otherwise return 42.
    private const string Types = "class Data { public int Value; } class Log(int[] all, int mark) : IDisposable { int[] all = all; int mark = mark; public void Dispose() { all[0] = all[0] * 10 + mark; } } ";
    private const string Helpers = "static async Task<int> Later(int x) { await Task.Delay(1); return x; } static async Task Slow(int[] log, int mark) { using var a = new Log(log, mark); await Task.Delay(100000); log[0] = 0 - 1; } static async Task<int> Use(Data d) { d.Value = d.Value + 1; await Task.Delay(1); d.Value = d.Value + 1; return d.Value; } static async Task<Data> Make() { await Task.Delay(1); return new Data(); } ";

    public static readonly (string Name, Action Body)[] All =
    [
        // Functions and lambdas.
        Runs("results", "return await Later(40) + await Later(2);"),
        Runs("tasks run at the same time", "var a = Later(1); var b = Later(41); return await b + await a;"),
        Runs("task awaited twice", "var a = Later(21); return await a + await a;"),
        Runs("task without a pause", "return await Now();", "static async Task<int> Now() => 42;"),
        Runs("task without a value", "var l = new int[1]; await Set(l); await Task.Delay(0); return l[0];", "static async Task Set(int[] l) { l[0] = 41; await Task.Delay(0); if (l[0] == 0) { return; } l[0] = 42; }"),
        Runs("function that forwards a task", "return await Forward();", "static Task<int> Forward() => Later(42);"),
        Runs("await as an operand", "var a = new int[3]; a[await Later(1)] = await Later(20) * await Later(2) + a[await Later(0)]; return a[1] + -await Later(-2);"),
        Runs("await in conditions", "var i = 0; while (await Later(i) < 5 && await Later(1) == 1) { i = i + 1; } if (await Later(1) == 2 || i == 5) { return 42; } return i;"),
        Runs("await in a switch", "return await Later(3) switch { 1 => 0, var x when await Later(x) == 3 => await Later(42), _ => 1 };"),
        Runs("await in arguments", "return Add(await Later(1), Add(await Later(30), await Later(11)));", "static int Add(int a, int b) => a + b;"),
        Runs("values of every size live across await", "sbyte a = (sbyte)(0 - 1); byte b = 200; short c = (short)(0 - 300); ushort d = 60000; uint e = 4000000000u; long f = -5000000000L; ulong g = 18000000000000000000UL; var h = true; var s = \"s\"; var t = (1, \"t\"); await Task.Delay(0); if (a == -1 && b == 200 && c == -300 && d == 60000 && e == 4000000000u && f == -5000000000L && g == 18000000000000000000UL && h && s == \"s\" && t.Item2 == \"t\") { return 42; } return 0;"),
        Runs("struct result in memory", "var t = await Big(); return t.Item1 + t.Item3.Length + (int)t.Item4;", "static async Task<(int, long, string[], long)> Big() { await Task.Delay(0); return (30, 1L, new string[2](\"\"), 10L); }"),
        Runs("parameters that change", "return await F(1, new Data());", "static async Task<int> F(int x, Data d) { x = x + 1; await Task.Delay(0); x = x * 20; var f = () => { x = x + 1; }; f(); await Task.Delay(0); f(); d = new Data(); return x + d.Value; }".Replace("var f = ", "() -> void f = ")),
        Runs("captured variable changes across await", "var x = 1; () -> int f = () => { x = x + 1; return x; }; await Task.Delay(0); f(); await Task.Delay(0); return x + f() + 37;"),
        Runs("lambda", "(int) -> Task<int> f = async x => await Later(x) + 1; return await f(41);"),
        Runs("lambda captures", "var d = new Data(); (int) -> Task<int> f = async x => { d.Value = x; await Task.Delay(0); d.Value = d.Value + 1; return d.Value; }; return await f(41);"),
        Runs("lambda in an async function", "var y = 2; (int) -> Task<int> f = async (int x) => { await Task.Delay(0); y = y + 1; (int) -> Task<int> g = async z => { await Task.Delay(0); return z + y; }; return await g(x); }; return await f(39);"),
        Runs("lambda without a value", "var d = new Data(); () -> Task f = async () => { await Task.Delay(0); d.Value = 42; }; await f(); return d.Value;"),
        Runs("lambda decides a type argument", "return await Call(async () => await Later(42));", "static async Task<T> Call<T>(() -> Task<T> f) => await f();"),
        Runs("question mark", "return (await F(true), await F(false)) switch { (Some(1), None) => 42, _ => 0 };", "static async Task<Option<int>> G(bool b) { await Task.Delay(0); if (b) { return Some(1); } return None; } static async Task<Option<int>> F(bool b) { var x = (await G(b))?; return Some(x); }"),
        Runs("null facts across await", "string? s = \"ab\"; if (s == null) { return 0; } await Task.Delay(0); return Length(s) + 41;", "static int Length(string s) => 1;"),
        Runs("deep recursion", "return await Down(300) - 258;", "static async Task<int> Down(int n) { if (n == 0) { await Task.Delay(0); return 0; } return await Down(n - 1) + 1; }"),
        ("async: methods", () => AssertProgram("interface I { Task<int> F(int x); } class A : I { public int V = 1; public async Task<int> F(int x) { await Task.Delay(0); V = V + x; return V; } } struct S : I { int v; public S(int v) { this.v = v; } public async Task<int> F(int x) { await Task.Delay(0); return v + x; } } abstract class B { public abstract Task<int> G(); } class C : B { public override async Task<int> G() { await Task.Delay(0); return 10; } }",
            "static async Task<int> Main() { I a = new A(); var s = new S(5); I t = (I)s; B b = new C(); return await a.F(1) + await a.F(10) + await s.F(1) + await t.F(2) + await b.G() + 5; }", 42)),
        ("async: generics", () => AssertProgram("class Box<T>(T v) { T v = v; public async Task<T> Get() { await Task.Delay(0); return v; } public static async Task<(T, U)> With<U>(Box<T> b, U u) { var x = await b.Get(); await Task.Delay(0); return (x, u); } }",
            "static async Task<int> Main() { var a = await Box<int>.With(new Box<int>(40), \"x\"); var b = await Box<string>.With(new Box<string>(\"y\"), 2L); if (a.Item2 == \"x\" && b.Item1 == \"y\") { return a.Item1 + (int)b.Item2; } return 0; }", 42)),
        ("async: Main without async", () => AssertProgram("", "static async Task F() { await Task.Delay(1); var x = 1 % 0; } static int Main() { _ = Task.Delay(0); return 42; }", 42)),
        ("async: Main waits for every task", () => AssertProgramPanic("", "static async Task F() { await Task.Delay(1); var x = 1 % 0; } static int Main() { _ = F(); return 42; }", "remainder by zero")),
        ("async: Main returns Task", () => AssertProgram("", "static async Task Main() { await Task.Delay(0); }", 0)),
        ("async: Main returns Ok", () => AssertProgram("readonly class E : IError { public string Message() => \"bad\"; }", "static async Task<Result<(), E>> Main() { await Task.Delay(0); return Ok(()); }", 0)),
        ("async: Main returns Err", () => AssertProgramFailure("readonly class E : IError { public string Message() => \"bad\"; }", "static async Task<Result<(), E>> Main() { await Task.Delay(0); return Err(new E()); }", 1, "Error: bad\n")),
        ("async: Main is canceled", () => AssertProgramFailure("", "static async Task Main() { await TaskGroup.Open(async group => { var t = group.RunAsync(() => Task.Delay(100000)); group.Cancel(); await t; }); }", 1, "Error: Main was canceled\n")),

        // Groups.
        Runs("group", "return await TaskGroup.Open(async group => { var a = group.Run(() => 20); var b = group.RunAsync(() => Later(22)); return await a + await b; });"),
        ("async: group waits for its tasks", () => AssertProgramPanic("", "static async Task<int> Main() { await TaskGroup.Open(async group => { _ = group.RunAsync(async () => { await Task.Delay(2); return 1 % 0; }); }); while (true) { } }", "remainder by zero")),
        Runs("group in a group", "return await TaskGroup.Open(async outer => { var t = outer.RunAsync(async () => await TaskGroup.Open(async inner => { var u = inner.Run(() => 40); return await u + 1; })); return await t + 1; });"),
        Runs("group uses local values", "var d = new Data(); await TaskGroup.Open(async group => { d.Value = 41; var t = group.Run(() => 1); d.Value = d.Value + await t; }); return d.Value;"),
        Runs("task starts a task in the group", "return await TaskGroup.Open(async group => { var t = group.RunAsync(async () => { var u = group.Run(() => 42); return await u; }); return await t; });"),
        ("async: closed group", () => AssertProgramPanic("", "static async Task<int> Main() { var g = await TaskGroup.Open(async group => group); _ = g.Run(() => 1); return 0; }", "the task group has already ended")),

        // Cancellation and cleanup.
        Runs("cancel runs cleanup", "var log = new int[1]; var r = await Task.Timeout(5, async () => { using var a = new Log(log, 1); using (var b = new Log(log, 2)) { await Slow(log, 3); } }); if (r is None && log[0] == 321) { return 42; } return log[0];"),
        Runs("timeout does not hit", "return await Task.Timeout(100000, () => Later(42)) switch { Some(var x) => x, None => 0 };"),
        Runs("outcomes", "return await TaskGroup.Open(async group => { var slow = group.RunAsync(async () => { await Task.Delay(100000); return 1; }); var quick = group.RunAsync(() => Later(41)); var q = await quick; group.Cancel(); return (await slow.Outcome(), await quick.Outcome()) switch { (None, Some(41)) => q + 1, _ => 0 }; });"),
        // With several threads, another one could start the task before it is canceled.
        ("async: cancel before the start", () => Assert.Equal(42, BuildAndRun(
            "class Program { static async Task<int> Main() { " + "return await TaskGroup.Open(async group => { var t = group.Run(() => 1 % 0); group.Cancel(); var u = group.Run(() => 1 % 0); return (await t.Outcome(), await u.Outcome()) switch { (None, None) => 42, _ => 0 }; });" + " } }", [("AVA_THREADS", "1")]).ExitCode)),
        Runs("cancel reaches inner groups", "return await TaskGroup.Open(async group => { var t = group.RunAsync(async () => await TaskGroup.Open(async inner => { var u = inner.RunAsync(async () => { await Task.Delay(100000); return 1; }); return await u; })); await Task.Delay(1); group.Cancel(); return await t.Outcome() switch { None => 42, _ => 0 }; });"),
        Runs("cancel while waiting for another group", "var other = Task.Delay(60); var r = await Task.Timeout(5, async () => await other); await other; if (r is None) { return 42; } return 0;"),
        Runs("cancel at the next await", "return await TaskGroup.Open(async group => { var t = group.RunAsync(async () => { group.Cancel(); await Task.CheckCanceled(); return 1 % 0; }); return await t.Outcome() switch { None => 42, _ => 0 }; });"),
        Runs("finished task stays finished", "return await TaskGroup.Open(async group => { var t = group.RunAsync(async () => { await Task.Delay(0); group.Cancel(); return 42; }); return await t.Outcome() switch { Some(var x) => x, _ => 0 }; });"),
        Runs("canceled task cancels its waiter", "var r = await Task.Timeout(100000, async () => await TaskGroup.Open(async group => { var t = group.RunAsync(() => Later(1)); group.Cancel(); return await t; })).Outcome(); if (r is None) { return 42; } return 0;"),

        // A result with something to clean up reaches a canceled task, which then stops at the next await.
        Delivers("result", "using var r = await Open(log);"),
        Delivers("Result with a question mark", "using var r = (await TryOpen(log))?;", "Result<int, E>", "Ok(1)"),
        Delivers("tuple", "var (r, n) = await Pair(log); using var s = r;"),
        Delivers("struct", "var h = await Hold(log); using var r = h.R;"),
        Delivers("null", "var m = await Maybe(log); if (m is Res r) { using var s = r; await Task.CheckCanceled(); }"),
        Delivers("array", "var a = await Many(log); using var r = a[0];"),
        Delivers("interface that extends IDisposable", "using var r = await AsOther(log);"),
        Delivers("derived class", "using var r = await Derived(log);"),
        Delivers("generic function", "using var r = await Pass(() => Open(log));"),
        Delivers("generic function with a Result", "using var r = (await PassAll(() => TryOpen(log)))?;", "Result<int, E>", "Ok(1)"),
        Delivers("value type in a generic function", "var h = await Pass(() => Hold(log)); using var r = h.R;"),
        Delivers("generic class", "using var r = await new Source<Res>(() => Open(log)).Get();"),
        Delivers("Timeout", "using var r = await Task.Timeout(100000, () => Open(log)) switch { Some(var x) => x, None => panic() };"),
        Delivers("Outcome", "var t = OpenShared(log); using var r = await t.Outcome() switch { Some(var x) => x, None => panic() };"),
        Delivers("group", "using var r = await TaskGroup.Open(async g => await Open(log));"),
        Delivers("RunAsync", "using var r = await TaskGroup.Open(async g => await g.RunAsync(() => OpenShared(log)));"),
        Delivers("lock", "var l = new Lock<Data>(() => new Data()); using var r = await l.WithAsync(async d => await OpenShared(log));"),
        Stops("ordinary results", "while (true) { await Now(); }"),
        Stops("CheckCanceled", "await Task.CheckCanceled(); var x = 1 % 0;"),
        Stops("ordinary result of a generic function", "while (true) { await Pass(() => Now()); }"),
        Stops("ordinary object of a generic function", "while (true) { await Pass(() => Text()); }"),
        Stops("function that returns a resource", "while (true) { await Factory(log); }"),
        Runs("result with a type that contains itself", "var t = await Tree(); return t.Items.Length + 42;", "static async Task<Node> Tree() { await Task.Delay(0); return new Node(new Node[0](i => panic())); }", "struct Node { public Node[] Items; public Node(Node[] items) { Items = items; } }"),
        Runs("cleanup on return and break", "var log = new int[1]; var i = 0; while (true) { using var a = new Log(log, 1); await Task.Delay(0); i = i + 1; if (i == 2) { break; } } await F(log); return log[0] - 70;", "static async Task F(int[] log) { using var a = new Log(log, 2); await Task.Delay(0); return; }"),
        Runs("timers end in order", "var log = new int[1]; await TaskGroup.Open(async group => { var c = Task.Delay(30); var a = Task.Delay(10); var b = Task.Delay(20); await a; log[0] = 1; await b; log[0] = log[0] * 4; await c; log[0] = log[0] * 10 + 2; }); return log[0];"),
        Runs("many timers", "var all = new Task<int>?[200]; var i = 0; while (i < 200) { all[i] = After(i * 7919 % 50); i = i + 1; } var sum = 0; while (i > 0) { i = i - 1; if (all[i] is Task<int> t) { sum = sum + await t; } } return sum - 4900 + 42;", "static async Task<int> After(int ms) { await Task.Delay(ms); return ms; }"),
        ("async: negative delay", () => AssertProgramPanic("", "static async Task Main() { await Task.Delay(0 - 1); }", "Ava panic")),

        // Values that are not sendable.
        Runs("local values if awaited at once", "var d = new Data(); await Use(d); return await Use(d) + (await Make()).Value + 38;"),
        Rejects("argument", "var d = new Data(); var t = Use(d); return await t;", "This call starts a task that shares a 'Data' with the code here, which is not sendable: its field 'Value' can change. Await the call at once"),
        Rejects("argument of a discarded call", "_ = Use(new Data()); return 0;", "shares a 'Data'"),
        Rejects("result", "var t = Make(); return (await t).Value;", "The result of this task has type 'Data', which is not sendable"),
        Rejects("receiver", "var c = new C(); var t = c.F(); return await t;", "shares a 'C'", types: "class C { public int V; public async Task<int> F() => V; }"),
        Rejects("implicit receiver", "return 0;", "shares a 'C'", types: "class C { public int V; public async Task<int> F() => V; public async Task<int> G() { var t = F(); return await t; } }"),
        Rejects("interface", "I c = new C(); var t = c.F(); return await t;", "shares a 'I'", types: "interface I { Task<int> F(); } class C : I { public int V; public async Task<int> F() => V; }"),
        Rejects("function value", "var d = new Data(); () -> Task<int> f = async () => { d.Value = 1; return 1; }; var t = f(); return await t;", "shares a '() -> Task<int>'"),
        Rejects("argument of a sendable function", "Sendable<(Data) -> Task<int>> f = async d => d.Value; var t = f(new Data()); return await t;", "shares a 'Data'"),
        Rejects("unconstrained type", "return 0;", "shares a 'T'", "static async Task<T> F<T>(T x) => x; static async Task<T> G<T>(T x) { var t = F(x); return await t; }"),
        Rejects("lambda that forwards", "var d = new Data(); () -> Task<int> f = () => Use(d); return await f();", "shares a 'Data'"),
        Rejects("Open that is not awaited", "var d = new Data(); var t = TaskGroup.Open(async group => d.Value); return await t;", "shares 'd' with the code here"),
        Rejects("Run with local values", "var d = new Data(); return await TaskGroup.Open(async group => { var t = group.Run(() => d.Value); return await t; });", "it captures 'd'"),
        Rejects("Run with a local result", "return await TaskGroup.Open(async group => { var t = group.Run(() => new Data()); return (await t).Value; });", "'Data' is not sendable, which 'T' requires"),

        // Generic code that does not know that it starts a task.
        Rejects("generic call of an async lambda", "var d = new Data(); var t = Call(async () => await Use(d)); return await t;", "cannot be used as '() -> R' here", "static R Call<R>(() -> R f) => f();"),
        Rejects("generic call with a local argument", "var t = Call(async (Data d) => await Use(d), new Data()); return await t;", "cannot be used as '(A) -> R' here", "static R Call<A, R>((A) -> R f, A a) => f(a);"),
        Rejects("generic call of a function value", "var d = new Data(); () -> Task<int> f = async () => await Use(d); var t = Call(f); return await t;", "cannot be used as '() -> R' here", "static R Call<R>(() -> R f) => f();"),
        Rejects("generic call with an explicit type", "var d = new Data(); var t = Call<Task<int>>(async () => await Use(d)); return await t;", "cannot be used as '() -> R' here", "static R Call<R>(() -> R f) => f();"),
        Rejects("generic constructor", "var d = new Data(); () -> Task<int> f = async () => await Use(d); var t = new Lazy<Task<int>>(f).Get(); return await t;", "cannot be used as '() -> R' here", types: "class Lazy<R>(() -> R f) { () -> R f = f; public R Get() => f(); }"),
        Rejects("generic base constructor", "return 0;", "cannot be used as '() -> R' here", types: "class Lazy<R> { () -> R f; public Lazy(() -> R f) { this.f = f; } } class Mine : Lazy<Task<int>> { public Mine(() -> Task<int> f) : base(f) { } }"),
        Rejects("generic field", "() -> Task<int> f = async () => 1; var l = new Lazy<Task<int>>(); l.F = f; return 0;", "cannot be used as '() -> R?' here", types: "class Lazy<R> { public (() -> R)? F; }"),
        Rejects("generic property", "() -> Task<int> f = async () => 1; var l = new Lazy<Task<int>>(); l.F = f; return 0;", "cannot be used as '() -> R' here", types: "class Lazy<R> { public () -> R F { set { } } }"),
        Rejects("generic function in an Option", "() -> Task<int> f = async () => 1; var t = Call(Some(f)); return await t;", "cannot be used as 'Option<() -> R>' here", "static R Call<R>(Option<() -> R> f) => f switch { Some(var g) => g(), None => panic() };"),
        Rejects("wrapped generic call", "var d = new Data(); var g = Wrap(async () => await Use(d)); var t = g(); return await t;", "cannot be used as '() -> R' here", "static () -> R Wrap<R>(() -> R f) => () => f();"),
        Rejects("generic array of functions", "() -> Task<int> f = async () => 1; var t = Call(new () -> Task<int>[] { f }); return await t;".Replace("new () -> Task<int>[] { f }", "Wrap(f)"), "cannot be used as 'Slice<() -> R>' here", "static R Call<R>(Slice<() -> R> f) => f[0](); static Slice<T> Wrap<T>(T x) => new T[1](x)[..];"),
        Rejects("generic interface", "return 0;", "cannot be 'async', because 'I<R>.F' is not declared to return a task", types: "interface I<R> { R F(Data d); } class C : I<Task<int>> { public async Task<int> F(Data d) => d.Value; }"),
        Rejects("generic base method", "return 0;", "cannot be 'async', because 'B<R>.F' is not declared to return a task", types: "abstract class B<R> { public abstract R F(Data d); } class C : B<Task<int>> { public override async Task<int> F(Data d) => d.Value; }"),
        Rejects("generic interface that returns a function", "return 0;", "cannot be used as '(Data) -> R' here", types: "interface I<R> { (Data) -> R F(); } class C : I<Task<int>> { public (Data) -> Task<int> F() => async d => d.Value; }"),
        Runs("generic call of sendable async lambdas", "var a = Map(1, async x => await Later(x) + 1); var b = Map(\"s\", s => Later(39)); return await a + await b + await Map(1, Later1());", "static R Map<A, R>(A a, (A) -> R f) => f(a); static Sendable<(int) -> Task<int>> Later1() => x => Later(x);"),
        Runs("generic container of tasks", "var l = new Items<Task<int>>(Later(0)); l.Set(Later(42)); return await l.Get();", types: "class Items<T>(T x) { T x = x; public void Set(T y) { x = y; } public T Get() => x; }"),

        // Other errors.
        Runs("discard", "_ = Later(1); var x = 41; _ = x; _ = (1, \"a\"); return x + 1;"),
        Rejects("discarded lambda", "_ = () => 1; return 0;", "Cannot tell the type of 'lambda' here"),
        Error("discarded void call", "static void F() { _ = F(); }", "A void call does not produce a value"),
        Rejects("unused task", "Later(1); return 0;", "Nothing uses this task. Write 'await' before the call"),
        Rejects("unused task in a lambda", "() -> void f = () => Later(1); return 0;", "Nothing uses this task"),
        Error("await in an ordinary function", "static int F() => await Later(1);", "'await' can only be used in an async function or lambda"),
        Error("await in an ordinary lambda", "static async Task<int> F() { () -> int f = () => await Later(1); return f(); }", "'await' can only be used in an async function or lambda"),
        Error("await in a fixed block", "static async unsafe Task<int> F(int[] a) { fixed (int* p = a) { await Task.Delay(1); } return 1; }", "'await' cannot be used in a 'fixed' block"),
        Error("await without a task", "static async Task<int> F() => await 1;", "'await' needs a task, not 'int'"),
        Error("await with a possible null", "static async Task<int> F(Task<int>? t) => await t;", "might be null"),
        Error("async void", "static async void F() { }", "An async function must return 'Task' or 'Task<T>'"),
        Error("async int", "static async int F() => 1;", "An async function must return 'Task' or 'Task<T>'"),
        Error("async extern", "[Import(\"getpid\")] static async extern Task<int> F();", "it has no body"),
        Error("async property", "static async Task<int> P => Later(1);", "Only a function or a lambda can be 'async'"),
        Error("async lambda for an ordinary function", "static void F() { () -> int f = async () => 1; }", "An async lambda returns a task, but this one must return 'int'"),
        Error("wrong result", "static async Task<int> F() => \"a\";", "Expected 'int', found 'string'"),
        Error("missing return", "static async Task<int> F() { await Task.Delay(1); }", "does not return on every path"),
        Error("result is not a task", "static int F() => Later(1);", "Expected 'int', found 'Task<int>'"),
        Error("Task in another package's name", "static void F() { var t = new Task<int>(); }", "Every constructor of 'Task<int>' is private"),
        ("async: Main returns a task of something else", () => AssertProgramError("", "static async Task<string> Main() => \"\";", "or a task with one of these results")),
        ("async: abstract", () => AssertProgramError("abstract class C { public abstract async Task F(); }", "static int Main() { return 0; }", "it has no body")),
        ("async: error must be readonly", () => AssertProgramError("class E : IError { public string Message() => \"\"; }", "static int Main() { return 0; }", "must be a 'readonly class', because 'IError' is readonly")),
    ];

    private static (string, Action) Runs(string name, string body, string members = "", string types = "") =>
        ($"async: {name}", () => AssertProgram(Types + types, $"{Helpers}{members} static async Task<int> Main() {{ {body} }}", 42));

    private const string Resources = """
        readonly class E : IError { public string Message() => "e"; }
        interface IOther : IDisposable { }
        unsafe class Count : ISendable { public int Open; public int Closed; public int After; public TaskGroup? Group; }
        unsafe class Res : IOther, ISendable { Count c; public Res(Count c) { this.c = c; c.Open += 1; if (c.Group is TaskGroup g) { g.Cancel(); } } public void Dispose() { c.Closed += 1; } }
        unsafe class Sub : Res, ISendable { public Sub(Count c) : base(c) { } }
        struct Held { public int N; public Res R; public Held(Res r) { N = 1; R = r; } }
        class Source<T>(() -> Task<T> f) { () -> Task<T> f = f; public async Task<T> Get() { var x = await f(); return x; } }

        """;

    private const string Openers = """
        static async Task<Res> Open(Count c) { await Task.Delay(0); return new Res(c); }
        static async Task<Res> OpenShared(Count c) { await Task.Delay(0); return new Res(c); }
        static async Task<Result<Res, E>> TryOpen(Count c) { await Task.Delay(0); return Ok(new Res(c)); }
        static async Task<(Res, int)> Pair(Count c) { await Task.Delay(0); return (new Res(c), 1); }
        static async Task<Held> Hold(Count c) { await Task.Delay(0); return new Held(new Res(c)); }
        static async Task<Res?> Maybe(Count c) { await Task.Delay(0); return new Res(c); }
        static async Task<Res[]> Many(Count c) { await Task.Delay(0); return new Res[] { new Res(c) }; }
        static async Task<IOther> AsOther(Count c) { await Task.Delay(0); return new Res(c); }
        static async Task<Sub> Derived(Count c) { await Task.Delay(0); return new Sub(c); }
        static async Task<() -> Res> Factory(Count c) => () => new Res(c);
        static async Task<int> Now() => 1;
        static async Task<string> Text() => "a";
        static async Task<T> Pass<T>(() -> Task<T> f) { var x = await f(); return x; }
        static async Task<Result<T, X>> PassAll<T, X>(() -> Task<Result<T, X>> f) { var x = (await f())?; return Ok(x); }

        """;

    /// <summary>The group is canceled when the resource is created, so before the await that waits for it goes on.</summary>
    private static (string, Action) Delivers(string name, string body, string result = "int", string value = "1") => ($"async: canceled task gets its result: {name}", () => AssertProgram(
        Types + Resources, $"{Helpers}{Openers} static async Task<{result}> Run(Count log) {{ {body} await Task.CheckCanceled(); log.After += 1; return {value}; }} " +
        "static async Task<int> Main() { var log = new Count(); var isCanceled = await TaskGroup.Open(async group => { log.Group = group; var t = group.RunAsync(() => Run(log)); return await t.Outcome() is None; }); " +
        "if (isCanceled && log.Open == 1 && log.Closed == 1 && log.After == 0) { return 42; } return 1 + log.Open * 2 + log.Closed * 4 + log.After * 8; }", 42));

    private static (string, Action) Stops(string name, string body) => ($"async: canceled task stops: {name}", () => AssertProgram(
        Types + Resources, $"{Helpers}{Openers} static async Task<int> Run(Count log) {{ {body} return 1; }} " +
        "static async Task<int> Main() { var log = new Count(); return await TaskGroup.Open(async group => { var t = group.RunAsync(async () => { group.Cancel(); return await Run(log); }); return await t.Outcome() switch { None => 42, Some(_) => 1 }; }); }", 42));

    private static (string, Action) Rejects(string name, string body, string message, string members = "", string types = "") =>
        ($"async rejects: {name}", () => AssertProgramError(Types + types, $"{Helpers}{members} static async Task<int> Main() {{ {body} }}", message));

    private static (string, Action) Error(string name, string members, string message) =>
        ($"async rejects: {name}", () => AssertProgramError(Types, $"{Helpers}{members} static int Main() {{ return 0; }}", message));
}
