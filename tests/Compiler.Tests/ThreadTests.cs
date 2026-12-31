using static Ava.Compiler.Tests.Program;

namespace Ava.Compiler.Tests;

/// <summary>Tasks on several threads, and what they share.</summary>
internal static class ThreadTests
{
    private const string Types = "class Data { public int Value; public void Add(int x) { Value = Value + x; } } ";

    public static readonly (string Name, Action Body)[] All =
    [
        Runs("many tasks", "return await TaskGroup.Open(async group => { var tasks = new Task<int>?[100]; var i = 0; while (i < 100) { var n = i; tasks[i] = group.Run(() => n); i = i + 1; } var sum = 0; while (i > 0) { i = i - 1; if (tasks[i] is Task<int> t) { sum = sum + await t; } } return sum - 4908; });"),
        // Both functions wait until the other one runs.
        ("threads: tasks run in parallel", () => AssertThreads("return await TaskGroup.Open(async group => { var a = new AtomicInt(0); var x = group.Run(() => { a.Add(1); while (a.Load() < 2) { } return 20; }); var y = group.Run(() => { a.Add(1); while (a.Load() < 2) { } return 22; }); return await x + await y; });", "2", "4")),
        ("threads: timer during a long calculation", () => AssertThreads("return await TaskGroup.Open(async group => { var stop = new AtomicInt(0); var x = group.Run(() => { while (stop.Load() == 0) { } return 42; }); await Task.Delay(5); stop.Store(1); return await x; });", "2", "4")),
        ("threads: wrong setting", () => AssertFailure("AVA_THREADS", "0", 2, "AVA_THREADS must be a number from 1 to 1024")),

        // Locks.
        Runs("lock", "var m = new Lock<Data>(() => new Data()); await TaskGroup.Open(async group => { var i = 0; while (i < 20) { _ = group.Run(() => { var k = 0; while (k < 50) { m.With(d => d.Add(1)); k = k + 1; } return 0; }); i = i + 1; } }); return m.With(d => d.Value) - 958;"),
        Runs("lock inside another", "var a = new Lock<Data>(() => new Data()); var b = new Lock<Data>(() => new Data()); return a.With(d => { d.Value = 40; return b.With(e => { e.Value = 2; return e.Value; }) + 0; }) + a.With(d => d.Value);"),
        Runs("lock in a static field", "M.With(d => { d.Value = 42; }); return M.With(d => d.Value);", "static readonly Lock<Data> M = new Lock<Data>(() => new Data());"),
        ("threads: lock locked twice", () => AssertProgramPanic(Types, "static int Main() { var m = new Lock<Data>(() => new Data()); return m.With(d => m.With(e => 1)); }", "this code already holds the lock")),
        Rejects("lock value as a result", "var m = new Lock<Data>(() => new Data()); return m.With(d => d).Value;", "'Data' is not sendable, which 'R' requires"),
        Rejects("lock value assigned to a variable", "var m = new Lock<Data>(() => new Data()); var x = new Data(); m.With(d => { x = d; }); return x.Value;", "is not sendable, because"),
        Rejects("lock around a shared value", "var d = new Data(); var m = new Lock<Data>(() => d); return 0;", "it captures 'd'"),
        Rejects("await in a lock", "var m = new Lock<Data>(() => new Data()); await m.With(async d => { await Task.Delay(1); d.Value = 1; }); return 0;", "cannot be used as 'Sendable<(T) -> R>' here"),

        Runs("lock kinds", "return await Try(LockKind.Standard) + await Try(LockKind.Spin) + await Try(LockKind.Fair);", "static async Task<int> Try(LockKind kind) { var l = new Lock<Data>(() => new Data(), kind); await TaskGroup.Open(async group => { var i = 0; while (i < 14) { _ = group.Run(() => { var k = 0; while (k < 30) { l.With(d => d.Add(1)); k = k + 1; } return 0; }); i = i + 1; } }); return l.With(d => d.Value) / 30; } "),
        Runs("async lock", "return await Try(LockKind.Standard) + await Try(LockKind.Fair) + 2;", "static async Task<int> Try(LockKind kind) { var l = new Lock<Data>(() => new Data(), kind); await TaskGroup.Open(async group => { var i = 0; while (i < 20) { var n = i; _ = group.RunAsync(() => l.WithAsync(async d => { var before = d.Value; await Task.Delay(n % 2); d.Value = before + 1; return 0; })); _ = group.Run(() => { l.With(d => d.Add(1)); return 0; }); i = i + 1; } }); return l.With(d => d.Value) / 2; } "),
        Runs("async lock result", "var l = new Lock<Data>(() => new Data()); await l.WithAsync(async d => { await Change(d); }); return await l.WithAsync(async d => d.Value);", "static async Task Change(Data d) { await Task.Delay(1); d.Value = 42; } "),
        Runs("fair lock keeps the order", "var l = new Lock<Data>(() => new Data(), LockKind.Fair); await TaskGroup.Open(async group => { _ = l.WithAsync(async d => { await Task.Delay(2); }); var i = 1; while (i <= 5) { var n = i; _ = l.WithAsync(async d => { await Task.Delay(0); d.Value = d.Value * 10 + n; }); i = i + 1; } }); return await l.WithAsync(async d => d.Value) - 12303;"),
        Runs("canceled while waiting for a lock", "return await Try(LockKind.Standard) + await Try(LockKind.Fair);", "static async Task<int> Try(LockKind kind) { var l = new Lock<Data>(() => new Data(), kind); var isLate = new AtomicInt(0); var first = l.WithAsync(async d => { while (isLate.Load() == 0) { await Task.Delay(1); } d.Add(1); }); var none = await Task.Timeout(1, () => l.WithAsync(async d => { d.Add(100); })); var last = l.WithAsync(async d => { d.Add(20); }); isLate.Store(1); await first; await last; if (none is Some(_)) { return 0; } return l.With(d => d.Value); } "),
        Runs("canceled while holding a lock", "var l = new Lock<Data>(() => new Data()); var began = new AtomicInt(0); await TaskGroup.Open(async group => { var t = group.RunAsync(() => l.WithAsync(async d => { d.Add(42); began.Store(1); await Task.Delay(100000); d.Add(1); })); while (began.Load() == 0) { await Task.Delay(1); } group.Cancel(); await t.Outcome(); }).Outcome(); return l.With(d => d.Value);"),
        Runs("lock is held until all tasks inside end", "var l = new Lock<Data>(() => new Data()); var done = new AtomicInt(0); _ = l.WithAsync(async d => { _ = Late(done); }); return l.With(d => done.Load());", "static async Task Late(AtomicInt done) { await Task.Delay(2); done.Store(42); } "),
        ("threads: spin lock in async code", () => AssertProgramPanic(Types, "static async Task Main() { var l = new Lock<Data>(() => new Data(), LockKind.Spin); await l.WithAsync(async d => { d.Add(1); }); }", "cannot be used with 'WithAsync'")),
        ("threads: async lock taken twice", () => AssertProgramPanic(Types, "static async Task Main() { var l = new Lock<Data>(() => new Data()); await l.WithAsync(async d => { await Task.Delay(1); await l.WithAsync(async e => { }); }); }", "this code already holds the lock")),
        ("threads: lock taken inside an async one", () => AssertProgramPanic(Types, "static async Task Main() { var l = new Lock<Data>(() => new Data()); await l.WithAsync(async d => { await Task.Delay(1); l.With(e => { }); }); }", "this code already holds the lock")),
        // Found by a review: threads that wait for a lock must not keep others from running.
        Runs("waiting for two locks", "var a = new Lock<Data>(() => new Data()); var b = new Lock<Data>(() => new Data()); await TaskGroup.Open(async group => { _ = group.RunAsync(() => b.WithAsync(async x => { await Task.Delay(30); x.Value = 1; return 0; })); await Task.Delay(5); var i = 0; while (i < 24) { _ = group.Run(() => a.With(x => b.With(y => { y.Add(1); return 0; }))); i = i + 1; } }); return b.With(y => y.Value) + 17;"),
        ("threads: canceled just as the lock becomes free", () => AssertThreads("var r = 0; while (r < 150) { await TaskGroup.Open(async g => { var k = 0; while (k < 8) { var n = r + k * 997; _ = g.RunAsync(() => Round(n)); k = k + 1; } }); r = r + 1;  } return 42;", ["2", "8"],
            "static int Spin(int n) { var i = 0; var s = 0; while (i < n) { s = (s + i) % 7; i = i + 1; } return s; } static async Task<int> Round(int r) { var l = new Lock<Data>(() => new Data()); var go = new AtomicInt(0); await TaskGroup.Open(async all => { _ = all.RunAsync(() => l.WithAsync(async b => { go.Add(1); while (go.Load() < 2) { await Task.Delay(0); } Spin(r % 400); return 0; })); while (go.Load() < 1) { await Task.Delay(0); } var gone = await TaskGroup.Open(async g => { var first = g.RunAsync(() => l.WithAsync(async b => { b.Add(1); return 0; })); await Task.Delay(1); _ = all.RunAsync(() => l.WithAsync(async b => { b.Add(1); return 0; })); await Task.Delay(1); go.Add(1); Spin(r / 400 % 50 * 20); g.Cancel(); return 0; }).Outcome(); }); return 0; }", "")),
        Runs("canceled task that forwards another", "var slow = Slow(); return await TaskGroup.Open(async group => { var t = group.RunAsync(() => slow); await Task.Delay(5); group.Cancel(); return await t.Outcome(); }) switch { None => 42, Some(var v) => v };", "static async Task<int> Slow() { await Task.Delay(200); return 1; }"),
        Runs("timeout around a group that forwards", "var slow = Slow(); return await Task.Timeout(5, async () => await TaskGroup.Open(g => slow)) switch { None => 42, Some(var v) => v };", "static async Task<int> Slow() { await Task.Delay(200); return 1; }"),
        Runs("timeout around a lock that forwards", "var slow = Slow(); var l = new Lock<int>(() => 1); return await Task.Timeout(5, async () => await l.WithAsync(s => slow)) switch { None => 40 + l.With(x => x + 1), Some(var v) => v };", "static async Task<int> Slow() { await Task.Delay(200); return 1; }"),
        Runs("timeout that forwards", "var slow = Slow(); return await Task.Timeout(5, () => slow) switch { None => 40, Some(var v) => v } + await Task.Timeout(5000, () => slow) switch { None => 0, Some(var v) => v + 1 };", "static async Task<int> Slow() { await Task.Delay(200); return 1; }"),
        Runs("timeout of nothing", "return await Task.Timeout<int>(0, async () => { while (true) { await Task.CheckCanceled(); } }) switch { None => 40, Some(var v) => v } + await Task.Timeout(0, async () => 2) switch { None => 0, Some(var v) => v };", "static async Task<int> Slow() { await Task.Delay(200); return 1; }"),
        ("threads: polling beside a calculation", () => AssertThreads("var f = new AtomicInt(0); await TaskGroup.Open(async g => { _ = g.RunAsync(async () => { while (f.Load() == 0) { await Task.Delay(0); } return 0; }); unsafe { usleep(5000); } _ = g.Run(() => { f.Store(1); return 0; }); while (f.Load() == 0) { } return 0; }); return 42;", ["2"], "[Import(\"usleep\")] static extern int usleep(int n);", "")),
        Rejects("async lock value as a result", "var l = new Lock<Data>(() => new Data()); return (await l.WithAsync(async d => d)).Value;", "'Data' is not sendable, which 'R' requires"),
        Rejects("async lock value in a task that goes on", "var l = new Lock<Data>(() => new Data()); await l.WithAsync(async d => { _ = Use(d); }); return 0;", "shares a 'Data'"),

        // Atomic numbers.
        Runs("atomic numbers", "var a = new AtomicInt(0); var b = new AtomicLong(5000000000L); await TaskGroup.Open(async group => { var i = 0; while (i < 20) { _ = group.Run(() => { var k = 0; while (k < 50) { a.Add(1); b.Add(-1L); k = k + 1; } return 0; }); i = i + 1; } }); if (b.Load() != 4999999000L) { return 1; } b.Store(7L); if (b.CompareExchange(6L, 1L) || !b.CompareExchange(7L, 8L) || b.Load() != 8L || b.Add(2L) != 10L) { return 2; } if (a.CompareExchange(1, 0) || !a.CompareExchange(1000, 41)) { return 3; } return a.Add(1);"),
        ("threads: atomic overflow", () => AssertProgramPanic("", "static int Main() { var a = new AtomicInt(2147483647); return a.Add(1); }", "integer overflow")),
        ("threads: atomic long overflow", () => AssertProgramPanic("", "static int Main() { var a = new AtomicLong(-9223372036854775807L); a.Add(-2L); return 0; }", "integer overflow")),

        // Channels.
        Runs("channel in order", "var c = new Channel<int>(2); return await TaskGroup.Open(async group => { _ = group.RunAsync(async () => { var i = 0; while (i < 50) { await c.Send(i); i = i + 1; } c.Close(); return 0; }); var next = 0; while (await c.Receive() is Some(var x)) { if (x != next) { return 1; } next = next + 1; } return next - 8; });"),
        Runs("channel between many tasks", "var c = new Channel<int>(3); var sum = new AtomicInt(0); await TaskGroup.Open(async group => { var i = 0; while (i < 5) { _ = group.RunAsync(async () => { var k = 0; while (k < 20) { await c.Send(k); k = k + 1; } return 0; }); _ = group.RunAsync(async () => { var k = 0; while (k < 20) { if (await c.Receive() is Some(var x)) { sum.Add(x); } k = k + 1; } return 0; }); i = i + 1; } }); return sum.Load() - 908;"),
        Runs("closed channel", "var c = new Channel<string>(2); if (!await c.Send(\"a\")) { return 1; } c.Close(); c.Close(); if (await c.Send(\"b\")) { return 2; } if (await c.Receive() is Some(\"a\")) { if (await c.Receive() is None) { return 42; } } return 3;"),
        Runs("close wakes senders and receivers", "var full = new Channel<int>(1); var empty = new Channel<int>(1); await full.Send(1); var s = full.Send(2); var r = empty.Receive(); full.Close(); empty.Close(); if (!await s && await r is None && await full.Receive() is Some(1) && await full.Receive() is None) { return 42; } return 1;"),
        Runs("canceled receiver takes nothing", "var c = new Channel<int>(1); var r = await Task.Timeout(1, () => c.Receive()); await c.Send(42); if (r is Some(_)) { return 1; } return await c.Receive() switch { Some(var x) => x, None => 0 };"),
        Runs("canceled sender sends nothing", "var c = new Channel<int>(1); await c.Send(42); var r = await Task.Timeout(1, () => c.Send(1)); if (r is Some(_)) { return 1; } var x = await c.Receive(); c.Close(); if (await c.Receive() is Some(_)) { return 2; } return x switch { Some(var y) => y, None => 0 };"),
        ("threads: channel without room", () => AssertProgramPanic("", "static int Main() { var c = new Channel<int>(0); return 0; }", "a channel needs room for at least one value")),
        ("threads: nobody sends", () => AssertProgramPanic("", "static async Task Main() { var c = new Channel<int>(1); await c.Receive(); }", "every task is waiting for another one")),
        Rejects("channel of arrays", "var c = new Channel<int[]>(1); return 0;", "'int[]' is not sendable, which 'T' requires"),

        // Descriptors and blocking calls.
        Runs("wait to read", "var (r, w) = Open(); var t = Task.UntilReadable(r); await Task.Delay(1); Put(w, 42); await t; await Task.UntilReadable(r); return (int)Take(r);", Foreign),
        Runs("wait to write", "var (r, w) = Open(); await Task.UntilWritable(w); while (true) { var before = Used.Load(); Fill(w); if (Used.Load() == before) { break; } } var t = Task.UntilWritable(w); var n = 0L; await Task.Delay(1); while (n < (long)Used.Load()) { n = n + Take(r); } await t; Put(w, 42); return (int)Take(r);", Foreign + "static readonly AtomicInt Used = new AtomicInt(0); static void Fill(int f) { var b = new byte[1000]; unsafe { fixed (byte* p = b) { var n = Write(f, p, 1000UL); if (n > 0L) { Used.Add((int)n); } } } } "),
        Runs("several tasks wait for one descriptor", "var (r, w) = Open(); var a = Task.UntilReadable(r); var b = Task.UntilReadable(r); var c = await Task.Timeout(1, () => Task.UntilReadable(r)); if (c is Some(_)) { return 1; } Put(w, 42); await a; await b; return (int)Take(r);", Foreign),
        Runs("closed at the other end", "var (r, w) = Open(); var t = Task.UntilReadable(r); unsafe { Close(w); } await t; return (int)Take(r) + 42;", Foreign),
        Runs("nothing to wait for", "await Task.UntilReadable(-1); await Task.UntilWritable(1000000); return 42;"),
        Runs("canceled wait", "var (r, w) = Open(); var t = await Task.Timeout(1, () => Task.UntilReadable(r)); return t switch { None => 42, _ => 0 };", Foreign),
        Runs("pipes between tasks", "return await TaskGroup.Open(async group => { var i = 0; while (i < 10) { var (r, w) = Open(); _ = group.RunAsync(async () => { var k = 0; while (k < 10) { Put(w, 1); await Task.Delay(k % 2); k = k + 1; } unsafe { Close(w); } return 0; }); _ = group.RunAsync(async () => { while (true) { await Task.UntilReadable(r); var n = Take(r); if (n == 0L) { return 0; } if (n > 0L) { Sum.Add((int)n); } } }); i = i + 1; } return 0; }) + Sum.Load() - 58;", Foreign + "static readonly AtomicInt Sum = new AtomicInt(0); "),
        ("threads: others go on during a blocking call", () => AssertThreads("var ticks = new AtomicInt(0); return await TaskGroup.Open(async group => { _ = group.RunAsync(async () => { while (ticks.Load() < 42) { await Task.Delay(0); ticks.Add(1); } return 0; }); while (ticks.Load() < 42) { unsafe { Sleep(100u); } } return ticks.Load(); });", ["1", "2"], Foreign, "")),
        ("threads: timers go on during a blocking call", () => AssertThreads("var ticks = new AtomicInt(0); return await TaskGroup.Open(async group => { _ = group.RunAsync(async () => { while (ticks.Load() < 42) { await Task.Delay(1); ticks.Add(1); } return 0; }); while (ticks.Load() < 42) { unsafe { Sleep(100u); } } return ticks.Load(); });", ["1", "2"], Foreign, "")),
        Runs("blocking call in a lock", "var m = new Lock<Data>(() => new Data()); await TaskGroup.Open(async group => { var i = 0; while (i < 8) { _ = group.Run(() => { m.With(d => { unsafe { Sleep(50u); } d.Add(1); }); return 0; }); i = i + 1; } }); return m.With(d => d.Value) + 34;", Foreign),
        Runs("blocking call before Main", "return N + 42;", Foreign + "static readonly int N = Nap(); static int Nap() { unsafe { return Sleep(1u); } } "),
        ("threads: timeout of a calculation", () => AssertThreads("var r = await Task.Timeout<int>(5, async () => { while (true) { await Task.CheckCanceled(); } }); return r switch { None => 42, _ => 0 };", "2", "4")),

        // Tasks and groups before Main and on other threads.
        Runs("task in a static field", "return await T;", "static readonly Task<int> T = Later(42);"),
        Runs("random trees of tasks", "var seed = 1; while (seed <= 8) { var open = new AtomicInt(0); var s = seed; await Task.Timeout(3, async () => await Node(open, s, 3)); if (open.Load() != 0) { return seed; } seed = seed + 1; } return 42;",
            "static int Next(int seed, int n) => (int)(((long)seed * 48271L + (long)n * 7919L + 11L) % 2147483647L); static async Task<int> Node(AtomicInt open, int seed, int depth) { open.Add(1); using var held = new Held(open); if (depth == 0) { await Task.Delay(seed % 3); return 1; } var kind = Next(seed, 1) % 4; var result = await TaskGroup.Open(async group => { var i = 0; while (i < 3) { var n = Next(seed, 10 + i); _ = group.RunAsync(() => Node(open, n, depth - 1)); i = i + 1; } if (kind == 0) { group.Cancel(); } if (kind == 1) { await Task.Delay(1); group.Cancel(); } return 1; }).Outcome(); return 1; }",
            "readonly class Held(AtomicInt open) : IDisposable { readonly AtomicInt open = open; public void Dispose() { open.Add(-1); } } "),
    ];

