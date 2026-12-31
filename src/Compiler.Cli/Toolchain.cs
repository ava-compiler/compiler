using System.ComponentModel;
using System.Diagnostics;
using Ava.Compiler;

namespace Ava.Cli;

/// <summary>Turns sources into programs with the compiler, the assembler, and the linker.</summary>
internal static class Toolchain
{
    /// <summary>What Linux calls ENOENT.</summary>
    private const int NoSuchFile = 2;

    /// <summary>Compiles sources, or reports where the first error is.</summary>
    /// <param name="package">What the sources are part of, or null for a program without a project.</param>
    /// <param name="library">The packages that they can use, or null for those that come with Ava.</param>
    /// <param name="root">The folder that paths in debug information start from, or null to keep them as they are.</param>
    public static T Compile<T>(IEnumerable<string> paths, Func<SourceSet, T> compile, Package? package = null, Library? library = null, string? root = null)
    {
        var sources = new SourceSet(
            [.. paths.Select(path => new SourceText(path, File.ReadAllText(path))
            {
                Package = package ?? Package.Program,
                RecordedName = root is null ? path : Path.GetRelativePath(root, path),
            })], library);
        try
        {
            return compile(sources);
        }
        catch (CompilationException exception)
        {
            var (file, line, column) = sources.Locate(exception.Offset);
            throw new CommandException($"{sources.AllFiles[file].Name}:{line}:{column}: error: {exception.Message}");
        }
    }

    /// <summary>Compiles a program without a project.</summary>
    public static string Compile(IReadOnlyList<string> paths, bool isDebug = false) =>
        Compile(paths, sources => AvaCompiler.CompileToAssembly(sources, isDebug), root: FindSharedFolder(paths));

    /// <summary>The innermost folder that contains all files.</summary>
    internal static string FindSharedFolder(IReadOnlyList<string> paths)
    {
        var shared = Path.GetDirectoryName(Path.GetFullPath(paths[0]))!;
        while (paths.Any(path => Path.GetRelativePath(shared, path).StartsWith("../", StringComparison.Ordinal)))
            shared = Path.GetDirectoryName(shared)!;
        return shared;
    }

    public static async Task Link(string assembly, IEnumerable<string> linkInputs, string outputPath)
    {
        if (!File.Exists(Program.RuntimePath))
            throw new CommandException($"error: runtime not found at '{Program.RuntimePath}'");
        var directory = Directory.CreateTempSubdirectory("ava-").FullName;
        try
        {
            var assemblyPath = Path.Combine(directory, "program.s");
            var objectPath = Path.Combine(directory, "program.o");
            await File.WriteAllTextAsync(assemblyPath, assembly);
            await Assemble(assemblyPath, objectPath);
            await LinkObject(objectPath, linkInputs, outputPath);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    internal static Task Assemble(string assemblyPath, string objectPath) => RunTool("as", ["--64", "-o", objectPath, assemblyPath]);

    internal static Task LinkObject(string objectPath, IEnumerable<string> linkInputs, string outputPath) =>
        RunTool("cc", ["-pthread", objectPath, .. linkInputs, Program.RuntimePath, "-lm", "-o", outputPath]);

    private static async Task RunTool(string fileName, string[] arguments)
    {
        int? exitCode;
        string output, error;
        try
        {
            (exitCode, output, error) = await Capture(fileName, arguments);
        }
        catch (Win32Exception exception) when (exception.NativeErrorCode == NoSuchFile)
        {
            throw new CommandException($"error: '{fileName}' was not found. Ava makes programs with 'as' and 'cc'. On most systems, they come with the package 'gcc', or with 'clang' and 'binutils'.");
        }
        Console.Out.Write(output);
        Console.Error.Write(error);
        if (exitCode != 0)
            throw new CommandException($"error: '{fileName}' failed");
    }

    /// <summary>Runs a program without input, and returns what it printed.</summary>
    /// <param name="timeout">How long the program may run. After that, it is stopped and the exit code is null.</param>
    public static async Task<(int? ExitCode, string Output, string Error)> Capture(
        string fileName, IEnumerable<string> arguments, (string Name, string Value)[]? environment = null, TimeSpan? timeout = null,
        bool onFastCores = false)
    {
        var startInfo = new ProcessStartInfo(fileName, arguments)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var (name, value) in environment ?? [])
            startInfo.Environment[name] = value;
        Process process;
        using (onFastCores ? new FastCores() : null)
            process = Children.Start(startInfo);
        try
        {
            process.StandardInput.Close();
            using var stopReading = new CancellationTokenSource();
            var output = LimitedOutput.Read(process.StandardOutput, stopReading.Token);
            var error = LimitedOutput.Read(process.StandardError, stopReading.Token);
            int? exitCode = null;
            using (var timer = new CancellationTokenSource(timeout ?? Timeout.InfiniteTimeSpan))
            {
                try
                {
                    await WaitForEnd(process, timer.Token);
                    exitCode = process.ExitCode;
                }
                catch (OperationCanceledException)
                {
                    Children.Stop(process);
                    await WaitForEnd(process, CancellationToken.None);
                }
            }

            // Something that the program started may still hold its output open.
            stopReading.CancelAfter(TimeSpan.FromSeconds(1));
            return (exitCode, await output, await error);
        }
        finally
        {
            Children.Remove(process);
        }
    }

    /// <summary>Unlike WaitForExitAsync, this does not depend on who else holds the program's output open.</summary>
    private static async Task WaitForEnd(Process process, CancellationToken cancellation)
    {
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        process.EnableRaisingEvents = true;
        process.Exited += (_, _) => ended.TrySetResult();
        if (!process.HasExited)
            await ended.Task.WaitAsync(cancellation);
    }
}
