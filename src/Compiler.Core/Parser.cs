namespace Ava.Compiler;

internal sealed class Parser(IReadOnlyList<Token> tokens, Package package)
{
    private int position;

    // How many statements, expressions, types, and patterns are around the current token. It is wrong after an error, which ends parsing.
    private int depth;

    private Token Current => tokens[position];
    private Token Next => tokens[Math.Min(position + 1, tokens.Count - 1)];
    private Token Second => tokens[Math.Min(position + 2, tokens.Count - 1)];

    public static SourceFile Parse(IReadOnlyList<Token> tokens, Package? package = null) =>
        new Parser(tokens, package ?? Package.Program).ParseSourceFile();

    private SourceFile ParseSourceFile()
    {
        Token? name = null;
        var usings = new List<UsingSyntax>();
        while (true)
        {
            var start = Current;
            if (IsNamespace)
            {
                if (name is not null)
                    throw new CompilationException("A file can have only one namespace.", start.Position);
                position++;
                name = ParseQualifiedName("Expected a namespace.");
                Expect(TokenKind.Semicolon, "Expected ';' after the namespace. It is for the whole file and has no braces.");
            }
            else if (Match(TokenKind.Using))
            {
                var shortName = Next.Kind == TokenKind.Assign ? Expect(TokenKind.Identifier, "Expected a name before '='.").Text : null;
                if (shortName is not null)
                    position++;
                var imported = ParseQualifiedName("Expected a namespace.");
                Expect(TokenKind.Semicolon, "Expected ';' after the name.");
                usings.Add(new UsingSyntax(shortName, imported.Text, imported.Position));
            }
            else
            {
                break;
            }
        }

        var types = new List<TypeDeclarationSyntax>();
        while (Current.Kind != TokenKind.End)
        {
            if (IsNamespace || Current.Kind == TokenKind.Using)
                throw new CompilationException($"'{Current.Text}' must come before the file's types.", Current.Position);
            types.Add(ParseTypeDeclaration() with { Namespace = name?.Text ?? "", Package = package });
        }
        return new SourceFile(name?.Text ?? "", name?.Position ?? 0, usings, types) { Package = package };
    }

    private bool IsNamespace => Current is { Kind: TokenKind.Identifier, Text: "namespace" };

    /// <summary>Parses names with dots between them, and returns them as one.</summary>
    private Token ParseQualifiedName(string message) => ParseRestOfName(Expect(TokenKind.Identifier, message));

    private Token ParseRestOfName(Token first)
    {
        var name = first.Text;
        while (Current.Kind == TokenKind.Dot && Next.Kind == TokenKind.Identifier)
        {
            name += $".{Next.Text}";
            position += 2;
        }
        return first with { Text = name };
    }

    private TypeDeclarationSyntax ParseTypeDeclaration()
    {
        var attributes = ParseAttributes();

        // Types are internal by default, which makes them visible throughout their package (D81).
        var isPublic = Match(TokenKind.Public);
        if (!isPublic)
            Match(TokenKind.Internal);
        return ParseTypeDeclaration(attributes) with { IsPublic = isPublic };
    }

    private TypeDeclarationSyntax ParseTypeDeclaration(IReadOnlyList<AttributeSyntax> attributes)
    {
        var isAbstract = false;
        var isSealed = false;
        var isReadonly = false;
        var isUnsafe = false;
        while (Current.Kind is TokenKind.Abstract or TokenKind.Sealed or TokenKind.Readonly or TokenKind.Unsafe)
        {
            isReadonly |= Current.Kind == TokenKind.Readonly;
            isAbstract |= Current.Kind == TokenKind.Abstract;
            isSealed |= Current.Kind == TokenKind.Sealed;
            isUnsafe |= Current.Kind == TokenKind.Unsafe;
            position++;
        }
        if ((isAbstract || isSealed) && Current.Kind != TokenKind.Class)
            throw new CompilationException("Only a class can be 'abstract' or 'sealed'.", Current.Position);
        if (isAbstract && isSealed)
            throw new CompilationException("A class cannot be both 'abstract' and 'sealed'.", Current.Position);
        if (isUnsafe && Current.Kind is not (TokenKind.Class or TokenKind.Struct))
            throw new CompilationException("Only a class or a struct can be 'unsafe'.", Current.Position);
        if (isReadonly && Current.Kind == TokenKind.Enum)
            throw new CompilationException("An enum cannot be 'readonly'. Its values never change.", Current.Position);
        if (Match(TokenKind.Enum))
        {
            AttributeValues.Check(attributes, "enum");
            return ParseEnum();
        }
        if (Current is { Kind: TokenKind.Identifier, Text: "union" } && Next.Kind == TokenKind.Identifier)
        {
            if (isReadonly)
                throw new CompilationException("A union cannot be 'readonly'. Its values never change.", Current.Position);
            position++;
            var unionValues = AttributeValues.Check(attributes, "union");
            return ParseUnion() with { Language = unionValues.FindText("Language") };
        }
        var kind = Current.Kind switch
        {
            TokenKind.Class => DeclarationKind.Class,
            TokenKind.Struct => DeclarationKind.Struct,
            TokenKind.Interface => DeclarationKind.Interface,
            _ => throw new CompilationException("Expected 'class', 'struct', 'interface', 'enum', or 'union'.", Current.Position),
        };
        var keyword = tokens[position++].Text;
        var values = AttributeValues.Check(attributes, keyword);
        var name = Expect(TokenKind.Identifier, $"Expected {(kind == DeclarationKind.Interface ? "an" : "a")} {keyword} name.");
        var parameterNames = ParseTypeParameterNames();
        var primaryParameters = kind != DeclarationKind.Interface && Match(TokenKind.LeftParen) ? ParseParameters() : null;
        var bases = new List<TypeSyntax>();
        IReadOnlyList<ExpressionSyntax>? baseArguments = null;
        var promisesSendable = false;
        if (Match(TokenKind.Colon))
        {
            do
            {
                if (Current is { Kind: TokenKind.Identifier, Text: BuiltIn.SendableInterface } promise)
                {
                    if (kind != DeclarationKind.Class || !isUnsafe || isReadonly)
                    {
                        throw new CompilationException(isReadonly
                            ? $"A readonly type is sendable without '{BuiltIn.SendableInterface}'."
                            : $"Only an 'unsafe class' can implement '{BuiltIn.SendableInterface}', by which its author promises that threads can share its objects.", promise.Position);
                    }
                    position++;
                    promisesSendable = true;
                    continue;
                }
                bases.Add(ParseType(kind == DeclarationKind.Class ? "Expected a base class or an interface." : "Expected an interface."));
                if (bases.Count == 1 && kind == DeclarationKind.Class && Match(TokenKind.LeftParen))
                    baseArguments = ParseArguments();
            } while (Match(TokenKind.Comma));
        }
        var typeParameters = ParseTypeParameterConstraints(parameterNames);
        Expect(TokenKind.LeftBrace, "Expected '{'.");

        var fields = new List<FieldSyntax>();
        var constructors = new List<ConstructorSyntax>();
        var functions = new List<FunctionSyntax>();
        var properties = new List<PropertySyntax>();
        while (!Match(TokenKind.RightBrace))
        {
            if (Current.Kind == TokenKind.End)
                throw new CompilationException("Expected '}' after the type's members.", Current.Position);
            if (kind == DeclarationKind.Interface)
                ParseInterfaceMember(fields, functions, properties);
            else
                ParseMember(name.Text, fields, constructors, functions, properties);
        }
        return new TypeDeclarationSyntax(
            name.Text,
            kind,
            typeParameters,
            primaryParameters,
            bases,
            baseArguments,
            fields,
            constructors,
            functions,
            properties,
            isAbstract,
            isSealed,
            isReadonly,
            isUnsafe,
            promisesSendable,
            name.Position)
        {
            Pack = values.FindNumber("Pack"),
            Language = values.FindText("Language"),
        };
    }

    /// <summary>Parses any number of lists such as <c>[Import("getpid"), Blocking]</c>.</summary>
    private IReadOnlyList<AttributeSyntax> ParseAttributes()
    {
        var attributes = new List<AttributeSyntax>();
        while (Match(TokenKind.LeftBracket))
        {
            do
            {
                var name = Expect(TokenKind.Identifier, "Expected an attribute name.");
                attributes.Add(new AttributeSyntax(name.Text, Match(TokenKind.LeftParen) ? ParseArguments() : [], name.Position));
            } while (Match(TokenKind.Comma));
            Expect(TokenKind.RightBracket, "Expected ']' after the attribute.");
        }
        return attributes;
    }

