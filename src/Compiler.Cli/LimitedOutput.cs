using System.Text;

namespace Ava.Cli;

/// <summary>Reads everything that a program prints, but keeps only the start and the end if it is too much.</summary>
internal static class LimitedOutput
{
    private const int Limit = 64 * 1024;

    public static async Task<string> Read(StreamReader reader, CancellationToken cancellation)
    {
        var start = new StringBuilder();
        var end = new StringBuilder();
        var skipped = 0L;
        var buffer = new char[16 * 1024];
        try
        {
            while (await reader.ReadAsync(buffer, cancellation) is var count and not 0)
            {
                var kept = Math.Min(count, Limit - start.Length);
                start.Append(buffer, 0, kept);
                end.Append(buffer, kept, count - kept);
                if (end.Length > 2 * Limit)
                {
                    skipped += end.Length - Limit;
                    end.Remove(0, end.Length - Limit);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // What was read until now is all there is.
        }
        return skipped == 0 ? $"{start}{end}" : $"{start}\n... {skipped} characters are left out ...\n{end}";
    }
}
