using System.Text.RegularExpressions;

namespace Ava.Compiler.Tests;

/// <summary>Runs the programs in tests/conformance, whose README.md describes them.</summary>
internal static class ConformanceTests
{
    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "conformance");

    public static IEnumerable<(string Name, Action Body)> FindAll()
    {
        yield return ("conformance: folders are chapters", CheckFolders);
        foreach (var path in Directory.GetFiles(Folder, "*.ava", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            yield return ($"conformance: {Path.GetRelativePath(Folder, path)}", () => Check(File.ReadAllText(path)));
    }

    private static void CheckFolders()
    {
        var document = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "LANGUAGE.md"));
        var chapters = Regex.Matches(document, "^## (.*)$", RegexOptions.Multiline)
            .Select(match => Regex.Replace(match.Groups[1].Value.Trim().ToLowerInvariant().Replace(",", "", StringComparison.Ordinal), @"\s+", "-")).ToHashSet();
        foreach (var folder in Directory.GetDirectories(Folder).Select(Path.GetFileName))
            Assert.True(chapters.Contains(folder!), $"LANGUAGE.md has no chapter '{folder}'.");
    }

    private static void Check(string source)
    {
        var lines = source.Split('\n');
        var expected = Regex.Match(lines[0], @"^// (exit|panic|error): (.+?)\r?$");
        Assert.True(!lines[0].TrimEnd().EndsWith('?'), "The first line still has to say what is expected.");
        Assert.True(expected.Success, "The first line must be '// exit: 42', '// panic: ...', or '// error: ...'.");
        var (kind, text) = (expected.Groups[1].Value, expected.Groups[2].Value);
        if (kind == "error")
        {
            CheckError(source, lines, text);
            return;
        }

        var (exitCode, error) = Program.BuildAndRun([source]);
        if (kind == "exit")
        {
            Assert.True(exitCode == int.Parse(text), $"Expected exit code {text}, got {exitCode}. {error}");
            return;
        }
        Assert.Equal(134, exitCode, error);
        Assert.Contains(text, error);
    }

    private static void CheckError(string source, string[] lines, string text)
    {
        var marked = Array.FindIndex(lines, line => line.TrimEnd().EndsWith("// here", StringComparison.Ordinal)) + 1;
        try
        {
            AvaCompiler.CompileToAssembly(source);
        }
        catch (CompilationException error)
        {
            Assert.Contains(text, error.Message);
            var line = source[..error.Offset].Count(character => character == '\n') + 1;
            Assert.True(marked == 0 || line == marked, $"The error is in line {line}, not {marked}: {error.Message}");
            return;
        }
        throw new InvalidOperationException("The program was accepted.");
    }
}