    /// <summary>Parses a union after its keyword.</summary>
    private TypeDeclarationSyntax ParseUnion()
    {
        var name = Expect(TokenKind.Identifier, "Expected a union name.");
        var parameterNames = ParseTypeParameterNames();
        var typeParameters = ParseTypeParameterConstraints(parameterNames);
        Expect(TokenKind.LeftBrace, "Expected '{'.");
        var cases = new List<UnionCaseSyntax>();
        while (Current.Kind != TokenKind.RightBrace)
        {
            var item = Expect(TokenKind.Identifier, "Expected the name of a case.");
            if (cases.Any(other => other.Name == item.Text))
                throw new CompilationException($"Case '{item.Text}' is already declared.", item.Position);
            var hasValues = Match(TokenKind.LeftParen);
            var parameters = hasValues ? ParseParameters() : [];
            if (hasValues && parameters.Count == 0)
                throw new CompilationException($"Case '{item.Text}' has no values, so leave out the parentheses.", item.Position);
            cases.Add(new UnionCaseSyntax(item.Text, parameters, item.Position));
            if (!Match(TokenKind.Comma))
                break;
        }
        Expect(TokenKind.RightBrace, "Expected ',' or '}'.");
        if (cases.Count == 0)
            throw new CompilationException("A union needs at least one case.", name.Position);
        return new TypeDeclarationSyntax(
            name.Text, DeclarationKind.Union, typeParameters, null, [], null, [], [], [], [], IsAbstract: false, IsSealed: false, IsReadonly: false,
            IsUnsafe: false, PromisesSendable: false, name.Position)
        {
            Cases = cases,
        };
    }

    /// <summary>Parses an enum after its keyword. A member without a value has one more than the member before it.</summary>
    private TypeDeclarationSyntax ParseEnum()
    {
        var name = Expect(TokenKind.Identifier, "Expected an enum name.");
        var underlying = ScalarType.Int;
        if (Match(TokenKind.Colon))
        {
            var type = KeywordType(Current.Kind);
            if (type?.IsInteger != true || type == AvaType.Char)
                throw new CompilationException("Expected an integer type.", Current.Position);
            underlying = type.Primitive!.Value;
            position++;
        }
        Expect(TokenKind.LeftBrace, "Expected '{'.");
        var (minimum, maximum) = underlying.IntegerRange();
        var members = new List<EnumMember>();
        Int128 value = 0;
        while (Current.Kind != TokenKind.RightBrace)
        {
            var member = Expect(TokenKind.Identifier, "Expected the name of an enum member.");
            var valuePosition = member.Position;
            if (Match(TokenKind.Assign))
            {
                valuePosition = Current.Position;
                var isNegative = Match(TokenKind.Minus);
                if (!IsNumber(Current.Kind))
                    throw new CompilationException("Expected a number.", Current.Position);
                if (!isNegative)
                    RequireInRange(Current);
                value = tokens[position++].IntegerValue;
                if (isNegative)
                    value = -value;
            }
            if (value < minimum || value > maximum)
                throw new CompilationException($"'{value}' does not fit in '{AvaType.FromScalar(underlying)}'.", valuePosition);
            if (members.Any(other => other.Name == member.Text))
                throw new CompilationException($"Enum member '{member.Text}' is already declared.", member.Position);
            if (members.Find(other => other.Value == value) is { } same)
                throw new CompilationException($"Enum member '{same.Name}' already has the value {value}.", valuePosition);
            members.Add(new EnumMember(member.Text, value));
            value++;
            if (!Match(TokenKind.Comma))
                break;
        }
        Expect(TokenKind.RightBrace, "Expected ',' or '}'.");
        if (members.Count == 0)
            throw new CompilationException("An enum needs at least one member.", name.Position);
        return new TypeDeclarationSyntax(
            name.Text, DeclarationKind.Enum, [], null, [], null, [], [], [], [], IsAbstract: false, IsSealed: false, IsReadonly: false,
            IsUnsafe: false, PromisesSendable: false, name.Position)
        {
            Enum = new EnumSyntax(underlying, members),
        };
    }

    private IReadOnlyList<Token> ParseTypeParameterNames()
    {
        var names = new List<Token>();
        if (Match(TokenKind.Less))
        {
            do names.Add(Expect(TokenKind.Identifier, "Expected a type parameter name.")); while (Match(TokenKind.Comma));
            Expect(TokenKind.Greater, "Expected '>'.");
        }
        return names;
    }

    /// <summary>Parses clauses such as <c>where T : IShape, IEquatable</c>.</summary>
    private IReadOnlyList<TypeParameterSyntax> ParseTypeParameterConstraints(IReadOnlyList<Token> names)
    {
        var parameters = names
            .Select(name => new TypeParameterSyntax(name.Text, [], IsEquatable: false, IsSendable: false, name.Position))
            .ToArray();
        var constrained = new HashSet<string>(StringComparer.Ordinal);
        while (Current is { Kind: TokenKind.Identifier, Text: "where" })
        {
            position++;
            var name = Expect(TokenKind.Identifier, "Expected a type parameter name after 'where'.");
            var index = Array.FindIndex(parameters, parameter => parameter.Name == name.Text);
            if (index < 0)
                throw new CompilationException($"There is no type parameter '{name.Text}' here.", name.Position);
            if (!constrained.Add(name.Text))
                throw new CompilationException($"Type parameter '{name.Text}' already has a 'where' clause.", name.Position);
            Expect(TokenKind.Colon, "Expected ':' after the type parameter.");
            var constraints = new List<TypeSyntax>();
            var isEquatable = false;
            var isSendable = false;
            do
            {
                if (Current is { Kind: TokenKind.Identifier, Text: BuiltIn.EquatableInterface or BuiltIn.SendableInterface } requirement)
                {
                    position++;
                    isEquatable |= requirement.Text == BuiltIn.EquatableInterface;
                    isSendable |= requirement.Text == BuiltIn.SendableInterface;
                    continue;
                }
                constraints.Add(ParseType("Expected an interface."));
            } while (Match(TokenKind.Comma));
            parameters[index] = parameters[index] with
            {
                Constraints = constraints,
                IsEquatable = isEquatable,
                IsSendable = isSendable,
            };
        }
        return parameters;
    }

    private void ParseInterfaceMember(List<FieldSyntax> fields, List<FunctionSyntax> functions, List<PropertySyntax> properties)
    {
        AttributeValues.Check(ParseAttributes(), "member of an interface");
        var type = ParseReturnType("Expected an interface method or '}'.");
        if (Current.Kind == TokenKind.This)
        {
            var indexer = tokens[position++];
            Expect(TokenKind.LeftBracket, "Expected '[' after 'this'.");
            ParseProperty(
                type, indexer, Access.Public, false, MethodModifiers.None, isInterface: true, fields, functions, properties,
                indexes: ParseIndexerParameters(isStatic: false, indexer.Position));
            return;
        }
        var name = Expect(TokenKind.Identifier, "Expected a method name.");
        if (Current.Kind == TokenKind.LeftBrace)
        {
            ParseProperty(type, name, Access.Public, false, MethodModifiers.None, isInterface: true, fields, functions, properties);
            return;
        }
        Expect(TokenKind.LeftParen, "Expected '(' after the method name.");
        var parameters = ParseParameters();
        Expect(TokenKind.Semicolon, "Expected ';' after the interface method.");
        functions.Add(new FunctionSyntax(
            name.Text, [], type, parameters, [], IsStatic: false, Access.Public, MethodModifiers.None, name.Position));
    }

    /// <summary>Whether 'void' comes next as a type of its own, rather than in 'void*'.</summary>
    private bool IsVoid => Current.Kind == TokenKind.Void && Next.Kind != TokenKind.Star;

    private TypeSyntax ParseReturnType(string message) => IsVoid
        ? new KeywordTypeSyntax(AvaType.Unit, tokens[position++].Position)
        : ParseType(message);

