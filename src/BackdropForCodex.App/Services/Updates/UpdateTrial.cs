using System.Diagnostics;
using System.IO;

namespace BackdropForCodex.App.Services.Updates;

internal static class UpdateTrial
{
    private const string Argument = "--backdrop-update-trial";
    private static string EventName(Guid id) => $@"Local\BackdropForCodex.Started.{id:N}";

    internal static bool IsTrial(string[] args) => args.Contains(Argument, StringComparer.Ordinal);

    internal static bool Launch(string candidate, bool enhanced)
    {
        var id = Guid.NewGuid();
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, EventName(id), out var created);
        if (!created)
        {
            return false;
        }

        var start = new ProcessStartInfo(candidate)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(Path.GetDirectoryName(candidate)!)!,
            ArgumentList = { Argument, id.ToString("N") },
        };
        if (enhanced)
        {
            start.ArgumentList.Add("--launch");
        }

        using var child = Process.Start(start);
        if (child is null)
        {
            return false;
        }

        var elapsed = Stopwatch.StartNew();
        while (!ready.WaitOne(100))
        {
            if (child.HasExited)
            {
                return ready.WaitOne(0);
            }

            if (elapsed.Elapsed > TimeSpan.FromSeconds(45))
            {
                // Only the exact child we started, before accepting any launch command.
                if (ready.WaitOne(0))
                {
                    return true;
                }

                child.Kill();
                child.WaitForExit(5000);
                return false;
            }
        }

        return true;
    }

    internal static bool Confirm(string[] args)
    {
        if (args is not [Argument, var token, ..] || !Guid.TryParseExact(token, "N", out var id) ||
            !EventWaitHandle.TryOpenExisting(EventName(id), out var ready))
        {
            return false;
        }

        using (ready)
        {
            return ready.Set();
        }
    }
}
