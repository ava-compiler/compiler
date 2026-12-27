namespace Ava.Compiler;

internal abstract record TypeSyntax(int Position);

/// <summary>A keyword type, including 'void'.</summary>
internal sealed record KeywordTypeSyntax(AvaType Type, int Position) : TypeSyntax(Position);

internal sealed record VarTypeSyntax(int Position) : TypeSyntax(Position);

internal sealed record NamedTypeSyntax(string Name, IReadOnlyList<TypeSyntax> Arguments, int Position)
    : TypeSyntax(Position);

internal sealed record ArrayTypeSyntax(TypeSyntax Element, int Position) : TypeSyntax(Position);

internal sealed record NullableTypeSyntax(TypeSyntax Element, int Position) : TypeSyntax(Position);

internal sealed record TupleTypeSyntax(IReadOnlyList<TypeSyntax> Elements, int Position) : TypeSyntax(Position);

internal sealed record SourceFile(IReadOnlyList<TypeDeclarationSyntax> Types);

internal enum DeclarationKind
{
    Class,
    Struct,
    Interface,
}

/// <param name="Constraints">The interfaces that arguments must implement.</param>
internal sealed record TypeParameterSyntax(
    string Name,
    IReadOnlyList<TypeSyntax> Constraints,
    bool IsEquatable,
    bool IsSendable,
    int Position);

/// <param name="PrimaryParameters">The parameters after the type name, or null if there are none.</param>
internal sealed record TypeDeclarationSyntax(
    string Name,
    DeclarationKind Kind,
    IReadOnlyList<TypeParameterSyntax> TypeParameters,
    IReadOnlyList<ParameterSyntax>? PrimaryParameters,
    IReadOnlyList<TypeSyntax> Interfaces,
    IReadOnlyList<FieldSyntax> Fields,
    IReadOnlyList<ConstructorSyntax> Constructors,
    IReadOnlyList<FunctionSyntax> Functions,
    int Position);

internal sealed record FieldSyntax(
    string Name,
    TypeSyntax Type,
    ExpressionSyntax? Initializer,
    bool IsStatic,
    bool IsPrivate,
    bool IsReadonly,
    int Position);

/// <param name="ChainedArguments">The arguments of <c>: this(...)</c>, or null without one.</param>
internal sealed record ConstructorSyntax(
    IReadOnlyList<ParameterSyntax> Parameters,
    IReadOnlyList<ExpressionSyntax>? ChainedArguments,
    IReadOnlyList<StatementSyntax> Body,
    bool IsPrivate,
    int Position);

internal sealed record ParameterSyntax(string Name, TypeSyntax Type, int Position);

/// <param name="Body">Empty for an interface method.</param>
internal sealed record FunctionSyntax(
    string Name,
    IReadOnlyList<TypeParameterSyntax> TypeParameters,
    TypeSyntax ReturnType,
    IReadOnlyList<ParameterSyntax> Parameters,
    IReadOnlyList<StatementSyntax> Body,
    bool IsStatic,
    bool IsPrivate,
    int Position);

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
internal sealed record CasePatternSyntax(VariantCase Case, PatternSyntax? Payload, int Position) : PatternSyntax(Position);

/// <summary>Assigns to a variable, field, or element, or to several through a tuple expression.</summary>
internal sealed record AssignmentStatement(ExpressionSyntax Target, ExpressionSyntax Value, int Position)
    : StatementSyntax(Position);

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

internal sealed record BreakStatement(int Position) : StatementSyntax(Position);

internal sealed record ContinueStatement(int Position) : StatementSyntax(Position);

internal sealed record ReturnStatement(ExpressionSyntax? Value, int Position) : StatementSyntax(Position);

internal abstract record ExpressionSyntax(int Position);

internal sealed record PanicExpression(int Position) : ExpressionSyntax(Position);

internal sealed record LiteralExpression(ulong Value, ScalarType Type, int Position) : ExpressionSyntax(Position);

internal sealed record StringExpression(string Text, int Position) : ExpressionSyntax(Position);

/// <summary><c>()</c>, the only value of the unit type.</summary>
internal sealed record UnitExpression(int Position) : ExpressionSyntax(Position);

/// <summary>A generic type before a dot, as in <c>List&lt;int&gt;.Create()</c>.</summary>
internal sealed record TypeExpression(NamedTypeSyntax Type, int Position) : ExpressionSyntax(Position);

/// <summary><c>operand?</c> unwraps an Option or Result, or returns its failure from the function.</summary>
internal sealed record PropagateExpression(ExpressionSyntax Operand, int Position) : ExpressionSyntax(Position);

internal sealed record IsExpression(ExpressionSyntax Operand, PatternSyntax Pattern, int Position)
    : ExpressionSyntax(Position);

internal sealed record NullExpression(int Position) : ExpressionSyntax(Position);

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

internal sealed record IndexExpression(ExpressionSyntax Target, ExpressionSyntax Index, int Position)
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
