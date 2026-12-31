using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Ava.Compiler;

namespace Ava.Cli;

public static class Program
{
    private const string Usage = """
        usage: ava <command>

        ava new <name> [--library]       Create a project in a new folder
        ava build [<file.ava>...]        Build the project, or a program from single files
        ava run [<file.ava>...]          Build and run it. Arguments for it come after '--'
        ava test [<text>]                Run the project's tests, or those with this text in their names
        ava bench [<text>]               Measure the project's benchmarks, or those with this text in their names
        ava add <address> [<version>]    Use a package, or change its version
        ava remove <address>             Stop using a package
        ava restore [--update]           Download the project's packages, or choose the newest versions
        ava clean                        Delete what was built
        ava version                      Print the version

        Options of 'build':              -o <output>
        Options of 'build' and 'run':    <file.o> <file.a> -l <library> -L <directory>
                                         --debug, so that debuggers can show all variables
        Options of 'test' and 'bench':   --timeout <seconds>
        Options of 'bench':              --save, to compare later runs with this one
        """;

    /// <summary>The C runtime to link into every program, compiled when this project is built.</summary>
    public static string RuntimePath { get; } = Path.Combine(AppContext.BaseDirectory, "runtime", "ava_runtime.o");

    /// <summary>Teaches GDB to show values as in Ava.</summary>
    private static string DebuggerScriptPath { get; } = Path.Combine(AppContext.BaseDirectory, "runtime", "ava_gdb.py");

    public static async Task<int> Main(string[] args)
    {
        using var signals = Children.StopOnSignals();
        try
        {
            switch (args)
            {
                case ["new", .. var rest]:
                    ProjectTemplate.Create(ParseNew(rest, out var isLibrary), isLibrary);
                    return 0;
                case ["build", .. var rest]:
                    await Build(BuildArguments.Parse(rest, allowsOutput: true));
                    return 0;
                case ["run", .. var rest]:
                    {
                    // What comes after '--' is for the program.
                    var end = Array.IndexOf(rest, "--");
                    return end < 0
                        ? await Run(BuildArguments.Parse(rest, allowsOutput: false), [])
                        : await Run(BuildArguments.Parse(rest[..end], allowsOutput: false), rest[(end + 1)..]);
                }
                case ["test", .. var rest]:
                    return await Test(rest);
                case ["bench", .. var rest]:
                    return await Bench(rest);
                case ["add", var address] when !address.StartsWith('-'):
                    await Packages.Add(Project.Find(), address, null);
                    return 0;
                case ["add", var address, var version] when !address.StartsWith('-') && !version.StartsWith('-'):
                    await Packages.Add(Project.Find(), address, version);
                    return 0;
                case ["remove", var address] when !address.StartsWith('-'):
                    await Packages.Remove(Project.Find(), address);
                    return 0;
                case ["restore"]:
                    await Packages.Restore(Project.Find(), isUpdate: false);
                    return 0;
                case ["restore", "--update"]:
                    await Packages.Restore(Project.Find(), isUpdate: true);
                    return 0;
                case ["add" or "remove"]:
                    throw UsageError($"'{args[0]}' needs the address of a package");
                case ["clean"]:
                    Clean(Project.Find(needsCompiler: false));
                    return 0;
                case ["version"]:
                    Console.WriteLine($"Ava {AvaCompiler.Version}");
                    return 0;
                case ["help" or "--help" or "-h"]:
                    Console.WriteLine(Usage);
                    return 0;
                case []:
                    throw UsageError("a command is missing");
                default:
                    throw UsageError($"unexpected argument '{(args[0] is "clean" or "version" or "help" or "add" or "remove" or "restore" ? args[1] : args[0])}'");
            }
        }
        catch (CommandException exception)
        {
            Console.Error.WriteLine(exception.Message);
            return exception.ExitCode;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or Win32Exception)
        {
            Console.Error.WriteLine($"error: {exception.Message}");
            return 1;
        }
    }

    internal static CommandException UsageError(string problem) => new($"error: {problem}\n{Usage}", exitCode: 2);

