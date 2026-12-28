namespace Ava.Compiler;

internal abstract record TypeSyntax(int Position);

/// <summary>A keyword type, including 'void'.</summary>
internal sealed record KeywordTypeSyntax(AvaType Type, int Position) : TypeSyntax(Position);

internal sealed record VarTypeSyntax(int Position) : TypeSyntax(Position);

/// <param name="Name">Contains dots if namespaces come before the type.</param>
internal sealed record NamedTypeSyntax(string Name, IReadOnlyList<TypeSyntax> Arguments, int Position)
    : TypeSyntax(Position);

internal sealed record ArrayTypeSyntax(TypeSyntax Element, int Position) : TypeSyntax(Position);

internal sealed record NullableTypeSyntax(TypeSyntax Element, int Position) : TypeSyntax(Position);

/// <summary><c>T*</c>, or <c>void*</c>, whose element is the unit type.</summary>
internal sealed record PointerTypeSyntax(TypeSyntax Element, int Position) : TypeSyntax(Position);

internal sealed record TupleTypeSyntax(IReadOnlyList<TypeSyntax> Elements, int Position) : TypeSyntax(Position);

/// <summary><c>(int, bool) -&gt; string</c></summary>
internal sealed record FunctionTypeSyntax(IReadOnlyList<TypeSyntax> Parameters, TypeSyntax ReturnType, int Position)
    : TypeSyntax(Position);

/// <summary><c>[Name]</c> or <c>[Name(arguments)]</c>.</summary>
internal sealed record AttributeSyntax(string Name, IReadOnlyList<ExpressionSyntax> Arguments, int Position);

/// <param name="UsesTasks">Whether it mentions a type for tasks, without which there cannot be any.</param>
internal sealed record SourceFile(
    string Namespace,
    int NamespacePosition,
    IReadOnlyList<UsingSyntax> Usings,
    IReadOnlyList<TypeDeclarationSyntax> Types,
    bool UsesTasks)
{
    /// <summary>The position of the file's first character.</summary>
    public int Start { get; init; }

    public Package Package { get; init; } = Package.Program;
}

/// <summary><c>using Name;</c>, or <c>using ShortName = Name;</c>, where the name can also be a type's.</summary>
internal sealed record UsingSyntax(string? ShortName, string Name, int Position);

internal enum DeclarationKind
{
    Class,
    Struct,
    Interface,
    Enum,
    Union,
}

/// <summary>One case of a union, such as <c>Some(T value)</c>. Without parentheses, it has no parameters.</summary>
internal sealed record UnionCaseSyntax(string Name, IReadOnlyList<ParameterSyntax> Parameters, int Position);

internal sealed record EnumMember(string Name, Int128 Value);

internal sealed record EnumSyntax(ScalarType Underlying, IReadOnlyList<EnumMember> Members);

/// <param name="Constraints">The interfaces that arguments must implement.</param>
internal sealed record TypeParameterSyntax(
    string Name,
    IReadOnlyList<TypeSyntax> Constraints,
    bool IsEquatable,
    bool IsSendable,
    int Position);

/// <summary>Who may use a member. 'internal' is for the code of the same package (D81).</summary>
internal enum Access
{
    Private,
    Protected,
    Internal,
    Public,
}

[Flags]
internal enum MethodModifiers
{
    None = 0,
    Virtual = 1,
    Abstract = 2,
    Override = 4,
    Sealed = 8,
    Unsafe = 16,
    Async = 32,
}

