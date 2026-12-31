using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Ava.Cli;

/// <summary>The programs that this one has started. They are stopped if this one is asked to end.</summary>
internal static class Children
{
    private static readonly HashSet<Process> running = [];
    private static int? signal;

    /// <summary>Stops everything on these signals. The commands then notice that and clean up.</summary>
    public static IDisposable StopOnSignals() => new Registrations(
        [PosixSignal.SIGTERM, PosixSignal.SIGHUP, PosixSignal.SIGINT], static context =>
        {
            context.Cancel = true;
            lock (running)
            {
                // A terminal sends Ctrl+C to the program that runs in it too, which decides what to do.
                if (context.Signal == PosixSignal.SIGINT && running.Any(process => !process.StartInfo.RedirectStandardOutput))
                    return;
                signal = context.Signal switch { PosixSignal.SIGHUP => 1, PosixSignal.SIGINT => 2, _ => 15 };
                foreach (var process in running)
                    Stop(process);

                // Compiling does not notice it, and could still take long.
                var exitCode = 128 + signal.Value;
                Task.Delay(1000).ContinueWith(_ => Environment.Exit(exitCode));
            }
        });

    public static Process Start(ProcessStartInfo startInfo)
    {
        lock (running)
        {
            ThrowIfStopping();
            var process = Process.Start(startInfo) ?? throw new Win32Exception($"Could not start '{startInfo.FileName}'.");
            running.Add(process);
            return process;
        }
    }

    /// <summary>Forgets a program that has ended.</summary>
    public static void Remove(Process process)
    {
        lock (running)
        {
            running.Remove(process);
            process.Dispose();
            ThrowIfStopping();
        }
    }

    public static void Stop(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // It has just ended by itself.
        }
    }

    private static void ThrowIfStopping()
    {
        if (signal is int number)
            throw new CommandException("Stopped.", 128 + number);
    }

    private sealed class Registrations(PosixSignal[] signals, Action<PosixSignalContext> handler) : IDisposable
    {
        private readonly PosixSignalRegistration[] registrations = [.. signals.Select(signal => PosixSignalRegistration.Create(signal, handler))];

        public void Dispose()
        {
            foreach (var registration in registrations)
                registration.Dispose();
        }
    }
}
