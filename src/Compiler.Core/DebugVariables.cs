namespace Ava.Compiler;

/// <summary>
/// A variable of a debug build, with memory in the stack frame that always has its value. The program itself never reads
/// that. It is there for debuggers, which would otherwise need to know in which register the value is at each moment.
/// </summary>
/// <param name="Offset">Where it is in the frame's <see cref="VariableArea"/>.</param>
/// <param name="IsParameter">Whether debuggers show it as an argument.</param>
/// <param name="IsShared">Whether a <see cref="CellType"/> has the value, to which this is only the reference.</param>
internal sealed record DebugVariable(string Name, AvaType Type, int Offset, bool IsParameter, bool IsShared);

/// <summary>The code where a variable can be used. Later variables of the same block have scopes inside of it.</summary>
/// <param name="outer">The scope that this is in, or null if the whole function is around it.</param>
internal sealed class DebugScope(DebugScope? outer, DebugVariable variable)
{
    public DebugScope? Outer => outer;
    public DebugVariable Variable => variable;
}

/// <summary>The part of a stack frame for the variables of a debug build.</summary>
/// <param name="References">Where in it references are. The collector keeps them up to date, so they are null before they are set.</param>
public sealed record VariableArea(int Size, IReadOnlyList<int> References)
{
    public static VariableArea None { get; } = new(0, []);
}
