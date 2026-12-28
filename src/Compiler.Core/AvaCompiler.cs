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
        var files = sources.Files.Select((file, index) => Parse(file.Text, sources.StartOf(index))).ToArray();
        var hir = Binder.Bind(files);
        var mir = Instantiator.Instantiate(hir);
        return X86AssemblyEmitter.Emit(mir, sources, registers);
    }

    private static SourceFile Parse(string text, int start)
    {
        IReadOnlyList<Token> tokens;
        try
        {
            tokens = Lexer.Tokenize(text);
        }
        catch (CompilationException exception)
        {
            throw new CompilationException(exception.Message, start + exception.Offset);
        }
        return Parser.Parse(tokens.Select(token => token with { Position = start + token.Position }).ToArray()) with { Start = start };
    }
}
