namespace Ava.Compiler;

internal sealed record VariableSymbol(int Id, string Name, AvaType Type);

/// <param name="Functions">Every function with a body, checked but not yet instantiated.</param>
internal sealed record HirProgram(
    ProgramSymbols Symbols,
    IReadOnlyDictionary<CallableSymbol, HirFunction> Functions,
    CallableSymbol EntryPoint);

internal sealed record HirFunction(
    CallableSymbol Symbol,
    AvaType ReturnType,
    IReadOnlyList<VariableSymbol> Parameters,
    IReadOnlyList<HirStatement> Body,
    int Position);

/// <summary>A function together with arguments for its owner's type parameters and then its own.</summary>
internal sealed class MethodReference(CallableSymbol symbol, IReadOnlyList<AvaType> arguments) : IEquatable<MethodReference>
{
    public CallableSymbol Symbol => symbol;
    public IReadOnlyList<AvaType> Arguments => arguments;

    public MethodReference Rewrite(Func<AvaType, AvaType?> replace) => arguments.Count == 0
        ? this
        : new MethodReference(symbol, arguments.Select(argument => argument.Rewrite(replace)).ToArray());

    public bool Equals(MethodReference? other) =>
        other is not null && other.Symbol == symbol && other.Arguments.SequenceEqual(arguments);

    public override bool Equals(object? other) => Equals(other as MethodReference);
    public override int GetHashCode() => arguments.Aggregate(symbol.GetHashCode(), HashCode.Combine);
}

internal abstract record HirStatement(int Position);

internal sealed record HirLocalDeclaration(VariableSymbol Variable, HirExpression? Initializer, int Position)
    : HirStatement(Position);

/// <summary>
/// Evaluates the operands of every target, then the value, then stores to each target in order.
/// </summary>
internal sealed record HirAssignment(IReadOnlyList<HirAssignmentTarget> Targets, HirExpression Value, int Position)
    : HirStatement(Position);

/// <param name="Place">A variable, an element, an object's field, or a struct field of any of these.</param>
/// <param name="Path">Which tuple element of the assigned value to store, by index at each level.</param>
internal sealed record HirAssignmentTarget(HirExpression Place, IReadOnlyList<int> Path);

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
    MethodReference Constructor,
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
    MethodReference Method,
    IReadOnlyList<HirExpression> Arguments,
    IReadOnlyList<AvaType> ParameterTypes,
    AvaType ReturnType) : HirExpression(ReturnType);

/// <summary>Calls a C function in the runtime that never collects garbage.</summary>
internal sealed record HirRuntimeCall(
    string Symbol,
    IReadOnlyList<HirExpression> Arguments,
    AvaType ReturnType) : HirExpression(ReturnType);

/// <summary>
/// Calls the method that the class of the receiver, which is the first argument, has for an interface
/// or virtual method. Instantiation makes the call direct if the receiver turns out to be a struct.
/// </summary>
/// <param name="Owner">The interface or class that declares the method.</param>
internal sealed record HirDispatchedCall(
    AvaType Owner,
    FunctionSymbol Method,
    IReadOnlyList<HirExpression> Arguments,
    IReadOnlyList<AvaType> ParameterTypes,
    AvaType ReturnType) : HirExpression(ReturnType);

/// <summary>Designates a property, which can only be assigned.</summary>
/// <param name="Call">The call of its setter, without the last argument, which is the assigned value.</param>
internal sealed record HirProperty(HirExpression Call, AvaType PropertyType) : HirExpression(PropertyType);

/// <summary>Converts to an interface, which moves a struct into a new object.</summary>
internal sealed record HirBox(HirExpression Operand, InterfaceType Interface) : HirExpression(Interface);

internal sealed record HirString(string Text) : HirExpression(AvaType.String);

internal sealed record HirUnit() : HirExpression(AvaType.Unit);

/// <param name="ValueType">The Option or Result, or an <see cref="UnresolvedVariantType"/> until it is known.</param>
internal sealed record HirVariant(AvaType ValueType, VariantCase Case, HirExpression? Payload) : HirExpression(ValueType);

/// <summary>Unwraps an Option or Result, or returns its failure as the function's result.</summary>
internal sealed record HirPropagate(HirExpression Operand, AvaType PayloadType, VariantType ReturnType)
    : HirExpression(PayloadType);

/// <param name="Owner">The type that declares the field. Each instantiation has its own storage.</param>
/// <param name="Index">Position among the owner's static fields.</param>
internal sealed record HirStaticField(AvaType Owner, int Index, AvaType FieldType) : HirExpression(FieldType);

/// <summary>Tests the operand against a pattern and, if it matches, assigns the pattern's variables.</summary>
internal sealed record HirIs(HirExpression Operand, HirPattern Pattern) : HirExpression(AvaType.Bool);

internal abstract record HirPattern;

/// <summary>Matches everything.</summary>
/// <param name="Variable">Receives the value, unless null.</param>
internal sealed record HirAnyPattern(VariableSymbol? Variable) : HirPattern;

/// <summary>Matches a reference that is not null and has the type.</summary>
/// <param name="SourceType">The static type of the value: an interface, or something nullable.</param>
internal sealed record HirTypePattern(AvaType SourceType, AvaType TargetType, VariableSymbol? Variable) : HirPattern;

internal sealed record HirCasePattern(VariantType VariantType, VariantCase Case, HirPattern? Payload) : HirPattern;

internal sealed record HirTuplePattern(TupleType TupleType, IReadOnlyList<HirPattern> Elements) : HirPattern;
