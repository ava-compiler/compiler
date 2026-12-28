namespace Ava.Compiler;

/// <summary>
/// The types that syntax needs. Libraries declare them and mark them with [Language("…")] (D197). A marked
/// type must have what the compiler uses of it.
/// </summary>
internal static class LanguageTypes
{
    public const string Option = "Option";
    public const string Result = "Result";
    public const string Error = "Error";
    public const string Disposable = "Disposable";
    public const string Task = "Task";
    public const string Scheduler = "Scheduler";
    public const string Text = "Text";
    public const string Arguments = "Arguments";
    public const string Benchmark = "Benchmark";

    /// <summary>The field of the scheduler that holds the only one there is.</summary>
    public const string SchedulerInstance = "instance";

    /// <summary>The function of a task that returns what its function returned.</summary>
    public const string TaskResult = "Result";

    public static readonly IReadOnlyList<string> All = [Option, Result, Error, Disposable, Task, Scheduler, Text, Arguments, Benchmark];

    public static void Check(TypeMembers type)
    {
        var definition = type.Definition;
        switch (definition.Syntax.Language)
        {
            case Option:
                Require(IsUnion(1, [("Some", [0]), ("None", [])]), "a union 'Name<T> { Some(T value), None }'");
                break;
            case Result:
                Require(IsUnion(2, [("Ok", [0]), ("Err", [1])]), "a union 'Name<T, E> { Ok(T value), Err(E error) }'");
                break;
            case Error:
                Require(IsInterface("Message", AvaType.String), "an interface with only 'string Message();'");
                break;
            case Disposable:
                Require(IsInterface("Dispose", AvaType.Unit), "an interface with only 'void Dispose();'");
                break;
            case Task:
                Require(definition.Syntax is { Kind: DeclarationKind.Class, IsSealed: true } && definition.Parameters.Count == 1, "a sealed class with one type parameter");
                RequireFunctions("Create", "Start", "Complete", "Pause", "IsStopped", "Stop", TaskResult, "WasCanceled");
                break;
            case Scheduler:
                Require(definition.Syntax.Kind == DeclarationKind.Class && definition.Parameters.Count == 0, "a class without type parameters");
                Require(definition.StaticFields.Any(field => field.Name == SchedulerInstance && field.Type == type.Type), $"a class with a static field '{SchedulerInstance}' of its own type");
                RequireFunctions("Run", "BeginBlocking");
                break;
            case Text:
                Require(definition.Syntax.Kind == DeclarationKind.Class && definition.Parameters.Count == 0, "a class without type parameters");
                RequireFunctions("Concat", "Slice", "SliceFrom", "Next", "FromChar", "FromBool", "FromLong", "FromULong", "FromFloat", "FromDouble");
                break;
            case Benchmark:
                Require(definition.Syntax.Kind == DeclarationKind.Class && definition.Parameters.Count == 0, "a class without type parameters");
                Require(type.Functions.GetValueOrDefault("NextBatch") is { Syntax.IsStatic: true, ParameterTypes.Count: 0 } next && next.ReturnType == AvaType.Long, "a class with a function 'static long NextBatch()'");
                break;
            case Arguments:
                Require(definition.Syntax.Kind == DeclarationKind.Class && definition.Parameters.Count == 0, "a class without type parameters");
                Require(type.Functions.GetValueOrDefault("Create") is { Syntax.IsStatic: true, ParameterTypes.Count: 0 } create && create.ReturnType == new ArrayType(AvaType.String), "a class with a function 'static string[] Create()'");
                break;
        }

        bool IsUnion(int parameterCount, IReadOnlyList<(string Name, int[] Values)> cases) =>
            definition.Syntax.Kind == DeclarationKind.Union && definition.Parameters.Count == parameterCount && definition.Cases.Count == cases.Count &&
            cases.All(item => definition.Cases.Find(other => other.Name == item.Name) is { } found &&
                found.ParameterTypes.SequenceEqual(item.Values.Select(index => (AvaType)definition.Parameters[index])));

        bool IsInterface(string function, AvaType returnType) =>
            definition.Syntax.Kind == DeclarationKind.Interface && definition.Parameters.Count == 0 && definition.Interfaces.Count == 0 &&
            type.Functions.Values.ToArray() is [{ ParameterTypes.Count: 0, Property: null } only] && only.Name == function && only.ReturnType == returnType;

        void RequireFunctions(params string[] names)
        {
            foreach (var name in names)
                Require(type.Type.SelfAndBases().Any(owner => ((IDeclaredType)owner).Definition.Syntax.Functions.Any(function => function.Name == name)), $"a class with a function '{name}'");
        }

        void Require(bool condition, string description)
        {
            if (!condition)
                throw new CompilationException($"A type with [Language(\"{definition.Syntax.Language}\")] must be {description}.", definition.Syntax.Position);
        }
    }
}