    private static string ParseNew(string[] args, out bool isLibrary)
    {
        isLibrary = args.Contains("--library");
        return args.Where(argument => argument != "--library").ToArray() is [var name] && !name.StartsWith('-')
            ? name
            : throw UsageError("'new' needs one name");
    }

    /// <returns>The path of the program, or null for a library, which is only checked.</returns>
    private static async Task<string?> Build(BuildArguments arguments)
    {
        if (arguments.Sources.Count != 0)
        {
            var output = Path.GetFullPath(arguments.Output ?? Path.GetFileNameWithoutExtension(arguments.Sources[0]));
            RequireNoInput(output, [.. arguments.Sources, .. arguments.LinkInputs]);
            await Toolchain.Link(Toolchain.Compile(arguments.Sources, arguments.IsDebug), arguments.LinkInputs, output);
            ReportProgram(output, arguments.IsDebug, Toolchain.FindSharedFolder(arguments.Sources));
            return output;
        }

        var project = Project.Find();
        var sources = RequireSources(project);
        var packages = await Packages.Load(project);
        if (project.IsLibrary)
        {
            if (arguments.Output is not null)
                throw new CommandException("A library has no program to write to '-o'.");
            Toolchain.Compile(sources, set =>
            {
                AvaCompiler.Check(set);
                return true;
            }, packages.CreateProgram(needsNamespaces: true), packages.Library);
            Console.WriteLine($"{project.ShortName}: no errors");
            return null;
        }
        var program = arguments.Output is null ? project.ProgramPath : Path.GetFullPath(arguments.Output);
        RequireNoInput(program, [.. sources, .. arguments.LinkInputs]);
        var assembly = Toolchain.Compile(sources, set => AvaCompiler.CompileToAssembly(set, arguments.IsDebug), packages.CreateProgram(), packages.Library, project.Directory);
        if (arguments.Output is null)
            Directory.CreateDirectory(project.BuildDirectory);
        await Toolchain.Link(assembly, [.. packages.LinkInputs, .. arguments.LinkInputs], program);
        ReportProgram(program, arguments.IsDebug, project.Directory);
        return program;
    }

    /// <param name="root">The folder that the names of the source files start from.</param>
    private static void ReportProgram(string path, bool isDebug, string root)
    {
        Console.WriteLine(path);
        if (isDebug)
            Console.WriteLine($"To debug it: gdb -x {Quote(DebuggerScriptPath)} -d {Quote(root)} {Quote(path)}");
    }

    /// <summary>Makes a path one word for a shell.</summary>
    private static string Quote(string path) =>
        path.All(character => char.IsAsciiLetterOrDigit(character) || "/._-+".Contains(character)) ? path : $"'{path.Replace("'", "'\\''")}'";

    /// <summary>Prevents that a wrong '-o' replaces a source file with the program.</summary>
    private static void RequireNoInput(string output, IReadOnlyList<string> inputs)
    {
        if (inputs.Contains(output))
            throw new CommandException($"error: '{output}' is one of the files to build from, so the program cannot be written there");
    }

