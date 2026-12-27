namespace Ava.Compiler;

internal static class Binder
{
    public static HirProgram Bind(SourceFile source)
    {
        var symbols = new ProgramSymbols(source);
        var entryPoint = FindEntryPoint(symbols);
        var functions = new List<HirFunction>();
        HirFunction? boundEntryPoint = null;
        var chains = new Dictionary<ConstructorSymbol, ConstructorSymbol>();
        foreach (var type in symbols.Members)
        {
            foreach (var constructor in type.Constructors)
            {
                var binder = new FunctionBinder(symbols, type);
                functions.Add(binder.BindConstructor(constructor));
                if (binder.ChainedConstructor is not null)
                    chains.Add(constructor, binder.ChainedConstructor);
            }
            foreach (var function in type.Functions.Values)
            {
                var bound = new FunctionBinder(symbols, type).BindFunction(function);
                functions.Add(bound);
                if (function == entryPoint)
                    boundEntryPoint = bound;
            }
        }
        CheckChains(chains);
        return new HirProgram(functions, boundEntryPoint!);
    }

    private static FunctionSymbol FindEntryPoint(ProgramSymbols symbols)
    {
        var candidates = symbols.Members
            .Where(type => type.Syntax.IsClass)
            .Select(type => type.Functions.GetValueOrDefault("Main"))
            .OfType<FunctionSymbol>()
            .Where(function => function.Syntax.IsStatic)
            .ToArray();
        if (candidates.Length == 0)
            throw new CompilationException("Program must contain 'static int Main()' or 'static void Main()'.", 0);
        if (candidates.Length > 1)
            throw new CompilationException("Program must contain only one static Main.", candidates[1].Syntax.Position);
        var main = candidates[0];
        if (main.ParameterTypes.Count != 0 || (main.ReturnType != AvaType.Int && main.ReturnType != AvaType.Unit))
        {
            throw new CompilationException(
                "Main must be 'static int Main()' or 'static void Main()' with no parameters.", main.Syntax.Position);
        }
        return main;
    }

    private static void CheckChains(Dictionary<ConstructorSymbol, ConstructorSymbol> chains)
    {
        foreach (var start in chains.Keys)
        {
            var visited = new HashSet<ConstructorSymbol>();
            for (var current = start; current is not null; current = chains.GetValueOrDefault(current))
            {
                if (!visited.Add(current))
                    throw new CompilationException("Constructors call each other in a cycle.", start.Position);
            }
        }
    }
}
