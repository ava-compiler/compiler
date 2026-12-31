namespace Ava.Compiler;

/// <param name="Position">Where it is declared, which identifies it within a function, or -1 for 'this'.</param>
/// <param name="IsHoisted">Whether it lives in an object, because a lambda captured it and it changes.</param>
internal sealed record VariableSymbol(int Id, string Name, AvaType Type, int Position = -1, bool IsHoisted = false);

/// <param name="Functions">What has a body, checked but not yet instantiated.</param>
/// <param name="EntryPoint">Null for a library, and if there are no tests to run.</param>
internal sealed record HirProgram(
    ProgramSymbols Symbols,
    BoundFunctions Functions,
    CallableSymbol? EntryPoint)
{
    /// <summary>The names of the tests, whose numbers are their places here.</summary>
    public IReadOnlyList<string> Tests { get; init; } = [];

    /// <summary>The field with the only scheduler. Code that cannot reach it cannot start tasks. Null without a scheduler.</summary>
    public StaticEntity? Scheduler { get; init; }
}

internal sealed record HirFunction(
    CallableSymbol Symbol,
    AvaType ReturnType,
    IReadOnlyList<VariableSymbol> Parameters,
    IReadOnlyList<HirStatement> Body,
    int Position)
{
    /// <summary>For a lambda, the variables that it captured, in the order of the closure's fields.</summary>
    public IReadOnlyList<VariableSymbol> Captures { get; init; } = [];

    /// <summary>For the body of an async function, the task that it completes instead of returning a value.</summary>
    public VariableSymbol? AsyncTask { get; init; }
}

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

/// <param name="Steps">What runs after the body, also if a 'continue' ended that.</param>
internal sealed record HirWhile(HirExpression Condition, IReadOnlyList<HirStatement> Body, IReadOnlyList<HirStatement> Steps, int Position)
    : HirStatement(Position);

/// <summary>Statements whose variables nothing after them can use.</summary>
internal sealed record HirScope(IReadOnlyList<HirStatement> Body, int Position) : HirStatement(Position);

/// <summary>Runs the body, and then the cleanup however the body is left, other than by a panic.</summary>
/// <param name="Cleanup">A call, which may be generated more than once.</param>
internal sealed record HirUsing(IReadOnlyList<HirStatement> Body, HirExpression Cleanup, int Position)
    : HirStatement(Position);

/// <summary>Keeps an array or the array of a slice in place while the body runs, and points to its first element.</summary>
internal sealed record HirFixed(VariableSymbol Pointer, HirExpression Target, IReadOnlyList<HirStatement> Body, int Position)
    : HirStatement(Position);

internal sealed record HirBreak(int Position) : HirStatement(Position);

internal sealed record HirContinue(int Position) : HirStatement(Position);

internal sealed record HirReturn(HirExpression? Value, int Position) : HirStatement(Position);

internal abstract record HirExpression(AvaType Type);

internal sealed record HirPanic(PanicKind Kind = PanicKind.Explicit) : HirExpression(AvaType.Never);

internal sealed record HirLiteral(ulong Value, ScalarType Scalar) : HirExpression(AvaType.FromScalar(Scalar));

internal sealed record HirVariable(VariableSymbol Variable) : HirExpression(Variable.Type);

/// <summary>Converts each scalar of the operand to the corresponding scalar of the target.</summary>
/// <param name="IsUnchecked">Whether to drop bits that do not fit instead of panicking.</param>
internal sealed record HirConversion(HirExpression Operand, AvaType TargetType, bool IsUnchecked = false) : HirExpression(TargetType);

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
/// <summary>How far a field is from the start of its object, for functions of the runtime.</summary>
internal sealed record HirFieldOffset(AvaType Container, Field Field) : HirExpression(AvaType.Int);

internal sealed record HirFieldAccess(HirExpression Target, Field Field) : HirExpression(Field.Type);

/// <summary>Reads or designates an element of an array or slice. The index is an int or a long.</summary>
internal sealed record HirElementAccess(HirExpression Target, HirExpression Index, AvaType ElementType)
    : HirExpression(ElementType);

/// <summary>Reads or designates what a pointer points to, or an element at an index from there.</summary>
/// <param name="Index">A long, or null for the first element. It is not checked.</param>
internal sealed record HirDereference(HirExpression Pointer, HirExpression? Index, AvaType ElementType)
    : HirExpression(ElementType);

internal sealed record HirSlice(HirExpression Target, HirExpression? Start, HirExpression? End, SliceType SliceType)
    : HirExpression(SliceType);

internal sealed record HirLength(HirExpression Target) : HirExpression(AvaType.Int);

/// <param name="Fill">Copied into every element; null leaves them zeroed.</param>
/// <param name="CallsFill">Whether the fill is instead a function that is called with the index of each element.</param>
internal sealed record HirNewArray(ArrayType ArrayType, HirExpression Length, HirExpression? Fill, bool CallsFill = false)
    : HirExpression(ArrayType);

internal sealed record HirArrayLiteral(ArrayType ArrayType, IReadOnlyList<HirExpression> Elements)
    : HirExpression(ArrayType);

internal sealed record HirHashCode(HirExpression Operand) : HirExpression(AvaType.Int);

internal enum HirUnaryOperator
{
    Negate,
    Not,
}

