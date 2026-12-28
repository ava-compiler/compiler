using System.ComponentModel;
using System.Diagnostics;
using Ava.Compiler;

namespace Ava.Cli;

public static class Program
{
    /// <summary>The C runtime to link into every program, compiled when this project is built.</summary>
    public static string RuntimePath { get; } = Path.Combine(AppContext.BaseDirectory, "runtime", "ava_runtime.o");

    public static async Task<int> Main(string[] args)
    {
        if (args.Length == 0 || args[0] != "build")
        {
            PrintUsage();
            return 2;
        }

        var sourcePaths = new List<string>();
        string? outputPath = null;
        var linkInputs = new List<string>();
        for (var index = 1; index < args.Length; index++)
        {
            if (args[index] == "-o" && index + 1 < args.Length && outputPath is null)
            {
                outputPath = args[++index];
            }
            else if (args[index] is "-l" or "-L" && index + 1 < args.Length)
            {
                linkInputs.Add(args[index] + args[++index]);
            }
            else if (args[index].Length > 2 && args[index][..2] is "-l" or "-L")
            {
                linkInputs.Add(args[index]);
            }
            else if (!args[index].StartsWith('-') && Path.GetExtension(args[index]) is ".o" or ".a")
            {
                linkInputs.Add(Path.GetFullPath(args[index]));
            }
            else if (!args[index].StartsWith('-') && (sourcePaths.Count == 0 || Path.GetExtension(args[index]) == ".ava"))
            {
                sourcePaths.Add(Path.GetFullPath(args[index]));
            }
            else
            {
                Console.Error.WriteLine($"error: unexpected argument '{args[index]}'");
                PrintUsage();
                return 2;
            }
        }

        if (sourcePaths.Count == 0)
        {
            Console.Error.WriteLine("error: no source file provided");
            PrintUsage();
            return 2;
        }

        outputPath = Path.GetFullPath(outputPath ?? Path.Combine(
            Directory.GetCurrentDirectory(),
            Path.GetFileNameWithoutExtension(sourcePaths[0])));

        var temporaryDirectory = Path.Combine(Path.GetTempPath(), $"ava-{Guid.NewGuid():N}");
        try
        {
            var files = new List<SourceText>();
            foreach (var path in sourcePaths.Distinct())
                files.Add(new SourceText(path, await File.ReadAllTextAsync(path)));
            var sources = new SourceSet(files);
            string assembly;
            try
            {
                assembly = AvaCompiler.CompileToAssembly(sources);
            }
            catch (CompilationException exception)
            {
                var (file, line, column) = sources.Locate(exception.Offset);
                Console.Error.WriteLine($"{sources.AllFiles[file].Name}:{line}:{column}: error: {exception.Message}");
                return 1;
            }

            Directory.CreateDirectory(temporaryDirectory);
            var assemblyPath = Path.Combine(temporaryDirectory, "program.s");
            var objectPath = Path.Combine(temporaryDirectory, "program.o");
            await File.WriteAllTextAsync(assemblyPath, assembly);

            if (await RunTool("as", ["--64", "-o", objectPath, assemblyPath]) != 0)
                return 1;

            if (!File.Exists(RuntimePath))
            {
                Console.Error.WriteLine($"error: runtime not found at '{RuntimePath}'");
                return 1;
            }

            if (await RunTool("cc", ["-pthread", objectPath, .. linkInputs, RuntimePath, "-o", outputPath]) != 0)
                return 1;

            Console.WriteLine(outputPath);
            return 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or Win32Exception)
        {
            Console.Error.WriteLine($"error: {exception.Message}");
            return 1;
        }
        finally
        {
            if (Directory.Exists(temporaryDirectory))
                Directory.Delete(temporaryDirectory, recursive: true);
        }
    }

    private static async Task<int> RunTool(string fileName, string[] arguments)
    {
        var startInfo = new ProcessStartInfo(fileName) { UseShellExecute = false };
        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);
        startInfo.RedirectStandardOutput = true;
        startInfo.RedirectStandardError = true;

        using var process = Process.Start(startInfo) ?? throw new Win32Exception($"Could not start '{fileName}'.");
        var standardOutput = process.StandardOutput.ReadToEndAsync();
        var standardError = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        var output = await standardOutput;
        var error = await standardError;
        if (output.Length != 0)
            Console.Out.Write(output);
        if (error.Length != 0)
            Console.Error.Write(error);
        return process.ExitCode;
    }

    private static void PrintUsage() => Console.Error.WriteLine(
        "usage: ava build <source.ava>... [-o <output>] [<file.o> | <file.a> | -l <library> | -L <directory>]...");
}
