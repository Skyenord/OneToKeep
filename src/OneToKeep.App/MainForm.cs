using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace OneToKeep.App;

/// <summary>The app window. It shows the review page.</summary>
internal sealed class MainForm : Form
{
    private static readonly Color Back = Color.FromArgb(15, 19, 27);

    private readonly AppState _state;
    private readonly LocalServer _server;
    private CoreWebView2? _page;
    private bool _closing;

    public MainForm(AppState state, LocalServer server)
    {
        _state = state;
        _server = server;
        Text = "OneToKeep";
        BackColor = Back;
        ForeColor = Color.WhiteSmoke;
        Font = new Font("Segoe UI", 11);
        StartPosition = FormStartPosition.CenterScreen;
        using (var icon = Assembly.GetExecutingAssembly().GetManifestResourceStream("app.ico")!) Icon = new Icon(icon);
        server.PickFolders = Pick;
        server.PickList = PickList;
        ShowPage();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int dark = 1;
        _ = DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int)); // dark title bar
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    private void ShowPage()
    {
        ClientSize = new Size(LogicalToDeviceUnits(1280), LogicalToDeviceUnits(820));
        MinimumSize = new Size(LogicalToDeviceUnits(560), LogicalToDeviceUnits(480));
        var view = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = Back };
        Controls.Add(view);
        Load += async (_, _) =>
        {
            try
            {
                await view.EnsureCoreWebView2Async(await CoreWebView2Environment.CreateAsync(null, Path.Combine(_state.CacheFolder, "webview"),
                    new CoreWebView2EnvironmentOptions { IsCustomCrashReportingEnabled = true }));
                var core = _page = view.CoreWebView2;
                core.Settings.AreDevToolsEnabled = false;
                core.Settings.IsStatusBarEnabled = false;
                core.Settings.IsPasswordAutosaveEnabled = false;
                core.Settings.IsGeneralAutofillEnabled = false;
                core.Settings.IsReputationCheckingRequired = false; // it only ever shows its own page, so no address has to be checked online
                core.NewWindowRequested += (_, e) => e.Handled = true;
                core.NavigationStarting += (_, e) => e.Cancel = !e.Uri.StartsWith(_server.Origin, StringComparison.Ordinal);
                core.ProcessFailed += (_, e) => BeginInvoke(() => PageFailed(core, e.ProcessFailedKind));
                core.Navigate(_server.StartUrl);
                view.Focus();
            }
            catch (Exception e) when (e is COMException or WebView2RuntimeNotFoundException or InvalidOperationException or UnauthorizedAccessException)
            {
                Fail(e.Message);
            }
        };
    }

    /// <summary>A page that crashed is loaded again. Choices are saved as they are made, so nothing is lost.</summary>
    private void PageFailed(CoreWebView2 core, CoreWebView2ProcessFailedKind kind)
    {
        if (kind == CoreWebView2ProcessFailedKind.BrowserProcessExited) Fail("The part of Windows that shows the page has stopped.");
        else if (kind is CoreWebView2ProcessFailedKind.RenderProcessExited or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive) core.Reload();
    }

    private void Fail(string why)
    {
        MessageBox.Show(this, "OneToKeep could not show its page.\n\n" + why + "\n\nYour choices are saved. Please start the app again.", "OneToKeep", MessageBoxButtons.OK, MessageBoxIcon.Error);
        Close();
    }

    private IReadOnlyList<string> Pick(bool several) => Invoke(() =>
    {
        string title = several ? "Choose one or more folders (hold Ctrl to choose several)" : "Choose a folder";
        using var dialog = new FolderBrowserDialog { Description = title, UseDescriptionForTitle = true, ShowNewFolderButton = !several, Multiselect = several };
        return dialog.ShowDialog(this) == DialogResult.OK ? several ? dialog.SelectedPaths : [dialog.SelectedPath] : (IReadOnlyList<string>)[];
    });

    private string? PickList(bool save) => Invoke(() =>
    {
        using FileDialog dialog = save ? new SaveFileDialog { FileName = "My list.onetokeep" } : new OpenFileDialog();
        dialog.Filter = "OneToKeep list (*.onetokeep)|*.onetokeep";
        return dialog.ShowDialog(this) == DialogResult.OK ? dialog.FileName : null;
    });

    /// <summary>The page saves a choice right after the click. When the window is closed just then, this waits until it is saved.</summary>
    private async void CloseWhenSaved()
    {
        try
        {
            var limit = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < limit && await _page!.ExecuteScriptAsync("saving !== null").WaitAsync(TimeSpan.FromSeconds(2)) == "true") await Task.Delay(30);
        }
        catch (Exception e) when (e is TimeoutException or COMException or InvalidOperationException) { } // the page has stopped, so there is nothing to wait for
        Close();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (!e.Cancel && !_closing && _page != null && e.CloseReason != CloseReason.WindowsShutDown)
        {
            _closing = e.Cancel = true;
            CloseWhenSaved();
            return;
        }
        // Moving stops after the current step, and a stopped scan continues quickly next time.
        if (!e.Cancel) _state.Dispose();
    }
}
