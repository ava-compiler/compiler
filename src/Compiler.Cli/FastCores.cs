using System.Globalization;
using System.Runtime.InteropServices;

namespace Ava.Cli;

/// <summary>
/// Many processors have fast and slow cores, and a program takes twice as long if it happens to run on a slow one.
/// Programs that are started while this exists only run on the fastest kind. It belongs to the current thread, so
/// nothing may be awaited before it is disposed.
/// </summary>
internal sealed class FastCores : IDisposable
{
    private const int BitsPerWord = 64;

    private readonly ulong[] before = new ulong[1024 / BitsPerWord];
    private readonly bool isChanged;

    public FastCores()
    {
        if (!OperatingSystem.IsLinux() || GetAffinity(0, (nuint)(before.Length * sizeof(ulong)), before) < 0)
            return;

        // Only cores that this program may use, which 'taskset' can change.
        var speeds = Enumerable.Range(0, before.Length * BitsPerWord)
            .Where(core => (before[core / BitsPerWord] >> (core % BitsPerWord) & 1) != 0)
            .Select(core => (Core: core, Speed: ReadSpeed(core)))
            .ToArray();
        var fast = new ulong[before.Length];
        foreach (var core in ChooseFastest(speeds))
            fast[core / BitsPerWord] |= 1UL << (core % BitsPerWord);
        isChanged = SetAffinity(0, (nuint)(fast.Length * sizeof(ulong)), fast) == 0;
    }

    /// <summary>All cores if the speed of any is unknown. Some cores of the same kind may run a little faster than others.</summary>
    internal static IEnumerable<int> ChooseFastest(IReadOnlyList<(int Core, long Speed)> cores) =>
        cores.Where(core => cores.Any(other => other.Speed == 0) || core.Speed * 10 >= cores.Max(other => other.Speed) * 9).Select(core => core.Core);

    public void Dispose()
    {
        if (isChanged)
            _ = SetAffinity(0, (nuint)(before.Length * sizeof(ulong)), before);
    }

    private static long ReadSpeed(int core)
    {
        try
        {
            return long.Parse(File.ReadAllText($"/sys/devices/system/cpu/cpu{core}/cpufreq/cpuinfo_max_freq"), CultureInfo.InvariantCulture);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or FormatException)
        {
            return 0;
        }
    }

    [DllImport("libc", EntryPoint = "sched_getaffinity")]
    private static extern int GetAffinity(int thread, nuint size, [Out] ulong[] cores);

    [DllImport("libc", EntryPoint = "sched_setaffinity")]
    private static extern int SetAffinity(int thread, nuint size, ulong[] cores);
}
