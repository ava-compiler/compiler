using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace Ava.Compiler.Tests;

/// <summary>
/// Changes correct programs at random. Whatever the compiler gets, it must make a program or report an error that is
/// somewhere in the file.
/// </summary>
internal static class FuzzTests
{
    private const int GroupSize = 250;
    private static readonly TimeSpan LongestTime = TimeSpan.FromSeconds(30);

    private static readonly Lazy<string[]> Programs = new(() =>
    [
        .. Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "examples"), "*.ava").Order(StringComparer.Ordinal).Select(File.ReadAllText),
        .. Regex.Matches(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "LANGUAGE.md")), @"^```csharp\r?\n(.*?)^```", RegexOptions.Multiline | RegexOptions.Singleline)
            .Select(match => match.Groups[1].Value)
            .Select(text => Regex.IsMatch(text, @"\b(class|struct|interface|enum|union) ") ? text : $"class Program {{ static void Main() {{ {text} }} }}"),
    ]);

    /// <summary>Tokens and longer pieces of all programs, to put in others.</summary>
    private static readonly Lazy<string[]> Pieces = new(() => [.. Programs.Value.SelectMany(Split).Where(piece => !string.IsNullOrWhiteSpace(piece)).Distinct()]);

    private static readonly string[] Unusual =
    [
        "\0", "\uFEFF", "\uD800", "\U0001F600", "\"", "'", "\\", "/*", "//", "0x", "0b", "1e999", "99999999999999999999", "9223372036854775808", "1_", "..", "?", "<", ">", ">>",
        "(", ")", "{", "}", "[", "]", ";", ",", "=>", "is", "null", "()", "Never", "void", "this", "base", "await", "async", "unsafe", "static", "readonly", "where", "T", "T?",
    ];

    public static readonly (string Name, Action Body)[] All =
    [
        .. Enumerable.Range(0, 8).Select(group => ($"fuzzing: changed programs {group + 1}", (Action)(() => RunGroup(group * GroupSize)))),
        ("nesting: just below the limit", () =>
        {
            const int Count = Nesting.Limit - 20;
            AvaCompiler.CompileToAssembly(InMain($"var x = F(1); x = x{Repeat(" + x", Count)};"));
            AvaCompiler.CompileToAssembly(InMain($"var x = {Repeat("F(", Count / 2)}1{Repeat(")", Count / 2)};"));
            AvaCompiler.CompileToAssembly(InMain($"{Repeat("while (F(1) > 0) { ", Count / 2)}{Repeat("} ", Count / 2)}"));
        }),
        ("nesting: far too deep", () =>
        {
            const int Count = 100_000;
            AssertTooDeep($"var x = {Repeat("(", Count)}1{Repeat(")", Count)};");
            AssertTooDeep($"var x = {Repeat("!", Count)}true;");
            AssertTooDeep($"var x = 0{Repeat(" + 0", Count)};");
            AssertTooDeep($"var x = {Repeat("(1, ", Count)}1{Repeat(")", Count)};");
            AssertTooDeep($"var x = 1; {Repeat("if (x == 2) { x = 3; } else ", Count)}{{ }}");
            AssertTooDeep($"int{Repeat("[]", Count)}? x = null;");
            AssertTooDeep($"List{Repeat("<List", Count)}{Repeat(">", Count)}? x = null;");
            AssertTooDeep($"var x = 1 is {Repeat("(", Count)}1{Repeat(")", Count)};");
            AssertTooDeep($"var x = {Repeat("x => ", Count)}1;");
            AssertTooDeep($"var x = 1{Repeat(".A", Count)};");
            AssertTooDeep($"F(1){Repeat("[0]", Count)} = 1;");
            AssertTooDeep($"var x = {Repeat("1 switch { _ => ", Count)}1{Repeat(" }", Count)};");
            AssertTooDeep($"var {Repeat("(a, ", Count)}b{Repeat(")", Count)} = 1;");
            AssertTooDeep($"{Repeat("(int a, ", Count)}int b{Repeat(")", Count)} = 1;");
        }),
        ("nesting: lambdas whose types are inferred", () =>
        {
            // The time must not double with each of them.
            var lambdas = string.Concat(Enumerable.Range(0, 40).Select(index => $"G(x{index} => "));
            AvaCompiler.CompileToAssembly(InMain($"var x = {lambdas}x0 + x39{Repeat(")", 40)};"));
        }),
    ];

    private static string InMain(string body) =>
        $"class Program {{ static int F(int x) => x; static T G<T>((int) -> T f) => f(1); static void Main() {{ {body} }} }}";

    private static string Repeat(string text, int count) => string.Concat(Enumerable.Repeat(text, count));

    private static void AssertTooDeep(string body)
    {
        try
        {
            AvaCompiler.CompileToAssembly(InMain(body));
        }
        catch (CompilationException error)
        {
            Assert.True(error.Message.Contains("nested more than", StringComparison.Ordinal), $"{body[..60]}: {error.Message}");
            return;
        }
        throw new InvalidOperationException("There was no error.");
    }

    private static void RunGroup(int firstSeed)
    {
        var problems = Enumerable.Range(firstSeed, GroupSize).Select(seed => (Seed: seed, Problem: FindProblem(Create(seed)))).Where(run => run.Problem is not null).ToArray();
        Assert.True(problems.Length == 0, string.Join("\n", problems.Select(run => $"seed {run.Seed}: {run.Problem}")));
    }

    /// <summary>Runs until the time is over, and prints one seed for each kind of problem.</summary>
    /// <param name="arguments">The first seed and the number of seconds, or a single seed whose program to print.</param>
    public static int RunLong(string[] arguments)
    {
        var first = int.Parse(arguments[0]);
        if (arguments.Length == 1)
        {
            var source = Create(first);
            Console.WriteLine(source);
            Console.WriteLine(FindProblem(source) ?? "no problem");
            return 0;
        }

        var kinds = new ConcurrentDictionary<string, (int Seed, int Count)>();
        var running = new ConcurrentDictionary<int, long>();
        var time = Stopwatch.StartNew();
        var end = TimeSpan.FromSeconds(int.Parse(arguments[1]));
        var seed = first - 1;
        using var watch = new Timer(_ =>
        {
            foreach (var (late, _) in running.Where(run => time.ElapsedMilliseconds - run.Value > LongestTime.TotalMilliseconds))
            {
                Console.WriteLine($"seed {late}: does not end");
                Environment.Exit(1);
            }
        }, null, 1000, 1000);
        Parallel.For(0, Math.Max(1, Environment.ProcessorCount / 2), _ =>
        {
            while (time.Elapsed < end)
            {
                var current = Interlocked.Increment(ref seed);
                running[current] = time.ElapsedMilliseconds;
                if (FindProblem(Create(current)) is { } problem)
                    kinds.AddOrUpdate(problem, (current, 1), (_, known) => (Math.Min(known.Seed, current), known.Count + 1));
                running.TryRemove(current, out long _);
            }
        });
        foreach (var (problem, (example, count)) in kinds.OrderByDescending(kind => kind.Value.Count))
            Console.WriteLine($"{count} times, such as seed {example}: {problem}");
        Console.WriteLine($"{seed - first + 1} programs, {kinds.Count} kinds of problems");
        return kinds.IsEmpty ? 0 : 1;
    }

    private static string? FindProblem(string source)
    {
        try
        {
            AvaCompiler.CompileToAssembly(source);
            return null;
        }
        catch (CompilationException error)
        {
            return error.Offset >= 0 && error.Offset <= source.Length ? null : $"error outside of the file: {error.Message}";
        }
        catch (Exception exception)
        {
            var place = new StackTrace(exception).GetFrames().Select(frame => frame.GetMethod())
                .FirstOrDefault(method => method?.DeclaringType?.Namespace == "Ava.Compiler");
            return $"{exception.GetType().Name} in {place?.DeclaringType?.Name}.{place?.Name}: {Regex.Replace(exception.Message, @"\d+", "N").Split('\n')[0]}";
        }
    }

    private static string Create(int seed)
    {
        var random = new Random(seed);
        var program = Pick(Programs.Value);
        if (!program.Contains(" Main(", StringComparison.Ordinal))
            program += " class Start { static void Main() { } }";
        var pieces = Split(program).ToList();
        if (seed % 4 != 0)
            return ReplaceSimilar();
        for (var changes = random.Next(1, 5); changes > 0; changes--)
        {
            var at = random.Next(pieces.Count);
            var length = Math.Min(random.Next(1, 8), pieces.Count - at);
            switch (random.Next(8))
            {
                case 0:
                    pieces.RemoveRange(at, length);
                    break;
                case 1:
                    pieces.InsertRange(random.Next(pieces.Count), pieces.GetRange(at, length));
                    break;
                case 2:
                    pieces.Insert(at, Pick(Unusual));
                    break;
                case 3:
                    (pieces[at], pieces[^1]) = (pieces[^1], pieces[at]);
                    break;
                case 4:
                    pieces.RemoveRange(at, pieces.Count - at);
                    break;
                default: // Another token of a program is most likely to get past the parser.
                    pieces[at] = Pick(Pieces.Value);
                    break;
            }
            if (pieces.Count == 0)
                pieces.Add(Pick(Unusual));
        }
        return new StringBuilder().AppendJoin("", pieces).ToString();

        // Most of these programs get past the parser, and some are correct.
        string ReplaceSimilar()
        {
            var own = pieces.ToArray();
            for (var changes = random.Next(1, 4); changes > 0; changes--)
            {
                int at;
                do at = random.Next(pieces.Count);
                while (string.IsNullOrWhiteSpace(pieces[at]) || "(){}[];,.\"".Contains(pieces[at], StringComparison.Ordinal));
                var similar = (random.Next(3) == 0 ? Pieces.Value : own).Where(piece => KindOf(piece) == KindOf(pieces[at])).ToArray();
                if (similar.Length != 0)
                    pieces[at] = Pick(similar);
            }
            return string.Concat(pieces);
        }

        string Pick(string[] choices) => choices[random.Next(choices.Length)];
    }

    private static int KindOf(string piece) =>
        char.IsDigit(piece[0]) ? 0
        : piece is "int" or "long" or "uint" or "ulong" or "byte" or "sbyte" or "short" or "ushort" or "char" or "bool" or "string" or "float" or "double" or "var" ? 1
        : piece is "class" or "struct" or "static" or "public" or "private" or "readonly" or "abstract" or "virtual" or "override" or "sealed" or "async" or "unsafe" ? 2
        : piece is "true" or "false" or "null" or "this" or "base" or "None" ? 3
        : piece is "if" or "while" or "return" or "break" or "continue" or "for" or "foreach" or "using" or "new" or "await" or "is" or "in" or "switch" or "else" or "where" ? 4
        : char.IsUpper(piece[0]) ? 5
        : char.IsLetter(piece[0]) || piece[0] == '_' ? 6
        : 7;

    /// <summary>Words, spaces, and single characters, which together are the whole text.</summary>
    private static IEnumerable<string> Split(string text) => Regex.Matches(text, @"\w+|\s+|=>|==|&&|\|\||.", RegexOptions.Singleline).Select(match => match.Value);
}
