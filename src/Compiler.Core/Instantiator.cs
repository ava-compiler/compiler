namespace Ava.Compiler;

/// <summary>
/// Finds every instantiation the program can reach and generates code for it. Value-type arguments
/// get code of their own. Instantiations that differ only in reference types share code, which
/// receives a dictionary of whatever depends on the actual types (D8, D73). If there is only one of
/// them, nothing is gained by sharing, so its code is made for the actual types as well.
/// </summary>
internal sealed class Instantiator
{
    private readonly HirProgram program;
    private readonly RuntimeTables tables = new();
    private readonly ObjectTypeTable objectTypes = new();
    private readonly Dictionary<MethodReference, string> shapeSymbols = new();
    private readonly Dictionary<string, string> displayNames = [];
    private readonly Dictionary<CallableSymbol, int> shapeCounts = new();
    private readonly Dictionary<MethodReference, FunctionCode> shapes = new();
    private readonly Dictionary<FunctionSymbol, UnboxingSymbol> unboxingSymbols = new();
    private readonly Dictionary<string, FrameType> frames = new();

    // The instantiations with reference types whose code no other one shares.
    private readonly HashSet<MethodReference> unshared = new();

    // What the program uses, with actual types. The lists keep the output deterministic.
    private readonly Stack<MethodReference> pendingMethods = new();
    private readonly HashSet<MethodReference> knownMethods = new();
    private readonly Dictionary<MethodReference, ActualUses> uses = new();
    private readonly HashSet<AvaType> allocatedTypes = new();
    private readonly Dictionary<AvaType, DispatchUses> dispatchers = new();
    private readonly List<StaticEntity> statics = new();
    private readonly HashSet<StaticEntity> knownStatics = new();

    // The calls of the scheduler wait here until it is known whether the rest of the program can start tasks.
    private readonly List<MethodReference> pendingHooks = new();
    private bool? canStartTasks;

    private sealed record ActualUses(
        IReadOnlyList<MethodReference> Methods,
        IReadOnlyList<DispatchEntity> Dispatches,
        IReadOnlyList<AvaType> Types,
        IReadOnlyList<StaticEntity> StaticReads);

    /// <summary>How the program uses an interface, a class with virtual methods, or a function type.</summary>
    /// <param name="Types">The allocated types that implement it or derive from it.</param>
    /// <param name="Methods">The methods that are called through it.</param>
    private sealed record DispatchUses(List<AvaType> Types, List<FunctionSymbol> Methods);

    private Instantiator(HirProgram program, bool isDebug)
    {
        this.program = program;
        IsDebug = isDebug;
    }

    /// <summary>Whether debuggers can show all variables, for which the program is not optimized.</summary>
    public bool IsDebug { get; }

    public InlinedLocations Locations { get; } = new();

    public ObjectTypeTable ObjectTypes => objectTypes;

    public RuntimeTables Tables => tables;

    public ProgramSymbols Symbols => program.Symbols;

    public static MirProgram Instantiate(HirProgram program, bool isDebug = false) => new Instantiator(program, isDebug).Run();

    /// <summary>Finds the errors that show only when code is generated. Generic code that nothing uses is not checked.</summary>
    public static void Check(HirProgram program)
    {
        var instantiator = new Instantiator(program, isDebug: false);
        instantiator.GenerateReachable();
        instantiator.OrderStatics();
    }

    public bool NeedsDictionary(MethodReference method) =>
        method.Arguments.Any(argument => argument.Contains(part => part.IsReference)) && !unshared.Contains(method);

    /// <summary>What a paused function is kept in. The function can be built twice, but must have only one such type.</summary>
    public FrameType FrameOf(string symbol)
    {
        if (!frames.TryGetValue(symbol, out var frame))
        {
            frame = new FrameType(symbol);
            frames.Add(symbol, frame);
        }
        return frame;
    }

    /// <summary>The symbol of the code for a method, which other instantiations may share.</summary>
    public string SymbolOf(MethodReference method)
    {
        var shape = Share(method, null);
        if (!shapeSymbols.TryGetValue(shape, out var symbol))
        {
            symbol = method.Symbol.AssemblySymbol;
            if (method.Symbol.AllParameters.Count != 0)
            {
                var count = shapeCounts.GetValueOrDefault(method.Symbol);
                shapeCounts[method.Symbol] = count + 1;
                symbol += $"_{count}";
            }
            shapeSymbols.Add(shape, symbol);
            displayNames.Add(symbol, shape.Symbol.Describe(shape.Arguments));
        }
        return symbol;
    }

