namespace Ava.Compiler;

/// <summary>The attributes of one declaration, all of which are built in (D56).</summary>
internal sealed class AttributeValues
{
    /// <param name="Targets">The kinds of declarations that the attribute is for.</param>
    /// <param name="Usage">How to write it.</param>
    private sealed record Definition(string[] Targets, string Usage, Func<IReadOnlyList<ExpressionSyntax>, bool> Accepts);

    private static readonly IReadOnlyDictionary<string, Definition> Known = new Dictionary<string, Definition>(StringComparer.Ordinal)
    {
        ["Import"] = new(["function"], "[Import(\"getpid\")], with the name of a C function",
            arguments => arguments is [StringExpression text] && IsForeignName(text.Text)),
        ["Blocking"] = new(["function"], "[Blocking], without arguments", arguments => arguments.Count == 0),
        ["Direct"] = new(["function"], "[Direct], without arguments", arguments => arguments.Count == 0),
        ["Test"] = new(["function"], "[Test], without arguments", arguments => arguments.Count == 0),
        ["Bench"] = new(["function"], "[Bench], without arguments", arguments => arguments.Count == 0),
        ["Pack"] = new(["struct"], "[Pack(n)], where n is 1, 2, 4, or 8",
            arguments => arguments is [LiteralExpression { Type: ScalarType.Int, Value: 1 or 2 or 4 or 8 }]),
        ["Offset"] = new(["field"], $"[Offset(n)], where n is from 0 to {MaximumOffset}",
            arguments => arguments is [LiteralExpression { Type: ScalarType.Int, Value: <= MaximumOffset }]),
        ["Language"] = new(["class", "interface", "union"], $"[Language(\"name\")], where the name is {string.Join(", ", LanguageTypes.All)}",
            arguments => arguments is [StringExpression name] && LanguageTypes.All.Contains(name.Text)),
    };

    private const int MaximumOffset = 65535;

    private readonly Dictionary<string, ExpressionSyntax?> values = new(StringComparer.Ordinal);

    /// <summary>Requires that each attribute exists, is for this kind of declaration, and has valid arguments.</summary>
    public static AttributeValues Check(IReadOnlyList<AttributeSyntax> attributes, string target)
    {
        var result = new AttributeValues();
        foreach (var attribute in attributes)
        {
            if (!Known.TryGetValue(attribute.Name, out var definition))
            {
                throw new CompilationException(
                    $"There is no attribute '{attribute.Name}'. The attributes are {string.Join(", ", Known.Keys)}.", attribute.Position);
            }
            if (!definition.Targets.Contains(target))
                throw new CompilationException($"[{attribute.Name}] is for a {string.Join(" or ", definition.Targets)}, not for a {target}.", attribute.Position);
            if (!definition.Accepts(attribute.Arguments))
                throw new CompilationException($"This must be {definition.Usage}.", attribute.Position);
            if (!result.values.TryAdd(attribute.Name, attribute.Arguments.FirstOrDefault()))
                throw new CompilationException($"[{attribute.Name}] is repeated.", attribute.Position);
        }
        return result;
    }

    public bool Has(string name) => values.ContainsKey(name);

    public string? FindText(string name) => (values.GetValueOrDefault(name) as StringExpression)?.Text;

    public int? FindNumber(string name) => (int?)(values.GetValueOrDefault(name) as LiteralExpression)?.Value;

    /// <summary>Whether this can name a C function. Names like 'Ava_x' are those of compiled Ava functions.</summary>
    private static bool IsForeignName(string name) =>
        name.Length != 0 && !char.IsAsciiDigit(name[0]) && name.All(character => char.IsAsciiLetterOrDigit(character) || character == '_') &&
        !name.StartsWith("Ava_", StringComparison.Ordinal);
}
