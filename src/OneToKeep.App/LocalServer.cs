using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OneToKeep.Core;

namespace OneToKeep.App;

/// <summary>
/// Serves the review page to this computer only. Every request needs a secret that is new each time the app starts,
/// so other programs, other users and web pages cannot read the person's files through it.
/// </summary>
public sealed class LocalServer : IDisposable
{
    private readonly AppState _state;
    private readonly Thumbnails _thumbnails;
    private readonly VideoClips _clips;
    private readonly HttpListener _listener = new();
    private readonly string _secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
    private readonly int _port;
    private readonly string _cookie;
    private static readonly string Version = typeof(LocalServer).Assembly.GetName().Version!.ToString(3);

    /// <summary>Asks for one or several folders with the normal Windows dialog. Null when there is no window.</summary>
    public Func<bool, IReadOnlyList<string>>? PickFolders { get; set; }
    /// <summary>Asks for a list file, to save (true) or to open.</summary>
    public Func<bool, string?>? PickList { get; set; }

    public string StartUrl => $"http://localhost:{_port}/?key={_secret}";
    public string Origin => $"http://localhost:{_port}/";

    public LocalServer(AppState state, int port = 0)
    {
        _state = state;
        _thumbnails = new Thumbnails(Path.Combine(state.CacheFolder, "previews"));
        _clips = new VideoClips(Path.Combine(state.CacheFolder, "clips"));
        _port = port != 0 ? port : FreePort();
        _cookie = "onetokeep" + _port;
        _listener.Prefixes.Add(Origin);
        _listener.Start();
        ThreadPool.GetMinThreads(out int workers, out int io);
        ThreadPool.SetMinThreads(Math.Max(workers, 32), io);
        new Thread(Listen) { IsBackground = true, Name = "Local server" }.Start();
    }

