namespace Ava.Compiler;

/// <summary>Lets 'benchmarks/compiler' see how long each part of the compiler takes.</summary>
internal static class Phases
{
    /// <summary>Is told the name of what was just done, which is everything since the last time. Null except while measuring.</summary>
    public static Action<string>? Ended { get; set; }
}
