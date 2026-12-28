namespace Ava.Compiler;

/// <summary>
/// Calls between Ava and C. Each imported C function has a wrapper, which is the only code that calls
/// it, and so has each Ava function that is passed to C. No references are live in a wrapper while C
/// code runs, so the collector needs to know only where the wrapper saved its caller's registers.
/// </summary>
internal static class ForeignFunctions
{
    /// <summary>What an address in unmanaged memory is to Ava code.</summary>
    public static readonly AvaType AddressType = AvaType.ULong;

    /// <summary>Whether this is a function of the runtime. Those know how to deal with objects and with blocked threads.</summary>
    public static bool IsRuntime(FunctionSymbol function) =>
        function.Syntax.Import?.StartsWith(BuiltIn.RuntimePrefix, StringComparison.Ordinal) == true;

    /// <summary>The type of the functions that C can be given for a parameter, or null if it takes something else.</summary>
    public static FunctionType? CallbackType(AvaType parameterType) =>
        (parameterType is NullableType nullable ? nullable.Element : parameterType) as FunctionType;

    /// <summary>Requires a signature that C code can have too.</summary>
    public static void Check(FunctionSymbol function)
    {
        if (function.AllParameters.Count != 0)
            throw new CompilationException("An 'extern' function and the type that contains it cannot be generic.", function.Position);
        if (function.Syntax.IsDirect &&
            (!IsRuntime(function) || function.Syntax.IsBlocking || function.ParameterTypes.Any(type => CallbackType(type) is not null)))
        {
            throw new CompilationException(
                $"[Direct] is only for functions of the runtime, whose names start with '{BuiltIn.RuntimePrefix}', that take no functions and do not block.", function.Position);
        }
        if (function.Syntax.IsDirect && ForeignType(function.ReturnType) is PrimitiveType result && result != AvaType.Bool && result != AvaType.Unit && !IsWide(result))
            throw new CompilationException("A function with [Direct] cannot return a number of less than 32 bits.", function.Position);
        if (IsRuntime(function))
            return;

        static bool IsWide(AvaType type) => type == AvaType.Char || type.IsFloat || type == AvaType.Int || type == AvaType.UInt || type == AvaType.Long || type == AvaType.ULong;
        foreach (var (type, syntax) in function.ParameterTypes.Zip(function.Syntax.Parameters))
        {
            if (IsString(type))
                continue;
            if (CallbackType(type) is not { } callback)
            {
                CheckType(type, syntax.Position);
                continue;
            }
            foreach (var parameter in callback.Parameters)
                CheckType(parameter, syntax.Position);
            if (callback.ReturnType != AvaType.Unit)
                CheckType(callback.ReturnType, syntax.Position);
        }
        if (function.ReturnType != AvaType.Unit)
            CheckType(function.ReturnType, function.Position);
    }

    /// <summary>The parameters of a C function as its wrapper takes them.</summary>
    public static AvaType[] WrapperParameterTypes(FunctionSymbol function) =>
        function.ParameterTypes.Select(type => CallbackType(type) is null ? type : AddressType).ToArray();

    /// <summary>
    /// Creates the function that Ava code calls to call a C function. Strings are copied for the time
    /// of the call, because C needs a zero after the text and an address that does not change.
    /// </summary>
    /// <param name="beforeBlocking">Lets another thread run tasks in the meantime, or null if there are no tasks.</param>
    public static HirFunction CreateWrapper(FunctionSymbol function, SchedulerHooks? hooks)
    {
        var position = function.Position;
        var parameters = CreateParameters(WrapperParameterTypes(function));
        var body = new List<HirStatement>();
        var arguments = new List<HirExpression>();
        var copies = new List<HirExpression>();
        foreach (var parameter in parameters)
        {
            HirExpression argument = new HirVariable(parameter);
            if (IsString(parameter.Type))
            {
                var copy = new VariableSymbol(parameters.Length + 1 + parameter.Id, "copy", AddressType);
                body.Add(new HirLocalDeclaration(copy, new HirRuntimeCall("ava_string_copy_to_c", [argument], AddressType), position));
                argument = new HirVariable(copy);
                copies.Add(argument);
            }
            arguments.Add(ToForeign(argument));
        }
        var call = new HirForeignCall(function.Syntax.Import!, function.Syntax.IsBlocking, arguments, ForeignType(function.ReturnType));
        var cleanup = copies.Select<HirExpression, HirExpression>(copy => new HirRuntimeCall("ava_string_free_copy", [copy], AvaType.Unit));
        if (function.Syntax.IsBlocking && !IsRuntime(function) && hooks is not null)
        {
            body.Add(new HirExpressionStatement(SchedulerHooks.Call(hooks.BeginBlocking), position));
            cleanup = cleanup.Prepend<HirExpression>(SchedulerHooks.Call(hooks.EndBlocking));
        }
        AddCallAndReturn(body, call, function.ReturnType, parameters.Length, cleanup, position);
        return new HirFunction(function, function.ReturnType, parameters, body, position);
    }