    private void GenerateReachable()
    {
        // The program's own code that needs no type arguments is generated whether or not Main can reach it. C functions
        // are the exception, so that a program needs to be linked only with those that it uses.
        foreach (var symbol in program.Functions.Symbols.Where(symbol =>
                     symbol.AllParameters.Count == 0 && symbol.Owner.Syntax.Package.IsProgram && symbol is not FunctionSymbol { IsForeign: true }).ToArray())
        {
            var method = new MethodReference(symbol, []);
            if (symbol is StaticInitializerSymbol initializer)
                UseStatic(new StaticEntity(symbol.OwnerType, initializer.Index));
            else
                Use(method);

            // Taking the newest first reaches the size limit soon if this never ends. Taking the
            // oldest first would go through exponentially many instantiations before that.
            ProcessPending();
        }
        canStartTasks = program.Scheduler is not null && knownStatics.Contains(program.Scheduler);
        pendingHooks.ForEach(pendingMethods.Push);
        ProcessPending();
    }

    private void ProcessPending()
    {
        while (pendingMethods.TryPop(out var next))
        {
            if (next.Symbol is SchedulerHookSymbol && canStartTasks is null)
                pendingHooks.Add(next);
            else
                Process(next);
        }
    }

    private MirProgram Run()
    {
        GenerateReachable();
        RebuildUnshared();
        var entryPoint = program.EntryPoint!;
        var thunks = new List<MirThunk>();
        var thunkSymbols = new Dictionary<MethodReference, string>();
        var dispatch = new Dictionary<string, IReadOnlyDictionary<int, DispatchTarget>>();
        foreach (var (type, used) in dispatchers)
        {
            foreach (var method in used.Methods)
            {
                var row = new SortedDictionary<int, string>();
                var targets = new Dictionary<int, DispatchTarget>();
                foreach (var implementer in used.Types)
                {
                    var implementation = FindImplementation(implementer, method);
                    var (symbol, dictionary) = DescribeCall(implementation);
                    row.Add(objectTypes.IndexOf(implementer), FindThunk(implementation));
                    targets.Add(objectTypes.IndexOf(implementer), new DispatchTarget(symbol, dictionary));
                }
                var entity = new DispatchEntity(type, method);
                tables.DefineDispatch(entity, row);
                dispatch.Add(tables.LabelOf(entity), targets);
            }
        }
        var lowerings = shapes.Values.Where(shape => shape.Lowering is not null).ToDictionary(shape => shape.Function.Symbol, shape => shape.Lowering!);
        var initializers = OrderStatics().Select(field => DescribeCall(InitializerOf(field))).ToArray();
        var entryPointSymbol = SymbolOf(new MethodReference(entryPoint, []));
        var facts = tables.Describe(dispatch, objectTypes, unshared.Select(SymbolOf));
        Phases.Ended?.Invoke("instantiation");
        MirFunction[] built = [.. shapes.Values.Select(shape => shape.Function)];
        var optimized = IsDebug ? built : ProgramOptimizer.Optimize(
            built, facts, initializers.Select(initializer => initializer.Symbol).Append(entryPointSymbol), Locations);
        Phases.Ended?.Invoke("choice of functions");
        var functions = optimized.Select(function => lowerings.TryGetValue(function.Symbol, out var lower) ? lower(function) : function).ToArray();
        Phases.Ended?.Invoke(nameof(AsyncLowering));
        return new MirProgram(
            functions,
            thunks,
            initializers,
            objectTypes,
            tables,
            Locations,
            displayNames,
            entryPointSymbol,
            entryPoint.ReturnType != AvaType.Unit);

        // Callers through an interface do not know the dictionary, so a thunk supplies it.
        string FindThunk(MethodReference method)
        {
            var (symbol, dictionary) = DescribeCall(method);
            if (dictionary is null)
                return symbol;
            if (!thunkSymbols.TryGetValue(method, out var thunk))
            {
                thunk = $".Lava_thunk{thunks.Count}";
                thunkSymbols.Add(method, thunk);
                thunks.Add(new MirThunk(thunk, symbol, dictionary));
            }
            return thunk;
        }
    }

    private (string Symbol, string? Dictionary) DescribeCall(MethodReference method) =>
        (SymbolOf(method), NeedsDictionary(method) ? tables.LabelOf(new DictionaryEntity(method)) : null);