    private static int FreePort()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        return ((IPEndPoint)probe.LocalEndpoint).Port;
    }

    private void Listen()
    {
        while (_listener.IsListening)
        {
            try { var context = _listener.GetContext(); ThreadPool.QueueUserWorkItem(_ => Handle(context)); }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or InvalidOperationException) { return; }
        }
    }

    // ---- Requests ----

    private void Handle(HttpListenerContext c)
    {
        try
        {
            var q = c.Request;
            c.Response.Headers["X-Content-Type-Options"] = "nosniff";
            c.Response.Headers["Referrer-Policy"] = "no-referrer";
            c.Response.Headers["Cache-Control"] = "no-store";
            if (q.UserHostName != $"localhost:{_port}" || q.Headers["Sec-Fetch-Site"] is "cross-site" or "same-site") { Text(c, 403, "Forbidden"); return; }
            string path = q.Url!.AbsolutePath;
            if (path == "/" && Arg(q, "key") is { } key)
            {
                if (!IsSecret(key)) { Text(c, 403, "Forbidden"); return; }
                c.Response.Headers["Set-Cookie"] = $"{_cookie}={_secret}; HttpOnly; SameSite=Strict; Path=/";
                c.Response.Redirect("/");
                return;
            }
            if (!IsSecret(q.Cookies[_cookie]?.Value)) { Text(c, 403, "Please open this page from the OneToKeep app."); return; }
            if (q.HttpMethod == "POST")
            {
                if (q.Headers["X-Review"] != "1") { Text(c, 403, "Forbidden"); return; }
                using var body = JsonDocument.Parse(q.InputStream);
                Json(c, Post(path, body.RootElement));
            }
            else if (q.HttpMethod is "GET" or "HEAD") Get(c, path);
            else Text(c, 405, "Not allowed");
        }
        catch (HttpListenerException) { } // the page stopped reading, which is normal when skipping through a video
        catch (Exception e) { TryFail(c, e); }
        finally { try { c.Response.Close(); } catch (Exception e) when (e is HttpListenerException or InvalidOperationException) { } }
    }

    private static void TryFail(HttpListenerContext c, Exception e)
    {
        int code = e switch
        {
            BusyException => 409,
            FileNotFoundException or DirectoryNotFoundException or KeyNotFoundException => 404,
            ArgumentException or JsonException or FormatException => 400,
            _ => 500,
        };
        try { Text(c, code, e.Message); } catch (Exception x) when (x is HttpListenerException or InvalidOperationException) { }
    }

    private bool IsSecret(string? value) => value != null && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(value), Encoding.UTF8.GetBytes(_secret));

    private void Get(HttpListenerContext c, string path)
    {
        var q = c.Request;
        switch (path)
        {
            case "/": Page(c, "index.html", "text/html; charset=utf-8", _state.Settings.Theme == "light" ? ("<html lang=\"en\">", "<html lang=\"en\" class=\"light\">") : null); break;
            case "/app.js": Page(c, "app.js", "text/javascript; charset=utf-8"); break;
            case "/app.css": Page(c, "app.css", "text/css; charset=utf-8"); break;
            case "/logo.png": Page(c, "logo.png", "image/png"); break;
            case "/favicon.png": Page(c, "favicon.png", "image/png"); break;
            case "/wordmark.png": Page(c, "wordmark.png", "image/png"); break;
            case "/wordmark-light.png": Page(c, "wordmark-light.png", "image/png"); break;
            case "/squirrel-run.png" or "/squirrel-carry.png" or "/squirrel-dig.png": Page(c, path[1..], "image/png"); break;
            case "/api/data": Json(c, Data()); break;
            case "/api/state": Json(c, new { files = _state.Current().Decisions, folders = _state.Current().Choices, trims = _state.Current().Trims, suggested = _state.Current().SuggestedMarks }); break;
            case "/api/held": Json(c, Held()); break;
            case "/api/settings": Json(c, _state.Settings); break;
            case "/api/scan": Json(c, _state.ScanStatus()); break;
            case "/api/problems": Json(c, _state.Current().Scan.Problems); break;
            case "/api/drives": Json(c, Drives()); break;
            case "/api/move": Json(c, _state.MoveStatus()); break;
            case "/api/history": Json(c, History()); break;
            case "/api/storage": Json(c, new { version = Version, folder = _state.DataFolder, previews = _thumbnails.Folder.Size + _clips.Folder.Size }); break;
            case "/api/folder": Json(c, ListFolder(int.Parse(Need(q, "i")))); break;
            case "/api/tree": Json(c, ListTree(int.Parse(Need(q, "i")))); break;
            case "/api/trim": Json(c, Trim(q)); break;
            case "/clip":
                if (_clips.Get(Resolve(int.Parse(Need(q, "f")), Need(q, "n"))) is { } clip) SendFile(c, clip, "video/mp4"); else Text(c, 404, "This video can't be shown here");
                break;
            case "/file":
                string file = Resolve(int.Parse(Need(q, "f")), Need(q, "n"));
                SendFile(c, file, Mime(file));
                break;
            case "/thumb":
                string source = Resolve(int.Parse(Need(q, "f")), Need(q, "n"));
                int size = Math.Clamp(int.Parse(Need(q, "s")), 64, 1600);
                if (_thumbnails.Get(source, File.GetLastWriteTimeUtc(PathTools.Long(source)), size) is not { } picture) { Text(c, 404, "No preview"); break; }
                c.Response.Headers["Cache-Control"] = "private, max-age=3600";
                Bytes(c, 200, "image/jpeg", picture);
                break;
            default: Text(c, 404, "Not found"); break;
        }
    }

    private object Post(string path, JsonElement body)
    {
        switch (path)
        {
            case "/api/decide":
                var changes = body.GetProperty("files").EnumerateObject().ToDictionary(p => int.Parse(p.Name), p => p.Value.GetString());
                var folders = body.TryGetProperty("folders", out var fo) && fo.ValueKind == JsonValueKind.Object ? fo.EnumerateObject().ToDictionary(p => int.Parse(p.Name), p => p.Value.Deserialize<FolderChoice?>(JsonStore.Options)) : null;
                var trims = body.TryGetProperty("trims", out var tr) && tr.ValueKind == JsonValueKind.Object ? tr.EnumerateObject().ToDictionary(p => int.Parse(p.Name), p => p.Value.Deserialize<TrimChoice?>(JsonStore.Options)) : null;
                var suggested = body.TryGetProperty("suggested", out var su) && su.ValueKind == JsonValueKind.Array ? su.Deserialize<HashSet<int>>() : null;
                return _state.Decide(body.GetProperty("scan").GetString()!, changes, folders, trims, suggested);
            case "/api/open": return OpenLocal(body.GetProperty("f").GetInt32(), body.GetProperty("n").GetString() ?? "", body.GetProperty("mode").GetString()!);
            case "/api/pick": return new { available = PickFolders != null, paths = PickFolders?.Invoke(body.TryGetProperty("several", out var several) && several.GetBoolean()) ?? [] };
            case "/api/exists": return new { path = Existing(body.GetProperty("path").GetString()!) };
            case "/api/place": return Place(body.GetProperty("path").GetString()!);
            case "/api/look": _state.SaveLook(body.TryGetProperty("theme", out var t) ? t.GetString() : null, body.TryGetProperty("view", out var v) ? v.GetString() : null); break;
            case "/api/holding/open": OpenHolding(body.GetProperty("path").GetString()!); break;
            case "/api/later": _state.RemindLater(); break;
            case "/api/list/open":
            case "/api/list/save":
                bool save = path.EndsWith("save");
                if (PickList == null) throw new BusyException("Lists can only be opened and saved in the app window.");
                if (PickList(save) is not { } listFile) return new { ok = false };
                if (save) _state.SaveList(listFile); else _state.OpenList(listFile);
                break;
            case "/api/storage/open": Process.Start("explorer.exe", $"\"{_state.DataFolder}\"")?.Dispose(); break;
            case "/api/storage/clear": _thumbnails.Folder.Clear(); _clips.Folder.Clear(); break;
            case "/api/settings": _state.SaveSettings(body.Deserialize<AppSettings>(JsonStore.Options)!); return _state.Settings;
            case "/api/scan/start": _state.StartScan(body.GetProperty("locations").Deserialize<List<string>>()!); break;
            case "/api/scan/pause": _state.PauseScan(); break;
            case "/api/scan/resume": _state.ResumeScan(); break;
            case "/api/scan/stop": _state.ResumeScan(); _state.Stop(); break;
            case "/api/plan": return Plan(_state.MakePlan(body.GetProperty("scan").GetString()!, body.TryGetProperty("only", out var only) && only.ValueKind == JsonValueKind.Array ? only.Deserialize<HashSet<int>>() : null));
            case "/api/move/start": _state.StartMove(body.GetProperty("plan").GetString()!); break;
            case "/api/move/stop": _state.Stop(); break;
            case "/api/check/start": _state.StartCheck(body.GetProperty("run").GetString()!); break;
            case "/api/delete/start": _state.StartDelete(body.GetProperty("runs").EnumerateArray().Select(r => (r.GetProperty("run").GetString()!, r.GetProperty("approval").GetString()!)).ToList()); break;
            case "/api/restore":
                _state.StartRestore(body.GetProperty("run").GetString()!, body.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array ? items.Deserialize<List<int>>() : null);
                break;
            default: throw new KeyNotFoundException("Not found");
        }
        return new { ok = true };
    }

    // ---- Answers ----

    private object Data()
    {
        var session = _state.Session;
        if (session == null) return new { id = (string?)null };
        lock (session.Lock)
        {
            var scan = session.Scan;
            var volumes = scan.Roots.Select(r => r.Volume).Distinct().ToList();
            var changes = _state.Journal.FolderChanges(scan.Id);
            return new
            {
                id = scan.Id,
                finished = scan.FinishedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm"),
                counts = scan.Counts,
                folders = Enumerable.Range(0, session.FolderCount).Select(session.FolderPath).ToList(),
                total = scan.Folders.Select(f => Math.Max(0, f.FileCount + changes.GetValueOrDefault(f.Path))).ToList(),
                step = scan.Folders.Select(f => f.Root),
                steps = scan.Roots.Select(r => r.Name ?? r.Path),
                drive = Enumerable.Range(0, session.FolderCount).Select(f => volumes.IndexOf(DriveOf(session, f))).ToList(),
                drives = volumes.Select(v => scan.Roots.First(r => r.Volume == v).VolumeName),
                files = session.Files.Select((f, i) => new object?[] { f.Group, f.Folder, f.Name, f.Size, f.ModifiedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm"), (int)session.Roles[i], f.Links, f.AddedUtc?.ToLocalTime().ToString("yyyy-MM-dd"), session.Reasons[i] }).ToList(),
                quick = session.QuickFolders, homes = session.HomeFolders, imported = scan.Suggested != null,
                gone = session.Gone.ToList(),
            };
        }
    }

    private static uint DriveOf(ReviewSession session, int folder)
    {
        try { return session.VolumeOfFolder(folder); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 0; } // the drive is unplugged
    }

    /// <summary>Gives a folder that was typed or picked a number, so files can be moved into it.</summary>
    private object Place(string typed)
    {
        string path = Existing(typed);
        if (PathTools.IsInHolding(path + "\\")) throw new ArgumentException("Files in the holding folder wait to be deleted, so it can't be a place to keep something.");
        var session = _state.Current();
        int n = session.FolderNumber(path);
        return new { n, path = session.FolderPath(n) };
    }

    private static string Existing(string typed)
    {
        string path = PathTools.Normalize(typed);
        return Directory.Exists(PathTools.Long(path)) ? path : throw new ArgumentException("That folder was not found: " + path);
    }

    /// <summary>Whether a video can be trimmed, where it can start, and how large the part to keep would be.</summary>
    private object Trim(HttpListenerRequest q)
    {
        string path = Resolve(int.Parse(Need(q, "f")), Need(q, "n"));
        if (!VideoTrimmer.CanTry(path)) return new { why = "Only MP4 and MOV videos can be trimmed without losing quality." };
        try
        {
            using var stream = new FileStream(PathTools.Long(path), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var video = new VideoTrimmer(stream);
            if (Arg(q, "start") is not { } start) return new { video.Length, video.Starts, size = stream.Length };
            var look = video.Look(double.Parse(start, CultureInfo.InvariantCulture), double.Parse(Need(q, "end"), CultureInfo.InvariantCulture));
            return new { look.Start, look.End, look.Size };
        }
        catch (TrimException e) { return new { why = e.Message }; }
    }

    private static object Plan(MovePlan plan) => new
    {
        trims = plan.Trims,
        plan.Id, plan.Ready, plan.Bytes, plan.Places, total = plan.Moves.Count,
        placed = plan.Moves.Where(m => m.Problem == null && m.Kind == MoveKind.Place).Select(m => new { m.From, m.To }),
        problems = plan.Moves.Where(m => m.Problem != null).Select(m => new { m.From, reason = m.Problem }),
        extras = plan.Moves.Where(m => m.Problem == null && m.Kind == MoveKind.Extra).Select(m => new { m.FileId, m.From, m.KeptCopy, m.Size }),
    };

    /// <summary>What waits in the holding folder, for all clean-ups together. Shown often, so without the files themselves.</summary>
    private object Held()
    {
        int files = 0, full = 0;
        long bytes = 0, fullBytes = 0;
        bool any = false;
        DateTime? oldest = null;
        var emptied = new List<string>();
        var delete = new List<object>();
        foreach (var run in _state.Journal.Runs)
            lock (run)
            {
                any |= run.Skipped.Count > 0 || run.Items.Any(i => i.State != MoveState.NotMoved);
                emptied.AddRange(run.Items.Where(i => i.Kind == MoveKind.Folder && i.State == MoveState.Held).Select(i => i.From));
                var held = run.Items.Where(i => i.Kind == MoveKind.Extra && i.State == MoveState.Held).ToList();
                var whole = run.Items.Where(i => i.IsReplaced).ToList();
                files += held.Count; bytes += held.Sum(i => i.Size); full += whole.Count; fullBytes += whole.Sum(i => i.Size);
                if (held.Count > 0 && (oldest == null || run.StartedUtc < oldest)) oldest = run.StartedUtc;
                var ready = run.Items.Where(i => i.CanBeDeleted).ToList();
                if (ready.Count > 0) delete.Add(new { run = run.Id, approval = Mover.ApprovalFor(run), files = ready.Count, bytes = ready.Sum(i => i.Size) });
            }
        int days = oldest is { } since ? (int)(DateTime.UtcNow - since).TotalDays : 0;
        return new { any, files, bytes, full, fullBytes, emptied, delete, holding = _state.Journal.Runs.SelectMany(HoldingFolders).Select(PathTools.ParentOf).Distinct(StringComparer.OrdinalIgnoreCase).ToList(), days, remind = days >= 30 && (_state.Settings.RemindAfterUtc is not { } later || later < DateTime.UtcNow) };
    }

    private object History() => _state.Journal.Runs.Reverse().Select(run =>
    {
        lock (run) return new
        {
            run.Id, started = run.StartedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm"),
            held = Count(run, MoveKind.Extra, MoveState.Held), restored = run.Items.Count(i => i.Kind != MoveKind.Folder && i.State == MoveState.Restored),
            heldBytes = run.Items.Where(i => i.Kind == MoveKind.Extra && i.State == MoveState.Held).Sum(i => i.Size),
            places = Count(run, MoveKind.Place, MoveState.Held), folders = Count(run, MoveKind.Folder, MoveState.Held),
            emptied = run.Items.Where(i => i.Kind == MoveKind.Folder && i.State == MoveState.Held).Select(i => i.From).ToList(),
            isChecked = run.Items.Count(i => i.Kind == MoveKind.Extra && i.State == MoveState.Held && i.CheckedCopy != null),
            deleted = Count(run, MoveKind.Extra, MoveState.Deleted), deletedBytes = run.Items.Where(i => i.Kind != MoveKind.FullVideo && i.State == MoveState.Deleted).Sum(i => i.Size),
            fullVideos = run.Items.Count(i => i.IsReplaced), fullBytes = run.Items.Where(i => i.IsReplaced).Sum(i => i.Size), fullSaved = run.Items.Where(i => i.IsReplaced).Sum(i => i.Size - i.TrimmedSize!.Value), fullApproval = Mover.ApprovalFor(run, true),
            fullDeleted = Count(run, MoveKind.FullVideo, MoveState.Deleted),
            canUndo = run.Items.Any(i => i.State == MoveState.Held), canDelete = run.Items.Count(i => i.CanBeDeleted), canDeleteBytes = run.Items.Where(i => i.CanBeDeleted).Sum(i => i.Size), approval = Mover.ApprovalFor(run),
            holding = HoldingFolders(run),
            itemCount = run.Items.Count(i => i.State != MoveState.NotMoved),
            items = run.Items.Where(i => i.State != MoveState.NotMoved).OrderBy(i => i.Kind).Take(2000).Select(i => new { i.Number, i.From, i.Held, keptCopy = i.CheckedCopy ?? i.KeptCopy, i.Size, i.RestoredTo, state = i.State.ToString(), kind = i.Kind.ToString(), isChecked = i.CheckedCopy != null }).ToList(),
            skipped = run.Skipped.Take(500).ToList(), skippedCount = run.Skipped.Count,
        };
    }).ToList();

    private static int Count(MoveRun run, MoveKind kind, MoveState state) => run.Items.Count(i => i.Kind == kind && i.State == state);

    /// <summary>The dated folders in which files of this clean-up wait, one for each drive.</summary>
    private static List<string> HoldingFolders(MoveRun run)
    {
        string mark = $"\\{run.Id}\\";
        lock (run)
            return run.Items.Where(i => i.Kind is MoveKind.Extra or MoveKind.FullVideo && i.State == MoveState.Held).Select(i => (i.Held, At: i.Held.IndexOf(mark, StringComparison.OrdinalIgnoreCase)))
                .Where(h => h.At > 0).Select(h => h.Held[..(h.At + mark.Length - 1)]).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Opens a holding folder in File Explorer. Only folders from the move log, so the page can't open anything else.</summary>
    private void OpenHolding(string path)
    {
        if (_state.Journal.Runs.SelectMany(HoldingFolders).SelectMany(f => new[] { f, PathTools.ParentOf(f) }).FirstOrDefault(f => f.Equals(path, StringComparison.OrdinalIgnoreCase)) is not { } folder) throw new KeyNotFoundException("That is not a holding folder.");
        if (!Directory.Exists(folder)) throw new BusyException("That folder is not there now. Is the drive plugged in?");
        Process.Start("explorer.exe", $"\"{folder}\"")?.Dispose();
    }

    private static object Drives() => DriveInfo.GetDrives().Where(d => d.IsReady).Select(d => new { path = d.Name, label = d.VolumeLabel, total = d.TotalSize, free = d.AvailableFreeSpace, kind = d.DriveType.ToString() }).ToList();

    private object ListFolder(int index)
    {
        string folder = _state.Current().FolderPath(index);
        var files = new List<object[]>();
        int subfolders = 0;
        foreach (var e in new DirectoryInfo(PathTools.Long(folder)).EnumerateFileSystemInfos())
        {
            if (e is FileInfo f) files.Add([f.Name, f.Length, f.LastWriteTime.ToString("yyyy-MM-dd HH:mm"), PathTools.IsCloudOnly(f.Attributes)]);
            else subfolders++;
        }
        return new { files, subfolders };
    }

    /// <summary>Everything in a folder and its subfolders. Subfolders that were not in the scan list get a number here.</summary>
    private object ListTree(int start)
    {
        const int limit = 20000;
        var session = _state.Current();
        var files = new List<object[]>();
        var dirs = new Dictionary<int, string>();
        var todo = new Stack<string>([session.FolderPath(start)]);
        int unread = 0;
        bool more = false;
        while (!more && todo.TryPop(out string? folder))
        {
            int n = session.FolderNumber(folder);
            dirs[n] = folder;
            try
            {
                foreach (var e in new DirectoryInfo(PathTools.Long(folder)).EnumerateFileSystemInfos("*", new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false }))
                {
                    if (e is DirectoryInfo)
                    {
                        if (e.Name.Equals(PathTools.HoldingFolderName, StringComparison.OrdinalIgnoreCase)) continue;
                        if (e.Attributes.HasFlag(FileAttributes.ReparsePoint) && !PathTools.IsCloudOnly(e.Attributes)) unread++; else todo.Push(PathTools.Join(folder, e.Name));
                        continue;
                    }
                    if (files.Count >= limit) { more = true; break; }
                    files.Add([n, e.Name, ((FileInfo)e).Length, e.LastWriteTime.ToString("yyyy-MM-dd HH:mm"), PathTools.IsCloudOnly(e.Attributes)]);
                }
            }
            catch (Exception e) when (folder != session.FolderPath(start) && e is IOException or UnauthorizedAccessException) { unread++; }
        }
        return new { files, dirs, unread, more };
    }

    /// <summary>Only plain file names directly inside folders from the scan, or folders the person looked into, can be reached.</summary>
    private string Resolve(int folder, string name)
    {
        var session = _state.Current();
        if (folder < 0 || folder >= session.FolderCount || name is "" or "." or ".." || name.IndexOfAny(['\\', '/', ':', '"', '<', '>', '|', '*', '?']) >= 0) throw new ArgumentException("Bad file name");
        string path = PathTools.Join(session.FolderPath(folder), name);
        var info = new FileInfo(PathTools.Long(path));
        if (!info.Exists) throw new FileNotFoundException("File not found");
        if (PathTools.IsCloudOnly(info.Attributes)) throw new FileNotFoundException("This file is only in the cloud");
        return path;
    }

    // Only ordinary media and documents. Programs and scripts are never started from here.
    private static readonly HashSet<string> Openable = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".heic", ".cr2", ".cr3", ".nef", ".arw", ".dng", ".rw2", ".tif", ".tiff", ".webp", ".avif",
        ".mov", ".mp4", ".m4v", ".mpg", ".mpeg", ".avi", ".wmv", ".m2ts", ".mts", ".flv", ".mkv", ".webm", ".mp3", ".wav", ".wma", ".m4a", ".flac", ".ogg",
        ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".odt", ".ods", ".odp", ".txt", ".rtf", ".csv",
    };

    private object OpenLocal(int folder, string name, string mode)
    {
        if (mode == "folder")
        {
            string path = _state.Current().FolderPath(folder);
            if (!Directory.Exists(path)) return new { ok = false, message = "That folder was not found." };
            Process.Start("explorer.exe", $"\"{path}\"")?.Dispose();
            return new { ok = true };
        }
        string file = Resolve(folder, name);
        if (mode == "show") { Process.Start("explorer.exe", $"/select,\"{file}\"")?.Dispose(); return new { ok = true }; }
        if (!Openable.Contains(Path.GetExtension(file))) return new { ok = false, message = "This type of file is not opened from here." };
        Process.Start(new ProcessStartInfo(file) { UseShellExecute = true })?.Dispose();
        return new { ok = true };
    }

    // ---- Sending ----

    private static string? Arg(HttpListenerRequest q, string name)
    {
        foreach (string part in q.Url!.Query.TrimStart('?').Split('&'))
        {
            int i = part.IndexOf('=');
            if (i > 0 && part[..i] == name) return Uri.UnescapeDataString(part[(i + 1)..]);
        }
        return null;
    }

    private static string Need(HttpListenerRequest q, string name) => Arg(q, name) ?? throw new ArgumentException("Missing " + name);

    private static void Page(HttpListenerContext c, string name, string type, (string Old, string New)? change = null)
    {
        c.Response.Headers["Content-Security-Policy"] = "default-src 'none'; script-src 'self'; style-src 'self'; img-src 'self'; media-src 'self'; frame-src 'self'; connect-src 'self'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("wwwroot/" + name)!;
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        Bytes(c, 200, type, change is { } x ? Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(memory.ToArray()).Replace(x.Old, x.New)) : memory.ToArray());
    }

    private static void Json(HttpListenerContext c, object value) => Bytes(c, 200, "application/json; charset=utf-8", JsonSerializer.SerializeToUtf8Bytes(value, JsonStore.Options));
    private static void Text(HttpListenerContext c, int code, string text) => Bytes(c, code, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes(text));

    private static void Bytes(HttpListenerContext c, int code, string type, byte[] bytes)
    {
        c.Response.StatusCode = code;
        c.Response.ContentType = type;
        c.Response.ContentLength64 = bytes.Length;
        if (c.Request.HttpMethod != "HEAD") c.Response.OutputStream.Write(bytes);
    }

    /// <summary>Sends a whole file or the part a video player asks for.</summary>
    private static void SendFile(HttpListenerContext c, string path, string type)
    {
        using var stream = new FileStream(PathTools.Long(path), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536);
        c.Response.ContentType = type;
        c.Response.Headers["Accept-Ranges"] = "bytes";
        long start = 0, end = stream.Length - 1;
        if (c.Request.Headers["Range"] is { } range && range.StartsWith("bytes=") && !range.Contains(',') && stream.Length > 0)
        {
            string[] ends = range[6..].Split('-');
            if (ends.Length == 2)
            {
                if (ends[0] == "") { if (long.TryParse(ends[1], out long last)) start = Math.Max(0, stream.Length - last); }
                else { _ = long.TryParse(ends[0], out start); if (long.TryParse(ends[1], out long to)) end = Math.Min(to, stream.Length - 1); }
            }
            if (start < 0 || start > end) { c.Response.StatusCode = 416; c.Response.Headers["Content-Range"] = "bytes */" + stream.Length; return; }
            // A browser opens few connections at once. Short answers leave one free, also when many copies of a video play together.
            end = Math.Min(end, start + (1 << 20) - 1);
            c.Response.StatusCode = 206;
            c.Response.Headers["Content-Range"] = $"bytes {start}-{end}/{stream.Length}";
        }
        long left = end - start + 1;
        c.Response.ContentLength64 = left;
        if (c.Request.HttpMethod == "HEAD") return;
        stream.Position = start;
        var buffer = new byte[262144];
        int n;
        while (left > 0 && (n = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, left))) > 0) { c.Response.OutputStream.Write(buffer, 0, n); left -= n; }
    }

    private static string Mime(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" => "image/jpeg", ".png" => "image/png", ".gif" => "image/gif", ".bmp" => "image/bmp", ".webp" => "image/webp", ".avif" => "image/avif",
        ".mp4" or ".m4v" or ".mov" => "video/mp4", ".webm" => "video/webm",
        ".mp3" => "audio/mpeg", ".wav" => "audio/wav", ".m4a" => "audio/mp4", ".flac" => "audio/flac", ".ogg" => "audio/ogg",
        ".pdf" => "application/pdf", ".txt" => "text/plain", _ => "application/octet-stream",
    };

    public void Dispose() => _listener.Close();
}