    private void ParseMember(
        string typeName,
        List<FieldSyntax> fields,
        List<ConstructorSyntax> constructors,
        List<FunctionSyntax> functions,
        List<PropertySyntax> properties)
    {
        var attributes = ParseAttributes();
        var access = ParseAccess();
        var modifiersPosition = Current.Position;
        var (isStatic, isReadonly, isExtern, modifiers) = ParseModifiers();

        var isUnsafe = modifiers.HasFlag(MethodModifiers.Unsafe);
        if (!isStatic && !isReadonly && !isExtern && modifiers is MethodModifiers.None or MethodModifiers.Unsafe && Current.Kind == TokenKind.Identifier && Current.Text == typeName && Next.Kind == TokenKind.LeftParen)
        {
            AttributeValues.Check(attributes, "constructor");
            constructors.Add(ParseConstructor(access) with { IsUnsafe = isUnsafe });
            return;
        }

        var isVoid = IsVoid;
        var type = ParseReturnType("Expected a member type or '}'.");
        var isIndexer = Current.Kind == TokenKind.This;
        var name = isIndexer ? tokens[position++] : Expect(TokenKind.Identifier, "Expected a member name.");
        if (isIndexer)
        {
            if (isReadonly || isExtern || modifiers.HasFlag(MethodModifiers.Async))
                throw new CompilationException("An indexer cannot be 'readonly', 'extern', or 'async'.", modifiersPosition);
            AttributeValues.Check(attributes, "indexer");
            var typeParameterNames = ParseTypeParameterNames();
            Expect(TokenKind.LeftBracket, "Expected '[' after 'this'.");
            var parameters = ParseIndexerParameters(isStatic, name.Position);
            var typeParameters = ParseTypeParameterConstraints(typeParameterNames);
            if (typeParameters.Count != 0 && !isStatic)
                throw new CompilationException("An indexer of the type itself cannot have type parameters.", name.Position);
            if (Current.Kind is not (TokenKind.LeftBrace or TokenKind.Arrow))
                throw new CompilationException("Expected '{' or '=>' after the indexer's parameters.", Current.Position);
            ParseProperty(type, name, access, isStatic, modifiers, isInterface: false, fields, functions, properties, typeParameters, parameters);
            return;
        }
        if (!isReadonly && Current.Kind is TokenKind.LeftParen or TokenKind.Less)
        {
            var typeParameterNames = ParseTypeParameterNames();
            Expect(TokenKind.LeftParen, "Expected '(' after the type parameters.");
            var parameters = ParseParameters(canExtend: isStatic);
            var typeParameters = ParseTypeParameterConstraints(typeParameterNames);
            if (parameters is [{ IsExtended: true }, ..] && Current.Kind == TokenKind.LeftBrace &&
                Next is { Kind: TokenKind.Identifier, Text: "get" or "set" } &&
                Second.Kind is TokenKind.Arrow or TokenKind.LeftBrace or TokenKind.Semicolon)
            {
                if (parameters.Count != 1)
                    throw new CompilationException("An extension property has no other parameters. Write a method or an indexer instead.", name.Position);
                if (isExtern || modifiers.HasFlag(MethodModifiers.Async))
                    throw new CompilationException("A property cannot be 'extern' or 'async'.", modifiersPosition);
                AttributeValues.Check(attributes, "property");
                ParseProperty(type, name, access, isStatic, modifiers, isInterface: false, fields, functions, properties, typeParameters, parameters);
                return;
            }
            var values = AttributeValues.Check(attributes, "function");
            var import = values.FindText("Import");
            CheckForeign(import is not null, isExtern, isStatic, values.Has("Blocking") || values.Has("Direct"), name.Position);
            IReadOnlyList<StatementSyntax> body = [];
            if (modifiers.HasFlag(MethodModifiers.Async) && (isExtern || modifiers.HasFlag(MethodModifiers.Abstract)))
                throw new CompilationException("This cannot be 'async', because it has no body. It can still return a task.", modifiersPosition);
            if (isExtern)
                Expect(TokenKind.Semicolon, "Expected ';', because an 'extern' function has no body.");
            else if (modifiers.HasFlag(MethodModifiers.Abstract))
                Expect(TokenKind.Semicolon, "Expected ';', because an abstract method has no body.");
            else
                body = ParseBody(isVoid);
            functions.Add(new FunctionSyntax(
                name.Text, typeParameters, type, parameters, body, isStatic, access, modifiers, name.Position)
            {
                Import = import,
                IsBlocking = values.Has("Blocking"),
                IsDirect = values.Has("Direct"),
                IsTest = values.Has("Test"),
                IsBenchmark = values.Has("Bench"),
            });
            return;
        }
        if (isExtern)
            throw new CompilationException("Only a function can be 'extern'.", modifiersPosition);
        if (modifiers.HasFlag(MethodModifiers.Async))
            throw new CompilationException("Only a function or a lambda can be 'async'.", modifiersPosition);

        if (Current.Kind is TokenKind.LeftBrace or TokenKind.Arrow)
        {
            if (isReadonly)
                throw new CompilationException("A property is readonly if it has no setter, so it cannot be marked 'readonly'.", name.Position);
            AttributeValues.Check(attributes, "property");
            ParseProperty(type, name, access, isStatic, modifiers, isInterface: false, fields, functions, properties);
            return;
        }

        if (modifiers == MethodModifiers.Unsafe)
            throw new CompilationException("A field cannot be 'unsafe'. Only the code that uses it can.", modifiersPosition);
        if (modifiers != MethodModifiers.None)
            throw new CompilationException("Only methods and properties can be 'virtual', 'abstract', 'override', or 'sealed'.", modifiersPosition);

        if (isVoid)
            throw new CompilationException("A field cannot have type 'void'.", type.Position);
        var initializer = Match(TokenKind.Assign) ? ParseExpression() : null;
        Expect(TokenKind.Semicolon, "Expected ';' after field.");
        fields.Add(new FieldSyntax(name.Text, type, initializer, isStatic, access, isReadonly, name.Position)
        {
            Offset = AttributeValues.Check(attributes, "field").FindNumber("Offset"),
        });
    }

    private static void CheckForeign(bool isImport, bool isExtern, bool isStatic, bool hasOptions, int position)
    {
        var problem = isExtern && !isImport ? "An 'extern' function needs [Import(\"name\")], which names the C function."
            : isImport && !isExtern ? "A function with [Import] must be 'static extern' and have no body."
            : isExtern && !isStatic ? "An 'extern' function must be 'static'."
            : hasOptions && !isImport ? "[Blocking] and [Direct] are only for functions with [Import]."
            : null;
        if (problem is not null)
            throw new CompilationException(problem, position);
    }

    /// <summary>Parses a block, or an expression after '=>' that is the result or, without one, the only statement.</summary>
    private IReadOnlyList<StatementSyntax> ParseBody(bool isVoid)
    {
        if (!Match(TokenKind.Arrow))
            return ParseBlock();
        if (isVoid)
            return [ParseExpressionStatement()];
        var value = ParseExpression();
        Expect(TokenKind.Semicolon, "Expected ';' after the expression.");
        return [new ReturnStatement(value, value.Position)];
    }