/// <param name="BaseArguments">The arguments of the primary constructor's call to the base class, or null.</param>
/// <param name="PrimaryParameters">The parameters after the type name, or null if there are none.</param>
/// <param name="IsReadonly">Whether its values must be deeply immutable (D69).</param>
/// <param name="IsUnsafe">Whether all code in it is unsafe.</param>
/// <param name="PromisesSendable">Whether its author vouches that threads can share its objects although they change (D198).</param>
internal sealed record TypeDeclarationSyntax(
    string Name,
    DeclarationKind Kind,
    IReadOnlyList<TypeParameterSyntax> TypeParameters,
    IReadOnlyList<ParameterSyntax>? PrimaryParameters,
    IReadOnlyList<TypeSyntax> Bases,
    IReadOnlyList<ExpressionSyntax>? BaseArguments,
    IReadOnlyList<FieldSyntax> Fields,
    IReadOnlyList<ConstructorSyntax> Constructors,
    IReadOnlyList<FunctionSyntax> Functions,
    IReadOnlyList<PropertySyntax> Properties,
    bool IsAbstract,
    bool IsSealed,
    bool IsReadonly,
    bool IsUnsafe,
    bool PromisesSendable,
    int Position)
{
    /// <summary>The namespace of its file, or empty.</summary>
    public string Namespace { get; init; } = "";

    /// <summary>The package that declares it.</summary>
    public Package Package { get; init; } = Package.Program;

    /// <summary>Whether other packages can use it.</summary>
    public bool IsPublic { get; init; }

    /// <summary>What syntax needs it for, from [Language], or null.</summary>
    public string? Language { get; init; }

    /// <summary>What an enum consists of. Null for other types.</summary>
    public EnumSyntax? Enum { get; init; }

    /// <summary>The cases of a union, in the order of their declaration. Empty for other types.</summary>
    public IReadOnlyList<UnionCaseSyntax> Cases { get; init; } = [];

    /// <summary>The largest alignment that a struct's fields get, from [Pack], or null.</summary>
    public int? Pack { get; init; }
}

/// <summary>
/// Names of the members that a property consists of. Its accessors are functions, and an automatic one
/// has a field. Their names contain a space, so programs cannot use them.
/// </summary>
internal static class PropertyNames
{
    /// <summary>The name of an indexer. It is a keyword, so nothing else can have it.</summary>
    public const string Indexer = "this";

    /// <summary>How messages call a property, at the start of a sentence.</summary>
    public static string Describe(string property) => property == Indexer ? "The indexer" : $"Property '{property}'";

    public static string Getter(string property) => $"get {property}";
    public static string Setter(string property) => $"set {property}";
    public static string Field(string property) => $"field {property}";

    /// <summary>The name to show for a member, which is the property's for its field.</summary>
    public static string DescribeField(string name) => name[(name.LastIndexOf(' ') + 1)..];
}

/// <summary>The accessors are among the type's functions, and the field of an automatic property among its fields.</summary>
internal sealed record PropertySyntax(string Name, bool IsAutomatic, int Position);

internal sealed record FieldSyntax(
    string Name,
    TypeSyntax Type,
    ExpressionSyntax? Initializer,
    bool IsStatic,
    Access Access,
    bool IsReadonly,
    int Position)
{
    /// <summary>The field's distance from the start of the struct, from [Offset], or null.</summary>
    public int? Offset { get; init; }
}

/// <param name="ChainedArguments">The arguments of <c>: this(...)</c> or <c>: base(...)</c>, or null without one.</param>
internal sealed record ConstructorSyntax(
    IReadOnlyList<ParameterSyntax> Parameters,
    IReadOnlyList<ExpressionSyntax>? ChainedArguments,
    bool CallsBase,
    IReadOnlyList<StatementSyntax> Body,
    Access Access,
    int Position)
{
    public bool IsUnsafe { get; init; }
}

internal sealed record ParameterSyntax(string Name, TypeSyntax Type, int Position)
{
    /// <summary>Whether 'this' is before it, so that the function extends the parameter's type.</summary>
    public bool IsExtended { get; init; }
}

/// <param name="Body">Empty for an interface method, an abstract one, or a C function.</param>
internal sealed record FunctionSyntax(
    string Name,
    IReadOnlyList<TypeParameterSyntax> TypeParameters,
    TypeSyntax ReturnType,
    IReadOnlyList<ParameterSyntax> Parameters,
    IReadOnlyList<StatementSyntax> Body,
    bool IsStatic,
    Access Access,
    MethodModifiers Modifiers,
    int Position)
{
    /// <summary>Whether it can be used like a member of its first parameter's type (D193).</summary>
    public bool IsExtension => Parameters is [{ IsExtended: true }, ..];

    /// <summary>The C function that this stands for, from [Import], or null.</summary>
    public string? Import { get; init; }

    /// <summary>Whether the C function may block, from [Blocking], so that other threads must not wait for it.</summary>
    public bool IsBlocking { get; init; }

    /// <summary>Whether it is a short function of the runtime that is called without a wrapper, from [Direct].</summary>
    public bool IsDirect { get; init; }

    /// <summary>Whether 'ava test' runs it, from [Test].</summary>
    public bool IsTest { get; init; }
}

