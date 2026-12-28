using System.Globalization;

namespace Ava.Compiler;

/// <summary>
/// Finds out whether patterns match every value of a type. Values are split by how patterns can tell
/// them apart: null or not, by the case of a union, by enum member, and by ranges of numbers.
/// </summary>
internal static class SwitchCoverage
{
    /// <summary>What a pattern certainly matches.</summary>
    private abstract record Cover;

    private sealed record Everything : Cover;

    /// <summary>Some values, but which ones is not known here, such as those of a derived class.</summary>
    private sealed record Something : Cover;

    private sealed record Null : Cover;

    private sealed record NotNull(Cover Value) : Cover;

    private sealed record Case(UnionCase Name, Cover? Payload) : Cover;

    private sealed record Tuple(IReadOnlyList<Cover> Elements) : Cover;

    private sealed record Range(Int128 Minimum, Int128 Maximum) : Cover;

    private static readonly Cover Any = new Everything();

    /// <summary>Describes a value that no pattern matches, or returns null if there is none.</summary>
    public static string? FindMissing(IEnumerable<HirPattern> patterns, AvaType type) =>
        FindUncovered(patterns.SelectMany(pattern => Convert(pattern, type)).Select(cover => new[] { cover }).ToArray(), [Any], [type])?[0];

    /// <summary>Whether the earlier patterns match everything that this one does.</summary>
    public static bool IsRedundant(IReadOnlyList<HirPattern> earlier, HirPattern pattern, AvaType type)
    {
        var rows = earlier.SelectMany(other => Convert(other, type)).Select(cover => new[] { cover }).ToArray();
        return Convert(pattern, type).All(cover => FindUncovered(rows, [cover], [type]) is null) ||
            (TargetOf(pattern) is { } target && earlier.Any(other =>
                other is HirTypePattern { TargetType: var covered } &&
                (target.SelfAndBases().Contains(covered) || target.FindInterfaces().Contains(covered))));
    }

    private static AvaType? TargetOf(HirPattern pattern) => pattern switch
    {
        HirTypePattern type => type.TargetType,
        HirMembersPattern members => TargetOf(members.Head),
        _ => null,
    };

    /// <summary>Returns covers that together match what the pattern does. Only '!=' would need several.</summary>
    private static IEnumerable<Cover> Convert(HirPattern pattern, AvaType type)
    {
        // Once null is handled, later patterns are for the type without null.
        if (type is NullableType nullable)
        {
            switch (pattern)
            {
                case HirNullPattern { IsNull: true }:
                    return [new Null()];
                case HirNullPattern:
                    return [new NotNull(Any)];
                case HirTypePattern { TargetType: var target } when target == nullable.Element:
                    return [new NotNull(Any)];
                case HirMembersPattern members when !members.Members.All(member => IsEverything(member.Pattern, member.Value.Type)):
                    return [new NotNull(new Something())];
                case HirMembersPattern members:
                    return Convert(members.Head, type);
                case HirAnyPattern:
                    return [Any];
                default:
                    return [new NotNull(new Something())];
            }
        }
        switch (pattern)
        {
            case HirAnyPattern:
                return [Any];
            case HirCasePattern { Payload: null } variant:
                return [new Case(variant.Case, null)];
            case HirCasePattern { Payload: { } payload } variant:
                return Convert(payload, variant.UnionType.PayloadOf(variant.Case)!.Type).Select(cover => new Case(variant.Case, cover));
            case HirTuplePattern tuple:
            {
                IEnumerable<Cover[]> rows = [[]];
                foreach (var (element, elementType) in tuple.Elements.Zip(tuple.TupleType.Elements))
                    rows = rows.SelectMany(row => Convert(element, elementType).Select(cover => (Cover[])[.. row, cover])).ToArray();
                return rows.Select(row => new Tuple(row));
            }
            case HirMembersPattern members:
                return members.Members.All(member => IsEverything(member.Pattern, member.Value.Type)) ? Convert(members.Head, type) : [new Something()];
            case HirComparePattern { Number: { } value } when type is EnumType:
                return [new Range(value, value)];
            case HirComparePattern { Number: { } number } compare:
            {
                var (minimum, maximum) = DomainOf(type);
                var range = compare.Operator switch
                {
                    HirBinaryOperator.Equal => new Range(number, number),
                    HirBinaryOperator.Less => new Range(minimum, number - 1),
                    HirBinaryOperator.LessEqual => new Range(minimum, number),
                    HirBinaryOperator.Greater => new Range(number + 1, maximum),
                    _ => new Range(number, maximum),
                };
                return range.Minimum > range.Maximum ? [] : [range];
            }
            default:
                return [new Something()];
        }
    }

    private static bool IsEverything(HirPattern pattern, AvaType type) => Convert(pattern, type).Any(cover => cover is Everything);

