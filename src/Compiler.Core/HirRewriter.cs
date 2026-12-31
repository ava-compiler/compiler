namespace Ava.Compiler;

/// <summary>Copies a function's HIR with other types in place of its type parameters.</summary>
internal sealed class HirRewriter(ProgramSymbols symbols, Substitution substitution)
{
    private readonly Dictionary<AvaType, AvaType> types = new();
    private readonly Dictionary<int, VariableSymbol> variables = new();

    public HirFunction Rewrite(HirFunction function) => new(
        function.Symbol,
        Rewrite(function.ReturnType),
        function.Parameters.Select(Rewrite).ToArray(),
        Rewrite(function.Body),
        function.Position)
    {
        Captures = function.Captures.Select(Rewrite).ToArray(),
        AsyncTask = RewriteOptional(function.AsyncTask),
    };

    private AvaType Rewrite(AvaType type)
    {
        // Sharing the results also shares the layouts that they compute.
        if (!types.TryGetValue(type, out var result))
        {
            result = substitution.Apply(type);
            types.Add(type, result);
        }
        return result;
    }

    private AvaType[] Rewrite(IReadOnlyList<AvaType> list) => list.Select(Rewrite).ToArray();

    private MethodReference Rewrite(MethodReference method) => new(method.Symbol, Rewrite(method.Arguments));

    private VariableSymbol Rewrite(VariableSymbol variable)
    {
        if (!variables.TryGetValue(variable.Id, out var result))
        {
            result = variable with { Type = Rewrite(variable.Type) };
            variables.Add(variable.Id, result);
        }
        return result;
    }

    private IReadOnlyList<HirStatement> Rewrite(IReadOnlyList<HirStatement> statements) => statements.Select(Rewrite).ToArray();

    private HirStatement Rewrite(HirStatement statement) => statement switch
    {
        HirLocalDeclaration declaration => new HirLocalDeclaration(
            Rewrite(declaration.Variable), RewriteOptional(declaration.Initializer), declaration.Position),
        HirAssignment assignment => new HirAssignment(
            assignment.Targets.Select(target => target with { Place = Rewrite(target.Place) }).ToArray(),
            Rewrite(assignment.Value),
            assignment.Position),
        HirExpressionStatement expression => expression with { Expression = Rewrite(expression.Expression) },
        HirReturn returnStatement => returnStatement with { Value = RewriteOptional(returnStatement.Value) },
        HirIf ifStatement => new HirIf(
            Rewrite(ifStatement.Condition), Rewrite(ifStatement.ThenBody), Rewrite(ifStatement.ElseBody), ifStatement.Position),
        HirWhile whileStatement => new HirWhile(
            Rewrite(whileStatement.Condition), Rewrite(whileStatement.Body), Rewrite(whileStatement.Steps), whileStatement.Position),
        HirScope scope => new HirScope(Rewrite(scope.Body), scope.Position),
        HirUsing use => new HirUsing(Rewrite(use.Body), Rewrite(use.Cleanup), use.Position),
        HirFixed pin => new HirFixed(Rewrite(pin.Pointer), Rewrite(pin.Target), Rewrite(pin.Body), pin.Position),
        HirBreak or HirContinue => statement,
        _ => throw new InvalidOperationException($"Unknown HIR statement {statement.GetType().Name}."),
    };

    private HirExpression? RewriteOptional(HirExpression? expression) => expression is null ? null : Rewrite(expression);

    private HirExpression[] Rewrite(IReadOnlyList<HirExpression> expressions) => expressions.Select(Rewrite).ToArray();

