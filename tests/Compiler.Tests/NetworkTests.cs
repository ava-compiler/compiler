using static Ava.Compiler.Tests.Program;

namespace Ava.Compiler.Tests;

/// <summary>Ava.Net: TCP, UDP, and addresses (D246, D252). All of it stays on this computer.</summary>
internal static class NetworkTests
{
    private const string Pair = """
        static async Task<Result<(TcpStream, TcpStream), NetworkError>> Connect() {
            using var l = TcpListener.Listen("127.0.0.1:0")?;
            var a = (await TcpStream.Connect(l.LocalAddress.ToString()))?;
            return Ok((a, (await l.Accept())?));
        }
        """;

    private const string Close = """
        static async Task<int> Read(TcpStream s) => Closed(await s.Read(new byte[4][..]));
        static async Task<int> Fill(TcpStream s) { var b = new byte[100000]; while (true) { var r = await s.Write(b[..]); if (r is Err(_)) { return Closed(r); } } }
        static async Task<int> Accept(TcpListener l) => Closed(await l.Accept());
        static async Task<int> Receive(UdpSocket u) => Closed(await u.ReceiveFrom(new byte[4][..]));
        static int Closed<T>(Result<T, NetworkError> r) { if (r is Err({ Kind: NetworkErrorKind.Closed })) { return 1; } return 0; }
        """;