    private static (Int128 Minimum, Int128 Maximum) DomainOf(AvaType type) =>
        type == AvaType.Bool ? (0, 1) : type.Primitive!.Value.IntegerRange();

    /// <summary>
    /// Finds values, one for each type, that match the wanted covers but none of the rows. Returns null
    /// if there are none, and otherwise describes the values.
    /// </summary>
    private static string[]? FindUncovered(IReadOnlyList<Cover[]> rows, Cover[] wanted, AvaType[] types)
    {
        rows = rows.Where(row => !row.Any(cover => cover is Something)).ToArray();

        // Without this, and the next check, the work would double with every element of a large tuple.
        if (rows.Any(row => row.All(cover => cover is Everything)))
            return null;
        if (types.Length == 0)
            return [];

        // Whatever an unknown part of the values is, it is covered if everything is.
        var first = wanted[0] is Something ? Any : wanted[0];
        if (first is Everything && rows.Count != 0 && rows.All(row => row[0] is Everything))
        {
            var others = FindUncovered(rows.Select(row => row[1..]).ToArray(), wanted[1..], types[1..]);
            return others is null ? null : ["_", .. others];
        }
        switch (types[0])
        {
            case NullableType nullable:
                return Split(cover => cover is Null ? [] : null, [], _ => "null")
                    ?? Split(cover => cover is NotNull notNull ? [notNull.Value] : null, [nullable.Element], parts => parts[0]);
            case UnionType union:
                return union.Definition.Cases.OrderBy(item => item.Tag).Select(item => Split(
                    cover => cover is Case match && match.Name == item ? TakeApart(match.Payload, item.ParameterTypes.Count) : null,
                    union.Substitution().Apply(item.ParameterTypes),
                    parts => item.Describe(parts))).FirstOrDefault(result => result is not null);
            case TupleType tuple:
                return Split(
                    cover => cover is Tuple match ? [.. match.Elements] : null,
                    [.. tuple.Elements],
                    parts => $"({string.Join(", ", parts)})");
            case EnumType type:
                return type.Members.Select(member => Split(
                    cover => cover is Range range && range.Minimum == member.Value ? [] : null,
                    [],
                    _ => $"{type}.{member.Name}")).FirstOrDefault(result => result is not null);
            case { Primitive: not null, IsFloat: false } type:
            {
                var (minimum, maximum) = DomainOf(type);
                var ranges = rows.Select(row => row[0]).Append(first).OfType<Range>().ToArray();
                var starts = ranges.SelectMany(range => new[] { range.Minimum, range.Maximum + 1 })
                    .Append(minimum)
                    .Append(0)
                    .Where(start => start <= maximum && !(type == AvaType.Char && start >= 0xD800 && start < 0xE000))
                    .Distinct()
                    .OrderBy(start => start != 0)
                    .ThenBy(start => start < 0)
                    .ThenBy(start => start);
                return starts.Select(start => Split(
                    cover => cover is Range range && range.Minimum <= start && start <= range.Maximum ? [] : null,
                    [],
                    _ => type == AvaType.Bool ? start == 0 ? "false" : "true"
                        : type == AvaType.Char ? DescribeCharacter((int)start)
                        : start.ToString(CultureInfo.InvariantCulture)))
                    .FirstOrDefault(result => result is not null);
            }
            default:
                return Split(_ => null, [], _ => "_");
        }

        static string DescribeCharacter(int code) =>
            code is >= ' ' and <= '~' and not '\'' and not '\\' ? $"'{(char)code}'" : "'\\u{" + code.ToString("X", CultureInfo.InvariantCulture) + "}'";

        // What a case requires of its values, which are a tuple if there are several.
        static Cover[] TakeApart(Cover? payload, int count) => payload switch
        {
            null => [],
            Tuple tuple when count > 1 => [.. tuple.Elements],
            _ => Enumerable.Repeat(payload, count).ToArray(),
        };

        // Considers the values made in one way. 'Take apart' returns what a cover requires of their parts,
        // or null if it does not match such values.
        string[]? Split(Func<Cover, Cover[]?> takeApart, AvaType[] partTypes, Func<string[], string> describe)
        {
            Cover[]? Expand(Cover cover) => cover is Everything ? partTypes.Select(_ => Any).ToArray() : takeApart(cover);
            if (Expand(first) is not { } wantedParts)
                return null;
            var remaining = rows
                .Select(row => (Parts: Expand(row[0]), Others: row[1..]))
                .Where(row => row.Parts is not null)
                .Select(row => (Cover[])[.. row.Parts!, .. row.Others])
                .ToArray();
            var result = FindUncovered(remaining, [.. wantedParts, .. wanted[1..]], [.. partTypes, .. types[1..]]);
            return result is null ? null : [describe(result[..partTypes.Length]), .. result[partTypes.Length..]];
        }
    }
}
