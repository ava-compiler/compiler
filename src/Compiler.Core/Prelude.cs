namespace Ava.Compiler;

/// <summary>Declarations that every program can use without importing them (D65).</summary>
internal static class Prelude
{
    public const string ErrorInterface = "IError";
    public const string DisposableInterface = "IDisposable";

    /// <summary>Names the compiler defines itself, so that programs cannot.</summary>
    public static readonly IReadOnlySet<string> ReservedTypeNames =
        new HashSet<string>(StringComparer.Ordinal) { "Option", "Result", "Slice", "string", "Some", "None", "Ok", "Err" };

    public static readonly IReadOnlySet<string> ReservedFunctionNames =
        new HashSet<string>(StringComparer.Ordinal) { "Some", "None", "Ok", "Err", "GetHashCode" };

    // An error that Main returns is reported with its message (D64). 'using' calls Dispose (D47).
    private const string Source = """
        public interface IError
        {
            string Message();
        }
        public interface IDisposable
        {
            void Dispose();
        }
        """;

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

    public static IReadOnlyList<TypeDeclarationSyntax> Declarations { get; } = Parser.Parse(Lexer.Tokenize(Source)).Types;
}
