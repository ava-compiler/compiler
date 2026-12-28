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
    String,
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
    Void,
    Var,
    Return,
    If,
    Else,
    While,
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
}

internal sealed record Token(TokenKind Kind, string Text, int Position, ulong IntegerValue = 0);

internal static class Lexer
{
    /// <summary>Reads a string literal and returns its text with escapes replaced.</summary>
    private static string ReadString(string source, ref int position)
    {
        var start = position++;
        var text = new StringBuilder();
        while (position < source.Length && source[position] is not ('"' or '\n'))
        {
            var current = source[position++];
            if (current == '\\' && position < source.Length)
            {
                current = source[position++] switch
                {
                    'n' => '\n',
                    'r' => '\r',
                    't' => '\t',
                    '0' => '\0',
                    '"' => '"',
                    '\\' => '\\',
                    var escape => throw new CompilationException($"Unknown escape '\\{escape}'.", position - 2),
                };
            }
            text.Append(current);
        }
        if (position >= source.Length || source[position] != '"')
            throw new CompilationException("Unterminated string literal.", start);
        position++;
        return text.ToString();
    }

    public static IReadOnlyList<Token> Tokenize(string source)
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
                    "void" => TokenKind.Void,
                    "var" => TokenKind.Var,
                    "return" => TokenKind.Return,
                    "if" => TokenKind.If,
                    "else" => TokenKind.Else,
                    "while" => TokenKind.While,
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
                tokens.Add(new Token(kind, text, start));
                continue;
            }

            if (char.IsAsciiDigit(current))
            {
                var start = position++;
                while (position < source.Length && char.IsAsciiDigit(source[position]))
                    position++;
                var digits = source[start..position];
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
                if (!ulong.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ||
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
                tokens.Add(new Token(kind, source[start..position], start, value));
                continue;
            }

            if (current == '"')
            {
                var start = position;
                tokens.Add(new Token(TokenKind.String, ReadString(source, ref position), start));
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
                '+' => Single(TokenKind.Plus),
                '-' when position + 1 < source.Length && source[position + 1] == '>' => Double(TokenKind.ThinArrow),
                '-' => Single(TokenKind.Minus),
                '*' => Single(TokenKind.Star),
                '/' => Single(TokenKind.Slash),
                '%' => Single(TokenKind.Percent),
                '=' when position + 1 < source.Length && source[position + 1] == '>' => Double(TokenKind.Arrow),
                '=' => MatchNext('=') ? TokenKind.Equal : TokenKind.Assign,
                '!' => MatchNext('=') ? TokenKind.NotEqual : TokenKind.Bang,
                '<' => MatchNext('=') ? TokenKind.LessEqual : TokenKind.Less,
                '>' => MatchNext('=') ? TokenKind.GreaterEqual : TokenKind.Greater,
                '&' => MatchNext('&') ? TokenKind.AndAnd : TokenKind.End,
                '|' => MatchNext('|') ? TokenKind.OrOr : TokenKind.End,
                _ => TokenKind.End,
            };
            if (tokenKind == TokenKind.End)
                throw new CompilationException($"Unexpected character '{current}'.", startPosition);
            tokens.Add(new Token(tokenKind, source[startPosition..position], startPosition));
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

        tokens.Add(new Token(TokenKind.End, string.Empty, source.Length));
        return tokens;
    }
}
