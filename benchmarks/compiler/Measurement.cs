using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Ava.Cli;

namespace Ava.Compiler.Benchmarks;

/// <summary>What a process of its own found out about one build of the compiler, for each program.</summary>
/// <param name="Milliseconds">Also has those of 'as' and 'cc'.</param>
/// <param name="Bytes">What the compiler allocated.</param>
/// <param name="Sizes">Of what it made, in bytes.</param>
/// <param name="Hashes">Whether two versions of the compiler make the same assembly.</param>
internal sealed record Measurement(
    Dictionary<(string Program, string Phase), double> Milliseconds,
    Dictionary<(string Program, string Phase), double> Bytes,
    Dictionary<(string Program, string Part), double> Sizes,
    Dictionary<string, string> Hashes)
{
    private const int Repetitions = 2;

    public static bool IsCompiler(string phase) => phase is not ("as" or "cc") && !phase.StartsWith('\'');

    /// <summary>Measures this process's version of the compiler and prints the result, for <see cref="Parse"/>.</summary>
    /// <param name="root">The folder of the repository, whose programs it compiles.</param>
    public static async Task Print(string root)
    {
        var programs = FindPrograms(root);

        // The parent process turned off that .NET first compiles without optimizing, so once is enough to warm up.
        foreach (var program in programs)
            program.Compile();

        var results = new Dictionary<(string Program, string Phase), (double Milliseconds, long Bytes)>();
        for (var repetition = 0; repetition < Repetitions; repetition++)
        {
            foreach (var program in programs)
            {
                // What one program leaves behind is not to be collected during the next one.
                GC.Collect();
                foreach (var (phase, (ticks, bytes)) in MeasurePhases(program))
                {
                    var milliseconds = ticks * 1000.0 / Stopwatch.Frequency;
                    results[(program.Name, phase)] = results.TryGetValue((program.Name, phase), out var best)
                        ? (Math.Min(milliseconds, best.Milliseconds), Math.Min(bytes, best.Bytes))
                        : (milliseconds, bytes);
                }
            }
        }
        foreach (var ((program, phase), (milliseconds, bytes)) in results)
        {
            Write("time", program, phase, milliseconds);
            Write("bytes", program, phase, bytes);
        }

        var directory = Directory.CreateTempSubdirectory("ava-").FullName;
        try
        {
            foreach (var program in programs)
                await MeasureProgram(program, directory);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    public static Measurement Parse(string output)
    {
        var result = new Measurement([], [], [], []);
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Split('\t');
            if (parts[0] == "hash")
            {
                result.Hashes.Add(parts[1], parts[3]);
                continue;
            }
            var values = parts[0] switch { "time" => result.Milliseconds, "bytes" => result.Bytes, _ => result.Sizes };
            values.Add((parts[1], parts[2]), double.Parse(parts[3], CultureInfo.InvariantCulture));
        }
        return result;
    }

    public static string FindRoot()
    {
        for (var directory = AppContext.BaseDirectory; directory is not null; directory = Path.GetDirectoryName(directory))
        {
            if (File.Exists(Path.Combine(directory, "Ava.sln")))
                return directory;
        }
        throw new CommandException("error: Run this from where it was built, because it needs the programs of the repository.");
    }

    public static double Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToArray();
        return sorted[sorted.Length / 2];
    }

    /// <summary>The machine code of all programs, in bytes, without the runtime. It only depends on the compiler and the library.</summary>
    public static async Task<long> MeasureCode(string root)
    {
        var directory = Directory.CreateTempSubdirectory("ava-").FullName;
        try
        {
            var size = 0L;
            foreach (var program in FindPrograms(root))
            {
                var (assemblyPath, objectPath) = (Path.Combine(directory, "program.s"), Path.Combine(directory, "program.o"));
                File.WriteAllText(assemblyPath, program.Compile());
                await Toolchain.Assemble(assemblyPath, objectPath);
                size += SizeOfCode(await ReadSymbols(objectPath));
            }
            return size;
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static Task<Dictionary<string, long>> ReadSymbols(string objectPath) => Read("nm", ["--radix=d", objectPath], name: 2, number: 0);

    private static long SizeOfCode(Dictionary<string, long> symbols) => symbols["ava_code_end"] - symbols["ava_code_start"];

    private static void Write(string kind, string program, string name, double value) =>
        Console.WriteLine($"{kind}\t{program}\t{name}\t{value.ToString("R", CultureInfo.InvariantCulture)}");

    private static List<(string Name, Func<string> Compile)> FindPrograms(string root)
    {
        // The assembly contains the paths, which are not to differ between two builds.
        SourceText[] library = [.. Library.Installed.Files.Select(file => file with { Name = Path.GetRelativePath(AppContext.BaseDirectory, file.Name) })];
        var suite = Project.Load(Path.Combine(root, "benchmarks", "suite"));
        var programs = new List<(string, Func<string>)>
        {
            ("suite", CreateCompiler(suite.FindSources("src"), sources => AvaCompiler.CompileBenchmarks(sources)!.Assembly)),
        };
        foreach (var folder in new[] { "benchmarks", "examples" })
        {
            foreach (var path in Directory.GetFiles(Path.Combine(root, folder), "*.ava").Order(StringComparer.Ordinal))
                programs.Add((Path.GetFileNameWithoutExtension(path), CreateCompiler([path], set => AvaCompiler.CompileToAssembly(set))));
        }
        return programs;

        // The library is parsed again each time, as when the compiler runs only once.
        Func<string> CreateCompiler(IReadOnlyList<string> paths, Func<SourceSet, string> compile)
        {
            var files = paths.Select(path => new SourceText(path, File.ReadAllText(path))).ToArray();
            return () => compile(new SourceSet(files, new Library(library, Library.Installed.Checked)));
        }
    }

    private static Dictionary<string, (long Ticks, long Bytes)> MeasurePhases((string Name, Func<string> Compile) program)
    {
        var phases = new Dictionary<string, (long Ticks, long Bytes)>();
        var (start, startBytes, startPause) = (Stopwatch.GetTimestamp(), GC.GetAllocatedBytesForCurrentThread(), GC.GetTotalPauseDuration());
        Phases.Ended = End;
        program.Compile();
        End("emission");
        Phases.Ended = null;
        return phases;

        void End(string phase)
        {
            // Otherwise the collections would count for the phases that they happen to be in, which changes with everything before.
            var pause = (long)((GC.GetTotalPauseDuration() - startPause).TotalSeconds * Stopwatch.Frequency);
            Add(phase, Stopwatch.GetTimestamp() - start - pause, GC.GetAllocatedBytesForCurrentThread() - startBytes);
            Add("garbage collection", pause, 0);
            (start, startBytes, startPause) = (Stopwatch.GetTimestamp(), GC.GetAllocatedBytesForCurrentThread(), GC.GetTotalPauseDuration());
        }

        void Add(string phase, long ticks, long bytes)
        {
            var (allTicks, allBytes) = phases.GetValueOrDefault(phase);
            phases[phase] = (allTicks + ticks, allBytes + bytes);
        }
    }

    private static async Task MeasureProgram((string Name, Func<string> Compile) program, string directory)
    {
        var assembly = program.Compile();
        Console.WriteLine($"hash\t{program.Name}\t\t{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(assembly)))}");
        var (assemblyPath, objectPath, outputPath) = (Path.Combine(directory, "program.s"), Path.Combine(directory, "program.o"), Path.Combine(directory, "program"));
        File.WriteAllText(assemblyPath, assembly);
        var time = Stopwatch.StartNew();
        await Toolchain.Assemble(assemblyPath, objectPath);
        Write("time", program.Name, "as", time.Elapsed.TotalMilliseconds);
        time.Restart();
        await Toolchain.LinkObject(objectPath, [], outputPath);
        Write("time", program.Name, "cc", time.Elapsed.TotalMilliseconds);

        // The runtime is only part of the size of the file, and is always the same.
        var symbols = await ReadSymbols(objectPath);
        var sections = await Read("size", ["-A", objectPath], name: 0, number: 1);
        var stackMaps = symbols["ava_type_count"] - symbols["ava_safepoint_count"];
        var dispatch = symbols["ava_static_roots"] - symbols["ava_dispatch"];
        WriteSize("code", SizeOfCode(symbols));
        WriteSize("stack maps", stackMaps);
        WriteSize("dispatch", dispatch);
        WriteSize("other data", SizeOf(".rodata") + SizeOf(".data") - stackMaps - dispatch);
        WriteSize("debug data", SizeOf(".debug"));
        WriteSize("file", new FileInfo(outputPath).Length);

        void WriteSize(string part, long size) => Write("size", program.Name, part, size);

        long SizeOf(string prefix) => sections.Where(section => section.Key.StartsWith(prefix, StringComparison.Ordinal)).Sum(section => section.Value);
    }

    /// <summary>Reads a table that a tool prints.</summary>
    /// <param name="name">The column with the names.</param>
    /// <param name="number">The column with the numbers.</param>
    private static async Task<Dictionary<string, long>> Read(string tool, string[] arguments, int name, int number)
    {
        var (_, output, _) = await Toolchain.Capture(tool, arguments);
        var result = new Dictionary<string, long>();
        foreach (var line in output.Split('\n'))
        {
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length > Math.Max(name, number) && long.TryParse(parts[number], NumberStyles.None, CultureInfo.InvariantCulture, out var value))
                result.TryAdd(parts[name], value);
        }
        return result;
    }
}
