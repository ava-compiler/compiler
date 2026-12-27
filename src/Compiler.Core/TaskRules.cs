namespace Ava.Compiler;

/// <summary>
/// What the compiler knows about tasks. A call that returns one goes on while its caller does, so what it
/// uses must be sendable unless it is awaited at once (D152). Code that cannot tell that a call returns a
/// task could not check that. Such calls are therefore kept from getting functions that depend on it.
/// </summary>
internal static class TaskRules
{
    public const string TaskClass = "Task";

    public static bool IsTask(TypeDefinition definition) => definition.Name == TaskClass && Prelude.Declares(definition);

    public static bool IsTask(AvaType type) => type is ClassType declared && IsTask(declared.Definition);

    /// <summary>Whether this is 'Task', which is short for 'Task&lt;()&gt;'.</summary>
    public static bool IsPlainTask(IDeclaredType type) => IsTask(type.Definition) && type.Arguments[0] == AvaType.Unit;

    public static AvaType ResultOf(AvaType task) => ((ClassType)task).Arguments[0];

    /// <summary>
    /// Whether code that sees a type as declared could call a function without knowing that it returns a
    /// task and that something involved is not sendable.
    /// </summary>
    public static bool HidesTask(AvaType declared, Substitution substitution) => declared.Contains(part =>
        part is FunctionType { ReturnType: TypeParameterType } function &&
        substitution.Apply(function) is FunctionType actual &&
        IsTask(actual.ReturnType) &&
        !SharesOnlySendable(actual));

    /// <summary>Whether calling a function that starts a task is safe even if the task is not awaited at once.</summary>
    public static bool SharesOnlySendable(FunctionType function) =>
        function.IsSendable && function.Parameters.All(parameter => parameter.IsSendable) && ResultOf(function.ReturnType).IsSendable;

    public static CompilationException CreateHiddenError(AvaType declared, Substitution substitution, int position) => new(
        $"'{substitution.Apply(declared)}' cannot be used as '{declared}' here, because generic code would not know that calling it starts a task. It could then share values that are not sendable.",
        position);

    /// <summary>Checks a method against what it implements or overrides.</summary>
    /// <param name="substitution">The type arguments for the type that declares the other method.</param>
    public static void CheckImplementation(FunctionSymbol function, FunctionSymbol declared, Substitution substitution)
    {
        if (function.IsAsync && declared.ReturnType is TypeParameterType)
        {
            throw new CompilationException(
                $"'{function.Description}' cannot be 'async', because '{declared.OwnerType}.{declared.Description}' is not declared to return a task.",
                function.Position);
        }
        if (declared.ParameterTypes.Append(declared.ReturnType).FirstOrDefault(type => HidesTask(type, substitution)) is { } hidden)
            throw CreateHiddenError(hidden, substitution, function.Position);
    }
}
