using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Ava.Cli;

/// <summary>
/// Where a package comes from: a Git repository, and a folder in it after '//' if it is not at the top.
/// Different ways to write the same address become equal (D77).
/// </summary>
/// <param name="Repository">A URL without '.git' at the end.</param>
/// <param name="Folder">Empty for the top of the repository.</param>
public sealed partial record PackageAddress(string Repository, string Folder)
{
    public const string Explanation = "It must be the address of a Git repository without a password, as in \"https://github.com/bob/physics\". A package in a folder of it has '//' before the folder.";

    public string ShortName => Uri.UnescapeDataString((Folder.Length == 0 ? Repository : Folder).Split('/')[^1]);

    /// <summary>What the paths and tags of the package start with. Each package of a repository has versions of its own.</summary>
    public string Prefix => Folder.Length == 0 ? "" : $"{Folder}/";

    /// <summary>Whether others on the way could change what is downloaded.</summary>
    public bool IsOpen => Repository.StartsWith("http://", StringComparison.Ordinal) || Repository.StartsWith("git://", StringComparison.Ordinal);

    /// <summary>
    /// What to try with Git, in this order. Some servers insist on '.git'. The path of an SSH address can be
    /// meant from the home folder, which is how 'user@host:path' works.
    /// </summary>
    public IEnumerable<string> Urls
    {
        get
        {
            yield return Repository;
            yield return $"{Repository}.git";
            if (SshPattern().Match(Repository) is { Success: true } match)
            {
                yield return $"{match.Groups["host"].Value}/~{match.Groups["path"].Value}";
                yield return $"{match.Groups["host"].Value}/~{match.Groups["path"].Value}.git";
            }
        }
    }

    public static PackageAddress? Parse(string text)
    {
        if (text.StartsWith('/'))
            text = $"file://{text}";
        else if (!text.Contains("://", StringComparison.Ordinal))
            text = ShortSshPattern().Match(text) is { Success: true } match ? $"ssh://{match.Groups["host"].Value}/{match.Groups["path"].Value}"
                : text.Split('/')[0].Contains('.') ? $"https://{text}"
                : text;
        var parts = Pattern().Match(text);
        if (!parts.Success)
            return null;

        var scheme = parts.Groups["scheme"].Value.ToLowerInvariant();
        var user = parts.Groups["user"].Value;
        var host = parts.Groups["host"].Value.ToLowerInvariant();
        var port = parts.Groups["port"].Value.TrimStart('0');
        if (scheme == "file" ? host is not ("" or "localhost") || user.Length + port.Length != 0 : host.Length == 0)
            return null;
        if (scheme == "file")
            host = "";
        if ((scheme, port) is ("https", "443") or ("http", "80") or ("ssh", "22") or ("git", "9418"))
            port = "";

        // For the web, a name only says who signs in, which can differ for everyone who uses the package.
        if (scheme != "ssh")
            user = "";
        var path = parts.Groups["path"].Value;
        var separator = path.IndexOf("//", StringComparison.Ordinal);
        var folder = separator < 0 ? "" : path[(separator + 2)..].TrimEnd('/');
        path = (separator < 0 ? path : path[..separator]).TrimEnd('/');
        if (path.EndsWith(".git", StringComparison.Ordinal) && !path.EndsWith("/.git", StringComparison.Ordinal))
            path = path[..^4];
        if (path.Length == 0 || (separator >= 0 && folder.Length == 0) ||
            Split(path[1..]) is not { } names || Split(folder) is not { } folders)
            return null;
        return new PackageAddress(
            $"{scheme}://{(user.Length == 0 ? "" : $"{user}@")}{host}{(port.Length == 0 ? "" : $":{port}")}/{string.Join('/', names.Select(Escape))}",
            string.Join('/', folders));

        static string[]? Split(string path)
        {
            if (path.Length == 0)
                return [];
            var names = path.Split('/').Select(Uri.UnescapeDataString).ToArray();
            return names.All(name => name is not ("" or "." or "..") && !name.Any(character => char.IsControl(character) || char.IsSurrogate(character) || character is '/' or '\\' or '"' or '\uFFFD')) ? names : null;
        }
    }

    public override string ToString() => Folder.Length == 0 ? Repository : $"{Repository}//{string.Join('/', Folder.Split('/').Select(Escape))}";

    /// <summary>Escapes everything that a URL's path cannot contain, and nothing else, so that equal names look the same.</summary>
    private static string Escape(string name)
    {
        var result = new StringBuilder();
        foreach (var value in Encoding.UTF8.GetBytes(name))
        {
            if (char.IsAsciiLetterOrDigit((char)value) || "-._~!$&'()*+,;=:@".Contains((char)value, StringComparison.Ordinal))
                result.Append((char)value);
            else
                result.Append(CultureInfo.InvariantCulture, $"%{value:X2}");
        }
        return result.ToString();
    }

    // A number after a host without a user is a port of a web address. Neither a user nor a host can start with '-', which SSH would take for an option.
    [GeneratedRegex(@"\A(?<host>(\w[\w.+-]*@)?([a-zA-Z0-9][\w.-]*|\[[0-9a-fA-F:.]+\])):(?<path>(?!(?<!@.*)[0-9]+/)[^/:].*)\z", RegexOptions.CultureInvariant)]
    private static partial Regex ShortSshPattern();

    [GeneratedRegex(@"\A(?<scheme>[a-zA-Z]+)(?<=\A(https?|ssh|git|file))://((?<user>\w[\w.+%-]*)@)?(?<host>([a-zA-Z0-9][\w.-]*|\[[0-9a-fA-F:.]+\])?)(:(?<port>[0-9]{1,5}))?(?<path>/[^?#\n\r]*)\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();

    [GeneratedRegex(@"\A(?<host>ssh://[^/]+)(?<path>/[^~].*)\z")]
    private static partial Regex SshPattern();
}