    /// <summary>
    /// Parses what follows a property's name: '=>' and its value, or accessors in braces. Accessors
    /// without bodies are abstract, or belong to an automatic property, which stores its value in a field.
    /// </summary>
    private void ParseProperty(
        TypeSyntax type,
        Token name,
        Access access,
        bool isStatic,
        MethodModifiers modifiers,
        bool isInterface,
        List<FieldSyntax> fields,
        List<FunctionSyntax> functions,
        List<PropertySyntax> properties,
        IReadOnlyList<TypeParameterSyntax>? typeParameters = null,
        IReadOnlyList<ParameterSyntax>? indexes = null)
    {
        indexes ??= [];
        if (type is KeywordTypeSyntax { Type: var keyword } && keyword == AvaType.Unit)
            throw new CompilationException("A property cannot have type 'void'.", type.Position);
        if (Current.Kind == TokenKind.Arrow)
        {
            if (modifiers.HasFlag(MethodModifiers.Abstract))
                throw new CompilationException("The accessors of an abstract property have no bodies.", Current.Position);
            AddAccessor(isGetter: true, access, ParseBody(isVoid: false));
            properties.Add(new PropertySyntax(name.Text, IsAutomatic: false, name.Position));
            return;
        }

        position++;
        (Access Access, IReadOnlyList<StatementSyntax>? Body)? getter = null;
        (Access Access, IReadOnlyList<StatementSyntax>? Body)? setter = null;
        while (!Match(TokenKind.RightBrace))
        {
            var start = Current;
            var accessorAccess = Current.Kind is TokenKind.Private or TokenKind.Protected or TokenKind.Internal ? ParseAccess() : access;
            if (accessorAccess > access || (isInterface && accessorAccess != access))
                throw new CompilationException("An accessor cannot be more accessible than its property.", start.Position);
            if (Current is not { Kind: TokenKind.Identifier, Text: "get" or "set" })
                throw new CompilationException("Expected 'get', 'set', or '}'.", Current.Position);
            var isGetter = tokens[position++].Text == "get";
            if ((isGetter ? getter : setter) is not null)
                throw new CompilationException($"The property already has a {(isGetter ? "getter" : "setter")}.", start.Position);
            var body = Match(TokenKind.Semicolon) ? null : ParseBody(isVoid: !isGetter);
            if (isGetter)
                getter = (accessorAccess, body);
            else
                setter = (accessorAccess, body);
        }

        var hasBodies = getter?.Body is not null || setter?.Body is not null;
        var isAbstract = isInterface || modifiers.HasFlag(MethodModifiers.Abstract);
        if (getter is null && setter is null)
            throw new CompilationException("A property needs a getter or a setter.", name.Position);
        if (isAbstract && hasBodies)
            throw new CompilationException("The accessors of an abstract property have no bodies.", name.Position);
        if (hasBodies && (getter is { Body: null } || setter is { Body: null }))
            throw new CompilationException("Either both accessors have bodies or neither does.", name.Position);
        var isAutomatic = !isAbstract && !hasBodies;
        if (isAutomatic && indexes.Count != 0)
            throw new CompilationException($"The accessors of an {(name.Kind == TokenKind.This ? "indexer" : "extension property")} need bodies.", name.Position);
        if (isAutomatic && getter is null)
            throw new CompilationException("A property that stores its value needs a getter.", name.Position);

        var field = new NameExpression(PropertyNames.Field(name.Text), name.Position);
        if (getter is not null)
            AddAccessor(isGetter: true, getter.Value.Access, getter.Value.Body ?? (isAutomatic ? [new ReturnStatement(field, name.Position)] : []));
        if (setter is not null)
        {
            var value = new NameExpression("value", name.Position);
            AddAccessor(
                isGetter: false,
                setter.Value.Access,
                setter.Value.Body ?? (isAutomatic ? [new AssignmentStatement(field, value, name.Position)] : []));
        }
        if (Match(TokenKind.Assign))
        {
            if (!isAutomatic)
                throw new CompilationException("Only a property that stores its value can have an initial value.", name.Position);
            var initializer = ParseExpression();
            Expect(TokenKind.Semicolon, "Expected ';' after the initial value.");
            AddField(initializer);
        }
        else if (isAutomatic)
        {
            AddField(null);
        }
        properties.Add(new PropertySyntax(name.Text, isAutomatic, name.Position));

        void AddField(ExpressionSyntax? initializer) => fields.Add(new FieldSyntax(
            field.Name, type, initializer, isStatic, Access.Private, IsReadonly: setter is null, name.Position));

        void AddAccessor(bool isGetter, Access accessorAccess, IReadOnlyList<StatementSyntax> body) => functions.Add(new FunctionSyntax(
            isGetter ? PropertyNames.Getter(name.Text) : PropertyNames.Setter(name.Text),
            typeParameters ?? [],
            isGetter ? type : new KeywordTypeSyntax(AvaType.Unit, name.Position),
            isGetter ? indexes : [.. indexes, new ParameterSyntax("value", type, name.Position)],
            body,
            isStatic,
            accessorAccess,
            modifiers,
            name.Position));
    }

    private Access ParseAccess()
    {
        if (Match(TokenKind.Public))
            return Access.Public;
        if (Match(TokenKind.Internal))
            return Access.Internal;
        if (Match(TokenKind.Protected))
            return Access.Protected;
        Match(TokenKind.Private);
        return Access.Private;
    }

    /// <summary>Parses what may come before a member's type, in any order.</summary>
    private (bool IsStatic, bool IsReadonly, bool IsExtern, MethodModifiers Modifiers) ParseModifiers()
    {
        var seen = new HashSet<TokenKind>();
        while (Current.Kind is TokenKind.Static or TokenKind.Readonly or TokenKind.Virtual or TokenKind.Abstract
            or TokenKind.Override or TokenKind.Sealed or TokenKind.Unsafe or TokenKind.Extern or TokenKind.Async)
        {
            if (!seen.Add(Current.Kind))
                throw new CompilationException($"'{Current.Text}' is repeated.", Current.Position);
            position++;
        }
        var modifiers = (seen.Contains(TokenKind.Virtual) ? MethodModifiers.Virtual : 0) |
            (seen.Contains(TokenKind.Abstract) ? MethodModifiers.Abstract : 0) |
            (seen.Contains(TokenKind.Override) ? MethodModifiers.Override : 0) |
            (seen.Contains(TokenKind.Sealed) ? MethodModifiers.Sealed : 0) |
            (seen.Contains(TokenKind.Unsafe) ? MethodModifiers.Unsafe : 0) |
            (seen.Contains(TokenKind.Async) ? MethodModifiers.Async : 0);
        return (seen.Contains(TokenKind.Static), seen.Contains(TokenKind.Readonly), seen.Contains(TokenKind.Extern), modifiers);
    }

    private ConstructorSyntax ParseConstructor(Access access)
    {
        var name = tokens[position];
        position += 2;
        var parameters = ParseParameters();
        IReadOnlyList<ExpressionSyntax>? chainedArguments = null;
        var callsBase = false;
        if (Match(TokenKind.Colon))
        {
            callsBase = Match(TokenKind.Base);
            if (!callsBase)
                Expect(TokenKind.This, "Expected 'this' or 'base' after ':'.");
            Expect(TokenKind.LeftParen, $"Expected '(' after '{(callsBase ? "base" : "this")}'.");
            chainedArguments = ParseArguments();
        }
        return new ConstructorSyntax(parameters, chainedArguments, callsBase, ParseBody(isVoid: true), access, name.Position);
    }

