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

        sealed class Memory
        {
            Memory() { }
            public static unsafe void* Allocate(long size) => ava_memory_allocate(size);
            public static unsafe void Free(void* memory) => ava_memory_free(memory);
        }

        sealed class Arena : IDisposable
        {
            void* state;
            public unsafe Arena() => state = ava_arena_create();
            public unsafe void* Allocate(long size) => ava_arena_allocate(state, size);
            public unsafe void Reset() => ava_arena_reset(state);

            public void Dispose()
            {
                unsafe
                {
                    ava_arena_dispose(state);
                    state = null;
                }
            }
        }
        """;

    private static readonly AvaType VoidPointer = new PointerType(AvaType.Unit);

    /// <summary>What the functions of the C runtime return that the declarations above call.</summary>
    public static readonly IReadOnlyDictionary<string, AvaType> RuntimeFunctions = new Dictionary<string, AvaType>(StringComparer.Ordinal)
    {
        ["ava_memory_allocate"] = VoidPointer,
        ["ava_memory_free"] = AvaType.Unit,
        ["ava_arena_create"] = VoidPointer,
        ["ava_arena_allocate"] = VoidPointer,
        ["ava_arena_reset"] = AvaType.Unit,
        ["ava_arena_dispose"] = AvaType.Unit,
    };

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

    // Positions refer to the program's source, so everything here counts as being at its start.
    public static IReadOnlyList<TypeDeclarationSyntax> Declarations { get; } =
        Parser.Parse(Lexer.Tokenize(Source).Select(token => token with { Position = 0 }).ToArray(), isLibrary: true).Types;

    public static bool Declares(TypeDefinition definition) => Declarations.Contains(definition.Syntax);
}
