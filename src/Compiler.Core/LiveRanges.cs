namespace Ava.Compiler;

/// <summary>
/// Exactly where a register holds something that is still needed. The instruction with number i in the function reads its
/// operands at position 2i and writes its results at 2i + 1, so a result can take the place of an operand that ends there.
/// The end of a block counts as an instruction.
/// </summary>
internal sealed class LiveRanges
{
    /// <summary>Both ends are included. They are in order and do not touch.</summary>
    private readonly List<(int Start, int End)> ranges;

    private LiveRanges(List<(int Start, int End)> ranges)
    {
        this.ranges = ranges;
        Length = ranges.Sum(range => range.End - range.Start + 1);
    }

    public int Length { get; }

    public bool IsEmpty => ranges.Count == 0;

    public List<(int Start, int End)>.Enumerator GetEnumerator() => ranges.GetEnumerator();

    /// <summary>The number of positions in the function.</summary>
    public static int LengthOf(MachineFunction function) => function.Blocks.Sum(block => 2 * block.Instructions.Count + 2);

    /// <summary>Finds the ranges of each virtual register. A result that nothing needs still takes the place where it is written.</summary>
    public static LiveRanges[] Find(MachineFunction function, ulong[][] liveOut)
    {
        // Going backwards, the ends are known first.
        var count = function.RegisterTypes.Count;
        var ranges = new List<(int Start, int End)>[count];
        for (var register = 0; register < count; register++)
            ranges[register] = [];
        var ends = new int[count];
        var live = new List<int>();
        var next = LengthOf(function);
        for (var index = function.Blocks.Count - 1; index >= 0; index--)
        {
            var instructions = function.Blocks[index].Instructions;
            var position = next - 2;
            live.Clear();
            foreach (var register in Liveness.SetBits(liveOut[index]))
                Start(register, position + 1);
            for (var place = instructions.Count - 1; place >= 0; place--)
            {
                position -= 2;
                foreach (var definition in instructions[place].Instruction.Definitions)
                {
                    if (definition is not VirtualRegister { Id: var register })
                        continue;
                    Add(register, position + 1, Math.Max(ends[register], position + 1));
                    ends[register] = 0;
                }
                foreach (var use in instructions[place].Instruction.Uses)
                {
                    if (use is VirtualRegister { Id: var register } && ends[register] == 0)
                        Start(register, position);
                }
            }
            foreach (var register in live.Where(register => ends[register] != 0))
            {
                Add(register, position, ends[register]);
                ends[register] = 0;
            }
            next = position;
        }
        foreach (var list in ranges)
            list.Reverse();
        return [.. ranges.Select(list => new LiveRanges(list))];

        // Positions that are ends are kept above zero, because the first operands are read there.
        void Start(int register, int end)
        {
            ends[register] = Math.Max(end, 1);
            live.Add(register);
        }

        void Add(int register, int start, int end)
        {
            var list = ranges[register];
            if (list.Count != 0 && list[^1].Start <= end + 1)
                list[^1] = (start, list[^1].End);
            else
                list.Add((start, end));
        }
    }

    public bool Contains(int position)
    {
        var index = ranges.BinarySearch((position, int.MaxValue));
        index = index < 0 ? ~index - 1 : index;
        return index >= 0 && ranges[index].End >= position;
    }

    /// <summary>The parts from one position to another.</summary>
    public LiveRanges Within(int start, int end) =>
        new([.. ranges.Where(range => range.End >= start && range.Start <= end).Select(range => (Math.Max(range.Start, start), Math.Min(range.End, end)))]);

    /// <summary>Returns the ranges of both together, or null if some overlap.</summary>
    public LiveRanges? Combine(LiveRanges other)
    {
        var result = new List<(int Start, int End)>(ranges.Count + other.ranges.Count);
        var (first, second) = (0, 0);
        while (first < ranges.Count || second < other.ranges.Count)
        {
            var range = second == other.ranges.Count || (first < ranges.Count && ranges[first].Start < other.ranges[second].Start) ? ranges[first++] : other.ranges[second++];
            if (result.Count != 0 && range.Start <= result[^1].End)
                return null;
            if (result.Count != 0 && range.Start == result[^1].End + 1)
                result[^1] = (result[^1].Start, range.End);
            else
                result.Add(range);
        }
        return new LiveRanges(result);
    }
}

/// <summary>The positions at which a register is taken.</summary>
internal sealed class PositionSet(int length)
{
    private readonly ulong[] words = new ulong[(length + 63) / 64];

    public void Add(LiveRanges ranges)
    {
        foreach (var range in ranges)
            Add(range);
    }

    public void Add((int Start, int End) range)
    {
        for (var index = range.Start >> 6; index <= range.End >> 6; index++)
            words[index] |= Mask(range, index);
    }

    public bool Overlaps(LiveRanges ranges)
    {
        foreach (var range in ranges)
        {
            for (var index = range.Start >> 6; index <= range.End >> 6; index++)
            {
                if ((words[index] & Mask(range, index)) != 0)
                    return true;
            }
        }
        return false;
    }

    /// <summary>The bits of a word that are in a range that touches it.</summary>
    private static ulong Mask((int Start, int End) range, int index)
    {
        var mask = ulong.MaxValue;
        if (index == range.Start >> 6)
            mask <<= range.Start & 63;
        if (index == range.End >> 6)
            mask &= ulong.MaxValue >> (63 - (range.End & 63));
        return mask;
    }
}
