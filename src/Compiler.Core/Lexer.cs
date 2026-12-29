using System.Buffers;
using System.Globalization;
using System.Text;

namespace Ava.Compiler;

internal enum TokenKind
{
    End,
    Identifier,
    Integer,
    UIntInteger,
    LongInteger,
    ULongInteger,
    Float,
    Double,
    String,
    Character,
    Class,
    Static,
    Struct,
    Interface,
    Enum,
    Is,
    New,
    Public,
    Private,
    Internal,
    Readonly,
    This,
    Arrow,
    ThinArrow,
    Abstract,
    Base,
    Override,
    Protected,
    Sealed,
    Switch,
    Using,
    Virtual,
    Extern,
    Unsafe,
    Async,
    Await,
    Null,
    SByte,
    Byte,
    Short,
    UShort,
    Int,
    UInt,
    Long,
    ULong,
    Bool,
    Char,
    FloatType,
    DoubleType,
    Void,
    Var,
    Return,
    If,
    Else,
    While,
    For,
    Foreach,
    Break,
    Continue,
    Panic,
    Fixed,
    Unchecked,
    SizeOf,
    True,
    False,
    LeftBrace,
    RightBrace,
    LeftParen,
    RightParen,
    LeftBracket,
    RightBracket,
    Dot,
    DotDot,
    Question,
    Colon,
    Comma,
    Semicolon,
    Assign,
    Plus,
    Minus,
    Star,
    Slash,
    Percent,
    Bang,
    Equal,
    NotEqual,
    Less,
    LessEqual,
    Greater,
    GreaterEqual,
    AndAnd,
    OrOr,
    And,
    Or,
    Caret,
    Tilde,
    ShiftLeft,
    PlusPlus,
    MinusMinus,
    PlusAssign,
    MinusAssign,
    StarAssign,
    SlashAssign,
    PercentAssign,
    AndAssign,
    OrAssign,
    CaretAssign,
    ShiftLeftAssign,
}

internal sealed record Token(TokenKind Kind, string Text, int Position, ulong IntegerValue = 0);

internal static class Lexer
{
    /// <summary>The operators as text, by their kinds, so that not every one in a program needs a text of its own.</summary>
    private static readonly string?[] texts = new string?[(int)TokenKind.ShiftLeftAssign + 1];

    /// <summary>Reads a string literal and returns its text with escapes replaced.</summary>
    private static string ReadString(string source, ref int position)
    {
        var start = position++;
        var text = new StringBuilder();
        while (position < source.Length && source[position] is not ('"' or '\n'))
        {
            var current = source[position++];
            if (current == '\\' && position < source.Length)
                text.Append(ReadEscape(source, ref position).ToString());
            else
                text.Append(current);
        }
        if (position >= source.Length || source[position] != '"')
            throw new CompilationException("Unterminated string literal.", start);
        position++;
        return text.ToString();
    }

