using System.Text;
using System.Text.Json;

namespace Ava.Cli;

/// <summary>Changes the dependencies in the text of a project file, and leaves its comments and layout as they are.</summary>
public static class ProjectEditor
{
    private const string Dependencies = "dependencies";

    /// <summary>A name and its value. The offsets count bytes.</summary>
    private sealed record Property(string Name, int Start, int ValueStart, int End);

    /// <summary>What an object contains. Commas are those outside comments.</summary>
    private sealed record Item(int Start, int End, IReadOnlyList<Property> Properties, IReadOnlyList<int> Commas);

    /// <summary>Adds a dependency, or changes the version of one that is there.</summary>
    /// <param name="range">Can be written as it is, without escaping.</param>
    public static string Set(string text, PackageAddress address, string range)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        var root = Read(bytes, FindRoot(bytes));
        if (root.Properties.FirstOrDefault(property => property.Name == Dependencies) is not { } property)
            return Append(text, bytes, root, (newLine, step) => $"\"{Dependencies}\": {{{newLine}{step}\"{address}\": \"{range}\"{newLine}}}");
        var dependencies = Read(bytes, property.ValueStart);
        return Find(dependencies, address) is { } old
            ? Splice(bytes, old.ValueStart, old.End, $"\"{range}\"")
            : Append(text, bytes, dependencies, (_, _) => $"\"{address}\": \"{range}\"");
    }

    public static string Remove(string text, PackageAddress address)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        var root = Read(bytes, FindRoot(bytes));
        var dependencies = Read(bytes, root.Properties.First(property => property.Name == Dependencies).ValueStart);
        var property = Find(dependencies, address)!;
        var index = dependencies.Properties.ToList().IndexOf(property);
        var (start, end) = (property.Start, property.End);
        if (index < dependencies.Commas.Count)
        {
            // Only what is before the comma can be a comment about this one.
            end = dependencies.Commas[index] + 1;
        }
        else if (index > 0)
        {
            var comma = dependencies.Commas[index - 1];
            bytes = [.. bytes[..comma], .. bytes[(comma + 1)..]];
            (start, end) = (start - 1, end - 1);
        }

        // If nothing else is on the line, it goes too.
        var lineStart = start;
        while (lineStart > 0 && bytes[lineStart - 1] is (byte)' ' or (byte)'\t')
            lineStart--;
        var lineEnd = end;
        while (lineEnd < bytes.Length && bytes[lineEnd] is (byte)' ' or (byte)'\t' or (byte)'\r')
            lineEnd++;
        if (lineStart > 0 && bytes[lineStart - 1] == '\n' && lineEnd < bytes.Length && bytes[lineEnd] == '\n')
            (start, end) = (lineStart, lineEnd + 1);
        return Splice(bytes, start, end, "");
    }

    private static Property? Find(Item dependencies, PackageAddress address) =>
        dependencies.Properties.FirstOrDefault(property => PackageAddress.Parse(property.Name) == address);

    /// <summary>Adds a property at the end of an object.</summary>
    /// <param name="write">Gets what starts a new line beside the property, and what one level is indented by. Both are empty if the object is on one line.</param>
    private static string Append(string text, byte[] bytes, Item item, Func<string, string, string> write)
    {
        // Between the last value and the brace, there may be a comma and comments.
        if (item.Properties is [.., var last] && item.Commas.Count < item.Properties.Count)
        {
            bytes = Encoding.UTF8.GetBytes(Splice(bytes, last.End, last.End, ","));
            item = item with { End = item.End + 1 };
        }
        var newLine = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var lineStart = Array.LastIndexOf(bytes, (byte)'\n', item.End) + 1;
        var before = Encoding.UTF8.GetString(bytes[lineStart..item.End]);
        if (string.IsNullOrWhiteSpace(before) && lineStart > item.Start)
        {
            var step = "  ";
            if (item.Properties is [.., var neighbor])
            {
                var place = Encoding.UTF8.GetString(bytes[(Array.LastIndexOf(bytes, (byte)'\n', neighbor.Start) + 1)..neighbor.Start]);
                if (string.IsNullOrWhiteSpace(place) && place.Length > before.Length && place.StartsWith(before, StringComparison.Ordinal))
                    step = place[before.Length..];
            }
            return Splice(bytes, lineStart, item.End, $"{before}{step}{write($"{newLine}{before}{step}", step)}{newLine}{before}");
        }
        if (item.Properties.Count == 0)
        {
            var line = Encoding.UTF8.GetString(bytes[lineStart..item.Start]);
            var indent = line[..^line.TrimStart(' ', '\t').Length];
            return Splice(bytes, item.End, item.End, $"{newLine}{indent}  {write($"{newLine}{indent}  ", "  ")}{newLine}{indent}");
        }
        var end = item.End;
        while (bytes[end - 1] == ' ')
            end--;
        return Splice(bytes, end, end, $" {write("", "")}");
    }

    private static string Splice(byte[] bytes, int start, int end, string text) =>
        Encoding.UTF8.GetString([.. bytes[..start], .. Encoding.UTF8.GetBytes(text), .. bytes[end..]]);

    private static int FindRoot(byte[] bytes)
    {
        var reader = CreateReader(bytes);
        while (reader.Read() && reader.TokenType == JsonTokenType.Comment)
        {
        }
        return (int)reader.TokenStartIndex;
    }

    /// <summary>Finds the parts of the object that starts at an offset.</summary>
    private static Item Read(byte[] bytes, int start)
    {
        var reader = CreateReader(bytes);
        while (reader.Read() && reader.TokenStartIndex != start)
        {
        }
        var depth = reader.CurrentDepth;
        var properties = new List<Property>();
        var commas = new List<int>();
        var end = (int)reader.BytesConsumed;
        while (reader.Read())
        {
            // Between tokens, there are only spaces, commas, and colons.
            var isOutside = reader.CurrentDepth == depth || (reader.CurrentDepth == depth + 1 && reader.TokenType is JsonTokenType.PropertyName or JsonTokenType.Comment);
            if (isOutside && Array.IndexOf(bytes, (byte)',', end, (int)reader.TokenStartIndex - end) is >= 0 and var comma)
                commas.Add(comma);
            end = (int)reader.BytesConsumed;
            if (reader.CurrentDepth == depth)
                return new Item(start, (int)reader.TokenStartIndex, properties, commas);
            if (reader.TokenType != JsonTokenType.PropertyName || reader.CurrentDepth != depth + 1)
                continue;
            var (name, nameStart) = (reader.GetString()!, (int)reader.TokenStartIndex);
            do
            {
                reader.Read();
            }
            while (reader.TokenType == JsonTokenType.Comment);
            var valueStart = (int)reader.TokenStartIndex;
            reader.Skip();
            end = (int)reader.BytesConsumed;
            properties.Add(new Property(name, nameStart, valueStart, end));
        }
        throw new InvalidOperationException("The object does not end.");
    }

    private static Utf8JsonReader CreateReader(byte[] bytes) =>
        new(bytes, new JsonReaderOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Allow });
}
