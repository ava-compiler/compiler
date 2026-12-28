namespace Ava.Compiler;

public static class AvaCompiler
{
    public static string CompileToAssembly(string source, string sourceName = "input.ava") =>
        CompileToAssembly(source, sourceName, RegisterAllocator.AllRegisters);

    /// <summary>Tests pass fewer registers to force spilling.</summary>
    public static string CompileToAssembly(
        string source,
        string sourceName,
        IReadOnlyList<PhysicalRegister> registers) =>
        CompileToAssembly(new SourceSet([new SourceText(sourceName, source)]), registers);

    public static string CompileToAssembly(SourceSet sources) => CompileToAssembly(sources, RegisterAllocator.AllRegisters);

    public static string CompileToAssembly(SourceSet sources, IReadOnlyList<PhysicalRegister> registers)
    {
        var files = sources.Files.Select((file, index) => Parse(file, sources.StartOf(index)));
        var hir = Binder.Bind([.. files, .. sources.Library.Parsed]);
        var mir = Instantiator.Instantiate(hir);
        return X86AssemblyEmitter.Emit(mir, sources, registers);
    }

    internal static SourceFile Parse(SourceText file, int start)
    {
        IReadOnlyList<Token> tokens;
        try
        {
            tokens = Lexer.Tokenize(file.Text);
        }
        catch (CompilationException exception)
        {
            throw new CompilationException(exception.Message, start + exception.Offset);
        }
        return Parser.Parse(tokens.Select(token => token with { Position = start + token.Position }).ToArray(), file.Package) with { Start = start };
    }
}
