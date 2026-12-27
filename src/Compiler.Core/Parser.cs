namespace Ava.Compiler;

internal sealed class Parser(IReadOnlyList<Token> tokens)
{
    private int position;

    private Token Current => tokens[position];
    private Token Next => tokens[Math.Min(position + 1, tokens.Count - 1)];
    private Token Second => tokens[Math.Min(position + 2, tokens.Count - 1)];

    public static SourceFile Parse(IReadOnlyList<Token> tokens) => new Parser(tokens).ParseSourceFile();

    private SourceFile ParseSourceFile()
    {
        var types = new List<TypeDeclarationSyntax>();
        do types.Add(ParseTypeDeclaration()); while (Current.Kind != TokenKind.End);
        return new SourceFile(types);
    }

    private TypeDeclarationSyntax ParseTypeDeclaration()
    {
        // Every top-level type is visible throughout the package, which is one file for now (D81).
        if (!Match(TokenKind.Public))
            Match(TokenKind.Internal);
        var isClass = Match(TokenKind.Class);
        if (!isClass)
            Expect(TokenKind.Struct, "Expected 'class' or 'struct'.");
        var name = Expect(TokenKind.Identifier, $"Expected a {(isClass ? "class" : "struct")} name.");
        var primaryParameters = Match(TokenKind.LeftParen) ? ParseParameters() : null;
        Expect(TokenKind.LeftBrace, "Expected '{'.");

        var fields = new List<FieldSyntax>();
        var constructors = new List<ConstructorSyntax>();
        var functions = new List<FunctionSyntax>();
        while (!Match(TokenKind.RightBrace))
        {
            if (Current.Kind == TokenKind.End)
                throw new CompilationException("Expected '}' after the type's members.", Current.Position);
            ParseMember(name.Text, fields, constructors, functions);
        }
        return new TypeDeclarationSyntax(
            name.Text, isClass, primaryParameters, fields, constructors, functions, name.Position);
    }

    private void ParseMember(
        string typeName,
        List<FieldSyntax> fields,
        List<ConstructorSyntax> constructors,
        List<FunctionSyntax> functions)
    {
        var isPrivate = !Match(TokenKind.Public) && !Match(TokenKind.Internal);
        if (isPrivate)
            Match(TokenKind.Private);
        var isStatic = Match(TokenKind.Static);
        var isReadonly = Match(TokenKind.Readonly);

        if (!isStatic && !isReadonly && Current.Kind == TokenKind.Identifier && Current.Text == typeName && Next.Kind == TokenKind.LeftParen)
        {
            constructors.Add(ParseConstructor(isPrivate));
            return;
        }

        var type = Current.Kind == TokenKind.Void
            ? new KeywordTypeSyntax(AvaType.Unit, tokens[position++].Position)
            : ParseType("Expected a member type or '}'.");
        var name = Expect(TokenKind.Identifier, "Expected a member name.");
        if (!isReadonly && Match(TokenKind.LeftParen))
        {
            var parameters = ParseParameters();
            functions.Add(new FunctionSyntax(name.Text, type, parameters, ParseBlock(), isStatic, isPrivate, name.Position));
            return;
        }

        if (isStatic)
            throw new CompilationException("Static fields are not supported in this slice.", name.Position);
        if (type is KeywordTypeSyntax keyword && keyword.Type == AvaType.Unit)
            throw new CompilationException("A field cannot have type 'void'.", type.Position);
        var initializer = Match(TokenKind.Assign) ? ParseExpression() : null;
        Expect(TokenKind.Semicolon, "Expected ';' after field.");
        fields.Add(new FieldSyntax(name.Text, type, initializer, isPrivate, isReadonly, name.Position));
    }

