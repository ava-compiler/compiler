using System.Runtime.ExceptionServices;

namespace Ava.Compiler;

/// <summary>
/// The functions of a program and its libraries. Those whose errors are to be found are bound at once, and others only when
/// something uses them, because a program uses little of the library.
/// </summary>
internal sealed class BoundFunctions(ProgramSymbols symbols, SchedulerHooks? hooks)
{
    private readonly Dictionary<CallableSymbol, HirFunction> functions = [];
    private readonly Dictionary<ConstructorSymbol, FunctionBinder> binders = [];

    /// <summary>The functions that are bound so far.</summary>
    public IEnumerable<CallableSymbol> Symbols => functions.Keys;

    public void Add(HirFunction function) => functions.Add(function.Symbol, function);

    /// <summary>Binds everything that a type declares.</summary>
    public void AddAll(TypeMembers type)
    {
        foreach (var constructor in type.Constructors)
            Find(constructor);
        foreach (var function in type.Functions.Values.Where(function => function.IsForeign))
            Find(function);
        foreach (var function in type.Functions.Values.Where(function => !function.IsAbstract && !function.IsForeign))
            Find(function);
        foreach (var initializer in type.StaticInitializers)
            Find(initializer);
    }

    public HirFunction Find(CallableSymbol symbol)
    {
        if (functions.TryGetValue(symbol, out var function))
            return function;
        function = symbol switch
        {
            ConstructorSymbol constructor => BindConstructor(constructor),
            FunctionSymbol { IsForeign: true } foreign => ForeignFunctions.CreateWrapper(foreign, hooks),
            FunctionSymbol declared => Bind(declared, binder => binder.BindFunction(declared)).Function,
            StaticInitializerSymbol initializer => Bind(initializer, binder => binder.BindStaticInitializer(initializer)).Function,
            _ => throw new InvalidOperationException($"'{symbol.AssemblySymbol}' has no declaration."),
        };
        functions.Add(symbol, function);
        return function;
    }

    /// <summary>Finds errors that depend on several constructors.</summary>
    public void CheckConstructors()
    {
        var bound = binders.ToArray();
        CheckChains(bound.Where(pair => pair.Value.ChainedConstructor is not null).ToDictionary(pair => pair.Key, pair => pair.Value.ChainedConstructor!));
        CheckBaseCalls(bound);
    }

    private HirFunction BindConstructor(ConstructorSymbol constructor)
    {
        var (binder, function) = Bind(constructor, binder => binder.BindConstructor(constructor));
        binders.Add(constructor, binder);
        return function;
    }

    /// <summary>
    /// How a variable is stored, and whether null checks on it hold, depends on what lambdas further down
    /// do with it. A function with lambdas is therefore bound again until that shows nothing new. Errors
    /// count only then, because they may come from what was not known yet.
    /// </summary>
    private (FunctionBinder Binder, HirFunction Function) Bind(CallableSymbol callable, Func<FunctionBinder, HirFunction> bind)
    {
        var type = symbols.Find(callable.OwnerType)!;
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

    /// <summary>
    /// A base constructor that uses 'this' as a whole might reach methods of the derived class. Every
    /// field that has no zero value must then be assigned before the base constructor runs (D74).
    /// </summary>
    private void CheckBaseCalls(IEnumerable<KeyValuePair<ConstructorSymbol, FunctionBinder>> bound)
    {
        var exposesThis = new Dictionary<ConstructorSymbol, bool>();
        foreach (var (constructor, binder) in bound)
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
                // That of a base class in the library may not be bound yet.
                Find(constructor);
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