    /// <summary>Creates the function that C code calls to call an Ava function.</summary>
    public static HirFunction CreateCallback(CallbackSymbol callback)
    {
        var target = callback.Target;
        var parameters = CreateParameters(target.ParameterTypes.Select(ForeignType));
        var hasEntered = new VariableSymbol(parameters.Length + 1, "hasEntered", AvaType.Bool);
        var body = new List<HirStatement>
        {
            new HirLocalDeclaration(hasEntered, new HirRuntimeCall("ava_callback_enter", [], AvaType.Bool), callback.Position),
        };
        var call = new HirCall(
            new MethodReference(target, []),
            parameters.Zip(target.ParameterTypes, (parameter, type) => FromForeign(parameter, type, parameters.Length + 2 + parameter.Id)).ToArray(),
            target.ParameterTypes,
            target.ReturnType);
        var leave = new HirRuntimeCall("ava_callback_leave", [new HirVariable(hasEntered)], AvaType.Unit);
        AddCallAndReturn(body, ToForeign(call), callback.ReturnType, parameters.Length, [leave], callback.Position);
        return new HirFunction(callback, callback.ReturnType, parameters, body, callback.Position);
    }

    /// <summary>C passes enums as integers.</summary>
    public static AvaType ForeignType(AvaType type) => type is EnumType enumType ? AvaType.FromScalar(enumType.Underlying) : type;

    private static HirExpression ToForeign(HirExpression value) =>
        value.Type is EnumType ? new HirConversion(value, ForeignType(value.Type)) : value;

    /// <summary>Checks that a number from C is a member if an enum is wanted.</summary>
    private static HirExpression FromForeign(VariableSymbol value, AvaType type, int unusedId) => type is EnumType enumType
        ? FunctionBinder.ConvertToEnum(new HirVariable(value), enumType, new VariableSymbol(unusedId, "number", value.Type))
        : new HirVariable(value);

    private static VariableSymbol[] CreateParameters(IEnumerable<AvaType> types) =>
        types.Select((type, index) => new VariableSymbol(index, $"parameter{index}", type)).ToArray();

    private static void AddCallAndReturn(
        List<HirStatement> body, HirExpression call, AvaType returnType, int resultId, IEnumerable<HirExpression> cleanup, int position)
    {
        var result = call.Type == AvaType.Unit ? null : new VariableSymbol(resultId, "result", call.Type);
        body.Add(result is null ? new HirExpressionStatement(call, position) : new HirLocalDeclaration(result, call, position));
        body.AddRange(cleanup.Select(expression => new HirExpressionStatement(expression, position)));
        body.Add(new HirReturn(result is null ? null : FromForeign(result, returnType, int.MaxValue), position));
    }

    private static bool IsString(AvaType type) => type is StringType or NullableType { Element: StringType };

    private static void CheckType(AvaType type, int position)
    {
        if (IsForeignType(type))
            return;
        if (IsString(type))
            throw new CompilationException("Only the parameters of an 'extern' function can pass a string between Ava and C.", position);
        if (type is FunctionType || CallbackType(type) is not null)
            throw new CompilationException("Only the parameters of an 'extern' function can pass a function between Ava and C.", position);
        throw new CompilationException(type.Leaves.Any(leaf => leaf.Type == ScalarType.Reference)
            ? $"C cannot use '{type}', because it contains references, and the garbage collector moves objects."
            : $"C has no type like '{type}'.", position);
    }

    private static bool IsForeignType(AvaType type) => type switch
    {
        PrimitiveType or PointerType or EnumType => true,
        StructType or TupleType => type.Leaves.Count != 0 && ((AggregateType)type).Declarations.All(field => IsForeignType(field.Type)),
        _ => false,
    };
}