    private ConstructorSyntax ParseConstructor(bool isPrivate)
    {
        var name = tokens[position];
        position += 2;
        var parameters = ParseParameters();
        IReadOnlyList<ExpressionSyntax>? chainedArguments = null;
        if (Match(TokenKind.Colon))
        {
            Expect(TokenKind.This, "Expected 'this' after ':'.");
            Expect(TokenKind.LeftParen, "Expected '(' after 'this'.");
            chainedArguments = ParseArguments();
        }
        return new ConstructorSyntax(parameters, chainedArguments, ParseBlock(), isPrivate, name.Position);
    }

    /// <summary>Parses parameters up to and including the closing parenthesis.</summary>
    private IReadOnlyList<ParameterSyntax> ParseParameters()
    {
        var parameters = new List<ParameterSyntax>();
        if (Current.Kind != TokenKind.RightParen)
        {
            do
            {
                var type = ParseType("Expected a parameter type.");
                var parameter = Expect(TokenKind.Identifier, "Expected a parameter name.");
                parameters.Add(new ParameterSyntax(parameter.Text, type, parameter.Position));
            } while (Match(TokenKind.Comma));
        }
        Expect(TokenKind.RightParen, "Expected ')'.");
        return parameters;
    }

    private IReadOnlyList<StatementSyntax> ParseBlock()
    {
        Expect(TokenKind.LeftBrace, "Expected '{'.");
        var statements = new List<StatementSyntax>();
        while (Current.Kind != TokenKind.RightBrace)
        {
            if (Current.Kind == TokenKind.End)
                throw new CompilationException("Expected '}' after block.", Current.Position);
            if (Match(TokenKind.Semicolon))
                continue;
            statements.Add(ParseStatement());
        }
        Expect(TokenKind.RightBrace, "Expected '}'.");
        return statements;
    }

    private StatementSyntax ParseStatement()
    {
        if (TryParseDeclaration() is { } declaration)
            return declaration;

        if (Match(TokenKind.If))
        {
            var keyword = tokens[position - 1];
            Expect(TokenKind.LeftParen, "Expected '(' after 'if'.");
            var condition = ParseExpression();
            Expect(TokenKind.RightParen, "Expected ')' after condition.");
            var thenBody = ParseBlock();
            var elseBody = Match(TokenKind.Else) ? ParseBlock() : null;
            return new IfStatement(condition, thenBody, elseBody, keyword.Position);
        }

        if (Match(TokenKind.While))
        {
            var keyword = tokens[position - 1];
            Expect(TokenKind.LeftParen, "Expected '(' after 'while'.");
            var condition = ParseExpression();
            Expect(TokenKind.RightParen, "Expected ')' after condition.");
            return new WhileStatement(condition, ParseBlock(), keyword.Position);
        }

        if (Match(TokenKind.Break))
        {
            var keyword = tokens[position - 1];
            Expect(TokenKind.Semicolon, "Expected ';' after 'break'.");
            return new BreakStatement(keyword.Position);
        }

        if (Match(TokenKind.Continue))
        {
            var keyword = tokens[position - 1];
            Expect(TokenKind.Semicolon, "Expected ';' after 'continue'.");
            return new ContinueStatement(keyword.Position);
        }

        if (Match(TokenKind.Return))
        {
            var keyword = tokens[position - 1];
            var value = Current.Kind == TokenKind.Semicolon ? null : ParseExpression();
            Expect(TokenKind.Semicolon, "Expected ';' after return.");
            return new ReturnStatement(value, keyword.Position);
        }

        var expression = ParseExpression();
        if (Match(TokenKind.Assign))
        {
            var value = ParseExpression();
            Expect(TokenKind.Semicolon, "Expected ';' after assignment.");
            return new AssignmentStatement(expression, value, expression.Position);
        }
        Expect(TokenKind.Semicolon, "Expected ';' after expression.");
        if (expression is not CallExpression and not MethodCallExpression and not NewObjectExpression and not PanicExpression)
            throw new CompilationException("Only function calls and panic expressions can be used as statements.", expression.Position);
        return new ExpressionStatement(expression, expression.Position);
    }

