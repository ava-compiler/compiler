namespace Ava.Compiler;

/// <summary>Improves the functions of a program with what is known about the others, before <see cref="AsyncLowering"/>.</summary>
internal static class ProgramOptimizer
{
    public static IReadOnlyList<MirFunction> Optimize(IReadOnlyList<MirFunction> functions, ProgramFacts facts, InlinedLocations locations)
    {
        return functions;
    }
}