    /// <summary>
    /// Replaces every reference type by a placeholder. If <paramref name="references"/> is given, it
    /// receives the types that were replaced, in the order of the placeholders' indexes.
    /// </summary>
    private static MethodReference Share(MethodReference method, List<AvaType>? references)
    {
        var count = 0;
        return method.Rewrite(type =>
        {
            if (!type.IsReference)
                return null;
            references?.Add(type);
            return new SharedReferenceType(count++);
        });
    }

    private void Process(MethodReference method)
    {
        var references = new List<AvaType>();
        var shape = Share(method, references);
        if (!shapes.TryGetValue(shape, out var code))
        {
            code = Build(shape, SymbolOf(method), NeedsDictionary(method));
            shapes.Add(shape, code);
        }

        AvaType? Actual(AvaType type) => type is SharedReferenceType shared ? references[shared.Index] : null;
        var actualMethods = code.Methods.Select(used => used.Rewrite(Actual)).ToArray();
        var entities = code.Entities.Select(entity => entity.Rewrite(Actual)).ToArray();
        uses.Add(method, new ActualUses(
            actualMethods,
            entities.OfType<DispatchEntity>().ToArray(),
            entities.OfType<TypeIndexEntity>().Select(entity => entity.Type).ToArray(),
            code.StaticReads.Select(entity => (StaticEntity)entity.Rewrite(Actual)).ToArray()));
        if (NeedsDictionary(method))
            tables.DefineDictionary(method, code.DictionarySlots.Select(entity => entity.Rewrite(Actual)).ToArray());

        foreach (var used in actualMethods)
            Use(used);
        foreach (var entity in entities)
        {
            switch (entity)
            {
                case TypeIndexEntity type:
                    UseType(type.Type);
                    break;
                case DispatchEntity dispatch:
                    UseDispatch(dispatch);
                    break;
                case StaticEntity field:
                    UseStatic(field);
                    break;
            }
        }
    }

    private FunctionCode Build(MethodReference method, string symbol, bool needsDictionary)
    {
        try
        {
            return BuildInside(method, symbol, needsDictionary);
        }
        catch (ValueTooLargeException exception)
        {
            throw exception.At(method.Symbol.Position);
        }
    }

    private FunctionCode BuildInside(MethodReference method, string symbol, bool needsDictionary)
    {
        Phases.Ended?.Invoke("instantiation");
        var declared = FindFunction(method.Symbol);
        Phases.Ended?.Invoke("binding");
        var function = new HirRewriter(program.Symbols, new Substitution(method.Symbol.AllParameters, method.Arguments)).Rewrite(declared);
        return MirBuilder.Build(function, symbol, needsDictionary, this);
    }

    /// <summary>
    /// Replaces shared code that only one instantiation uses. What the new code uses is already known, but it can
    /// know more about it: which methods it calls, and that it does not compare strings.
    /// </summary>
    private void RebuildUnshared()
    {
        var alone = uses.Keys.Where(NeedsDictionary).GroupBy(method => Share(method, null)).Where(group => group.Count() == 1).ToArray();
        unshared.UnionWith(alone.Select(group => group.Single()));
        foreach (var group in alone)
        {
            var method = group.Single();
            var code = Build(method, SymbolOf(method), needsDictionary: false);
            shapes[group.Key] = code;
            foreach (var dispatch in code.Entities.OfType<DispatchEntity>())
                UseDispatch(dispatch);

            // The dictionaries of other methods can still mention this one, but nothing reads it.
            tables.DefineDictionary(method, []);
        }
    }

    private void Use(MethodReference method)
    {
        if (!knownMethods.Add(method))
            return;
        if (AvaType.AreEndless(method.Arguments))
        {
            throw new CompilationException(
                "This needs endlessly many instantiations, because it uses itself with ever larger type arguments.",
                method.Symbol.Position);
        }
        pendingMethods.Push(method);
    }

    private void UseType(AvaType type)
    {
        objectTypes.IndexOf(type);
        if (!allocatedTypes.Add(type))
            return;
        var owners = type is ClosureType closure
            ? [closure.FunctionType]
            : type.FindInterfaces().Concat(type.SelfAndBases().Where(owner => owner is ClassType));
        foreach (var used in owners.Select(UsesOf))
        {
            used.Types.Add(type);
            foreach (var method in used.Methods)
                Use(FindImplementation(type, method));
        }
    }

    private void UseDispatch(DispatchEntity dispatch)
    {
        var used = UsesOf(dispatch.Owner);
        if (used.Methods.Contains(dispatch.Method))
            return;
        used.Methods.Add(dispatch.Method);
        foreach (var type in used.Types)
            Use(FindImplementation(type, dispatch.Method));
    }

