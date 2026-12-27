namespace Ava.Compiler;

public sealed class CompilationException(string message, int offset) : Exception(message)
{
    public int Offset { get; } = offset;
}
