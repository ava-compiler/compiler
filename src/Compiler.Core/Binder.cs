using System.Runtime.ExceptionServices;

namespace Ava.Compiler;

internal static class Binder
{
    /// <param name="mode">What the entry point is.</param>
    public static HirProgram Bind(IReadOnlyList<SourceFile> files, CompilationMode mode)
    {
        var symbols = new ProgramSymbols(files);
        var hooks = symbols.Types.Names.FindMarkedOrNull(LanguageTypes.Scheduler) is { } scheduler ? SchedulerHooks.Create(symbols, scheduler) : null;
        var functions = new Dictionary<CallableSymbol, HirFunction>();
        var main = mode == CompilationMode.Program ? FindMain(symbols) : null;
        var tests = FindTests(symbols).ToArray();
        var benchmarks = FindBenchmarks(symbols).ToArray();
        if (mode == CompilationMode.Benchmarks)
            tests = benchmarks;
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
                functions.Add(function, ForeignFunctions.CreateWrapper(function, hooks));
            foreach (var function in type.Functions.Values.Where(function => !function.IsAbstract && !function.IsForeign))
                functions.Add(function, Bind(symbols, type, function, binder => binder.BindFunction(function)).Function);
            foreach (var initializer in type.StaticInitializers)
                functions.Add(initializer, Bind(symbols, type, initializer, binder => binder.BindStaticInitializer(initializer)).Function);
        }
        if (hooks is not null)
        {
            foreach (var hook in new[] { hooks.Run, hooks.BeginBlocking, hooks.EndBlocking })
                functions.Add(hook.Symbol, hook);
        }
        CheckChains(chains);
        CheckBaseCalls(binders);
        CallableSymbol? entryPoint;
        if (mode == CompilationMode.Library || (mode is CompilationMode.Tests or CompilationMode.Benchmarks && tests.Length == 0))
        {
            entryPoint = null;
        }
        else if (main is not null && main.ReturnType is not UnionType && !TaskRules.IsTask(main.ReturnType) && !TakesArguments(main) && hooks is null)
        {
            entryPoint = main;
        }
        else
        {
            var wrapper = main is null
                ? new HirFunction(new EntryPointSymbol(tests[0]), AvaType.Int, [], RunTests(symbols, tests, hooks, mode == CompilationMode.Benchmarks), tests[0].Position)
                : new HirFunction(new EntryPointSymbol(main), AvaType.Int, [], Run(symbols, main, hooks, 0), main.Position);
            functions.Add(wrapper.Symbol, wrapper);
            entryPoint = wrapper.Symbol;
        }
        return new HirProgram(symbols, functions, entryPoint) { Tests = tests.Select(test => $"{test.Owner.FullName}.{test.Name}").ToArray(), Scheduler = hooks?.Instance };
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
            .Where(type => type.Definition.Syntax is { Kind: DeclarationKind.Class, Package.IsProgram: true })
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
        var result = TaskRules.IsTask(main.ReturnType) ? TaskRules.ResultOf(main.ReturnType) : main.ReturnType;
        var isResult = result is UnionType { IsResult: true } variant && variant.Arguments[0] == AvaType.Unit;
        if ((main.ParameterTypes.Count != 0 && !TakesArguments(main)) || (result != AvaType.Int && result != AvaType.Unit && !isResult))
        {
            throw new CompilationException(
                "Main must return 'int', 'void', or 'Result<(), E>', or a task with one of these results, and have no parameters or only one of type 'string[]'.", main.Position);
        }
        if (main.AllParameters.Count != 0)
            throw new CompilationException("Main and the class that contains it cannot be generic.", main.Position);
        return main;
    }

    private static bool TakesArguments(FunctionSymbol main) => main.ParameterTypes is [ArrayType { Element: var element }] && element == AvaType.String;

    /// <summary>The program's functions with [Test], in the order of their declarations (D203).</summary>
    private static IEnumerable<FunctionSymbol> FindTests(ProgramSymbols symbols)
    {
        foreach (var test in symbols.Members.SelectMany(type => type.Functions.Values).Where(function => function.Syntax.IsTest))
        {
            var result = TaskRules.IsTask(test.ReturnType) ? TaskRules.ResultOf(test.ReturnType) : test.ReturnType;
            if (!test.Syntax.IsStatic || test.IsForeign || test.IsUnsafe || test.ParameterTypes.Count != 0 || test.AllParameters.Count != 0 ||
                (result != AvaType.Unit && !(result is UnionType { IsResult: true } union && union.Arguments[0] == AvaType.Unit)))
            {
                throw new CompilationException(
                    "A test must be a static function without parameters or type parameters that is not 'extern' or 'unsafe' and returns 'void', 'Result<(), E>', or a task with one of these results.",
                    test.Position);
            }
            if (test.Owner.Syntax.Package.IsProgram)
                yield return test;
        }
    }

    /// <summary>The program's functions with [Bench]. They can return anything, so that no calculation seems useless.</summary>
    private static IEnumerable<FunctionSymbol> FindBenchmarks(ProgramSymbols symbols)
    {
        foreach (var benchmark in symbols.Members.SelectMany(type => type.Functions.Values).Where(function => function.Syntax.IsBenchmark))
        {
            if (!benchmark.Syntax.IsStatic || benchmark.IsForeign || benchmark.IsUnsafe || benchmark.ParameterTypes.Count != 0 || benchmark.AllParameters.Count != 0)
            {
                throw new CompilationException(
                    "A benchmark must be a static function without parameters or type parameters that is not 'extern' or 'unsafe'.", benchmark.Position);
            }
            if (benchmark.Owner.Syntax.Package.IsProgram)
                yield return benchmark;
        }
    }

    /// <summary>Runs only the test whose number the runtime was given, so that each has a process of its own.</summary>
    private static List<HirStatement> RunTests(ProgramSymbols symbols, IReadOnlyList<FunctionSymbol> tests, SchedulerHooks? hooks, bool isBenchmark)
    {
        var position = tests[0].Position;
        var chosen = new VariableSymbol(0, "chosen", AvaType.Int);
        var body = new List<HirStatement> { new HirLocalDeclaration(chosen, new HirRuntimeCall("ava_chosen_test", [], AvaType.Int), position) };
        foreach (var (index, test) in tests.Index())
        {
            var isChosen = new HirBinary(
                HirBinaryOperator.Equal, new HirVariable(chosen), new HirLiteral((ulong)index, ScalarType.Int), AvaType.Bool);
            var run = isBenchmark ? RunBenchmark(symbols, test, hooks, 1 + index * 4) : Run(symbols, test, hooks, 1 + index * 2);
            body.Add(new HirIf(isChosen, run, [], position));
        }
        body.Add(new HirReturn(new HirLiteral(2, ScalarType.Int), position));
        return body;
    }

    /// <summary>Calls a benchmark as many times as the library says, until it says 0.</summary>
    /// <param name="variableId">The first of the four numbers for the variables that this needs.</param>
    private static List<HirStatement> RunBenchmark(ProgramSymbols symbols, FunctionSymbol benchmark, SchedulerHooks? hooks, int variableId)
    {
        var position = benchmark.Position;
        var type = symbols.Types.Names.FindMarked(LanguageTypes.Benchmark, position).Instantiate([]);
        var size = new VariableSymbol(variableId, "size", AvaType.Long);
        var index = new VariableSymbol(variableId + 1, "index", AvaType.Long);
        var zero = new HirLiteral(0, ScalarType.Long);
        var isTask = TaskRules.IsTask(benchmark.ReturnType);
        var (call, _) = Call(symbols, benchmark, isTask ? hooks : null, variableId + 2);

        var next = new HirBinary(HirBinaryOperator.Add, new HirVariable(index), new HirLiteral(1, ScalarType.Long), AvaType.Long);
        var batch = new List<HirStatement>
        {
            new HirLocalDeclaration(index, zero, position),
            new HirWhile(new HirBinary(HirBinaryOperator.Less, new HirVariable(index), new HirVariable(size), AvaType.Bool), call, [Assign(index, next)], position),
        };

        // Tasks that the function started without waiting for them count too, but looking for them each time would take longer than many functions do.
        if (!isTask && hooks is not null)
            batch.Add(new HirExpressionStatement(SchedulerHooks.Call(hooks.Run), position));
        batch.Add(Assign(size, symbols.CallLibrary(type, "NextBatch")));
        return
        [
            new HirLocalDeclaration(size, symbols.CallLibrary(type, "NextBatch"), position),
            new HirWhile(new HirBinary(HirBinaryOperator.NotEqual, new HirVariable(size), zero, AvaType.Bool), batch, [], position),
            new HirReturn(new HirLiteral(0, ScalarType.Int), position),
        ];

        HirAssignment Assign(VariableSymbol variable, HirExpression value) => new([new HirAssignmentTarget(new HirVariable(variable), [])], value, position);
    }

    /// <summary>
    /// Calls Main or a test and then runs every task until it has ended (D72). Ok(()) exits with 0; Err(e)
    /// prints e's message and exits with 1 (D64), and so does a function that was canceled.
    /// </summary>
    /// <param name="variableId">The first of the two numbers for the variables that this needs.</param>
    private static List<HirStatement> Run(ProgramSymbols symbols, FunctionSymbol main, SchedulerHooks? hooks, int variableId)
    {
        var (body, result) = Call(symbols, main, hooks, variableId);
        body.Add(new HirReturn(result.Type == AvaType.Int ? result : new HirLiteral(0, ScalarType.Int), main.Position));
        return body;
    }

    /// <summary>Leaves the function that contains the statements only if something went wrong.</summary>
    /// <param name="hooks">What runs the tasks, or null if that is done elsewhere.</param>
    private static (List<HirStatement> Body, HirExpression Result) Call(ProgramSymbols symbols, FunctionSymbol main, SchedulerHooks? hooks, int variableId)
    {
        var position = main.Position;
        var body = new List<HirStatement>();

        HirExpression[] arguments = TakesArguments(main)
            ? [symbols.CallLibrary(symbols.Types.Names.FindMarked(LanguageTypes.Arguments, position).Instantiate([]), "Create")]
            : [];
        var call = new HirCall(new MethodReference(main, []), arguments, main.ParameterTypes, main.ReturnType);
        var returned = new VariableSymbol(variableId, "returned", main.ReturnType);
        body.Add(new HirLocalDeclaration(returned, call, position));
        if (hooks is not null)
            body.Add(new HirExpressionStatement(SchedulerHooks.Call(hooks.Run), position));
        else if (symbols.Types.Names.FindMarkedOrNull(LanguageTypes.Task) is not null)
            symbols.Types.Names.FindMarked(LanguageTypes.Scheduler, position); // Reports that nothing could run the tasks.
        HirExpression result = new HirVariable(returned);
        if (TaskRules.IsTask(main.ReturnType))
        {
            body.Add(new HirIf(
                symbols.CallLibrary(main.ReturnType, "WasCanceled", result),
                [main.Syntax.IsBenchmark ? Execute("ava_print_error", new HirString("the benchmark was canceled")) : Execute(variableId != 0 ? "ava_print_test_canceled" : "ava_print_canceled"), Exit(1)],
                [],
                position));
            result = symbols.CallLibrary(main.ReturnType, LanguageTypes.TaskResult, result);
        }
        if (result.Type is UnionType { IsResult: true } resultType)
        {
            var errorInterface = new InterfaceType(symbols.Types.Names.FindMarked(LanguageTypes.Error, position), []);
            var errorType = resultType.Arguments[1];
            if (!errorType.FindInterfaces().Contains(errorInterface))
            {
                throw new CompilationException(
                    $"The error type '{errorType}' of '{main.Name}' must implement '{errorInterface}', so that it can be printed.", main.Position);
            }
            var error = new VariableSymbol(variableId + 1, "error", errorType);
            var message = symbols.Find(errorInterface)!.Functions.Values.Single();
            var isError = new HirIs(result, new HirCasePattern(resultType, resultType.FindCase("Err"), new HirAnyPattern(error)));
            var text = new HirDispatchedCall(errorInterface, message, [new HirVariable(error)], [errorType], AvaType.String);
            body.Add(new HirIf(isError, [Execute("ava_print_error", text), Exit(1)], [], position));
        }
        return (body, result);

        HirReturn Exit(ulong code) => new(new HirLiteral(code, ScalarType.Int), position);

        HirExpressionStatement Execute(string function, params HirExpression[] arguments) =>
            new(new HirRuntimeCall(function, arguments, AvaType.Unit), position);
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
