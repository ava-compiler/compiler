using System.Globalization;
using System.Text;
using static Ava.Compiler.Tests.Program;

namespace Ava.Compiler.Tests;

/// <summary>The library's functions for strings, and Ava.Text (D250).</summary>
internal static class TextLibraryTests
{
    // Pieces that make matches, near matches, and characters of every size likely.
    private static readonly string[] Pieces = ["a", "b", "ab", "é", "è", "€", "😀", " ", "\t", "\u00A0", "\u3000", ",", "Z", "z"];

    public static (string Name, Action Body)[] All =>
    [
        ("text: the same as .NET", () => Check(random =>
        {
            var text = Create(random, 9);
            var wanted = Create(random, 2);
            var separator = Pieces.Where(piece => piece.EnumerateRunes().Count() == 1).ElementAt(random.Next(11));
            var index = text.IndexOf(wanted, StringComparison.Ordinal);
            var bytes = index < 0 ? "None" : $"Some({Encoding.UTF8.GetByteCount(text[..index])})";
            var t = Quote(text);
            var w = Quote(wanted);
            var conditions = new List<string>
            {
                $"{t}.IndexOf({w}) == {bytes}",
                $"{t}.Contains({w}) == {Word(index >= 0)}",
                $"{t}.StartsWith({w}) == {Word(text.StartsWith(wanted, StringComparison.Ordinal))}",
                $"{t}.EndsWith({w}) == {Word(text.EndsWith(wanted, StringComparison.Ordinal))}",
                $"{t}.Trim() == {Quote(text.Trim())}",
                $"Join({t}.Split('{Escape(separator)}')) == {Quote(string.Concat(text.Split(separator).Select(part => part + "|")))}",
                $"{t}.ToUpper() == {Quote(ChangeCase(text, char.IsAsciiLetterLower, char.ToUpperInvariant))}",
                $"{t}.ToLower() == {Quote(ChangeCase(text, char.IsAsciiLetterUpper, char.ToLowerInvariant))}",
                $"Encoding.FromUtf8({t}.ToBytes()) == Some({t})",
            };
            if (wanted.Length != 0)
                conditions.Add($"{t}.Replace({w}, \"<é>\") == {Quote(text.Replace(wanted, "<é>", StringComparison.Ordinal))}");
            return conditions;
        }, 60)),
        ("text: numbers as in .NET", () => Check(random =>
        {
            var number = random.Next(4) switch
            {
                0 => random.NextInt64(long.MinValue, long.MaxValue).ToString(CultureInfo.InvariantCulture),
                1 => random.Next(int.MinValue, int.MaxValue).ToString(CultureInfo.InvariantCulture),
                2 => BitConverter.Int64BitsToDouble(random.NextInt64()).ToString("R", CultureInfo.InvariantCulture),
                _ => $"{random.Next(-50, 50)}.{random.Next(1000):000}e{random.Next(-30, 30)}",
            };
            var isDouble = double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value);
            return
            [
                $"\"{number}\".ParseInt() == {(int.TryParse(number, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var i) ? $"Some({i})" : "None")}",
                $"\"{number}\".ParseLong() == {(long.TryParse(number, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var l) ? $"Some({l}L)" : "None")}",
                $"\"{number}\".ParseDouble() == {(isDouble ? $"Some({value.ToString("E16", CultureInfo.InvariantCulture)})" : "None")}",
            ];
        }, 120)),
        ("text: UTF-8 as in .NET", () => Check(random =>
        {
            byte[] interesting = [0, 0x41, 0x7F, 0x80, 0x8F, 0x90, 0x9F, 0xA0, 0xBF, 0xC0, 0xC1, 0xC2, 0xDF, 0xE0, 0xE1, 0xEC, 0xED, 0xEE, 0xEF, 0xF0, 0xF1, 0xF3, 0xF4, 0xF5, 0xFF];
            // Most of these start with something that needs more bytes, followed by bytes that could be them.
            var bytes = Enumerable.Range(0, random.Next(1, 6)).Select(index => index == 0 ? interesting[random.Next(11, 24)] : interesting[random.Next(random.Next(3) == 0 ? 25 : 9)]).ToArray();
            string expected;
            try
            {
                expected = $"Some({Quote(new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes))})";
            }
            catch (DecoderFallbackException)
            {
                expected = "None";
            }
            return [$"Encoding.FromUtf8(new byte[] {{ {string.Join(", ", bytes)} }}) == {expected}"];
        }, 400)),
        Runs("limits of integers", "\"2147483647\".ParseInt() == Some(2147483647) && \"-2147483648\".ParseInt() == Some(-2147483648) && \"2147483648\".ParseInt() == None && \"-2147483649\".ParseInt() == None && \"9223372036854775807\".ParseLong() == Some(9223372036854775807L) && \"-9223372036854775808\".ParseLong() == Some(-9223372036854775808L) && \"9223372036854775808\".ParseLong() == None && \"-9223372036854775809\".ParseLong() == None && \"99999999999999999999\".ParseLong() == None && \"+007\".ParseInt() == Some(7)"),
        Runs("no integers", "\"\".ParseInt() == None && \"-\".ParseInt() == None && \" 1\".ParseInt() == None && \"1 \".ParseInt() == None && \"1.0\".ParseInt() == None && \"--1\".ParseInt() == None && \"0x1\".ParseInt() == None && \"1_0\".ParseInt() == None && \"١\".ParseInt() == None"),
        Runs("no floating-point numbers", "\"\".ParseDouble() == None && \".\".ParseDouble() == None && \".5\".ParseDouble() == None && \"5.\".ParseDouble() == None && \"1e\".ParseDouble() == None && \"1e+\".ParseDouble() == None && \" 1\".ParseDouble() == None && \"0x10\".ParseDouble() == None && \"inf\".ParseDouble() == None && \"1e999\".ParseDouble() == None && \"1.5f\".ParseDouble() == None && \"1\\0\".ParseDouble() == None && \"-\".ParseDouble() == None"),
        Runs("text of numbers can be read", "(1 / 0.0).ToString().ParseDouble() == Some(1 / 0.0) && (-1 / 0.0).ToString().ParseDouble() == Some(-1 / 0.0) && (0.0 / 0.0).ToString().ParseDouble() is Some(var x) && x != x && 5e-324.ToString().ParseDouble() == Some(5e-324) && \"-0\".ParseDouble() is Some(var z) && 1 / z < 0"),
        Runs("empty text", "\"\".Split(',').Length == 1 && \"\".Trim() == \"\" && \"\".Contains(\"\") && \"a\".IndexOf(\"\") == Some(0) && \"\".IndexOf(\"a\") == None && \"\".ToBytes().Length == 0 && Encoding.FromUtf8(new byte[0]) == Some(\"\") && \",\".Split(',').Length == 2"),
        Runs("replacing does not look at the result", "\"aaa\".Replace(\"a\", \"aa\") == \"aaaaaa\" && \"aaaa\".Replace(\"aa\", \"\") == \"\" && \"abc\".Replace(\"x\", \"y\") == \"abc\""),
        ("text: empty text to replace", () => AssertProgramPanic("", "static int Main() { \"a\".Replace(\"\", \"b\"); return 0; }", "the text to replace is empty")),
        ("text: bytes are a copy", () => AssertProgram("using Ava.Text;", "static int Main() { var s = \"ab\"; var b = s.ToBytes(); b[0] = 99; var t = Encoding.FromUtf8(b); b[0] = 255; if (s == \"ab\" && t == Some(\"cb\")) { return 42; } return 1; }", 42)),
        ("text: builder", () => AssertProgram("using Ava.Text;", "static int Main() { var b = new TextBuilder(); var s = \"\"; for (var i = 0; i < 300; i++) { b.Append(\"é\" + i); s += \"é\" + i; } var t = b.ToString(); b.Append(\"!\"); if (t != s || b.Length != s.Length + 1 || b + \"\" != s + \"!\") { return 1; } b.Clear(); b.Append(\"\"); if (b.ToString() != \"\") { return 2; } b.Append(\"x\"); if (b.ToString() == \"x\") { return 42; } return 3; }", 42)),
        ("text: an own function comes first", () => AssertProgram("class E { public static int Trim(this string s) => 42; }", "static int Main() => \"\".Trim();", 42)),
    ];

    private static (string, Action) Runs(string name, string condition) =>
        ($"text: {name}", () => AssertProgram("using Ava.Text;", $"static int Main() {{ if ({condition}) {{ return 42; }} return 1; }}", 42));

    /// <summary>Runs a program that checks conditions made from random numbers, and names the first that is wrong.</summary>
    private static void Check(Func<Random, IReadOnlyList<string>> create, int count)
    {
        var random = new Random(1);
        var conditions = Enumerable.Range(0, count).SelectMany(_ => create(random)).ToArray();
        var checks = conditions.Chunk(50).Select((chunk, part) =>
            $"static int F{part}() {{ {string.Concat(chunk.Select((condition, index) => $"if (!({condition})) {{ return {index + 1}; }} "))} return 0; }}").ToArray();
        var calls = string.Concat(checks.Select((_, part) => $"n = F{part}(); if (n != 0) {{ unsafe {{ Puts(\"\" + ({part * 50 - 1} + n)); }} return 1; }} "));
        var source = $"using Ava.Text; class Program {{ [Import(\"perror\")] static extern void Puts(string s); static string Join(string[] parts) {{ var t = \"\"; foreach (var p in parts) {{ t += p + \"|\"; }} return t; }} {string.Join(' ', checks)} static int Main() {{ int n; {calls} return 42; }} }}";
        var (exitCode, error) = BuildAndRun(source, stress: false);
        Assert.True(exitCode == 42, int.TryParse(error.Split(':')[0], out var wrong) ? conditions[wrong] : error);
    }

    private static string Create(Random random, int count) => string.Concat(Enumerable.Range(0, random.Next(count + 1)).Select(_ => Pieces[random.Next(Pieces.Length)]));

    private static string ChangeCase(string text, Func<char, bool> isChanged, Func<char, char> change) => string.Concat(text.Select(letter => isChanged(letter) ? change(letter) : letter));

    private static string Word(bool value) => value ? "true" : "false";

    private static string Quote(string text) => $"\"{Escape(text)}\"";

    private static string Escape(string text) => string.Concat(text.EnumerateRunes().Select(rune => $"\\u{{{rune.Value:X}}}"));
}
