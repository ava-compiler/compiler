namespace Ava.Compiler;

internal sealed record VariableSymbol(int Id, string Name, AvaType Type);

internal sealed record HirProgram(IReadOnlyList<HirFunction> Functions, HirFunction EntryPoint);

/// <param name="Symbol">The assembly symbol, unique across the program.</param>
internal sealed record HirFunction(
    string Symbol,
    AvaType ReturnType,
    IReadOnlyList<VariableSymbol> Parameters,
    IReadOnlyList<HirStatement> Body,
    int Position);

internal abstract record HirStatement(int Position);

internal sealed record HirLocalDeclaration(VariableSymbol Variable, HirExpression? Initializer, int Position)
    : HirStatement(Position);

/// <summary>
/// Evaluates the operands of every target, then the value, then stores to each target in order.
/// </summary>
internal sealed record HirAssignment(IReadOnlyList<HirAssignmentTarget> Targets, HirExpression Value, int Position)
    : HirStatement(Position);

/// <param name="Place">A variable, an element, an object's field, or a struct field of any of these.</param>
/// <param name="FirstLeaf">Where this target's scalars start within the assigned value.</param>
internal sealed record HirAssignmentTarget(HirExpression Place, int FirstLeaf);

internal sealed record HirExpressionStatement(HirExpression Expression, int Position)
    : HirStatement(Position);

internal sealed record HirIf(
    HirExpression Condition,
    IReadOnlyList<HirStatement> ThenBody,
    IReadOnlyList<HirStatement> ElseBody,
    int Position) : HirStatement(Position);

internal sealed record HirWhile(HirExpression Condition, IReadOnlyList<HirStatement> Body, int Position)
    : HirStatement(Position);

internal sealed record HirBreak(int Position) : HirStatement(Position);

internal sealed record HirContinue(int Position) : HirStatement(Position);

internal sealed record HirReturn(HirExpression? Value, int Position) : HirStatement(Position);

internal abstract record HirExpression(AvaType Type);

internal sealed record HirPanic() : HirExpression(AvaType.Never);

internal sealed record HirLiteral(ulong Value, ScalarType Scalar) : HirExpression(AvaType.FromScalar(Scalar));

internal sealed record HirVariable(VariableSymbol Variable) : HirExpression(Variable.Type);

/// <summary>Converts each scalar of the operand to the corresponding scalar of the target.</summary>
internal sealed record HirConversion(HirExpression Operand, AvaType TargetType) : HirExpression(TargetType);

internal sealed record HirTuple(IReadOnlyList<HirExpression> Elements, TupleType TupleType) : HirExpression(TupleType);

internal sealed record HirZeroValue(AvaType ValueType) : HirExpression(ValueType);

internal sealed record HirNull() : HirExpression(AvaType.Null);

/// <summary>A nullable value that flow analysis has proved is not null. It has no runtime cost.</summary>
internal sealed record HirNonNull(HirExpression Operand, AvaType ElementType) : HirExpression(ElementType);

internal sealed record HirNullCheck(HirExpression Operand, bool IsNull) : HirExpression(AvaType.Bool);

/// <summary>Allocates a zeroed object, then runs a constructor on it.</summary>
internal sealed record HirNewObject(
    ClassType ClassType,
    string ConstructorSymbol,
    IReadOnlyList<HirExpression> Arguments,
    IReadOnlyList<AvaType> ParameterTypes) : HirExpression(ClassType);

/// <summary>Reads or designates a field of the object that a class reference points to.</summary>
internal sealed record HirObjectField(HirExpression Target, Field Field) : HirExpression(Field.Type);

/// <summary>Reads or designates a field within a struct or tuple value.</summary>
internal sealed record HirFieldAccess(HirExpression Target, Field Field) : HirExpression(Field.Type);

/// <summary>Reads or designates an element of an array or slice. The index is an int or a long.</summary>
internal sealed record HirElementAccess(HirExpression Target, HirExpression Index, AvaType ElementType)
    : HirExpression(ElementType);

internal sealed record HirSlice(HirExpression Target, HirExpression? Start, HirExpression? End, SliceType SliceType)
    : HirExpression(SliceType);

internal sealed record HirLength(HirExpression Target) : HirExpression(AvaType.Int);

/// <param name="Fill">Copied into every element; null leaves them zeroed.</param>
internal sealed record HirNewArray(ArrayType ArrayType, HirExpression Length, HirExpression? Fill)
    : HirExpression(ArrayType);

internal sealed record HirArrayLiteral(ArrayType ArrayType, IReadOnlyList<HirExpression> Elements)
    : HirExpression(ArrayType);

internal sealed record HirHashCode(HirExpression Operand) : HirExpression(AvaType.Int);

internal enum HirUnaryOperator
{
    Negate,
    Not,
}

internal sealed record HirUnary(HirUnaryOperator Operator, HirExpression Operand)
    : HirExpression(Operand.Type);

internal enum HirBinaryOperator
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

internal sealed record HirBinary(
    HirBinaryOperator Operator,
    HirExpression Left,
    HirExpression Right,
    AvaType ResultType) : HirExpression(ResultType);

internal sealed record HirCall(
    string Symbol,
    IReadOnlyList<HirExpression> Arguments,
    IReadOnlyList<AvaType> ParameterTypes,
    AvaType ReturnType) : HirExpression(ReturnType);
