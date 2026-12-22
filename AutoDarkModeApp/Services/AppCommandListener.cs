using System;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;

namespace AutoDarkModeApp.Services;

/// <summary>
/// Listens on the reverse command channel (Address.PipeAppRequest) for requests from the service.
/// The service runs as a background process, and applying a High Contrast theme from inside it always
/// shows the system "Please Wait" screen. Applying the same theme from inside this App process is
/// largely silent (measured on 26H2: ~10% of applies show a "Please Wait", and none of them when the
/// window is minimized), so the service hands the scheme switch to the App when the App is present.
/// The listener runs on a background thread; it needs no window and keeps working while the App window
/// is minimized. High Contrast is never enabled or disabled here - only schemes are switched, and only
/// while High Contrast is already on (the handler re-checks the registry).
/// </summary>
public static class AppCommandListener
{
    private static readonly CancellationTokenSource Cancel = new();

    /// <summary>
    /// Starts the listener loop. Runs until the process exits; every connection is handled one after the
    /// other, so a request from the service is answered while the App is resident (window open or minimized).
    /// </summary>
    public static void Start()
    {
        _ = Task.Run(async () =>
        {
            string pipeName = Address.PipePrefix + Address.PipeAppRequest;
            while (!Cancel.IsCancellationRequested)
            {
                try
                {
                    using NamedPipeServerStream pipe = new(pipeName, PipeDirection.InOut, 1,
                        PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                    await pipe.WaitForConnectionAsync(Cancel.Token);
                    using StreamReader sr = new(pipe);
                    using StreamWriter sw = new(pipe) { AutoFlush = true };
                    string? line = await sr.ReadLineAsync(Cancel.Token);
                    await sw.WriteLineAsync(Handle(line));
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (IOException)
                {
                    // the connection was dropped before the reply could be written; keep listening
                }
                catch (Exception)
                {
                    // a broken request must not kill the listener; the service verifies the registry itself
                }
            }
        }, Cancel.Token);
    }

    /// <summary>
    /// Handles one request line. "ok" if the requested scheme is active afterwards, "no" if nothing was applied.
    /// </summary>
    private static string Handle(string? line)
    {
        if (string.IsNullOrWhiteSpace(line))
            return "no";

        string[] parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2 || parts[0] != Command.ApplyHcScheme)
            return "no";

        if (!Enum.TryParse(parts[1], ignoreCase: true, out HcScheme target))
            return "no";

        return HighContrastHandler.ApplyScheme(target) ? "ok" : "no";
    }
}
