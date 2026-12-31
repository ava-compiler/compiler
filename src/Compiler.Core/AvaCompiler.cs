namespace Ava.Compiler;

/// <summary>What the sources are compiled to.</summary>
internal enum CompilationMode
{
    Program,
    Library,
    Tests,
    Benchmarks,
}

/// <summary>A program for tests or for benchmarks.</summary>
/// <param name="Assembly">A program that runs the test whose number is in the environment variable AVA_TEST.</param>
/// <param name="Names">The full names of the tests. Their numbers are their places here.</param>
public sealed record TestProgram(string Assembly, IReadOnlyList<string> Names);

public static class AvaCompiler
{
    /// <summary>The compiler's version, which projects can require.</summary>
    public static Version Version { get; } = new(0, 1, 0);

    public static string CompileToAssembly(string source, string sourceName = "input.ava") =>
        CompileToAssembly(source, sourceName, RegisterAllocator.AllRegisters);

    /// <summary>Tests pass fewer registers to force spilling.</summary>
    public static string CompileToAssembly(
        string source,
        string sourceName,
        IReadOnlyList<PhysicalRegister> registers) =>
        CompileToAssembly(new SourceSet([new SourceText(sourceName, source)]), registers);

    /// <param name="isDebug">Whether debuggers can show all variables, for which the program is not optimized.</param>
    public static string CompileToAssembly(SourceSet sources, bool isDebug = false) => CompileToAssembly(sources, RegisterAllocator.AllRegisters, isDebug);

    public static string CompileToAssembly(SourceSet sources, IReadOnlyList<PhysicalRegister> registers, bool isDebug = false) =>
        Emit(Bind(sources, CompilationMode.Program), sources, registers, isDebug);

    /// <summary>Finds the errors of a library, which has no Main.</summary>
    public static void Check(SourceSet sources) => Instantiator.Check(Bind(sources, CompilationMode.Library));

    /// <summary>Compiles the functions with [Test], or returns null if there are none. Main is not used.</summary>
    public static TestProgram? CompileTests(SourceSet sources) => CompileMarked(sources, CompilationMode.Tests);

    /// <summary>The same for the functions with [Bench].</summary>
    public static TestProgram? CompileBenchmarks(SourceSet sources) => CompileMarked(sources, CompilationMode.Benchmarks);

    private static TestProgram? CompileMarked(SourceSet sources, CompilationMode mode)
    {
        var program = Bind(sources, mode);
        if (program.EntryPoint is not null)
            return new TestProgram(Emit(program, sources, RegisterAllocator.AllRegisters), program.Tests);
        Instantiator.Check(program);
        return null;
    }

    /// <summary>Whether a file has code that the compiler cannot check, which includes calls of C functions.</summary>
    public static bool HasUnsafeCode(string source)
    {
        try
        {
            return Lexer.Tokenize(source).Any(token => token.Kind is TokenKind.Unsafe or TokenKind.Extern);
        }
        catch (CompilationException)
        {
            // Building it will report the error.
            return false;
        }
    }

    private static HirProgram Bind(SourceSet sources, CompilationMode mode)
    {
        var files = sources.Files.Select((file, index) => Parse(file, sources.StartOf(index)));
        SourceFile[] all = [.. files, .. sources.Library.Parsed];
        Phases.Ended?.Invoke("parsing");
        try
        {
            var program = Binder.Bind(all, sources.Library.Checked, mode);
            Phases.Ended?.Invoke("binding");
            return program;
        }
        catch (ValueTooLargeException exception)
        {
            throw exception.At(0);
        }
    }

    private static string Emit(HirProgram program, SourceSet sources, IReadOnlyList<PhysicalRegister> registers, bool isDebug = false) =>
        X86AssemblyEmitter.Emit(Instantiator.Instantiate(program, isDebug), sources, registers);

    internal static SourceFile Parse(SourceText file, int start)
    {
        IReadOnlyList<Token> tokens;
        try
        {
            tokens = Lexer.Tokenize(file.Text, start);
        }
        catch (CompilationException exception)
        {
            throw new CompilationException(exception.Message, start + exception.Offset);
        }
        return Parser.Parse(tokens, file.Package) with { Start = start };
    }
}