internal abstract record StatementSyntax(int Position);

internal sealed record LocalDeclarationStatement(
    string Name,
    TypeSyntax DeclaredType,
    ExpressionSyntax? Initializer,
    int Position) : StatementSyntax(Position);

/// <summary>Declares the names in a pattern: <c>var (a, b) = e;</c> or <c>(int a, bool b) = e;</c>.</summary>
internal sealed record DestructuringDeclarationStatement(
    TuplePatternSyntax Pattern,
    ExpressionSyntax Value,
    int Position) : StatementSyntax(Position);

internal abstract record PatternSyntax(int Position);

/// <summary>A name to declare. The name '_' discards the value.</summary>
internal sealed record NamePatternSyntax(TypeSyntax Type, string Name, int Position) : PatternSyntax(Position);

internal sealed record TuplePatternSyntax(IReadOnlyList<PatternSyntax> Elements, int Position) : PatternSyntax(Position);

/// <summary>Matches any value of the type, without naming it.</summary>
internal sealed record TypePatternSyntax(TypeSyntax Type, int Position) : PatternSyntax(Position);

/// <summary><c>None</c>, <c>Some(p)</c>, <c>Ok(p)</c>, or <c>Err(p)</c>.</summary>
/// <param name="Union">What comes before the case, as in <c>Shape.Circle(var r)</c>, or null.</param>
internal sealed record CasePatternSyntax(TypeSyntax? Union, string Name, IReadOnlyList<PatternSyntax> Values, int Position) : PatternSyntax(Position);

/// <summary>A literal, or a comparison with one: <c>5</c>, <c>null</c>, or <c>&gt;= 5</c>.</summary>
internal sealed record ComparePatternSyntax(BinaryOperator Operator, bool IsNegative, ExpressionSyntax Literal, int Position)
    : PatternSyntax(Position);

/// <summary>A member of an enum: <c>Color.Red</c>.</summary>
/// <param name="Type">The part before the last dot. If it is not a type, the whole is one, with its namespace.</param>
internal sealed record EnumPatternSyntax(TypeSyntax Type, string Name, int Position) : PatternSyntax(Position);

/// <summary>
/// <c>Type { Member: pattern, ... } name</c>. The type and the name can each be left out.
/// </summary>
internal sealed record MembersPatternSyntax(
    TypeSyntax? Type,
    IReadOnlyList<(string Name, PatternSyntax Pattern, int Position)> Members,
    string? Name,
    int Position) : PatternSyntax(Position);

/// <summary>Assigns to a variable, field, or element, or to several through a tuple expression.</summary>
internal sealed record AssignmentStatement(ExpressionSyntax Target, ExpressionSyntax Value, int Position)
    : StatementSyntax(Position)
{
    /// <summary>What <c>target += value</c> and the like do with both, or null for <c>target = value</c>.</summary>
    public BinaryOperator? Operator { get; init; }
}

internal sealed record ExpressionStatement(ExpressionSyntax Expression, int Position)
    : StatementSyntax(Position);

internal sealed record IfStatement(
    ExpressionSyntax Condition,
    IReadOnlyList<StatementSyntax> ThenBody,
    IReadOnlyList<StatementSyntax>? ElseBody,
    int Position) : StatementSyntax(Position);

internal sealed record WhileStatement(
    ExpressionSyntax Condition,
    IReadOnlyList<StatementSyntax> Body,
    int Position) : StatementSyntax(Position);

/// <summary>
/// <c>using (var f = e) { ... }</c>, or <c>using var f = e;</c>, whose body is the rest of the block around it.
/// </summary>
internal sealed record UsingStatement(
    LocalDeclarationStatement Resource,
    IReadOnlyList<StatementSyntax> Body,
    int Position) : StatementSyntax(Position);

/// <summary><c>unsafe { ... }</c>.</summary>
internal sealed record UnsafeStatement(IReadOnlyList<StatementSyntax> Body, int Position) : StatementSyntax(Position);