    /// <summary>
    /// Returns null, consuming nothing, unless the statement starts with a type or pattern
    /// followed by what a declaration needs next.
    /// </summary>
    private StatementSyntax? TryParseDeclaration()
    {
        var start = position;
        var startPosition = Current.Position;
        if (Match(TokenKind.Var))
        {
            if (Current.Kind == TokenKind.LeftParen)
                return ParseDestructuring(ParseVarPattern(), startPosition);
            return ParseLocalDeclaration(new VarTypeSyntax(startPosition));
        }

        if (Current.Kind == TokenKind.LeftParen && TryParseTypedPattern() is { } pattern && Current.Kind == TokenKind.Assign)
            return ParseDestructuring(pattern, startPosition);
        position = start;

        var isKeyword = KeywordType(Current.Kind) is not null;
        var type = TryParseType();
        if (type is not null && (isKeyword || Current.Kind == TokenKind.Identifier))
            return ParseLocalDeclaration(type);
        position = start;
        return null;
    }

    private LocalDeclarationStatement ParseLocalDeclaration(TypeSyntax type)
    {
        var name = Expect(TokenKind.Identifier, "Expected a local variable name.");
        ExpressionSyntax? initializer = null;
        if (Match(TokenKind.Assign))
            initializer = ParseExpression();
        Expect(TokenKind.Semicolon, "Expected ';' after local declaration.");
        return new LocalDeclarationStatement(name.Text, type, initializer, type.Position);
    }

    private DestructuringDeclarationStatement ParseDestructuring(TuplePatternSyntax pattern, int startPosition)
    {
        Expect(TokenKind.Assign, "Expected '=' after the names to declare.");
        var value = ParseExpression();
        Expect(TokenKind.Semicolon, "Expected ';' after local declaration.");
        return new DestructuringDeclarationStatement(pattern, value, startPosition);
    }

    /// <summary>The parenthesized names after 'var', such as <c>(a, (b, _))</c>.</summary>
    private TuplePatternSyntax ParseVarPattern()
    {
        var start = Expect(TokenKind.LeftParen, "Expected '('.");
        var elements = new List<PatternSyntax>();
        do
        {
            if (Current.Kind == TokenKind.LeftParen)
            {
                elements.Add(ParseVarPattern());
                continue;
            }
            var name = Expect(TokenKind.Identifier, "Expected a variable name.");
            elements.Add(new NamePatternSyntax(new VarTypeSyntax(name.Position), name.Text, name.Position));
        } while (Match(TokenKind.Comma));
        Expect(TokenKind.RightParen, "Expected ')'.");
        if (elements.Count < 2)
            throw new CompilationException("Destructuring needs at least two names.", start.Position);
        return new TuplePatternSyntax(elements, start.Position);
    }

    /// <summary>A pattern that names its types, such as <c>(int a, (bool b, long c))</c>, or null.</summary>
    private TuplePatternSyntax? TryParseTypedPattern()
    {
        var start = tokens[position++];
        var elements = new List<PatternSyntax>();
        do
        {
            var elementStart = position;
            if (Current.Kind == TokenKind.LeftParen && TryParseTypedPattern() is { } nested)
            {
                elements.Add(nested);
                continue;
            }
            position = elementStart;
            if (Current is { Kind: TokenKind.Identifier, Text: "_" } && Next.Kind is TokenKind.Comma or TokenKind.RightParen)
            {
                var discard = tokens[position++];
                elements.Add(new NamePatternSyntax(new VarTypeSyntax(discard.Position), discard.Text, discard.Position));
                continue;
            }
            TypeSyntax? type = Current.Kind == TokenKind.Var
                ? new VarTypeSyntax(tokens[position++].Position)
                : TryParseType();
            if (type is null || Current.Kind != TokenKind.Identifier)
                return null;
            var name = tokens[position++];
            elements.Add(new NamePatternSyntax(type, name.Text, name.Position));
        } while (Match(TokenKind.Comma));
        return elements.Count >= 2 && Match(TokenKind.RightParen)
            ? new TuplePatternSyntax(elements, start.Position)
            : null;
    }

