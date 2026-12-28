using OneToKeep.Core;
using Photino.NET;

namespace OneToKeep.App;

internal static class Program
{
    /// <summary>
    /// OneToKeep                 opens the app in its own window
    /// OneToKeep --serve [port]  no window; prints the address. For development.
    /// OneToKeep --data folder   keeps the app's own data somewhere else
    /// OneToKeep --open file     opens a saved list
    /// </summary>
    [STAThread]
    private static int Main(string[] args)
    {
        try { return Run(args); }
        catch (Exception e)
        {
            Console.Error.WriteLine(e);
            if (!args.Contains("--serve")) Desktop.Say("OneToKeep could not start.\n\n" + e.Message);
            return 1;
        }
    }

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
            else Desktop.Say("OneToKeep is already open. Look for its window, or its icon in the Dock.");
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
            ShowWindow(state, server);
        }
        return 0;
    }

    /// <summary>Shows the review page, and waits until the window is closed.</summary>
    private static void ShowWindow(AppState state, LocalServer server)
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        // The page saves a choice right after the click. When the window is closed just then, this waits until it is saved.
        bool saving = false, closing = false, waited = false, done = false;
        PhotinoWindow window = null!;
        void Close() => Task.Run(() => { if (!done) window.Invoke(window.Close); });
        bool MayClose()
        {
            if (!saving || waited)
            {
                // Moving stops after the current step, and a stopped scan continues quickly next time.
                if (!done) state.Dispose();
                return done = true;
            }
            if (!closing)
            {
                closing = true;
                Task.Delay(TimeSpan.FromSeconds(5)).ContinueWith(_ => { waited = true; Close(); }); // the page may have stopped
            }
            return false;
        }
        window = new PhotinoWindow()
            .SetLogVerbosity(0)
            .SetTitle("OneToKeep")
            .SetUseOsDefaultSize(false)
            .SetSize(1280, 820)
            .SetMinSize(560, 480)
            .Center()
            .SetDevToolsEnabled(false)
            .SetContextMenuEnabled(false)
            .SetGrantBrowserPermissions(false)
            .SetMediaAutoplayEnabled(true) // "Play all" starts several videos with one click
            .RegisterWebMessageReceivedHandler((_, text) => { saving = text == "saving"; if (closing && !saving) Close(); })
            .RegisterWindowCreatedHandler((_, _) => Desktop.BeforeQuit(MayClose))
            .RegisterWindowClosingHandler((_, _) => !MayClose());
        // The page asks from another thread, and macOS shows dialogs on the main one only.
        server.PickFolders = several =>
        {
            string[]? chosen = null;
            window.Invoke(() => chosen = window.ShowOpenFolder(several ? "Choose one or more folders (hold Cmd to choose several)" : "Choose a folder", home, several));
            return chosen ?? [];
        };
        server.PickList = save =>
        {
            string? chosen = null;
            (string, string[])[] kind = [("OneToKeep list", ["onetokeep"])];
            window.Invoke(() => chosen = save ? window.ShowSaveFile("Save the list", Path.Combine(home, "My list.onetokeep"), kind) : window.ShowOpenFile("Open a list", home, false, kind).FirstOrDefault());
            if (string.IsNullOrEmpty(chosen)) return null;
            return save && !chosen.EndsWith(".onetokeep", StringComparison.OrdinalIgnoreCase) ? chosen + ".onetokeep" : chosen;
        };
        window.Load(new Uri(server.StartUrl));
        window.WaitForClose();
    }

    private static string? After(string[] args, string name)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length && !args[i + 1].StartsWith("--") ? args[i + 1] : null;
    }
}
