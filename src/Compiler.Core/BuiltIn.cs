namespace Ava.Compiler;

/// <summary>What belongs to the language itself and needs no library.</summary>
internal static class BuiltIn
{
    // The compiler decides which types meet these requirements. The last one marks functions that do.
    public const string EquatableInterface = "IEquatable";
    public const string SendableInterface = "ISendable";
    public const string SendableType = "Sendable";

    /// <summary>Unsafe code uses this for atomic operations, unless a type has the name.</summary>
    public const string Atomic = "Atomic";

    /// <summary>Functions of the C runtime start with this. They know about objects, unlike other C functions.</summary>
    public const string RuntimePrefix = "ava_";

    /// <summary>Names the compiler defines itself, so that programs cannot.</summary>
    public static readonly IReadOnlySet<string> ReservedTypeNames =
        new HashSet<string>(StringComparer.Ordinal) { "Slice", "string", EquatableInterface, SendableInterface, SendableType };

    public static readonly IReadOnlySet<string> ReservedFunctionNames =
        new HashSet<string>(StringComparer.Ordinal) { "GetHashCode" };

    /// <summary>
    /// Stands for the only method of every function type, which calls the function. The parameters and
    /// the result are those of the function type.
    /// </summary>
    public static FunctionSymbol Invoke { get; } = CreateInvoke();

    private static FunctionSymbol CreateInvoke()
    {
        var syntax = Parser.Parse(Lexer.Tokenize("interface Function { void Invoke(); }")).Types[0];
        return new FunctionSymbol(new TypeDefinition(syntax, []), syntax.Functions[0], [], AvaType.Unit, []);
    }
}