    // Each record passes its type to the base constructor, so a copy made with 'with' would keep the old one.
    private HirExpression Rewrite(HirExpression expression) => expression switch
    {
        HirPanic or HirLiteral or HirNull or HirString or HirUnit or HirCallback => expression,
        HirVariable variable => new HirVariable(Rewrite(variable.Variable)),
        HirConversion conversion => new HirConversion(Rewrite(conversion.Operand), Rewrite(conversion.TargetType), conversion.IsUnchecked),
        HirTuple tuple => new HirTuple(Rewrite(tuple.Elements), (TupleType)Rewrite(tuple.TupleType)),
        HirZeroValue zero => new HirZeroValue(Rewrite(zero.ValueType)),
        HirNonNull nonNull => new HirNonNull(Rewrite(nonNull.Operand), Rewrite(nonNull.ElementType)),
        HirNullCheck check => new HirNullCheck(Rewrite(check.Operand), check.IsNull),
        HirNewObject creation => new HirNewObject(
            (ClassType)Rewrite(creation.ClassType),
            Rewrite(creation.Constructor),
            Rewrite(creation.Arguments),
            Rewrite(creation.ParameterTypes)),
        HirObjectField access => RewriteField(access.Target, access.Field, (target, field) => new HirObjectField(target, field)),
        HirFieldAccess access => RewriteField(access.Target, access.Field, (target, field) => new HirFieldAccess(target, field)),
        HirFieldOffset offset when Rewrite(offset.Container) is var container => new HirFieldOffset(container, ((IFieldContainer)container).Fields[offset.Field.Index]),
        HirElementAccess access => new HirElementAccess(
            Rewrite(access.Target), Rewrite(access.Index), Rewrite(access.ElementType)),
        HirDereference access => new HirDereference(
            Rewrite(access.Pointer), RewriteOptional(access.Index), Rewrite(access.ElementType)),
        HirSlice slice => new HirSlice(
            Rewrite(slice.Target), RewriteOptional(slice.Start), RewriteOptional(slice.End), (SliceType)Rewrite(slice.SliceType)),
        HirLength length => new HirLength(Rewrite(length.Target)),
        HirNewArray creation => new HirNewArray(
            (ArrayType)Rewrite(creation.ArrayType), Rewrite(creation.Length), RewriteOptional(creation.Fill), creation.CallsFill),
        HirArrayLiteral literal => new HirArrayLiteral((ArrayType)Rewrite(literal.ArrayType), Rewrite(literal.Elements)),
        HirHashCode hash => new HirHashCode(Rewrite(hash.Operand)),
        HirUnary unary => new HirUnary(unary.Operator, Rewrite(unary.Operand), unary.IsUnchecked),
        HirBinary binary => new HirBinary(
            binary.Operator, Rewrite(binary.Left), Rewrite(binary.Right), Rewrite(binary.ResultType), binary.IsUnchecked),
        HirCall call => new HirCall(
            Rewrite(call.Method), Rewrite(call.Arguments), Rewrite(call.ParameterTypes), Rewrite(call.ReturnType)),
        HirRuntimeCall call => new HirRuntimeCall(call.Symbol, Rewrite(call.Arguments), Rewrite(call.ReturnType)),
        HirForeignCall call => new HirForeignCall(call.Symbol, call.IsBlocking, Rewrite(call.Arguments), Rewrite(call.ReturnType)),
        HirDispatchedCall call => RewriteDispatchedCall(call),
        HirProperty property => new HirProperty(Rewrite(property.Call), Rewrite(property.PropertyType)),
        HirBox box => new HirBox(Rewrite(box.Operand), (InterfaceType)Rewrite(box.Interface)),
        HirVariant variant => new HirVariant(Rewrite(variant.ValueType), variant.Case, RewriteOptional(variant.Payload)),
        HirPropagate propagate => new HirPropagate(
            Rewrite(propagate.Operand), Rewrite(propagate.PayloadType), (UnionType)Rewrite(propagate.ReturnType)),
        HirAwait wait => new HirAwait(Rewrite(wait.Operand), Rewrite(wait.ResultType)),
        HirStaticField field => new HirStaticField(Rewrite(field.Owner), field.Index, Rewrite(field.FieldType)),
        HirLambda lambda => new HirLambda(
            Rewrite(lambda.Method), lambda.Captures.Select(Rewrite).ToArray(), (FunctionType)Rewrite(lambda.FunctionType)),
        HirSwitch choice => new HirSwitch(
            Rewrite(choice.Operand),
            choice.Arms.Select(arm => new HirSwitchArm(Rewrite(arm.Pattern), RewriteOptional(arm.Guard), Rewrite(arm.Value))).ToArray(),
            Rewrite(choice.ResultType)),
        HirIs test => new HirIs(Rewrite(test.Operand), Rewrite(test.Pattern)),
        _ => throw new InvalidOperationException($"Unknown HIR expression {expression.GetType().Name}."),
    };

    private HirExpression RewriteField(HirExpression target, Field field, Func<HirExpression, Field, HirExpression> create)
    {
        var rewritten = Rewrite(target);
        return create(rewritten, ((IFieldContainer)rewritten.Type).Fields[field.Index]);
    }

    /// <summary>
    /// A receiver that turns out to be a struct is called directly and without boxing (D73). For one that turns out
    /// to be of a class, only the methods of that class and those derived from it are possible.
    /// </summary>
    private HirExpression RewriteDispatchedCall(HirDispatchedCall call)
    {
        var arguments = Rewrite(call.Arguments);
        var parameterTypes = Rewrite(call.ParameterTypes);
        var returnType = Rewrite(call.ReturnType);
        return parameterTypes[0] is StructType receiver
            ? new HirCall(symbols.FindImplementation(receiver, call.Method), arguments, parameterTypes, returnType)
            : new HirDispatchedCall(parameterTypes[0] is ClassType ? parameterTypes[0] : Rewrite(call.Owner), call.Method, arguments, parameterTypes, returnType);
    }

    private HirPattern Rewrite(HirPattern pattern) => pattern switch
    {
        HirAnyPattern any => new HirAnyPattern(RewriteOptional(any.Variable)),
        HirTypePattern type => new HirTypePattern(
            Rewrite(type.SourceType), Rewrite(type.TargetType), RewriteOptional(type.Variable)),
        HirNullPattern or HirComparePattern => pattern,
        HirMembersPattern members => new HirMembersPattern(
            Rewrite(members.Head),
            Rewrite(members.Variable),
            members.Members.Select(member => (Rewrite(member.Value), Rewrite(member.Pattern))).ToArray()),
        HirCasePattern variant => new HirCasePattern(
            (UnionType)Rewrite(variant.UnionType),
            variant.Case,
            variant.Payload is null ? null : Rewrite(variant.Payload)),
        HirTuplePattern tuple => new HirTuplePattern(
            (TupleType)Rewrite(tuple.TupleType), tuple.Elements.Select(Rewrite).ToArray()),
        _ => throw new InvalidOperationException($"Unknown HIR pattern {pattern.GetType().Name}."),
    };

    private VariableSymbol? RewriteOptional(VariableSymbol? variable) => variable is null ? null : Rewrite(variable);
}
