namespace Ava.Cli;

/// <param name="Sources">The full paths of single files to build, or empty for the project.</param>
/// <param name="IsDebug">Whether debuggers can show all variables, for which the program is not optimized.</param>
/// <param name="LinkInputs">Object files, C libraries, and where to find them, as the linker takes them.</param>
internal sealed record BuildArguments(IReadOnlyList<string> Sources, IReadOnlyList<string> LinkInputs, string? Output, bool IsDebug)
{
    public static BuildArguments Parse(string[] args, bool allowsOutput)
    {
        var sources = new List<string>();
        var linkInputs = new List<string>();
        string? output = null;
        var isDebug = false;
        for (var index = 0; index < args.Length; index++)
        {
            var argument = args[index];
            if (argument == "-o" && allowsOutput && index + 1 < args.Length && output is null)
                output = args[++index] is { Length: not 0 } path ? path : throw Program.UsageError("'-o' needs a path");
            else if (argument == "--debug")
                isDebug = true;
            else if (argument is "-l" or "-L" && index + 1 < args.Length)
                linkInputs.Add(argument + args[++index]);
            else if (argument.Length > 2 && argument[..2] is "-l" or "-L")
                linkInputs.Add(argument);
            else if (!argument.StartsWith('-') && Path.GetExtension(argument) is ".o" or ".a")
                linkInputs.Add(Path.GetFullPath(argument));
            else if (!argument.StartsWith('-') && Path.GetExtension(argument) == ".ava" && Path.GetFileNameWithoutExtension(argument).Length != 0)
                sources.Add(Path.GetFullPath(argument));
            else
                throw Program.UsageError($"unexpected argument '{argument}'");
        }
        return new BuildArguments([.. sources.Distinct()], linkInputs, output, isDebug);
    }
}