    private TypeSyntax ParseType(string message)
    {
        var start = Current.Position;
        return TryParseType() ?? throw new CompilationException(message, start);
    }

    /// <summary>Returns null if no type starts here; the position is then unspecified.</summary>
    private TypeSyntax? TryParseType()
    {
        var type = TryParseNonArrayType();
        while (type is not null)
        {
            if (Match(TokenKind.Question))
            {
                type = new NullableTypeSyntax(type, type.Position);
            }
            else if (Current.Kind == TokenKind.LeftBracket && Next.Kind == TokenKind.RightBracket)
            {
                position += 2;
                type = new ArrayTypeSyntax(type, type.Position);
            }
            else
            {
                break;
            }
        }
        return type;
    }

    private TypeSyntax? TryParseNonArrayType()
    {
        var token = Current;
        if (KeywordType(token.Kind) is { } keyword)
        {
            position++;
            return new KeywordTypeSyntax(keyword, token.Position);
        }

        if (Match(TokenKind.Identifier))
        {
            if (token.Text != "Slice" || !Match(TokenKind.Less))
                return new NamedTypeSyntax(token.Text, token.Position);
            return TryParseType() is { } element && Match(TokenKind.Greater)
                ? new SliceTypeSyntax(element, token.Position)
                : null;
        }

        if (!Match(TokenKind.LeftParen))
            return null;
        var elements = new List<TypeSyntax>();
        do
        {
            if (TryParseType() is not { } element)
                return null;
            elements.Add(element);
        } while (Match(TokenKind.Comma));
        return elements.Count >= 2 && Match(TokenKind.RightParen)
            ? new TupleTypeSyntax(elements, token.Position)
            : null;
    }

    private static AvaType? KeywordType(TokenKind kind) => kind switch
    {
        TokenKind.SByte => AvaType.SByte,
        TokenKind.Byte => AvaType.Byte,
        TokenKind.Short => AvaType.Short,
        TokenKind.UShort => AvaType.UShort,
        TokenKind.Int => AvaType.Int,
        TokenKind.UInt => AvaType.UInt,
        TokenKind.Long => AvaType.Long,
        TokenKind.ULong => AvaType.ULong,
        TokenKind.Bool => AvaType.Bool,
        _ => null,
    };

    private ExpressionSyntax ParseExpression() => ParseOr();

    private ExpressionSyntax ParseOr() => ParseLogical(
        ParseAnd,
        TokenKind.OrOr,
        BinaryOperator.Or);

    private ExpressionSyntax ParseAnd() => ParseLogical(
        ParseEquality,
        TokenKind.AndAnd,
        BinaryOperator.And);

    private ExpressionSyntax ParseLogical(
        Func<ExpressionSyntax> parseOperand,
        TokenKind tokenKind,
        BinaryOperator operation)
    {
        var left = parseOperand();
        while (Match(tokenKind))
        {
            var token = tokens[position - 1];
            left = new BinaryExpression(operation, left, parseOperand(), token.Position);
        }
        return left;
    }

    private ExpressionSyntax ParseEquality()
    {
        var left = ParseRelational();
        while (Current.Kind is TokenKind.Equal or TokenKind.NotEqual)
        {
            var token = Current;
            position++;
            var operation = token.Kind == TokenKind.Equal ? BinaryOperator.Equal : BinaryOperator.NotEqual;
            left = new BinaryExpression(operation, left, ParseRelational(), token.Position);
        }
        return left;
    }

    private ExpressionSyntax ParseRelational()
    {
        var left = ParseAdditive();
        while (Current.Kind is TokenKind.Less or TokenKind.LessEqual or TokenKind.Greater or TokenKind.GreaterEqual)
        {
            var token = Current;
            position++;
            var operation = token.Kind switch
            {
                TokenKind.Less => BinaryOperator.Less,
                TokenKind.LessEqual => BinaryOperator.LessEqual,
                TokenKind.Greater => BinaryOperator.Greater,
                _ => BinaryOperator.GreaterEqual,
            };
            left = new BinaryExpression(operation, left, ParseAdditive(), token.Position);
        }
        return left;
    }