    public static (string Name, Action Body)[] All =>
    [
        Runs("echo for many clients", """
            using var l = TcpListener.Listen("127.0.0.1:0")?;
            var address = l.LocalAddress.ToString();
            var sum = await TaskGroup.Open(async g => {
                var server = g.RunAsync(() => Serve(l, 20));
                var clients = new List<Task<Result<int, NetworkError>>>();
                for (var i = 0; i < 20; i++) { var n = i; clients.Add(g.RunAsync(() => Talk(address, n))); }
                var total = 0;
                foreach (var c in clients) { total += await c switch { Ok(var n) => n, Err(_) => 1000 }; }
                if (await server is Err(_)) { return 0; }
                return total;
            });
            return Ok(sum - 148);
            """, """
            static async Task<Result<(), NetworkError>> Serve(TcpListener l, int count) {
                return await TaskGroup.Open(async g => await AcceptAll(g, l, count));
            }
            static async Task<Result<(), NetworkError>> AcceptAll(TaskGroup g, TcpListener l, int count) {
                for (var i = 0; i < count; i++) { var s = (await l.Accept())?; _ = g.RunAsync(() => Echo(s)); }
                return Ok(());
            }
            static async Task<Result<(), NetworkError>> Echo(TcpStream s) {
                using var own = s;
                var b = new byte[7];
                while (true) { var n = (await own.Read(b[..]))?; if (n == 0) { return Ok(()); } (await own.Write(b[..n]))?; }
            }
            static async Task<Result<int, NetworkError>> Talk(string address, int n) {
                using var s = (await TcpStream.Connect(address))?;
                var b = new byte[20];
                for (var round = 0; round < 5; round++) {
                    (await s.Write(new byte[20](i => (byte)(i + n + round))[..]))?;
                    var have = 0;
                    while (have < 20) { have += (await s.Read(b[have..]))?; }
                    for (var i = 0; i < 20; i++) { if (b[i] != i + n + round) { return Ok(1000); } }
                }
                return Ok(n);
            }
            """),
        // More than the system keeps, so that writing has to wait for the reader.
        Runs("much data in both directions", """
            var (a, b) = (await Connect())?;
            using var x = a; using var y = b;
            var good = await TaskGroup.Open(async g => {
                var t = g.RunAsync(() => Send(a)); var u = g.RunAsync(() => Send(b)); var v = g.RunAsync(() => Verify(a)); var w = g.RunAsync(() => Verify(b));
                return (await t is Ok(_)) && (await u is Ok(_)) && await v == Ok(42) && await w == Ok(42);
            });
            if (good) { return Ok(42); } return Ok(1);
            """, Pair + """
            static async Task<Result<(), NetworkError>> Send(TcpStream s) { return await s.Write(new byte[6000000](i => (byte)(i % 251))[..]); }
            static async Task<Result<int, NetworkError>> Verify(TcpStream s) {
                var b = new byte[50000]; var done = 0;
                while (done < 6000000) { var n = (await s.Read(b[..]))?; if (n == 0) { return Ok(1); } for (var i = 0; i < n; i++) { if (b[i] != (done + i) % 251) { return Ok(2); } } done += n; }
                return Ok(42);
            }
            """, stress: false),
        Runs("the end and a lost connection", """
            var (a, b) = (await Connect())?;
            using (var y = b) { (await b.Write("abc".ToBytes()[..]))?; }
            var space = new byte[9];
            var first = (await a.Read(space[..]))?;
            var last = (await a.Read(space[..]))?;
            var kind = NetworkErrorKind.Other;
            for (var i = 0; i < 100 && kind == NetworkErrorKind.Other; i++) { if (await a.Write(new byte[1][..]) is Err(var e)) { kind = e.Kind; } await Task.Delay(1); }
            a.Dispose(); a.Dispose();
            if (first == 3 && last == 0 && kind == NetworkErrorKind.Disconnected) { return Ok(42); } return Ok(1);
            """, Pair),
        Runs("closing wakes those who wait", """
            var (a, b) = (await Connect())?;
            var l = TcpListener.Listen("127.0.0.1:0")?; var u = UdpSocket.Bind("127.0.0.1:0")?;
            var woken = await TaskGroup.Open(async g => {
                var r = g.RunAsync(() => Read(a)); var w = g.RunAsync(() => Fill(a)); var t = g.RunAsync(() => Accept(l)); var v = g.RunAsync(() => Receive(u)); var x = g.RunAsync(() => Receive(u));
                await Task.Delay(20);
                a.Dispose(); l.Dispose(); u.Dispose();
                return await r + await w + await t + await v + await x;
            });
            b.Dispose();
            return Ok(woken * 6 + await Read(a) * 3 + await Accept(l) * 3 + await Receive(u) * 3 + await Fill(b) * 3);
            """, Pair + Close),
        // Descriptors get the numbers of closed ones at once here, so a mistake would show as a foreign message or a wait without end.
        Runs("closing while others begin", """
            for (var i = 0; i < 150; i++) {
                var (a, b) = (await Connect())?;
                var sum = await TaskGroup.Open(async g => {
                    var r = g.RunAsync(() => Read(a)); var s = g.RunAsync(() => Read(a)); var w = g.RunAsync(() => Fill(a));
                    var c = g.Run(() => a.Dispose()); var d = g.Run(() => a.Dispose());
                    return await r + await s + await w;
                });
                b.Dispose();
                if (sum != 3) { return Ok(1); }
            }
            if (File.Exists("/proc/self/fd/40")) { return Ok(2); }
            return Ok(42);
            """, Pair + Close, stress: false),
        Runs("canceled operations", """
            var (a, b) = (await Connect())?;
            using var x = a; using var y = b;
            using var l = TcpListener.Listen("127.0.0.1:0")?; using var u = UdpSocket.Bind("127.0.0.1:0")?;
            var none = (await Task.Timeout(5, () => Read(a)) is None) && (await Task.Timeout(5, () => Accept(l)) is None) && (await Task.Timeout(5, () => Receive(u)) is None) && (await Task.Timeout(20, () => Fill(b)) is None);
            // They still work.
            var space = new byte[4];
            using var c = (await TcpStream.Connect(l.LocalAddress.ToString()))?;
            using var d = (await l.Accept())?;
            (await d.Write("hi".ToBytes()[..]))?;
            if (none && (await c.Read(space[..]))? == 2 && (await a.Read(space[..]))? == 4) { return Ok(42); } return Ok(1);
            """, Pair + Close),
        // Whoever accepts a connection just as it is canceled still gets it, and its cleanup closes it.
        Runs("a server that is canceled", """
            for (var i = 0; i < 60; i++) {
                using var l = TcpListener.Listen("127.0.0.1:0")?;
                var address = l.LocalAddress.ToString();
                var delay = i % 3;
                await TaskGroup.Open(async g => {
                    var server = g.RunAsync(() => Serve(l));
                    for (var k = 0; k < 6; k++) { _ = g.RunAsync(() => Visit(address)); }
                    await Task.Delay(delay);
                    g.Cancel();
                });
            }
            if (File.Exists("/proc/self/fd/30")) { return Ok(1); } return Ok(42);
            """, """
            static async Task<Result<(), NetworkError>> Serve(TcpListener l) { while (true) { _ = Handle((await l.Accept())?); } }
            static async Task<Result<(), NetworkError>> Handle(TcpStream s) { using var own = s; var b = new byte[4]; while (true) { (await own.Write(b[..]))?; (await own.Read(b[..]))?; } }
            static async Task<Result<int, NetworkError>> Visit(string address) { while (true) { using var s = (await TcpStream.Connect(address))?; (await s.Read(new byte[4][..]))?; } }
            """, stress: false),
        Runs("messages", """
            using var u = UdpSocket.Bind("127.0.0.1:0")?; using var v = UdpSocket.Bind("127.0.0.1:0")?;
            var space = new byte[5];
            (await u.SendTo("hello".ToBytes()[..], v.LocalAddress))?; (await u.SendTo(new byte[0][..], v.LocalAddress))?; (await u.SendTo(new byte[6][..], v.LocalAddress))?; (await u.SendTo("x".ToBytes()[..], v.LocalAddress))?;
            var (n, from) = (await v.ReceiveFrom(space[..]))?; var letter = space[1]; var (empty, _) = (await v.ReceiveFrom(space[..]))?;
            var isLong = await v.ReceiveFrom(space[..]) is Err({ Kind: NetworkErrorKind.TooLong });
            var (one, _) = (await v.ReceiveFrom(space[..]))?;
            var isTooLong = await u.SendTo(new byte[70000][..], v.LocalAddress) is Err({ Kind: NetworkErrorKind.TooLong });
            var seen = new Dictionary<Address, int>(); seen[from] = 42;
            if (n == 5 && empty == 0 && one == 1 && isLong && isTooLong && letter == 'e') { return Ok(seen[u.LocalAddress]); } return Ok(1);
            """),
        Runs("both versions of the protocol", """
            using var u = UdpSocket.Bind("[::]:0")?; using var v = UdpSocket.Bind("127.0.0.1:0")?; using var w = UdpSocket.Bind("[::1]:0")?;
            var port = u.LocalAddress.Port; var space = new byte[5];
            (await v.SendTo("4".ToBytes()[..], (await Address.Find("127.0.0.1:" + port))?))?;
            var (_, four) = (await u.ReceiveFrom(space[..]))?;
            (await w.SendTo("6".ToBytes()[..], (await Address.Find("[::1]:" + port))?))?;
            var (_, six) = (await u.ReceiveFrom(space[..]))?;
            (await u.SendTo("a".ToBytes()[..], four))?;
            var (_, back) = (await v.ReceiveFrom(space[..]))?;
            if (four == v.LocalAddress && six == w.LocalAddress && six.ToString().StartsWith("[::1]:") && back.Port == port) { return Ok(42); } return Ok(1);
            """),
        Runs("addresses", """
            foreach (var good in new string[] { "127.0.0.1:0", "1.2.3.4:65535", "[::1]:80", "[2001:db8::ff]:443" }) { if ((await Address.Find(good))?.ToString() != good) { return Ok(1); } }
            foreach (var bad in new string[] { "", ":", ":80", "a", "a:", "a:b", "a:-1", "a:+1", "a:65536", "::1:80", "[::1:80", "[]:80", "1.2.3.4:80 ", "a\0b:80" }) { if (!(await Address.Find(bad) is Err({ Kind: NetworkErrorKind.InvalidAddress }))) { Console.WriteError(bad); return Ok(2); } }
            if ((await Address.Find("[::ffff:1.2.3.4]:5"))? != (await Address.Find("1.2.3.4:5"))? || (await Address.Find("localhost:7"))?.ToString() != "127.0.0.1:7") { return Ok(3); }
            return Ok(42);
            """),
        Runs("errors", """
            var l = TcpListener.Listen("127.0.0.1:0")?;
            var address = l.LocalAddress.ToString();
            var isInUse = TcpListener.Listen(address) is Err({ Kind: NetworkErrorKind.AddressInUse });
            l.Dispose();
            var refused = await TcpStream.Connect(address) switch { Err(var e) when e.Kind == NetworkErrorKind.Refused => e.Message(), _ => "" };
            var isUnknown = await TcpStream.Connect("no-such-name.invalid:1") is Err({ Kind: NetworkErrorKind.NotFound });
            if (isInUse && isUnknown && refused == address + ": Connection refused") { return Ok(42); } return Ok(1);
            """, stress: false),
        ("network: connecting without IPv6", () =>
        {
            // 'localhost' often stands for ::1 first, for which there is no socket here.
            WithForeign("#define _GNU_SOURCE\n#include <dlfcn.h>\n#include <errno.h>\nint socket(int f, int t, int p) { if (f == 10) { errno = EAFNOSUPPORT; return -1; } return ((int (*)(int, int, int))dlsym(RTLD_NEXT, \"socket\"))(f, t, p); }", library =>
            {
                var program = "using Ava.Net; class Program { static async Task<Result<int, NetworkError>> Go() { var l = TcpListener.Listen(\"127.0.0.1:0\")?; var a = \"localhost:\" + l.LocalAddress.Port; using (var s = (await TcpStream.Connect(a))?) { } l.Dispose(); return await TcpStream.Connect(a) switch { Err({ Kind: NetworkErrorKind.Refused }) => Ok(42), _ => Ok(1) }; } static async Task<int> Main() => await Go() switch { Ok(var n) => n, Err(_) => 2 }; }";
                Assert.Equal((42, ""), BuildAndRun(program, [("LD_PRELOAD", library)]));
            });
        }),
        // No name server is asked, because this takes the place of the system's function.
        ("network: canceled while looking up a name", () => WithForeign("#include <unistd.h>\nint getaddrinfo(const char *n, const char *s, const int *h, void **r) { if (*h == 0) sleep(2); return -2; }", library =>
        {
            const string Program = """
                using Ava.Net;
                class Program {
                    [Import("time")] static extern long Time(long* t);
                    static long Now() { unsafe { return Time(null); } }
                    static async Task<int> Main() {
                        var start = Now();
                        for (var i = 0; i < 3; i++) {
                            if (!(await Task.Timeout(20, () => TcpStream.Connect("slow.test:80")) is None) || !(await Task.Timeout(20, () => Address.Find("slow.test:80")) is None)) { return 1; }
                        }
                        if (Now() - start > 1) { return 2; }
                        if (await Address.Find("slow.test:80") is Err({ Kind: NetworkErrorKind.NotFound })) { return 42; }
                        return 3;
                    }
                }
                """;
            foreach (var threads in new[] { "1", "4" })
                Assert.Equal((42, ""), BuildAndRun(Program, [("LD_PRELOAD", library), ("AVA_THREADS", threads)], stress: false));
        })),
        ("network: reading into nothing", () => AssertProgramPanic("using Ava.Net;", Pair + "static async Task Main() { if (await Connect() is Ok((var a, var b))) { _ = await a.Read(new byte[0][..]); } }", "cannot read into an empty slice")),
        ("network: buffers are not shared", () => AssertProgramError("using Ava.Net;", "static async Task<Result<(), NetworkError>> F(TcpStream s) { var b = new byte[4]; var t = s.Read(b[..]); b[0] = 1; (await t)?; return Ok(()); } static void Main() { }", "not sendable")),
    ];

    /// <summary>Passes the path of a library with C functions that can take the place of the system's.</summary>
    private static void WithForeign(string code, Action<string> action)
    {
        var directory = Directory.CreateTempSubdirectory("ava-network-");
        try
        {
            var source = Path.Combine(directory.FullName, "foreign.c");
            var library = Path.Combine(directory.FullName, "foreign.so");
            File.WriteAllText(source, code);
            Assert.Equal(0, Run("cc", ["-shared", "-fPIC", source, "-o", library, "-ldl"]).ExitCode);
            action(library);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static (string, Action) Runs(string name, string body, string members = "", bool stress = true) => ($"network: {name}", () =>
    {
        var source = $$"""
            using Ava.Collections; using Ava.IO; using Ava.Net;
            class Program {
                {{members}}
                static async Task<Result<int, NetworkError>> Check() { {{body}} }
                static async Task<int> Main() {
                    var result = await Check();
                    if (result is Err(var e)) { Console.WriteError(e.Message()); }
                    return result switch { Ok(var code) => code, Err(_) => 1 };
                }
            }
            """;
        foreach (var threads in new[] { "1", "4" })
            Assert.Equal((42, ""), BuildAndRun(source, [("AVA_THREADS", threads)], stress));
    });
}