/// <summary><c>fixed (T* name = target) { ... }</c>.</summary>
internal sealed record FixedStatement(
    TypeSyntax Type,
    string Name,
    int NamePosition,
    ExpressionSyntax Target,
    IReadOnlyList<StatementSyntax> Body,
    int Position) : StatementSyntax(Position);

/// <summary><c>for (initializers; condition; steps) { ... }</c>.</summary>
/// <param name="Condition">Null to go on until something leaves the loop.</param>
internal sealed record ForStatement(
    IReadOnlyList<StatementSyntax> Initializers,
    ExpressionSyntax? Condition,
    IReadOnlyList<StatementSyntax> Steps,
    IReadOnlyList<StatementSyntax> Body,
    int Position) : StatementSyntax(Position);

/// <summary><c>foreach (var name in collection) { ... }</c>.</summary>
internal sealed record ForeachStatement(
    PatternSyntax Pattern,
    ExpressionSyntax Collection,
    IReadOnlyList<StatementSyntax> Body,
    int Position) : StatementSyntax(Position);

internal sealed record BreakStatement(int Position) : StatementSyntax(Position);

internal sealed record ContinueStatement(int Position) : StatementSyntax(Position);

internal sealed record ReturnStatement(ExpressionSyntax? Value, int Position) : StatementSyntax(Position);

internal abstract record ExpressionSyntax(int Position);

internal sealed record PanicExpression(int Position) : ExpressionSyntax(Position);

/// <summary><c>unchecked(operand)</c>, in which arithmetic wraps around and casts truncate.</summary>
internal sealed record UncheckedExpression(ExpressionSyntax Operand, int Position) : ExpressionSyntax(Position);

internal sealed record SizeOfExpression(TypeSyntax Type, int Position) : ExpressionSyntax(Position);

internal sealed record LiteralExpression(ulong Value, ScalarType Type, int Position) : ExpressionSyntax(Position);

/// <summary>The character of a string at an index, and the index of the next one. Only 'foreach' makes these.</summary>
internal sealed record NextCharacterExpression(ExpressionSyntax Text, ExpressionSyntax Index, int Position) : ExpressionSyntax(Position);

internal sealed record StringExpression(string Text, int Position) : ExpressionSyntax(Position);

/// <summary><c>()</c>, the only value of the unit type.</summary>
internal sealed record UnitExpression(int Position) : ExpressionSyntax(Position);

/// <summary>A generic type before a dot, as in <c>List&lt;int&gt;.Create()</c>.</summary>
internal sealed record TypeExpression(NamedTypeSyntax Type, int Position) : ExpressionSyntax(Position);

/// <summary><c>operand?</c> unwraps an Option or Result, or returns its failure from the function.</summary>
internal sealed record PropagateExpression(ExpressionSyntax Operand, int Position) : ExpressionSyntax(Position);

/// <summary><c>await operand</c> pauses the function until the task ends, and has the value of its result.</summary>
internal sealed record AwaitExpression(ExpressionSyntax Operand, int Position) : ExpressionSyntax(Position);

internal sealed record IsExpression(ExpressionSyntax Operand, PatternSyntax Pattern, int Position)
    : ExpressionSyntax(Position);

/// <summary><c>operand switch { pattern when guard => value, ... }</c>.</summary>
internal sealed record SwitchExpression(ExpressionSyntax Operand, IReadOnlyList<SwitchArmSyntax> Arms, int Position)
    : ExpressionSyntax(Position);

internal sealed record SwitchArmSyntax(PatternSyntax Pattern, ExpressionSyntax? Guard, ExpressionSyntax Value, int Position);

/// <summary><c>x =&gt; value</c> or <c>(int x, int y) =&gt; { ... }</c>. Either the value or the body is null.</summary>
internal sealed record LambdaExpression(
    IReadOnlyList<LambdaParameterSyntax> Parameters,
    ExpressionSyntax? Value,
    IReadOnlyList<StatementSyntax>? Body,
    int Position) : ExpressionSyntax(Position)
{
    public bool IsAsync { get; init; }
}