    private ExpressionSyntax ParseAdditive()
    {
        var left = ParseMultiplicative();
        while (Current.Kind is TokenKind.Plus or TokenKind.Minus)
        {
            var token = Current;
            position++;
            var right = ParseMultiplicative();
            var operation = token.Kind == TokenKind.Plus ? BinaryOperator.Add : BinaryOperator.Subtract;
            left = new BinaryExpression(operation, left, right, token.Position);
        }
        return left;
    }

    private ExpressionSyntax ParseMultiplicative()
    {
        var left = ParseUnary();
        while (Current.Kind is TokenKind.Star or TokenKind.Slash or TokenKind.Percent)
        {
            var token = Current;
            position++;
            var right = ParseUnary();
            var operation = token.Kind switch
            {
                TokenKind.Star => BinaryOperator.Multiply,
                TokenKind.Slash => BinaryOperator.Divide,
                _ => BinaryOperator.Remainder,
            };
            left = new BinaryExpression(operation, left, right, token.Position);
        }
        return left;
    }

    private ExpressionSyntax ParseUnary()
    {
        if (Current.Kind == TokenKind.LeftParen &&
            KeywordType(Next.Kind) is { IsNumeric: true } target &&
            Second.Kind == TokenKind.RightParen)
        {
            var start = Current.Position;
            position += 3;
            return new CastExpression(target, ParseUnary(), start);
        }

        if (Current.Kind is TokenKind.Minus or TokenKind.Bang)
        {
            var token = Current;
            position++;
            var operation = token.Kind == TokenKind.Minus ? UnaryOperator.Negate : UnaryOperator.Not;
            return new UnaryExpression(operation, ParseUnary(), token.Position);
        }
        return ParsePostfix();
    }

    private ExpressionSyntax ParsePostfix()
    {
        var expression = ParsePrimary();
        while (true)
        {
            var token = Current;
            if (Match(TokenKind.Dot))
            {
                var name = Expect(TokenKind.Identifier, "Expected a member name.");
                expression = Match(TokenKind.LeftParen)
                    ? new MethodCallExpression(expression, name.Text, ParseArguments(), name.Position)
                    : new MemberExpression(expression, name.Text, name.Position);
            }
            else if (Match(TokenKind.LeftBracket))
            {
                var start = Current.Kind == TokenKind.DotDot ? null : ParseExpression();
                if (Match(TokenKind.DotDot))
                {
                    var end = Current.Kind == TokenKind.RightBracket ? null : ParseExpression();
                    expression = new SliceExpression(expression, start, end, token.Position);
                }
                else
                {
                    expression = new IndexExpression(expression, start!, token.Position);
                }
                Expect(TokenKind.RightBracket, "Expected ']'.");
            }
            else
            {
                return expression;
            }
        }
    }

    private IReadOnlyList<ExpressionSyntax> ParseArguments()
    {
        var arguments = new List<ExpressionSyntax>();
        if (Current.Kind != TokenKind.RightParen)
        {
            do arguments.Add(ParseExpression()); while (Match(TokenKind.Comma));
        }
        Expect(TokenKind.RightParen, "Expected ')' after arguments.");
        return arguments;
    }