/// <param name="IsUnchecked">Whether the result wraps around instead of panicking.</param>
internal sealed record HirUnary(HirUnaryOperator Operator, HirExpression Operand, bool IsUnchecked = false)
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
    BitwiseAnd,
    BitwiseOr,
    BitwiseXor,

    /// <summary>The right side of a shift is an int, whatever the type of the left one.</summary>
    ShiftLeft,
    ShiftRight,
}

/// <param name="IsUnchecked">Whether a sum, difference, or product wraps around instead of panicking.</param>
internal sealed record HirBinary(
    HirBinaryOperator Operator,
    HirExpression Left,
    HirExpression Right,
    AvaType ResultType,
    bool IsUnchecked = false) : HirExpression(ResultType);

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

/// <summary>Calls a C function that is not part of the runtime. It may call back into Ava, and so may collect garbage.</summary>
internal sealed record HirForeignCall(
    string Symbol,
    bool IsBlocking,
    IReadOnlyList<HirExpression> Arguments,
    AvaType ReturnType) : HirExpression(ReturnType);

/// <summary>The address of a static function in the form that C can call.</summary>
internal sealed record HirCallback(FunctionSymbol Function) : HirExpression(ForeignFunctions.AddressType);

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

/// <param name="ValueType">The union, or an <see cref="UnresolvedUnionType"/> until it is known.</param>
internal sealed record HirVariant(AvaType ValueType, UnionCase Case, HirExpression? Payload) : HirExpression(ValueType);

/// <summary>Unwraps an Option or Result, or returns its failure as the function's result.</summary>
internal sealed record HirPropagate(HirExpression Operand, AvaType PayloadType, UnionType ReturnType)
    : HirExpression(PayloadType);

/// <summary>Pauses the function until a task ends, and has the value of the task's result.</summary>
internal sealed record HirAwait(HirExpression Operand, AvaType ResultType) : HirExpression(ResultType);

/// <param name="Owner">The type that declares the field. Each instantiation has its own storage.</param>
/// <param name="Index">Position among the owner's static fields.</param>
internal sealed record HirStaticField(AvaType Owner, int Index, AvaType FieldType) : HirExpression(FieldType);

/// <summary>Tests the operand against a pattern and, if it matches, assigns the pattern's variables.</summary>
internal sealed record HirIs(HirExpression Operand, HirPattern Pattern) : HirExpression(AvaType.Bool);

/// <summary>Has the value of the first arm whose pattern and guard match. Some arm always does.</summary>
/// <param name="ResultType">An <see cref="UnresolvedSwitchType"/> until it is known.</param>
internal sealed record HirSwitch(HirExpression Operand, IReadOnlyList<HirSwitchArm> Arms, AvaType ResultType) : HirExpression(ResultType)
{
    /// <summary>The cases before their values were converted to the result type, for converting them to another.</summary>
    public IReadOnlyList<HirSwitchArm> OriginalArms { get; init; } = Arms;
}

internal sealed record HirSwitchArm(HirPattern Pattern, HirExpression? Guard, HirExpression Value);

/// <summary>Creates a function value from a lambda, whose variables are captured from the function around it.</summary>
internal sealed record HirLambda(MethodReference Method, IReadOnlyList<VariableSymbol> Captures, FunctionType FunctionType)
    : HirExpression(FunctionType);

/// <summary>A lambda whose types are not known yet. Converting it to a function type binds its body.</summary>
/// <param name="ParameterTypes">The types that the parameters are declared with, if any.</param>
/// <param name="Flow">What is known where the lambda is.</param>
/// <param name="Scopes">The variables that are visible where the lambda is.</param>
internal sealed record HirUnboundLambda(
    LambdaExpression Syntax,
    IReadOnlyList<AvaType?> ParameterTypes,
    FlowState Flow,
    IReadOnlyList<Dictionary<string, VariableSymbol>> Scopes)
    : HirExpression(new UnresolvedLambdaType());

internal abstract record HirPattern;

/// <summary>Matches everything.</summary>
/// <param name="Variable">Receives the value, unless null.</param>
internal sealed record HirAnyPattern(VariableSymbol? Variable) : HirPattern;

/// <summary>Matches a reference that is not null and has the type.</summary>
/// <param name="SourceType">The static type of the value: an interface, or something nullable.</param>
internal sealed record HirTypePattern(AvaType SourceType, AvaType TargetType, VariableSymbol? Variable) : HirPattern;

internal sealed record HirNullPattern(bool IsNull) : HirPattern;

/// <summary>Compares a number, bool, or string with a constant.</summary>
/// <param name="Number">The constant, unless it is a string.</param>
internal sealed record HirComparePattern(AvaType Type, HirBinaryOperator Operator, HirExpression Constant, Int128? Number) : HirPattern;

/// <summary>Matches the head, which assigns the variable, and then tests members of the variable.</summary>
internal sealed record HirMembersPattern(
    HirPattern Head,
    VariableSymbol Variable,
    IReadOnlyList<(HirExpression Value, HirPattern Pattern)> Members) : HirPattern;

internal sealed record HirCasePattern(UnionType UnionType, UnionCase Case, HirPattern? Payload) : HirPattern;

internal sealed record HirTuplePattern(TupleType TupleType, IReadOnlyList<HirPattern> Elements) : HirPattern;