    private static async Task<int> Run(BuildArguments arguments, string[] programArguments)
    {
        if (arguments.Sources.Count == 0)
        {
            var project = Project.Find();
            if (project.IsLibrary)
                throw new CommandException("A library cannot be run. Its tests can, with 'ava test'.");
            var sources = RequireSources(project);
            var packages = await Packages.Load(project);
            var assembly = Toolchain.Compile(sources, set => AvaCompiler.CompileToAssembly(set, arguments.IsDebug), packages.CreateProgram(), packages.Library, project.Directory);
            Directory.CreateDirectory(project.BuildDirectory);
            await Toolchain.Link(assembly, [.. packages.LinkInputs, .. arguments.LinkInputs], project.ProgramPath);
            return await Start(project.ProgramPath, programArguments);
        }
        var directory = Directory.CreateTempSubdirectory("ava-").FullName;
        try
        {
            var program = Path.Combine(directory, Path.GetFileNameWithoutExtension(arguments.Sources[0]));
            await Toolchain.Link(Toolchain.Compile(arguments.Sources, arguments.IsDebug), arguments.LinkInputs, program);
            return await Start(program, programArguments);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>Runs a program with the terminal of this one, and returns its exit code.</summary>
    private static async Task<int> Start(string program, string[] arguments)
    {
        var process = Children.Start(new ProcessStartInfo(program, arguments) { UseShellExecute = false });
        try
        {
            await process.WaitForExitAsync();
            return process.ExitCode;
        }
        finally
        {
            Children.Remove(process);
        }
    }

    private static async Task<int> Test(string[] args)
    {
        var (filter, timeout) = ParseFilter(args);
        var project = Project.Find();
        var sources = RequireSources(project).Concat(project.FindSources("tests"));
        var packages = await Packages.Load(project);
        var tests = Toolchain.Compile(sources, AvaCompiler.CompileTests, packages.CreateProgram(), packages.Library);
        if (tests is null)
        {
            Console.WriteLine("There are no tests. A test is a static function with [Test].");
            return 0;
        }
        Directory.CreateDirectory(project.BuildDirectory);
        await Toolchain.Link(tests.Assembly, packages.LinkInputs, project.TestPath);
        return await TestRunner.Run(project.TestPath, tests.Names, filter, timeout) ? 0 : 1;
    }

    private static async Task<int> Bench(string[] args)
    {
        var (filter, timeout) = ParseFilter([.. args.Where(argument => argument != "--save")]);
        var project = Project.Find();
        var sources = RequireSources(project).Concat(project.FindSources("benchmarks"));
        var packages = await Packages.Load(project);
        var benchmarks = Toolchain.Compile(sources, AvaCompiler.CompileBenchmarks, packages.CreateProgram(), packages.Library);
        if (benchmarks is null)
        {
            Console.WriteLine("There are no benchmarks. A benchmark is a static function with [Bench].");
            return 0;
        }
        Directory.CreateDirectory(project.BuildDirectory);
        await Toolchain.Link(benchmarks.Assembly, packages.LinkInputs, project.BenchmarkPath);
        return await BenchmarkRunner.Run(project.BenchmarkPath, benchmarks.Names, filter, timeout, project.SavedBenchmarkPath, args.Contains("--save")) ? 0 : 1;
    }

    /// <summary>The arguments that 'test' and 'bench' share.</summary>
    private static (string? Filter, TimeSpan Timeout) ParseFilter(string[] args)
    {
        string? filter = null;
        var timeout = TestRunner.DefaultTimeout;
        for (var index = 0; index < args.Length; index++)
        {
            if (args[index] == "--timeout")
            {
                if (index + 1 == args.Length || !int.TryParse(args[++index], NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) || seconds is 0 or > 86400)
                    throw UsageError("'--timeout' needs a number of seconds from 1 to 86400");
                timeout = TimeSpan.FromSeconds(seconds);
            }
            else if (!args[index].StartsWith('-') && filter is null)
            {
                filter = args[index];
            }
            else
            {
                throw UsageError($"unexpected argument '{args[index]}'");
            }
        }
        return (filter, timeout);
    }

    private static IReadOnlyList<string> RequireSources(Project project) =>
        project.FindSources("src") is { Count: not 0 } sources ? sources : throw new CommandException($"There are no '.ava' files in '{Path.Combine(project.Directory, "src")}'.");

    /// <summary>Deletes only what the commands create, because the folder may hold something else.</summary>
    private static void Clean(Project project)
    {
        if (!Directory.Exists(project.BuildDirectory))
            return;
        File.Delete(project.ProgramPath);
        File.Delete(project.TestPath);
        File.Delete(project.BenchmarkPath);
        File.Delete(project.SavedBenchmarkPath);
        File.Delete(project.SavedBenchmarkPath + ".names");
        if (!Directory.EnumerateFileSystemEntries(project.BuildDirectory).Any())
            Directory.Delete(project.BuildDirectory);
    }
}
