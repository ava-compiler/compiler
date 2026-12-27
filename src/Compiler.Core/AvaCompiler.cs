namespace Ava.Compiler;

public static class AvaCompiler
{
    public static string CompileToAssembly(string source, string sourceName = "input.ava") =>
        CompileToAssembly(source, sourceName, RegisterAllocator.AllRegisters);

    /// <summary>Tests pass fewer registers to force spilling.</summary>
    public static string CompileToAssembly(
        string source,
        string sourceName,
        IReadOnlyList<PhysicalRegister> registers)
    {
        var syntax = Parser.Parse(Lexer.Tokenize(source));
        var hir = Binder.Bind(syntax);
        var mir = Instantiator.Instantiate(hir);
        return X86AssemblyEmitter.Emit(mir, source, sourceName, registers);
    }
}
