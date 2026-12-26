using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.Core;

namespace OneToKeep.App;

internal static class Program
{
    /// <summary>
    /// OneToKeep.exe                 opens the app in its own window
    /// OneToKeep.exe --serve [port]  no window; prints the address. For development.
    /// OneToKeep.exe --data folder   keeps the app's own data somewhere else
    /// OneToKeep.exe --open file     opens a saved list
    /// </summary>
    [STAThread]
    private static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        // A program with a window has no console of its own, so it borrows the one it was started from.
        if (args.Contains("--serve") && GetStdHandle(StandardOutput) is 0 or -1) AttachConsole(-1);
        try { return Run(args); }
        catch (Exception e)
        {
            if (args.Contains("--serve")) Console.Error.WriteLine(e);
            else MessageBox.Show("OneToKeep could not start.\n\n" + e.Message, "OneToKeep", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    private const int StandardOutput = -11;
    [DllImport("kernel32.dll")]
    private static extern nint GetStdHandle(int which);
    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int process);

    private static int Run(string[] args)
    {
        string data = After(args, "--data") is { } folder ? Path.GetFullPath(folder) : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OneToKeep");
        Directory.CreateDirectory(data);

        // Two copies of the app writing the same decisions would be unsafe, so the data folder is locked while in use.
        FileStream single;
        try { single = new FileStream(Path.Combine(data, "in-use.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose); }
        catch (IOException)
        {
            if (args.Contains("--serve")) Console.Error.WriteLine("OneToKeep is already running.");
            else MessageBox.Show("OneToKeep is already open. Look for its window on the taskbar.", "OneToKeep", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 1;
        }

        if (!args.Contains("--serve") && !HasWebView())
            using (single)
            {
                if (MessageBox.Show("OneToKeep needs Microsoft Edge WebView2 to show its window. It is free, and a normal part of Windows 11, but it is missing here.\n\nOpen Microsoft's download page?", "OneToKeep", MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                    Process.Start(new ProcessStartInfo("https://developer.microsoft.com/microsoft-edge/webview2/") { UseShellExecute = true })?.Dispose();
                return 1;
            }

        using (single)
        using (var state = new AppState(data))
        using (var server = new LocalServer(state, int.TryParse(After(args, "--serve"), out int port) ? port : 0))
        {
            if (After(args, "--open") is { } list) state.OpenList(Path.GetFullPath(list));
            if (args.Contains("--serve"))
            {
                Console.WriteLine(server.StartUrl);
                Thread.Sleep(Timeout.Infinite);
            }
            Application.Run(new MainForm(state, server));
        }
        return 0;
    }

    private static string? After(string[] args, string name)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length && !args[i + 1].StartsWith("--") ? args[i + 1] : null;
    }

    private static bool HasWebView()
    {
        try { return !string.IsNullOrEmpty(CoreWebView2Environment.GetAvailableBrowserVersionString()); }
        catch (WebView2RuntimeNotFoundException) { return false; }
    }
}
