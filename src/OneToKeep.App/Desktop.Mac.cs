using System.Diagnostics;
using OneToKeep.Core;

namespace OneToKeep.App;

internal sealed record DriveFacts(string Path, string Label, long Total, long Free, string Kind);

/// <summary>What the app asks of macOS outside its own window. It uses the small programs that every Mac has.</summary>
internal static class Desktop
{
    public const string Name = "mac";

    public static void OpenFolder(string path) => Start("/usr/bin/open", path);
    public static void ShowFile(string file) => Start("/usr/bin/open", "-R", file);
    public static void OpenFile(string file) => Start("/usr/bin/open", file);

    public static IEnumerable<DriveFacts> Drives() => MacFolders.Drives().Select(d => new DriveFacts(d.Path, d.Label, d.Facts.TotalSize, d.Facts.AvailableFreeSpace, d.Facts.DriveType.ToString()));

    public static bool LeadsElsewhere(FileSystemInfo entry, string path) => MacFolders.LeadsElsewhere(entry, path);

    private static readonly object _gate = new();
    private static Process? _awake;

    public static void KeepAwake(bool on)
    {
        lock (_gate)
        {
            try
            {
                // It ends by itself when this app does.
                if (on) _awake ??= Start("/usr/bin/caffeinate", "-i", "-w", Environment.ProcessId.ToString());
                else { _awake?.Kill(); _awake?.Dispose(); _awake = null; }
            }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { _awake = null; } // the task itself matters more
        }
    }

    /// <summary>Shows a short message when there is no window of our own.</summary>
    public static void Say(string text) => Run(TimeSpan.FromHours(1), "/usr/bin/osascript", "-e", "on run a", "-e", "display alert \"OneToKeep\" message (item 1 of a)", "-e", "end run", text);

    private static Process? Start(string program, params string[] arguments)
    {
        var start = new ProcessStartInfo(program) { UseShellExecute = false, RedirectStandardInput = true };
        foreach (string a in arguments) start.ArgumentList.Add(a);
        return Process.Start(start);
    }

    /// <summary>Runs a program and gives what it printed, or null when it failed or took too long.</summary>
    public static string? Run(TimeSpan limit, string program, params string[] arguments)
    {
        var start = new ProcessStartInfo(program) { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string a in arguments) start.ArgumentList.Add(a);
        try
        {
            using var p = Process.Start(start)!;
            p.StandardInput.Close();
            var output = p.StandardOutput.ReadToEndAsync();
            _ = p.StandardError.ReadToEndAsync(); // a full pipe would hold the program up
            if (p.WaitForExit(limit)) return p.ExitCode == 0 ? output.GetAwaiter().GetResult() : null;
            p.Kill(entireProcessTree: true);
            return null;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or InvalidOperationException) { return null; }
    }
}
