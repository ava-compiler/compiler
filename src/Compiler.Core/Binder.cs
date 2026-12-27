using System.Runtime.ExceptionServices;

namespace Ava.Compiler;

internal static class Binder
{
    public static HirProgram Bind(SourceFile source)
    {
        var symbols = new ProgramSymbols(source);
        var functions = new Dictionary<CallableSymbol, HirFunction>();
        var main = FindMain(symbols);
        var chains = new Dictionary<ConstructorSymbol, ConstructorSymbol>();
        var binders = new Dictionary<ConstructorSymbol, FunctionBinder>();
        foreach (var type in symbols.Members.Where(type => type.Definition.Syntax.Kind != DeclarationKind.Interface))
        {
            foreach (var constructor in type.Constructors)
            {
                var (binder, bound) = Bind(symbols, type, constructor, binder => binder.BindConstructor(constructor));
                functions.Add(constructor, bound);
                binders.Add(constructor, binder);
                if (binder.ChainedConstructor is not null)
                    chains.Add(constructor, binder.ChainedConstructor);
            }
            foreach (var function in type.Functions.Values.Where(function => function.IsForeign))
                functions.Add(function, ForeignFunctions.CreateWrapper(function));
            foreach (var function in type.Functions.Values.Where(function => !function.IsAbstract && !function.IsForeign))
                functions.Add(function, Bind(symbols, type, function, binder => binder.BindFunction(function)).Function);
            foreach (var initializer in type.StaticInitializers)
                functions.Add(initializer, Bind(symbols, type, initializer, binder => binder.BindStaticInitializer(initializer)).Function);
        }
        CheckChains(chains);
        CheckBaseCalls(binders);
        CallableSymbol entryPoint = main;
        if (main.ReturnType is VariantType resultType)
        {
            var wrapper = WrapMain(symbols, main, resultType);
            functions.Add(wrapper.Symbol, wrapper);
            entryPoint = wrapper.Symbol;
        }
        return new HirProgram(symbols, functions, entryPoint);
    }

    /// <summary>
    /// How a variable is stored, and whether null checks on it hold, depends on what lambdas further down
    /// do with it. A function with lambdas is therefore bound again until that shows nothing new. Errors
    /// count only then, because they may come from what was not known yet.
    /// </summary>
    private static (FunctionBinder Binder, HirFunction Function) Bind(
        ProgramSymbols symbols, TypeMembers type, CallableSymbol callable, Func<FunctionBinder, HirFunction> bind)
    {
        var known = new VariableUses();
        while (true)
        {
            var binder = new FunctionBinder(symbols, type, callable, known);
            HirFunction? function = null;
            CompilationException? error = null;
            try
            {
                function = bind(binder);
            }
            catch (CompilationException exception)
            {
                error = exception;
            }
            if (binder.Uses.Captured.Count != 0 && known.Add(binder.Uses))
                continue;
            if ((binder.Error ?? error) is { } first)
                ExceptionDispatchInfo.Throw(first);
            return (binder, function!);
        }
    }

    private static FunctionSymbol FindMain(ProgramSymbols symbols)
    {
        var candidates = symbols.Members
            .Where(type => type.Definition.Syntax.Kind == DeclarationKind.Class)
            .Select(type => type.Functions.GetValueOrDefault("Main"))
            .OfType<FunctionSymbol>()
            .Where(function => function.Syntax.IsStatic)
            .ToArray();
        if (candidates.Length == 0)
            throw new CompilationException("Program must contain 'static int Main()' or 'static void Main()'.", 0);
        if (candidates.Length > 1)
            throw new CompilationException("Program must contain only one static Main.", candidates[1].Position);
        var main = candidates[0];
        if (main.IsForeign)
            throw new CompilationException("Main cannot be a C function.", main.Position);
        var isResult = main.ReturnType is VariantType { IsOption: false } result && result.Arguments[0] == AvaType.Unit;
        if (main.ParameterTypes.Count != 0 || (main.ReturnType != AvaType.Int && main.ReturnType != AvaType.Unit && !isResult))
        {
            throw new CompilationException(
                "Main must return 'int', 'void', or 'Result<(), E>', and have no parameters.", main.Position);
        }
        if (main.AllParameters.Count != 0)
            throw new CompilationException("Main and the class that contains it cannot be generic.", main.Position);
        return main;
    }

    /// <summary>Main's Ok(()) exits with 0; Err(e) prints e's message and exits with 1 (D64).</summary>
    private static HirFunction WrapMain(ProgramSymbols symbols, FunctionSymbol main, VariantType resultType)
    {
        var errorInterface = new InterfaceType(symbols.Types.Find(Prelude.ErrorInterface)!, []);
        var errorType = resultType.Arguments[1];
        if (!errorType.FindInterfaces().Contains(errorInterface))
        {
            throw new CompilationException(
                $"Main's error type '{errorType}' must implement '{errorInterface}', so that it can be printed.", main.Position);
        }
        var error = new VariableSymbol(0, "error", errorType);
        var message = symbols.Find(errorInterface)!.Functions.Values.Single();
        var isError = new HirIs(
            new HirCall(new MethodReference(main, []), [], [], resultType),
            new HirCasePattern(resultType, VariantCase.Err, new HirAnyPattern(error)));

        var text = new HirDispatchedCall(errorInterface, message, [new HirVariable(error)], [errorType], AvaType.String);
        var position = main.Position;
        return new HirFunction(
            new ResultMainSymbol(main),
            AvaType.Int,
            [],
            [
                new HirIf(
                    isError,
                    [
                        new HirExpressionStatement(new HirRuntimeCall("ava_print_error", [text], AvaType.Unit), position),
                        new HirReturn(new HirLiteral(1, ScalarType.Int), position),
                    ],
                    [],
                    position),
                new HirReturn(new HirLiteral(0, ScalarType.Int), position),
            ],
            position);
    }

    /// <summary>
    /// A base constructor that uses 'this' as a whole might reach methods of the derived class. Every
    /// field that has no zero value must then be assigned before the base constructor runs (D74).
    /// </summary>
    private static void CheckBaseCalls(Dictionary<ConstructorSymbol, FunctionBinder> binders)
    {
        var exposesThis = new Dictionary<ConstructorSymbol, bool>();
        foreach (var (constructor, binder) in binders)
        {
            if (binder is { BaseConstructor: { } target, UnassignedAtBaseCall: { } field } && ExposesThis(target))
            {
                throw new CompilationException(
                    $"Field '{field.Declaration.Description}' needs an initializer, because the constructor of '{target.OwnerType}' uses 'this' before this constructor's body runs.",
                    constructor.Position);
            }
        }

        bool ExposesThis(ConstructorSymbol constructor)
        {
            if (!exposesThis.TryGetValue(constructor, out var result))
            {
                var binder = binders[constructor];
                var called = binder.ChainedConstructor ?? binder.BaseConstructor;
                result = binder.UsesWholeThis || (called is not null && ExposesThis(called));
                exposesThis.Add(constructor, result);
            }
            return result;
        }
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
