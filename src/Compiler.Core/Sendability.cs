namespace Ava.Compiler;

/// <summary>
/// Checks what makes a type sendable (D68, D69). No class is examined together with those that its fields
/// refer to: a readonly class counts as sendable everywhere, and its declaration is checked once under that
/// assumption. Classes that refer to each other therefore need no special treatment.
/// </summary>
internal static class Sendability
{
    /// <summary>Requires that a type declared 'readonly' is deeply immutable, and so are all types derived from it.</summary>
    public static void CheckDeclaration(TypeDefinition definition)
    {
        var syntax = definition.Syntax;
        var kind = syntax.Kind.ToString().ToLowerInvariant();
        if (!syntax.IsReadonly)
        {
            if (definition.BaseClass is { Definition.Syntax.PromisesSendable: true } promising && !syntax.PromisesSendable)
            {
                throw new CompilationException(
                    $"'{definition.Description}' must be an 'unsafe class' that implements '{BuiltIn.SendableInterface}' too, because threads can share objects of its base class '{promising}'.",
                    syntax.Position);
            }
            var inherited = definition.Interfaces.Append<IDeclaredType?>(definition.BaseClass)
                .FirstOrDefault(type => type?.Definition.Syntax.IsReadonly == true);
            if (inherited is not null)
                throw new CompilationException($"'{definition.Description}' must be a 'readonly {kind}', because '{inherited}' is readonly.", syntax.Position);
            return;
        }
        if (definition.BaseClass is { } baseClass && !baseClass.Definition.Syntax.IsReadonly)
        {
            throw new CompilationException(
                $"Readonly class '{definition.Description}' cannot derive from '{baseClass}', which is not readonly.", syntax.Position);
        }
        foreach (var (fieldSyntax, field) in syntax.Fields.Where(field => !field.IsStatic).Zip(definition.Fields))
        {
            if (!field.IsReadonly)
            {
                throw new CompilationException(IsProperty(field)
                    ? $"Property '{field.Description}' cannot have a setter, because {kind} '{definition.Description}' is readonly."
                    : $"Field '{field.Description}' must be 'readonly', because {kind} '{definition.Description}' is.", fieldSyntax.Position);
            }
            if (!field.Type.IsSendable)
            {
                throw new CompilationException(
                    $"Readonly {kind} '{definition.Description}' cannot contain '{field.Description}' of type '{field.Type}', {ExplainMentioned(field.Type)}.",
                    fieldSyntax.Position);
            }
        }
    }

    /// <summary>Says why a type is not sendable, to follow "is not sendable: ".</summary>
    public static string Explain(AvaType type) => Explain(type, "it", "its");

    /// <summary>Says why a type that was just mentioned is not sendable, to follow a comma.</summary>
    public static string ExplainMentioned(AvaType type) => Explain(type, "which", "whose");

    private static string Explain(AvaType type, string subject, string possessive)
    {
        switch (type)
        {
            case NullableType nullable:
                return Explain(nullable.Element, subject, possessive);
            case UnionType union:
            {
                var argument = union.Definition.Cases
                    .SelectMany(item => union.Substitution().Apply(item.ParameterTypes))
                    .First(argument => !argument.IsSendable);
                return $"{subject} can contain '{argument}', {ExplainMentioned(argument)}";
            }
            case AggregateType aggregate:
            {
                var field = aggregate.Declarations.First(field => !field.Type.IsSendable);
                return $"{possessive} {Describe(field)} has type '{field.Type}', {ExplainMentioned(field.Type)}";
            }
            case ClassType:
            {
                var mutable = type.SelfAndBases()
                    .SelectMany(owner => ((IDeclaredType)owner).Definition.Fields)
                    .FirstOrDefault(field => !field.IsReadonly);
                return mutable is null
                    ? $"{subject} is not declared as a 'readonly class'"
                    : $"{possessive} {Describe(mutable)} can change";
            }
            case InterfaceType:
                return $"{subject} could be an object that can change";
            case ArrayType or SliceType:
                return $"{possessive} elements can change";
            case FunctionType:
                return $"{subject} could have captured something that can change, unlike '{BuiltIn.SendableType}<{type}>'";
            case TypeParameterType:
                return $"{subject} could stand for any type without 'where {type} : ISendable'";
            default:
                return $"{subject} cannot be shared by threads";
        }
    }

    private static bool IsProperty(FieldDeclaration field) => field.Name != field.Description;

    private static string Describe(FieldDeclaration field) => $"{(IsProperty(field) ? "property" : "field")} '{field.Description}'";
}