    private ExpressionSyntax ParseNew(int start)
    {
        var type = TryParseNonArrayType() ?? throw new CompilationException("Expected a type after 'new'.", Current.Position);
        if (Match(TokenKind.LeftParen))
            return new NewObjectExpression(type, ParseArguments(), start);

        // A '?' before the length belongs to the element type: new Node?[3], new int[]?[3].
        while (true)
        {
            if (Match(TokenKind.Question))
            {
                type = new NullableTypeSyntax(type, type.Position);
            }
            else if (Current.Kind == TokenKind.LeftBracket && Next.Kind == TokenKind.RightBracket && Second.Kind == TokenKind.Question)
            {
                position += 2;
                type = new ArrayTypeSyntax(type, type.Position);
            }
            else
            {
                break;
            }
        }

        Expect(TokenKind.LeftBracket, "Expected '(' or '[' after the type.");
        var length = Current.Kind == TokenKind.RightBracket ? null : ParseExpression();
        Expect(TokenKind.RightBracket, "Expected ']'.");
        while (Current.Kind == TokenKind.LeftBracket && Next.Kind == TokenKind.RightBracket)
        {
            position += 2;
            type = new ArrayTypeSyntax(type, type.Position);
        }

        if (length is not null)
        {
            ExpressionSyntax? fill = null;
            if (Match(TokenKind.LeftParen))
            {
                fill = ParseExpression();
                Expect(TokenKind.RightParen, "Expected ')' after the fill value.");
            }
            return new NewArrayExpression(type, length, fill, start);
        }

        Expect(TokenKind.LeftBrace, "Expected an array length or a '{' element list.");
        var elements = new List<ExpressionSyntax>();
        while (Current.Kind != TokenKind.RightBrace)
        {
            elements.Add(ParseExpression());
            if (!Match(TokenKind.Comma))
                break;
        }
        Expect(TokenKind.RightBrace, "Expected '}' after the elements.");
        return new ArrayLiteralExpression(type, elements, start);
    }

    private ExpressionSyntax ParsePrimary()
    {
        var token = Current;
        if (Match(TokenKind.Panic))
        {
            Expect(TokenKind.LeftParen, "Expected '(' after 'panic'.");
            Expect(TokenKind.RightParen, "panic() does not take arguments in this slice.");
            return new PanicExpression(token.Position);
        }
        if (Match(TokenKind.Integer))
            return new LiteralExpression(token.IntegerValue, ScalarType.Int, token.Position);
        if (Match(TokenKind.UIntInteger))
            return new LiteralExpression(token.IntegerValue, ScalarType.UInt, token.Position);
        if (Match(TokenKind.LongInteger))
            return new LiteralExpression(token.IntegerValue, ScalarType.Long, token.Position);
        if (Match(TokenKind.ULongInteger))
            return new LiteralExpression(token.IntegerValue, ScalarType.ULong, token.Position);
        if (Match(TokenKind.True))
            return new LiteralExpression(1, ScalarType.Bool, token.Position);
        if (Match(TokenKind.False))
            return new LiteralExpression(0, ScalarType.Bool, token.Position);

        if (Match(TokenKind.Identifier))
        {
            if (!Match(TokenKind.LeftParen))
                return new NameExpression(token.Text, token.Position);

            return new CallExpression(token.Text, ParseArguments(), token.Position);
        }

        if (Match(TokenKind.LeftParen))
        {
            var expression = ParseExpression();
            if (Current.Kind == TokenKind.Comma)
            {
                var elements = new List<ExpressionSyntax> { expression };
                while (Match(TokenKind.Comma))
                    elements.Add(ParseExpression());
                expression = new TupleExpression(elements, token.Position);
            }
            Expect(TokenKind.RightParen, "Expected ')'.");
            return expression;
        }

        if (Match(TokenKind.This))
            return new ThisExpression(token.Position);
        if (Match(TokenKind.Null))
            return new NullExpression(token.Position);
        if (Match(TokenKind.New))
            return ParseNew(token.Position);

        throw new CompilationException("Expected a literal, name, call, or parenthesized expression.", token.Position);
    }

    private bool Match(TokenKind kind)
    {
        if (Current.Kind != kind)
            return false;
        position++;
        return true;
    }

    private Token Expect(TokenKind kind, string message)
    {
        if (Current.Kind != kind)
            throw new CompilationException(message, Current.Position);
        return tokens[position++];
    }
}