    /// <summary>Parses parameters up to and including the closing parenthesis.</summary>
    /// <param name="canExtend">Whether 'this' may come before the first one.</param>
    private IReadOnlyList<ParameterSyntax> ParseParameters(bool canExtend = false, TokenKind end = TokenKind.RightParen)
    {
        var parameters = new List<ParameterSyntax>();
        if (Current.Kind != end)
        {
            do
            {
                var start = Current.Position;
                var isExtended = Match(TokenKind.This);
                if (isExtended && (!canExtend || parameters.Count != 0))
                    throw new CompilationException("'this' can only be before the first parameter of a static function, property, or indexer.", start);
                var type = ParseType("Expected a parameter type.");
                var parameter = Expect(TokenKind.Identifier, "Expected a parameter name.");
                parameters.Add(new ParameterSyntax(parameter.Text, type, parameter.Position) { IsExtended = isExtended });
            } while (Match(TokenKind.Comma));
        }
        Expect(end, $"Expected '{(end == TokenKind.RightParen ? ")" : "]")}'.");
        return parameters;
    }

    /// <summary>Parses the parameters of an indexer up to and including the closing bracket.</summary>
    private IReadOnlyList<ParameterSyntax> ParseIndexerParameters(bool isStatic, int start)
    {
        var parameters = ParseParameters(canExtend: isStatic, TokenKind.RightBracket);
        var isExtension = parameters is [{ IsExtended: true }, ..];
        if (isStatic && !isExtension)
            throw new CompilationException("A static indexer needs 'this' before its first parameter, whose type it extends.", start);
        if (parameters.Count <= (isExtension ? 1 : 0))
            throw new CompilationException("An indexer needs a parameter for the index.", start);
        return parameters;
    }

    private IReadOnlyList<StatementSyntax> ParseBlock()
    {
        Expect(TokenKind.LeftBrace, "Expected '{'.");
        var statements = ParseStatements();
        Expect(TokenKind.RightBrace, "Expected '}'.");
        return statements;
    }

    /// <summary>Parses statements up to the end of the block that they are in.</summary>
    private IReadOnlyList<StatementSyntax> ParseStatements()
    {
        var statements = new List<StatementSyntax>();
        while (Current.Kind != TokenKind.RightBrace)
        {
            if (Current.Kind == TokenKind.End)
                throw new CompilationException("Expected '}' after block.", Current.Position);
            if (Match(TokenKind.Semicolon))
                continue;
            statements.Add(ParseStatement());
        }
        return statements;
    }

    private StatementSyntax ParseStatement()
    {
        Nesting.Check(++depth, Current.Position);
        var result = ParseStatementInside();
        depth--;
        return result;
    }

    private StatementSyntax ParseStatementInside()
    {
        if (TryParseDeclaration() is { } declaration)
            return declaration;

        if (Current.Kind == TokenKind.If)
            return ParseIf();

        if (Match(TokenKind.While))
        {
            var keyword = tokens[position - 1];
            Expect(TokenKind.LeftParen, "Expected '(' after 'while'.");
            var condition = ParseExpression();
            Expect(TokenKind.RightParen, "Expected ')' after condition.");
            return new WhileStatement(condition, ParseBlock(), keyword.Position);
        }

        if (Match(TokenKind.For))
            return ParseFor();
        if (Match(TokenKind.Foreach))
            return ParseForeach();
        if (Current.Kind == TokenKind.Using)
            return ParseUsing();
        if (Match(TokenKind.Unsafe))
        {
            var keyword = tokens[position - 1];
            return new UnsafeStatement(ParseBlock(), keyword.Position);
        }

        if (Match(TokenKind.Fixed))
        {
            var keyword = tokens[position - 1];
            Expect(TokenKind.LeftParen, "Expected '(' after 'fixed'.");
            var type = ParseType("Expected a pointer type.");
            var name = Expect(TokenKind.Identifier, "Expected a variable name.");
            Expect(TokenKind.Assign, "Expected '=' after the variable name.");
            var target = ParseExpression();
            Expect(TokenKind.RightParen, "Expected ')' after the array.");
            return new FixedStatement(type, name.Text, name.Position, target, ParseBlock(), keyword.Position);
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

        return ParseExpressionStatement();
    }

    private UsingStatement ParseUsing()
    {
        var keyword = Expect(TokenKind.Using, "Expected 'using'.");
        var isBlock = Match(TokenKind.LeftParen);
        var start = Current.Position;
        var type = Match(TokenKind.Var) ? new VarTypeSyntax(start) : ParseType("Expected 'var' or a type.");
        var name = Expect(TokenKind.Identifier, "Expected a variable name.");
        Expect(TokenKind.Assign, "Expected '=' and the resource to use.");
        var resource = new LocalDeclarationStatement(name.Text, type, ParseExpression(), start);
        if (isBlock)
            Expect(TokenKind.RightParen, "Expected ')' after the resource.");
        else
            Expect(TokenKind.Semicolon, "Expected ';' after local declaration.");
        return new UsingStatement(resource, isBlock ? ParseBlock() : ParseStatements(), keyword.Position);
    }

    private ForStatement ParseFor()
    {
        var keyword = tokens[position - 1];
        Expect(TokenKind.LeftParen, "Expected '(' after 'for'.");
        IReadOnlyList<StatementSyntax> initializers;
        if (TryParseDeclaration() is { } declaration)
        {
            initializers = [declaration];
        }
        else
        {
            initializers = ParseSimpleStatements(TokenKind.Semicolon);
            Expect(TokenKind.Semicolon, "Expected ';' after the start of the loop.");
        }
        var condition = Current.Kind == TokenKind.Semicolon ? null : ParseExpression();
        Expect(TokenKind.Semicolon, "Expected ';' after the condition.");
        var steps = ParseSimpleStatements(TokenKind.RightParen);
        Expect(TokenKind.RightParen, "Expected ')' after the steps of the loop.");
        return new ForStatement(initializers, condition, steps, ParseBlock(), keyword.Position);
    }

    private ForeachStatement ParseForeach()
    {
        var keyword = tokens[position - 1];
        Expect(TokenKind.LeftParen, "Expected '(' after 'foreach'.");
        PatternSyntax? pattern;
        var start = Current.Position;
        if (Match(TokenKind.Var))
        {
            pattern = Current.Kind == TokenKind.LeftParen ? ParseVarPattern() : ParseName(new VarTypeSyntax(start));
        }
        else
        {
            var before = position;
            pattern = Current.Kind == TokenKind.LeftParen ? TryParseTypedPattern() : null;
            if (pattern is null || !IsIn(Current))
            {
                position = before;
                pattern = ParseName(ParseType("Expected 'var' or a type."));
            }
        }
        if (!IsIn(Current))
            throw new CompilationException("Expected 'in' after the variable.", Current.Position);
        position++;
        var collection = ParseExpression();
        Expect(TokenKind.RightParen, "Expected ')' after what to go through.");
        return new ForeachStatement(pattern, collection, ParseBlock(), keyword.Position);

        NamePatternSyntax ParseName(TypeSyntax type)
        {
            var name = Expect(TokenKind.Identifier, "Expected a variable name.");
            return new NamePatternSyntax(type, name.Text, name.Position);
        }

        static bool IsIn(Token token) => token is { Kind: TokenKind.Identifier, Text: "in" };
    }

    /// <summary>Parses calls and assignments with commas between them, up to a token that ends them.</summary>
    private IReadOnlyList<StatementSyntax> ParseSimpleStatements(TokenKind end)
    {
        var statements = new List<StatementSyntax>();
        if (Current.Kind == end)
            return statements;
        do
            statements.Add(ParseSimpleStatement());
        while (Match(TokenKind.Comma));
        return statements;
    }

    private StatementSyntax ParseExpressionStatement()
    {
        var statement = ParseSimpleStatement();
        Expect(TokenKind.Semicolon, statement is AssignmentStatement ? "Expected ';' after assignment." : "Expected ';' after expression.");
        return statement;
    }

    /// <summary>Parses a call or an assignment, without what ends it.</summary>
    private StatementSyntax ParseSimpleStatement()
    {
        if (Current.Kind is TokenKind.PlusPlus or TokenKind.MinusMinus)
            throw new CompilationException($"Write '{Current.Text}' after the variable.", Current.Position);
        var expression = ParseExpression();
        if (TryParseAssignment(expression) is { } assignment)
            return assignment;
        if (Current.Kind != TokenKind.Semicolon && Current.Kind != TokenKind.Comma && Current.Kind != TokenKind.RightParen)
            throw new CompilationException("Expected ';' after expression.", Current.Position);
        if (!CanBeStatement(expression))
            throw new CompilationException("Only function calls and panic expressions can be used as statements.", expression.Position);
        return new ExpressionStatement(expression, expression.Position);
    }

    /// <summary>Parses what follows the target of an assignment, or returns null, consuming nothing.</summary>
    private AssignmentStatement? TryParseAssignment(ExpressionSyntax target)
    {
        if (Match(TokenKind.Assign))
            return new AssignmentStatement(target, ParseExpression(), target.Position);
        if (Current.Kind is TokenKind.PlusPlus or TokenKind.MinusMinus)
        {
            var step = tokens[position++];
            return new AssignmentStatement(target, new LiteralExpression(1, ScalarType.Int, step.Position), target.Position)
            {
                Operator = step.Kind == TokenKind.PlusPlus ? BinaryOperator.Add : BinaryOperator.Subtract,
            };
        }
        BinaryOperator? operation = Current.Kind switch
        {
            TokenKind.PlusAssign => BinaryOperator.Add,
            TokenKind.MinusAssign => BinaryOperator.Subtract,
            TokenKind.StarAssign => BinaryOperator.Multiply,
            TokenKind.SlashAssign => BinaryOperator.Divide,
            TokenKind.PercentAssign => BinaryOperator.Remainder,
            TokenKind.AndAssign => BinaryOperator.BitwiseAnd,
            TokenKind.OrAssign => BinaryOperator.BitwiseOr,
            TokenKind.CaretAssign => BinaryOperator.BitwiseXor,
            TokenKind.ShiftLeftAssign => BinaryOperator.ShiftLeft,
            TokenKind.Greater when IsJoined(TokenKind.GreaterEqual) => BinaryOperator.ShiftRight,
            _ => null,
        };
        if (operation is null)
            return null;
        position += operation == BinaryOperator.ShiftRight ? 2 : 1;
        return new AssignmentStatement(target, ParseExpression(), target.Position) { Operator = operation };
    }

    /// <summary>Whether the next token is of this kind and nothing is between it and this one.</summary>
    private bool IsJoined(TokenKind next) => Next.Kind == next && Next.Position == Current.Position + Current.Text.Length;

    /// <summary>Whether evaluating the expression may be useful without its value.</summary>
    public static bool CanBeStatement(ExpressionSyntax expression) => expression
        is CallExpression or MethodCallExpression or InvokeExpression or NewObjectExpression or PropagateExpression or AwaitExpression or PanicExpression;

    /// <summary>An 'else if' is an 'else' block that holds only the second 'if'.</summary>
    private IfStatement ParseIf()
    {
        var keyword = Expect(TokenKind.If, "Expected 'if'.");
        Expect(TokenKind.LeftParen, "Expected '(' after 'if'.");
        var condition = ParseExpression();
        Expect(TokenKind.RightParen, "Expected ')' after condition.");
        var thenBody = ParseBlock();
        IReadOnlyList<StatementSyntax>? elseBody = null;
        if (Match(TokenKind.Else))
            elseBody = Current.Kind == TokenKind.If ? [ParseStatement()] : ParseBlock();
        return new IfStatement(condition, thenBody, elseBody, keyword.Position);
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
        Nesting.Check(++depth, Current.Position);
        var result = ParseVarPatternInside();
        depth--;
        return result;
    }

    private TuplePatternSyntax ParseVarPatternInside()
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
        Nesting.Check(++depth, Current.Position);
        var result = TryParseTypedPatternInside();
        depth--;
        return result;
    }

    private TuplePatternSyntax? TryParseTypedPatternInside()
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
        for (var levels = depth + 1; type is not null; levels++)
        {
            Nesting.Check(levels, Current.Position);
            if (Match(TokenKind.Question))
            {
                type = new NullableTypeSyntax(type, type.Position);
            }
            else if (Current.Kind == TokenKind.LeftBracket && Next.Kind == TokenKind.RightBracket)
            {
                position += 2;
                type = new ArrayTypeSyntax(type, type.Position);
            }
            else if (Match(TokenKind.Star))
            {
                type = new PointerTypeSyntax(type, type.Position);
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
        Nesting.Check(++depth, Current.Position);
        var result = TryParseNonArrayTypeInside();
        depth--;
        return result;
    }

    private TypeSyntax? TryParseNonArrayTypeInside()
    {
        var token = Current;
        var isVoidPointer = token.Kind == TokenKind.Void && !IsVoid;
        if ((isVoidPointer ? AvaType.Unit : KeywordType(token.Kind)) is { } keyword)
        {
            position++;
            return new KeywordTypeSyntax(keyword, token.Position);
        }

        if (Match(TokenKind.Identifier))
        {
            token = ParseRestOfName(token);
            var arguments = Current.Kind == TokenKind.Less ? TryParseTypeArguments() : [];
            return arguments is null ? null : new NamedTypeSyntax(token.Text, arguments, token.Position);
        }

        if (!Match(TokenKind.LeftParen))
            return null;
        if (Match(TokenKind.RightParen))
            return Match(TokenKind.ThinArrow) ? TryParseFunctionType([]) : new KeywordTypeSyntax(AvaType.Unit, token.Position);
        var elements = new List<TypeSyntax>();
        do
        {
            if (TryParseType() is not { } element)
                return null;
            elements.Add(element);
        } while (Match(TokenKind.Comma));
        if (!Match(TokenKind.RightParen))
            return null;
        if (Match(TokenKind.ThinArrow))
            return TryParseFunctionType(elements);

        // Parentheses around one type are only of use for a function type, as in ((int) -> int)?.
        return elements.Count >= 2 ? new TupleTypeSyntax(elements, token.Position) : elements[0] as FunctionTypeSyntax;

        TypeSyntax? TryParseFunctionType(IReadOnlyList<TypeSyntax> parameters)
        {
            var returnType = IsVoid
                ? new KeywordTypeSyntax(AvaType.Unit, tokens[position++].Position)
                : TryParseType();
            return returnType is null ? null : new FunctionTypeSyntax(parameters, returnType, token.Position);
        }
    }

    /// <summary>Returns null if this is not a type argument list; the position is then unspecified.</summary>
    private IReadOnlyList<TypeSyntax>? TryParseTypeArguments()
    {
        position++;
        var arguments = new List<TypeSyntax>();
        do
        {
            if (TryParseType() is not { } argument)
                return null;
            arguments.Add(argument);
        } while (Match(TokenKind.Comma));
        return Match(TokenKind.Greater) ? arguments : null;
    }

    /// <summary>Parses what may follow 'is', or appear inside the case of a union.</summary>
    private PatternSyntax ParsePattern()
    {
        Nesting.Check(++depth, Current.Position);
        var result = ParsePatternInside();
        depth--;
        return result;
    }

    private PatternSyntax ParsePatternInside()
    {
        var token = Current;
        if (TryParseComparePattern() is { } comparison)
            return comparison;
        if (token.Kind == TokenKind.LeftBrace)
            return ParseMembersPattern(null);

        if (Match(TokenKind.Var))
        {
            var name = Expect(TokenKind.Identifier, "Expected a variable name after 'var'.");
            return new NamePatternSyntax(new VarTypeSyntax(token.Position), name.Text, name.Position);
        }
        if (token is { Kind: TokenKind.Identifier, Text: "_" })
        {
            position++;
            return new NamePatternSyntax(new VarTypeSyntax(token.Position), token.Text, token.Position);
        }

        // A tuple type is only told apart from a pattern for its elements by what follows it.
        var start = position;
        if (token.Kind == TokenKind.LeftParen &&
            (TryParseType() is not { } tupleType || (tupleType is TupleTypeSyntax && Current.Kind != TokenKind.Identifier)))
        {
            position = start + 1;
            var elements = new List<PatternSyntax>();
            do elements.Add(ParsePattern()); while (Match(TokenKind.Comma));
            Expect(TokenKind.RightParen, "Expected ')' after the pattern.");
            if (elements.Count < 2)
                throw new CompilationException("A tuple pattern needs at least two elements.", token.Position);
            return new TuplePatternSyntax(elements, token.Position);
        }

        position = start;
        var type = ParseType("Expected a type or pattern.");
        if (Current.Kind == TokenKind.LeftBrace)
            return ParseMembersPattern(type);
        if (Current.Kind == TokenKind.LeftParen && type is NamedTypeSyntax { Arguments.Count: 0 } unionCase)
        {
            var nameStart = unionCase.Name.LastIndexOf('.') + 1;
            return ParseCasePattern(
                nameStart == 0 ? null : unionCase with { Name = unionCase.Name[..(nameStart - 1)] }, unionCase.Name[nameStart..], type.Position);
        }
        if (Match(TokenKind.Dot))
        {
            var member = Expect(TokenKind.Identifier, "Expected the name of a case or an enum member.");
            if (Current.Kind == TokenKind.LeftParen)
                return ParseCasePattern(type, member.Text, member.Position);
            return new EnumPatternSyntax(type, member.Text, member.Position);
        }
        if (TryParsePatternName() is not { } variable)
        {
            // A name with a dot could be a member of an enum too.
            if (type is NamedTypeSyntax { Arguments.Count: 0 } named && named.Name.LastIndexOf('.') is var dot and > 0)
            {
                return new EnumPatternSyntax(
                    named with { Name = named.Name[..dot] }, named.Name[(dot + 1)..], tokens[position - 1].Position);
            }
            return new TypePatternSyntax(type, type.Position);
        }
        return new NamePatternSyntax(type, variable.Text, variable.Position);
    }

    private CasePatternSyntax ParseCasePattern(TypeSyntax? union, string name, int start)
    {
        Expect(TokenKind.LeftParen, "Expected '('.");
        var values = new List<PatternSyntax>();
        if (Current.Kind != TokenKind.RightParen)
        {
            do values.Add(ParsePattern()); while (Match(TokenKind.Comma));
        }
        Expect(TokenKind.RightParen, "Expected ')' after the pattern.");
        return new CasePatternSyntax(union, name, values, start);
    }

    /// <summary>The name after a pattern. 'when' starts the guard of a case instead.</summary>
    private Token? TryParsePatternName() =>
        Current is { Kind: TokenKind.Identifier, Text: not "when" } ? tokens[position++] : null;

    private ComparePatternSyntax? TryParseComparePattern()
    {
        var start = Current;
        if (start is { Kind: TokenKind.Identifier, Text: "not" } && Next.Kind == TokenKind.Null)
        {
            position += 2;
            return new ComparePatternSyntax(BinaryOperator.NotEqual, false, new NullExpression(start.Position), start.Position);
        }
        BinaryOperator? relation = start.Kind switch
        {
            TokenKind.Less => BinaryOperator.Less,
            TokenKind.LessEqual => BinaryOperator.LessEqual,
            TokenKind.Greater => BinaryOperator.Greater,
            TokenKind.GreaterEqual => BinaryOperator.GreaterEqual,
            _ => null,
        };
        if (relation is not null)
            position++;
        var isNegative = Match(TokenKind.Minus);
        var isNumber = IsNumber(Current.Kind);
        if (Current.Kind is TokenKind.Float or TokenKind.Double)
            throw new CompilationException("Patterns cannot test for a floating-point number. Use 'when' and a comparison.", Current.Position);
        if (!isNumber && (isNegative || (relation is not null && Current.Kind != TokenKind.Character)))
            throw new CompilationException(relation is null ? "Expected a number." : "Expected a number or a character.", Current.Position);
        if (isNegative && IsMinimum(Current))
            return new ComparePatternSyntax(relation ?? BinaryOperator.Equal, isNegative, ParseNumber(), start.Position);
        return isNumber || Current.Kind is TokenKind.Character or TokenKind.True or TokenKind.False or TokenKind.String or TokenKind.Null
            ? new ComparePatternSyntax(relation ?? BinaryOperator.Equal, isNegative, ParsePrimary(), start.Position)
            : null;
    }

    private static bool IsNumber(TokenKind kind) =>
        kind is TokenKind.Integer or TokenKind.UIntInteger or TokenKind.LongInteger or TokenKind.ULongInteger;

    /// <summary>Whether a number is written without its sign that fits only if that is a minus.</summary>
    private static bool IsMinimum(Token token) => token is { Kind: TokenKind.Integer, IntegerValue: 1UL << 31 } or { Kind: TokenKind.LongInteger, IntegerValue: 1UL << 63 };

    private static void RequireInRange(Token token)
    {
        if (IsMinimum(token))
            throw new CompilationException($"Numeric literal is outside the signed {(token.Kind == TokenKind.Integer ? 32 : 64)}-bit range.", token.Position);
    }

    private LiteralExpression ParseNumber()
    {
        var token = tokens[position++];
        var type = token.Kind switch
        {
            TokenKind.Integer => ScalarType.Int,
            TokenKind.UIntInteger => ScalarType.UInt,
            TokenKind.LongInteger => ScalarType.Long,
            _ => ScalarType.ULong,
        };
        return new LiteralExpression(token.IntegerValue, type, token.Position);
    }

    private MembersPatternSyntax ParseMembersPattern(TypeSyntax? type)
    {
        var start = Expect(TokenKind.LeftBrace, "Expected '{'.");
        var members = new List<(string, PatternSyntax, int)>();
        while (Current.Kind != TokenKind.RightBrace)
        {
            var member = Expect(TokenKind.Identifier, "Expected the name of a field or property.");
            Expect(TokenKind.Colon, "Expected ':' after the name.");
            members.Add((member.Text, ParsePattern(), member.Position));
            if (!Match(TokenKind.Comma))
                break;
        }
        Expect(TokenKind.RightBrace, "Expected ',' or '}'.");
        return new MembersPatternSyntax(type, members, TryParsePatternName()?.Text, type?.Position ?? start.Position);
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
        TokenKind.Char => AvaType.Char,
        TokenKind.FloatType => AvaType.Float,
        TokenKind.DoubleType => AvaType.Double,
        _ => null,
    };

    private ExpressionSyntax ParseExpression()
    {
        Nesting.Check(++depth, Current.Position);
        var result = IsLambda() ? ParseLambda() : ParseOr();
        depth--;
        return result;
    }

    /// <summary>Whether a name or a parenthesized list comes next that '=>' follows.</summary>
    private bool IsLambda()
    {
        if (Current.Kind == TokenKind.Async)
            return true;
        if (Current.Kind == TokenKind.Identifier)
            return Next.Kind == TokenKind.Arrow;
        if (Current.Kind != TokenKind.LeftParen)
            return false;
        var depth = 0;
        for (var index = position; index < tokens.Count; index++)
        {
            if (tokens[index].Kind == TokenKind.LeftParen)
                depth++;
            else if (tokens[index].Kind == TokenKind.RightParen && --depth == 0)
                return index + 1 < tokens.Count && tokens[index + 1].Kind == TokenKind.Arrow;
        }
        return false;
    }

    private LambdaExpression ParseLambda()
    {
        var start = Current.Position;
        var isAsync = Match(TokenKind.Async);
        if (isAsync && !IsLambda())
            throw new CompilationException("Expected a lambda after 'async'.", Current.Position);
        var parameters = new List<LambdaParameterSyntax>();
        if (Current.Kind == TokenKind.Identifier)
        {
            parameters.Add(new LambdaParameterSyntax(Current.Text, null, Current.Position));
            position++;
        }
        else if (Next.Kind == TokenKind.RightParen)
        {
            position += 2;
        }
        else
        {
            position++;
            do
            {
                var type = Next.Kind is TokenKind.Comma or TokenKind.RightParen ? null : ParseType("Expected a parameter.");
                var name = Expect(TokenKind.Identifier, "Expected a parameter name.");
                parameters.Add(new LambdaParameterSyntax(name.Text, type, name.Position));
            } while (Match(TokenKind.Comma));
            Expect(TokenKind.RightParen, "Expected ')' after the parameters.");
        }
        Expect(TokenKind.Arrow, "Expected '=>'.");
        if (Current.Kind == TokenKind.LeftBrace)
            return new LambdaExpression(parameters, null, ParseBlock(), start) { IsAsync = isAsync };
        var value = ParseExpression();
        return TryParseAssignment(value) is { } assignment
            ? new LambdaExpression(parameters, null, [assignment], start) { IsAsync = isAsync }
            : new LambdaExpression(parameters, value, null, start) { IsAsync = isAsync };
    }

    private ExpressionSyntax ParseOr() => ParseLogical(
        ParseAnd,
        TokenKind.OrOr,
        BinaryOperator.Or);

    private ExpressionSyntax ParseAnd() => ParseLogical(
        ParseBitwiseOr,
        TokenKind.AndAnd,
        BinaryOperator.And);

    private ExpressionSyntax ParseBitwiseOr() => ParseLogical(ParseBitwiseXor, TokenKind.Or, BinaryOperator.BitwiseOr);

    private ExpressionSyntax ParseBitwiseXor() => ParseLogical(ParseBitwiseAnd, TokenKind.Caret, BinaryOperator.BitwiseXor);

    private ExpressionSyntax ParseBitwiseAnd() => ParseLogical(ParseEquality, TokenKind.And, BinaryOperator.BitwiseAnd);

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
        var left = ParseShift();
        while (Current.Kind is TokenKind.Less or TokenKind.LessEqual or TokenKind.Greater or TokenKind.GreaterEqual or TokenKind.Is)
        {
            // The rest of '>>=', which is an assignment.
            if (Current.Kind == TokenKind.Greater && IsJoined(TokenKind.GreaterEqual))
                break;
            var token = Current;
            position++;
            if (token.Kind == TokenKind.Is)
            {
                left = new IsExpression(left, ParsePattern(), token.Position);
                continue;
            }
            var operation = token.Kind switch
            {
                TokenKind.Less => BinaryOperator.Less,
                TokenKind.LessEqual => BinaryOperator.LessEqual,
                TokenKind.Greater => BinaryOperator.Greater,
                _ => BinaryOperator.GreaterEqual,
            };
            left = new BinaryExpression(operation, left, ParseShift(), token.Position);
        }
        return left;
    }

    private ExpressionSyntax ParseShift()
    {
        var left = ParseAdditive();
        while (Current.Kind == TokenKind.ShiftLeft || (Current.Kind == TokenKind.Greater && IsJoined(TokenKind.Greater)))
        {
            var token = Current;
            position += token.Kind == TokenKind.ShiftLeft ? 1 : 2;
            var operation = token.Kind == TokenKind.ShiftLeft ? BinaryOperator.ShiftLeft : BinaryOperator.ShiftRight;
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
        var left = ParseSwitch();
        while (Current.Kind is TokenKind.Star or TokenKind.Slash or TokenKind.Percent)
        {
            var token = Current;
            position++;
            var right = ParseSwitch();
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

    private ExpressionSyntax ParseSwitch()
    {
        var operand = ParseUnary();
        while (Current.Kind == TokenKind.Switch)
        {
            var keyword = tokens[position++];
            Expect(TokenKind.LeftBrace, "Expected '{' after 'switch'.");
            var arms = new List<SwitchArmSyntax>();
            while (Current.Kind != TokenKind.RightBrace)
            {
                var start = Current.Position;
                var pattern = ParsePattern();
                ExpressionSyntax? guard = null;
                if (Current is { Kind: TokenKind.Identifier, Text: "when" })
                {
                    position++;

                    // Not a whole expression, because the '=>' of the case would make 'when x' a lambda.
                    guard = ParseOr();
                }
                Expect(TokenKind.Arrow, "Expected '=>' after the pattern.");
                arms.Add(new SwitchArmSyntax(pattern, guard, ParseExpression(), start));
                if (!Match(TokenKind.Comma))
                    break;
            }
            Expect(TokenKind.RightBrace, "Expected ',' or '}'.");
            if (arms.Count == 0)
                throw new CompilationException("A 'switch' needs at least one case.", keyword.Position);
            operand = new SwitchExpression(operand, arms, keyword.Position);
        }
        return operand;
    }

    private ExpressionSyntax ParseUnary()
    {
        Nesting.Check(++depth, Current.Position);
        var result = ParseUnaryInside();
        depth--;
        return result;
    }

    private ExpressionSyntax ParseUnaryInside()
    {
        if (Current.Kind == TokenKind.LeftParen)
        {
            var start = Current.Position;
            if (TryParseCastType() is { } target)
                return new CastExpression(target, ParseUnary(), start);
        }

        if (Current.Kind == TokenKind.Await)
        {
            var start = tokens[position++].Position;
            return new AwaitExpression(ParseUnary(), start);
        }
        if (Current.Kind is TokenKind.Minus or TokenKind.Bang or TokenKind.Star or TokenKind.Tilde)
        {
            var token = Current;
            position++;
            if (token.Kind == TokenKind.Minus && IsMinimum(Current))
            {
                var number = ParseNumber();
                return number with { Value = unchecked(0 - number.Value), Position = token.Position };
            }
            var operation = token.Kind switch
            {
                TokenKind.Minus => UnaryOperator.Negate,
                TokenKind.Bang => UnaryOperator.Not,
                TokenKind.Tilde => UnaryOperator.Complement,
                _ => UnaryOperator.Dereference,
            };
            return new UnaryExpression(operation, ParseUnary(), token.Position);
        }
        return ParsePostfix();
    }

    /// <summary>
    /// Returns the type of a cast, or null, consuming nothing. A name in parentheses could also be
    /// a value, so as in C# it is a cast only if something that cannot follow a value comes next.
    /// </summary>
    private TypeSyntax? TryParseCastType()
    {
        var start = position++;
        if (TryParseType() is { } type && Match(TokenKind.RightParen))
        {
            var isNumeric = type is KeywordTypeSyntax { Type.IsNumeric: true };
            if (isNumeric || type is FunctionTypeSyntax or PointerTypeSyntax || (type is NamedTypeSyntax && Current.Kind is TokenKind.Identifier or TokenKind.This
                    or TokenKind.New or TokenKind.Await or TokenKind.LeftParen or TokenKind.Tilde or TokenKind.String or TokenKind.Character or TokenKind.Float or TokenKind.Double or TokenKind.Integer
                    or TokenKind.UIntInteger or TokenKind.LongInteger or TokenKind.ULongInteger))
                return type;
        }
        position = start;
        return null;
    }

    private ExpressionSyntax ParsePostfix()
    {
        var expression = ParsePrimary();
        for (var levels = depth; ; levels++)
        {
            Nesting.Check(levels, Current.Position);
            var token = Current;
            if (Match(TokenKind.Dot) || Match(TokenKind.ThinArrow))
            {
                // p->Member is short for (*p).Member.
                if (token.Kind == TokenKind.ThinArrow)
                    expression = new UnaryExpression(UnaryOperator.Dereference, expression, token.Position);
                var name = Expect(TokenKind.Identifier, "Expected a member name.");
                var typeArguments = TryParseTypeArgumentsBefore(TokenKind.LeftParen);
                if (Match(TokenKind.LeftParen))
                {
                    expression = new MethodCallExpression(expression, name.Text, typeArguments, ParseArguments(), name.Position);
                    continue;
                }
                expression = new MemberExpression(expression, name.Text, name.Position);

                // Namespaces can come before a generic type, as in Shapes.Box<int>.Create().
                if (expression.FindQualifiedName() is { } type && TryParseTypeArgumentsBefore(TokenKind.Dot) is { Count: not 0 } arguments)
                    expression = new TypeExpression(new NamedTypeSyntax(type.Name, arguments, type.Position), type.Position);
            }
            else if (Match(TokenKind.Question))
            {
                expression = new PropagateExpression(expression, token.Position);
            }
            else if (Match(TokenKind.LeftParen))
            {
                expression = new InvokeExpression(expression, ParseArguments(), token.Position);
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
                    var indexes = new List<ExpressionSyntax> { start! };
                    while (Match(TokenKind.Comma))
                        indexes.Add(ParseExpression());
                    expression = new IndexExpression(expression, indexes, token.Position);
                }
                Expect(TokenKind.RightBracket, "Expected ']'.");
            }
            else
            {
                return expression;
            }
        }
    }

    /// <summary>
    /// Parses type arguments if the given token follows them. Otherwise the '&lt;' is a comparison,
    /// and this consumes nothing.
    /// </summary>
    private IReadOnlyList<TypeSyntax> TryParseTypeArgumentsBefore(TokenKind following)
    {
        var start = position;
        if (Current.Kind == TokenKind.Less && TryParseTypeArguments() is { } arguments && Current.Kind == following)
            return arguments;
        position = start;
        return [];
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
            else if (Match(TokenKind.Star))
            {
                type = new PointerTypeSyntax(type, type.Position);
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
        if (Match(TokenKind.Unchecked))
        {
            Expect(TokenKind.LeftParen, "Expected '(' after 'unchecked'.");
            var operand = ParseExpression();
            Expect(TokenKind.RightParen, "Expected ')'.");
            return new UncheckedExpression(operand, token.Position);
        }
        if (Match(TokenKind.SizeOf))
        {
            Expect(TokenKind.LeftParen, "Expected '(' after 'sizeof'.");
            var type = ParseType("Expected a type.");
            Expect(TokenKind.RightParen, "Expected ')' after the type.");
            return new SizeOfExpression(type, token.Position);
        }
        if (IsNumber(token.Kind))
        {
            RequireInRange(token);
            return ParseNumber();
        }
        if (Match(TokenKind.True))
            return new LiteralExpression(1, ScalarType.Bool, token.Position);
        if (Match(TokenKind.False))
            return new LiteralExpression(0, ScalarType.Bool, token.Position);

        if (Match(TokenKind.Identifier))
        {
            var typeArguments = TryParseTypeArgumentsBefore(TokenKind.LeftParen);
            if (Match(TokenKind.LeftParen))
                return new CallExpression(token.Text, typeArguments, ParseArguments(), token.Position);
            typeArguments = TryParseTypeArgumentsBefore(TokenKind.Dot);
            return typeArguments.Count == 0
                ? new NameExpression(token.Text, token.Position)
                : new TypeExpression(new NamedTypeSyntax(token.Text, typeArguments, token.Position), token.Position);
        }

        if (Match(TokenKind.String))
            return new StringExpression(token.Text, token.Position);
        if (Match(TokenKind.Float))
            return new LiteralExpression(token.IntegerValue, ScalarType.Float, token.Position);
        if (Match(TokenKind.Double))
            return new LiteralExpression(token.IntegerValue, ScalarType.Double, token.Position);
        if (Match(TokenKind.Character))
            return new LiteralExpression(token.IntegerValue, ScalarType.Char, token.Position);

        if (Match(TokenKind.LeftParen))
        {
            if (Match(TokenKind.RightParen))
                return new UnitExpression(token.Position);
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
        if (Match(TokenKind.Base))
            return new BaseExpression(token.Position);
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
