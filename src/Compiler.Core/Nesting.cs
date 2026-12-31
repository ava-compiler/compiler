namespace Ava.Compiler;

/// <summary>
/// Limits how deeply code can be nested. All phases call themselves for what is inside of something, so without a limit
/// the stack could overflow, which ends the compiler without an error message.
/// </summary>
internal static class Nesting
{
    public const int Limit = 500;

    public static void Check(int depth, int position)
    {
        if (depth > Limit)
            throw new CompilationException($"This is nested more than {Limit} levels deep. Split it into several parts.", position);
    }
}
