using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace Ava.Compiler;

/// <summary>
/// The files that come with the compiler: the library, the C runtime, and the script for GDB.
///
/// They are next to the compiler when it was built from the repository. A release is a single file that contains them
/// (D274). Other programs must read them too, so it writes them to a folder of the user when it runs for the first time.
/// </summary>
public static class Installation
{
    /// <summary>What the names of the files in the program start with.</summary>
    private const string Prefix = "installed/";

    private static readonly Lazy<string> folder = new(() => FindFiles(Assembly.GetEntryAssembly()) is { Count: not 0 } files ? Unpack(files, FindHome()) : AppContext.BaseDirectory);

    /// <summary>Has the folders 'library' and 'runtime'.</summary>
    public static string Folder => folder.Value;

    /// <summary>The folder '.ava' of the user.</summary>
    public static string FindHome() =>
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify) is { Length: not 0 } home
            ? Path.Combine(home, ".ava")
            : throw new IOException("HOME is not set, so there is no place for Ava's files.");

    private static List<(string Path, byte[] Content)> FindFiles(Assembly? assembly)
    {
        var files = new List<(string, byte[])>();
        foreach (var name in (assembly?.GetManifestResourceNames() ?? []).Where(name => name.StartsWith(Prefix, StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            using var stream = assembly!.GetManifestResourceStream(name)!;
            var content = new byte[stream.Length];
            stream.ReadExactly(content);
            files.Add((name[Prefix.Length..], content));
        }
        return files;
    }

    /// <summary>Writes the files unless they are already there, and returns their folder.</summary>
    internal static string Unpack(IReadOnlyList<(string Path, byte[] Content)> files, string home)
    {
        // Other builds of the compiler have a folder of their own, because their files can be different.
        var parent = Path.Combine(home, "installed");
        var target = Path.Combine(parent, $"{AvaCompiler.Version}-{Hash(files)}");
        if (Directory.Exists(target))
            return target;

        // Another process may do the same now. The folder must only appear with all of its files.
        Directory.CreateDirectory(parent);
        var temporary = Path.Combine(parent, $".{Guid.NewGuid():N}");
        try
        {
            foreach (var (path, content) in files)
            {
                var file = Path.Combine(temporary, path);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllBytes(file, content);
            }
            Directory.Move(temporary, target);
        }
        catch (IOException) when (Directory.Exists(target))
        {
        }
        finally
        {
            if (Directory.Exists(temporary))
                Directory.Delete(temporary, recursive: true);
        }
        return target;
    }

    private static string Hash(IReadOnlyList<(string Path, byte[] Content)> files)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var (path, content) in files)
        {
            hash.AppendData(Encoding.UTF8.GetBytes($"{path}\0{content.Length}\0"));
            hash.AppendData(content);
        }
        return Convert.ToHexString(hash.GetHashAndReset())[..16].ToLowerInvariant();
    }
}