    /// <summary>Reads what follows a backslash.</summary>
    private static Rune ReadEscape(string source, ref int position)
    {
        var start = position - 1;
        switch (source[position++])
        {
            case 'n':
                return new Rune('\n');
            case 'r':
                return new Rune('\r');
            case 't':
                return new Rune('\t');
            case '0':
                return new Rune('\0');
            case '"':
                return new Rune('"');
            case '\'':
                return new Rune('\'');
            case '\\':
                return new Rune('\\');
            case 'u':
            {
                var end = position < source.Length && source[position] == '{' ? source.IndexOf('}', position) : -1;
                if (end < 0 || end - position is < 2 or > 7 ||
                    !int.TryParse(source.AsSpan(position + 1, end - position - 1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var code) ||
                    !Rune.IsValid(code))
                    throw new CompilationException("'\\u' needs the number of a character, as in '\\u{1F600}'.", start);
                position = end + 1;
                return new Rune(code);
            }
            default:
                throw new CompilationException($"Unknown escape '\\{source[position - 1]}'.", start);
        }
    }

    /// <summary>Reads a character literal and returns its number.</summary>
    private static Rune ReadCharacter(string source, ref int position)
    {
        var start = position++;
        Rune result;
        if (position < source.Length && source[position] == '\\' && position + 1 < source.Length)
        {
            position++;
            result = ReadEscape(source, ref position);
        }
        else
        {
            if (Rune.DecodeFromUtf16(source.AsSpan(position), out result, out var length) != OperationStatus.Done || result.Value is '\'' or '\n')
                throw new CompilationException("A character literal needs one character, as in 'a'.", start);
            position += length;
        }
        if (position >= source.Length || source[position] != '\'')
            throw new CompilationException("A character literal needs one character, as in 'a'. Text is written in double quotes.", start);
        position++;
        return result;
    }

    /// <summary>
    /// Reads the rest of a number that has a point with digits after it, an exponent, or the suffix 'f' or 'd'.
    /// Returns null, consuming nothing, if it has none of these.
    /// </summary>
    private static Token? TryReadFloat(string source, int start, ref int position)
    {
        var end = position;
        if (At(end) == '.' && char.IsAsciiDigit(At(end + 1)))
            end = SkipDigits(end + 1);
        if (At(end) is 'e' or 'E')
        {
            var exponent = At(end + 1) is '+' or '-' ? end + 2 : end + 1;
            if (!char.IsAsciiDigit(At(exponent)))
                throw new CompilationException("The exponent of a number needs digits, as in '1e9'.", start);
            end = SkipDigits(exponent);
        }
        var isFloat = At(end) is 'f' or 'F';
        var hasSuffix = isFloat || At(end) is 'd' or 'D';
        if (end == position && !hasSuffix)
            return null;

        var text = source[start..end];
        if (text.EndsWith('_') || text.Contains("_.", StringComparison.Ordinal))
            throw new CompilationException($"'{text}' is not a number.", start);
        text = text.Replace("_", "");
        position = hasSuffix ? end + 1 : end;
        var isInfinite = isFloat
            ? float.IsInfinity(float.Parse(text, CultureInfo.InvariantCulture))
            : double.IsInfinity(double.Parse(text, CultureInfo.InvariantCulture));
        if (isInfinite)
            throw new CompilationException($"The number is too large for '{(isFloat ? "float" : "double")}'.", start);
        var bits = isFloat
            ? BitConverter.SingleToUInt32Bits(float.Parse(text, CultureInfo.InvariantCulture))
            : BitConverter.DoubleToUInt64Bits(double.Parse(text, CultureInfo.InvariantCulture));
        return new Token(isFloat ? TokenKind.Float : TokenKind.Double, source[start..position], start, bits);

        char At(int index) => index < source.Length ? source[index] : '\0';

        int SkipDigits(int index)
        {
            while (char.IsAsciiDigit(At(index)) || At(index) == '_')
                index++;
            return index;
        }
    }

    /// <param name="offset">What to add to the positions of the tokens. Errors have positions without it.</param>
    public static IReadOnlyList<Token> Tokenize(string source, int offset = 0)
    {
        var tokens = new List<Token>();
        var position = 0;

        while (position < source.Length)
        {
            var current = source[position];
            if (char.IsWhiteSpace(current))
            {
                position++;
                continue;
            }

            if (current == '/' && position + 1 < source.Length && source[position + 1] == '/')
            {
                position += 2;
                while (position < source.Length && source[position] != '\n')
                    position++;
                continue;
            }

            if (current == '/' && position + 1 < source.Length && source[position + 1] == '*')
            {
                var start = position;
                position += 2;
                while (position + 1 < source.Length && (source[position] != '*' || source[position + 1] != '/'))
                    position++;
                if (position + 1 >= source.Length)
                    throw new CompilationException("Unterminated block comment.", start);
                position += 2;
                continue;
            }

            if (char.IsAsciiLetter(current) || current == '_')
            {
                var start = position++;
                while (position < source.Length && (char.IsAsciiLetterOrDigit(source[position]) || source[position] == '_'))
                    position++;
                var text = source[start..position];
                var kind = text switch
                {
                    "class" => TokenKind.Class,
                    "static" => TokenKind.Static,
                    "struct" => TokenKind.Struct,
                    "interface" => TokenKind.Interface,
                    "enum" => TokenKind.Enum,
                    "is" => TokenKind.Is,
                    "new" => TokenKind.New,
                    "public" => TokenKind.Public,
                    "private" => TokenKind.Private,
                    "internal" => TokenKind.Internal,
                    "readonly" => TokenKind.Readonly,
                    "this" => TokenKind.This,
                    "abstract" => TokenKind.Abstract,
                    "base" => TokenKind.Base,
                    "override" => TokenKind.Override,
                    "protected" => TokenKind.Protected,
                    "sealed" => TokenKind.Sealed,
                    "switch" => TokenKind.Switch,
                    "using" => TokenKind.Using,
                    "virtual" => TokenKind.Virtual,
                    "extern" => TokenKind.Extern,
                    "unsafe" => TokenKind.Unsafe,
                    "async" => TokenKind.Async,
                    "await" => TokenKind.Await,
                    "null" => TokenKind.Null,
                    "sbyte" => TokenKind.SByte,
                    "byte" => TokenKind.Byte,
                    "short" => TokenKind.Short,
                    "ushort" => TokenKind.UShort,
                    "int" => TokenKind.Int,
                    "uint" => TokenKind.UInt,
                    "long" => TokenKind.Long,
                    "ulong" => TokenKind.ULong,
                    "bool" => TokenKind.Bool,
                    "char" => TokenKind.Char,
                    "float" => TokenKind.FloatType,
                    "double" => TokenKind.DoubleType,
                    "void" => TokenKind.Void,
                    "var" => TokenKind.Var,
                    "return" => TokenKind.Return,
                    "if" => TokenKind.If,
                    "else" => TokenKind.Else,
                    "while" => TokenKind.While,
                    "for" => TokenKind.For,
                    "foreach" => TokenKind.Foreach,
                    "break" => TokenKind.Break,
                    "continue" => TokenKind.Continue,
                    "panic" => TokenKind.Panic,
                    "fixed" => TokenKind.Fixed,
                    "unchecked" => TokenKind.Unchecked,
                    "sizeof" => TokenKind.SizeOf,
                    "true" => TokenKind.True,
                    "false" => TokenKind.False,
                    _ => TokenKind.Identifier,
                };
                Add(kind, text, start);
                continue;
            }

            if (char.IsAsciiDigit(current))
            {
                var start = position++;
                var numberBase = 10;
                if (current == '0' && position < source.Length && source[position] is 'x' or 'X' or 'b' or 'B')
                    numberBase = source[position++] is 'x' or 'X' ? 16 : 2;
                while (position < source.Length && (source[position] == '_' ||
                    (numberBase == 16 ? char.IsAsciiHexDigit(source[position]) : char.IsAsciiDigit(source[position]))))
                    position++;
                var digits = source[(numberBase == 10 ? start : start + 2)..position].Replace("_", "");
                if (digits.Length == 0 || source[position - 1] == '_' || (numberBase == 2 && digits.Any(digit => digit > '1')))
                    throw new CompilationException($"'{source[start..position]}' is not a number.", start);
                if (numberBase == 10 && TryReadFloat(source, start, ref position) is { } number)
                {
                    Add(number.Kind, number.Text, number.Position, number.IntegerValue);
                    continue;
                }
                var suffixStart = position;
                while (position < source.Length &&
                       position - suffixStart < 2 &&
                       source[position] is 'U' or 'u' or 'L' or 'l')
                {
                    position++;
                }
                var suffix = source[suffixStart..position].ToUpperInvariant();
                var kind = suffix switch
                {
                    "" => TokenKind.Integer,
                    "U" => TokenKind.UIntInteger,
                    "L" => TokenKind.LongInteger,
                    "UL" or "LU" => TokenKind.ULongInteger,
                    _ => TokenKind.End,
                };
                if (kind == TokenKind.End)
                    throw new CompilationException($"Invalid numeric suffix '{suffix}'.", suffixStart);

                // The parser rejects the largest of these if there is no minus sign before it.
                var style = numberBase switch
                {
                    10 => NumberStyles.None,
                    16 => NumberStyles.AllowHexSpecifier,
                    _ => NumberStyles.AllowBinarySpecifier,
                };
                if (!ulong.TryParse(digits, style, CultureInfo.InvariantCulture, out var value) ||
                    (kind == TokenKind.Integer && value > (ulong)int.MaxValue + 1) ||
                    (kind == TokenKind.UIntInteger && value > uint.MaxValue) ||
                    (kind == TokenKind.LongInteger && value > (ulong)long.MaxValue + 1))
                {
                    var range = kind switch
                    {
                        TokenKind.Integer => "signed 32-bit",
                        TokenKind.UIntInteger => "unsigned 32-bit",
                        TokenKind.LongInteger => "signed 64-bit",
                        _ => "unsigned 64-bit",
                    };
                    throw new CompilationException($"Numeric literal is outside the {range} range.", start);
                }
                Add(kind, source[start..position], start, value);
                continue;
            }

            if (current == '"')
            {
                var start = position;
                Add(TokenKind.String, ReadString(source, ref position), start);
                continue;
            }

            if (current == '\'')
            {
                var start = position;
                var value = (ulong)ReadCharacter(source, ref position).Value;
                Add(TokenKind.Character, source[start..position], start, value);
                continue;
            }

            var startPosition = position;
            var tokenKind = current switch
            {
                '{' => Single(TokenKind.LeftBrace),
                '}' => Single(TokenKind.RightBrace),
                '(' => Single(TokenKind.LeftParen),
                ')' => Single(TokenKind.RightParen),
                '[' => Single(TokenKind.LeftBracket),
                ']' => Single(TokenKind.RightBracket),
                '?' => Single(TokenKind.Question),
                ':' => Single(TokenKind.Colon),
                '.' => MatchNext('.') ? TokenKind.DotDot : TokenKind.Dot,
                ',' => Single(TokenKind.Comma),
                ';' => Single(TokenKind.Semicolon),
                '+' when Follows("+") => Double(TokenKind.PlusPlus),
                '+' => MatchNext('=') ? TokenKind.PlusAssign : TokenKind.Plus,
                '-' when Follows("-") => Double(TokenKind.MinusMinus),
                '-' when position + 1 < source.Length && source[position + 1] == '>' => Double(TokenKind.ThinArrow),
                '-' => MatchNext('=') ? TokenKind.MinusAssign : TokenKind.Minus,
                '*' => MatchNext('=') ? TokenKind.StarAssign : TokenKind.Star,
                '/' => MatchNext('=') ? TokenKind.SlashAssign : TokenKind.Slash,
                '%' => MatchNext('=') ? TokenKind.PercentAssign : TokenKind.Percent,
                '^' => MatchNext('=') ? TokenKind.CaretAssign : TokenKind.Caret,
                '~' => Single(TokenKind.Tilde),
                '=' when position + 1 < source.Length && source[position + 1] == '>' => Double(TokenKind.Arrow),
                '=' => MatchNext('=') ? TokenKind.Equal : TokenKind.Assign,
                '!' => MatchNext('=') ? TokenKind.NotEqual : TokenKind.Bang,
                '<' when Follows("<=") => Triple(TokenKind.ShiftLeftAssign),
                '<' when Follows("<") => Double(TokenKind.ShiftLeft),

                // Two '>' in a row can also end two lists of type arguments, so the parser finds shifts to the right.
                '<' => MatchNext('=') ? TokenKind.LessEqual : TokenKind.Less,
                '>' => MatchNext('=') ? TokenKind.GreaterEqual : TokenKind.Greater,
                '&' when Follows("&") => Double(TokenKind.AndAnd),
                '&' => MatchNext('=') ? TokenKind.AndAssign : TokenKind.And,
                '|' when Follows("|") => Double(TokenKind.OrOr),
                '|' => MatchNext('=') ? TokenKind.OrAssign : TokenKind.Or,
                _ => TokenKind.End,
            };
            if (tokenKind == TokenKind.End)
                throw new CompilationException($"Unexpected character '{current}'.", startPosition);
            Add(tokenKind, texts[(int)tokenKind] ??= source[startPosition..position], startPosition);
            continue;

            TokenKind Single(TokenKind singleKind)
            {
                position++;
                return singleKind;
            }

            TokenKind Double(TokenKind doubleKind)
            {
                position += 2;
                return doubleKind;
            }

            TokenKind Triple(TokenKind tripleKind)
            {
                position += 3;
                return tripleKind;
            }

            bool Follows(string expected) => string.CompareOrdinal(source, position + 1, expected, 0, expected.Length) == 0;

            bool MatchNext(char expected)
            {
                if (position + 1 < source.Length && source[position + 1] == expected)
                {
                    position += 2;
                    return true;
                }
                position++;
                return false;
            }
        }

        Add(TokenKind.End, string.Empty, source.Length);
        return tokens;

        void Add(TokenKind kind, string text, int position, ulong value = 0) => tokens.Add(new Token(kind, text, offset + position, value));
    }
}