    private DispatchUses UsesOf(AvaType type)
    {
        if (!dispatchers.TryGetValue(type, out var used))
        {
            used = new DispatchUses([], []);
            dispatchers.Add(type, used);
        }
        return used;
    }

    private void UseStatic(StaticEntity field)
    {
        if (knownStatics.Add(field))
            statics.Add(field);
        Use(InitializerOf(field));
    }

    private MethodReference InitializerOf(StaticEntity field) =>
        new(field.FindInitializer(program.Symbols), ((IDeclaredType)field.Owner).Arguments);

    private MethodReference FindImplementation(AvaType type, FunctionSymbol method)
    {
        if (type is not BoxType box)
            return program.Symbols.FindImplementation(type, method);
        var target = program.Symbols.FindImplementation(box.ValueType, method);
        var symbol = (FunctionSymbol)target.Symbol;
        if (!unboxingSymbols.TryGetValue(symbol, out var unboxing))
        {
            unboxing = new UnboxingSymbol(symbol);
            unboxingSymbols.Add(symbol, unboxing);
        }
        return new MethodReference(unboxing, target.Arguments);
    }

    private HirFunction FindFunction(CallableSymbol symbol) => symbol switch
    {
        UnboxingSymbol unboxing => CreateUnboxing(unboxing),
        LambdaSymbol lambda => lambda.Function!,
        CallbackSymbol callback => ForeignFunctions.CreateCallback(callback),
        SchedulerHookSymbol when canStartTasks == false => program.Functions.Find(symbol) with { Body = [] },
        _ => program.Functions.Find(symbol),
    };

    /// <summary>Loads the struct out of its box and calls its own method.</summary>
    private static HirFunction CreateUnboxing(UnboxingSymbol symbol)
    {
        var box = new BoxType(symbol.OwnerType);
        var self = new VariableSymbol(0, "this", box);
        var parameters = symbol.ParameterTypes
            .Select((type, index) => new VariableSymbol(index + 1, $"parameter{index}", type))
            .ToArray();
        var call = new HirCall(
            new MethodReference(symbol.Target, symbol.Owner.Parameters),
            [new HirObjectField(new HirVariable(self), box.ValueField), .. parameters.Select(parameter => new HirVariable(parameter))],
            [symbol.OwnerType, .. symbol.ParameterTypes],
            symbol.ReturnType);
        return new HirFunction(
            symbol, symbol.ReturnType, [self, .. parameters], [new HirReturn(call, symbol.Position)], symbol.Position);
    }

    /// <summary>Puts static fields after those that their initial values are computed from.</summary>
    private List<StaticEntity> OrderStatics()
    {
        var ordered = new List<StaticEntity>();
        var finished = new HashSet<StaticEntity>();
        var unfinished = new HashSet<StaticEntity>();
        foreach (var field in statics)
            Visit(field);
        return ordered;

        void Visit(StaticEntity field)
        {
            if (finished.Contains(field))
                return;
            if (!unfinished.Add(field))
            {
                var initializer = field.FindInitializer(program.Symbols);
                throw new CompilationException(
                    $"The initial value of static field '{PropertyNames.DescribeField(initializer.Syntax.Name)}' depends on itself.", initializer.Position);
            }
            foreach (var read in FindReads(InitializerOf(field)))
                Visit(read);
            finished.Add(field);
            ordered.Add(field);
        }
    }

    /// <summary>
    /// The static fields that running a method might read. No other code has run yet, so it can only
    /// come across objects that it creates itself, or that the initializers of those fields create.
    /// </summary>
    private List<StaticEntity> FindReads(MethodReference start)
    {
        var reads = new List<StaticEntity>();
        var visited = new HashSet<MethodReference> { start };
        var remaining = new Stack<MethodReference>([start]);
        var types = new HashSet<AvaType>();
        var dispatches = new HashSet<DispatchEntity>();
        while (remaining.TryPop(out var method))
        {
            var used = uses[method];
            reads.AddRange(used.StaticReads);
            var newTypes = used.Types.Where(types.Add).ToArray();
            var newDispatches = used.Dispatches.Where(dispatches.Add).ToArray();
            var implementations = dispatches
                .SelectMany(dispatch => (newDispatches.Contains(dispatch) ? types : newTypes.AsEnumerable())
                    .Where(UsesOf(dispatch.Owner).Types.Contains)
                    .Select(type => FindImplementation(type, dispatch.Method)));
            foreach (var next in used.Methods.Concat(implementations).Concat(used.StaticReads.Select(InitializerOf)).Where(visited.Add))
                remaining.Push(next);
        }
        return reads;
    }
}