    private const string Foreign = "[Import(\"pipe2\")] static extern int Pipe(int* f, int flags); [Import(\"read\")] static extern long Read(int f, byte* b, ulong n); [Import(\"write\")] static extern long Write(int f, byte* b, ulong n); [Import(\"close\")] static extern int Close(int f); [Import(\"usleep\"), Blocking] static extern int Sleep(uint time); static (int, int) Open() { var f = new int[2]; unsafe { fixed (int* p = f) { if (Pipe(p, 2048) != 0) { panic(); } } } return (f[0], f[1]); } static void Put(int f, int n) { var b = new byte[1000]; unsafe { fixed (byte* p = b) { Write(f, p, (ulong)n); } } } static long Take(int f) { var b = new byte[1000]; unsafe { fixed (byte* p = b) { return Read(f, p, 1000UL); } } } ";

    private const string Helpers = "static async Task Use(Data d) { await Task.Delay(1); d.Value = 1; } static async Task<int> Later(int x) { await Task.Delay(1); return x; } ";

    private static string Source(string types, string members, string body) =>
        $"{Types}{types} class Program {{ {Helpers}{members} static async Task<int> Main() {{ {body} }} }}";

    /// <summary>Runs the program on one thread, on a few, and on as many as there are cores.</summary>
    private static (string, Action) Runs(string name, string body, string members = "", string types = "") => ($"threads: {name}", () =>
    {
        AssertProgram(Types + types, $"{Helpers}{members} static async Task<int> Main() {{ {body} }}", 42);
        AssertThreads(body, ["1", "3"], members, types);
    });

    private static (string, Action) Rejects(string name, string body, string message) =>
        ($"threads reject: {name}", () => AssertProgramError(Types, $"{Helpers} static async Task<int> Main() {{ {body} }}", message));

    private static void AssertThreads(string body, params string[] counts) => AssertThreads(body, counts, "", "");

    private static void AssertThreads(string body, string[] counts, string members, string types)
    {
        foreach (var count in counts)
        {
            var result = BuildAndRun(Source(types, members, body), [("AVA_THREADS", count)], stress: false);
            Assert.Equal(42, result.ExitCode, $"With {count} threads: {result}.");
        }
    }

    private static void AssertFailure(string variable, string value, int exitCode, string message)
    {
        var result = BuildAndRun(Source("", "", "return 42;"), [(variable, value)], stress: false);
        Assert.Equal(exitCode, result.ExitCode, $"{result}");
        Assert.True(result.Error.Contains(message, StringComparison.Ordinal), $"{result}");
    }
}
