using Ava.Compiler;

namespace Ava.Cli;

/// <summary>Creates a project that builds and has a test that passes.</summary>
internal static class ProjectTemplate
{
    public static void Create(string name, bool isLibrary)
    {
        if (!Project.IsName(name))
            throw new CommandException($"'{name}' must consist of letters, digits, '-', and '_', and start with a letter.");
        var directory = Path.GetFullPath(name);
        if (File.Exists(directory) || (Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory).Any()))
            throw new CommandException($"'{directory}' already exists and is not empty.");

        Write(Project.FileName, $$"""
            {
              "name": "{{name}}",
              "version": "0.1.0",
              "kind": "{{(isLibrary ? "library" : "program")}}",
              "ava": "^{{AvaCompiler.Version.ToString(2)}}"
            }
            """);
        Write(".gitignore", "build/");

        // Every program can have a type 'Program', but the types of a library need a namespace.
        var words = name.Split(['-', '_'], StringSplitOptions.RemoveEmptyEntries);
        var space = string.Concat(words.Select(word => char.ToUpperInvariant(word[0]) + word[1..]));
        if (space == "Ava")
            space = "AvaLibrary";
        var type = isLibrary ? "Calculator" : "Program";
        Write($"src/{type}.ava", isLibrary
            ? $$"""
                namespace {{space}};

                public class Calculator
                {
                    public static int Add(int left, int right) => left + right;
                }
                """
            : """
                class Program
                {
                    static int Main() => Add(0, 0);

                    public static int Add(int left, int right) => left + right;
                }
                """);
        Write($"tests/{type}Tests.ava", $$"""
            {{(isLibrary ? $"namespace {space}.Tests;\n\n" : "")}}using Ava.Testing;

            class {{type}}Tests
            {
                [Test]
                static void Adds() => Assert.Equal(5, {{type}}.Add(2, 3));
            }
            """);
        Console.WriteLine($"Created '{directory}'. In it, run 'ava {(isLibrary ? "build" : "run")}' or 'ava test'.");

        void Write(string path, string text)
        {
            var target = Path.Combine(directory, path);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllText(target, text + "\n");
        }
    }
}