/// <param name="Type">Null if the context decides it.</param>
internal sealed record LambdaParameterSyntax(string Name, TypeSyntax? Type, int Position);

/// <summary>Calls a function value.</summary>
internal sealed record InvokeExpression(ExpressionSyntax Target, IReadOnlyList<ExpressionSyntax> Arguments, int Position)
    : ExpressionSyntax(Position);

internal sealed record NullExpression(int Position) : ExpressionSyntax(Position);

/// <summary><c>base</c>, which can only be used to call the base class's version of a method.</summary>
internal sealed record BaseExpression(int Position) : ExpressionSyntax(Position);

internal sealed record ThisExpression(int Position) : ExpressionSyntax(Position);

internal sealed record NameExpression(string Name, int Position) : ExpressionSyntax(Position);

internal sealed record TupleExpression(IReadOnlyList<ExpressionSyntax> Elements, int Position)
    : ExpressionSyntax(Position);

internal sealed record MemberExpression(ExpressionSyntax Target, string Name, int Position)
    : ExpressionSyntax(Position);

internal sealed record MethodCallExpression(
    ExpressionSyntax Target,
    string Name,
    IReadOnlyList<TypeSyntax> TypeArguments,
    IReadOnlyList<ExpressionSyntax> Arguments,
    int Position) : ExpressionSyntax(Position);

internal sealed record IndexExpression(ExpressionSyntax Target, IReadOnlyList<ExpressionSyntax> Indexes, int Position)
    : ExpressionSyntax(Position);

/// <summary><c>target[start..end]</c>, where either bound may be omitted.</summary>
internal sealed record SliceExpression(
    ExpressionSyntax Target,
    ExpressionSyntax? Start,
    ExpressionSyntax? End,
    int Position) : ExpressionSyntax(Position);

/// <summary><c>new T(arguments)</c>. Without a matching constructor, <c>new T()</c> is the zero value.</summary>
internal sealed record NewObjectExpression(TypeSyntax Type, IReadOnlyList<ExpressionSyntax> Arguments, int Position)
    : ExpressionSyntax(Position);

/// <summary><c>new T[length]</c>, or <c>new T[length](fill)</c> to copy one value into every element.</summary>
internal sealed record NewArrayExpression(
    TypeSyntax Element,
    ExpressionSyntax Length,
    ExpressionSyntax? Fill,
    int Position) : ExpressionSyntax(Position);

/// <summary><c>new T[] { a, b, c }</c>.</summary>
internal sealed record ArrayLiteralExpression(
    TypeSyntax Element,
    IReadOnlyList<ExpressionSyntax> Elements,
    int Position) : ExpressionSyntax(Position);

internal enum UnaryOperator
{
    Negate,
    Not,
    Complement,
    Dereference,
}

internal sealed record UnaryExpression(UnaryOperator Operator, ExpressionSyntax Operand, int Position)
    : ExpressionSyntax(Position);

internal sealed record CastExpression(TypeSyntax TargetType, ExpressionSyntax Operand, int Position)
    : ExpressionSyntax(Position);

internal enum BinaryOperator
{
    Add,
    Subtract,
    Multiply,
    Divide,
    Remainder,
    Equal,
    NotEqual,
    Less,
    LessEqual,
    Greater,
    GreaterEqual,
    And,
    Or,
    BitwiseAnd,
    BitwiseOr,
    BitwiseXor,
    ShiftLeft,
    ShiftRight,
}

internal sealed record BinaryExpression(
    BinaryOperator Operator,
    ExpressionSyntax Left,
    ExpressionSyntax Right,
    int Position) : ExpressionSyntax(Position);

internal sealed record CallExpression(
    string Name,
    IReadOnlyList<TypeSyntax> TypeArguments,
    IReadOnlyList<ExpressionSyntax> Arguments,
    int Position) : ExpressionSyntax(Position);

internal static class QualifiedNames
{
    /// <summary>The whole of an expression that consists of names with dots between them, or null.</summary>
    public static NameExpression? FindQualifiedName(this ExpressionSyntax syntax) => syntax switch
    {
        NameExpression name => name,
        MemberExpression member when member.Target.FindQualifiedName() is { } target => target with { Name = $"{target.Name}.{member.Name}" },
        _ => null,
    };
}
