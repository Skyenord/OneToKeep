using System.Diagnostics;
using OneToKeep.Core;

namespace OneToKeep.App;

public sealed record AppSettings
{
    public IReadOnlyList<string> Locations { get; init; } = [];
    public IReadOnlyList<string> PreferredFolders { get; init; } = [];
    public IReadOnlyList<string> TemporaryWords { get; init; } = SuggestionRules.DefaultTemporaryWords;
    public bool OtherDrivesAreBackups { get; init; } = true;
    public bool UseListSuggestions { get; init; } = true;
    public bool SkipSystemFolders { get; init; } = true;
    public IReadOnlyList<string> SkipFolderNames { get; init; } = ["AppData", ".git", ".svn", ".hg", "node_modules"];

    /// <summary>"light" or "dark".</summary>
    public string Theme { get; init; } = "dark";
    /// <summary>The tab that was open last.</summary>
    public string? View { get; init; }
    /// <summary>How the Clean up page shows the files: "folders", "grid" or "list".</summary>
    public string? CleanView { get; init; }
    /// <summary>The next day to say that removed copies are still waiting in the holding folder.</summary>
    public DateTime? RemindAfterUtc { get; init; }

    public SuggestionRules Rules => new() { PreferredFolders = PreferredFolders, TemporaryWords = TemporaryWords, OtherDrivesAreBackups = OtherDrivesAreBackups, UseListSuggestions = UseListSuggestions };

    /// <summary>Tidies what was typed. Throws when a folder is not a full path.</summary>
    public AppSettings Checked()
    {
        static List<string> Clean(IEnumerable<string>? lines) => (lines ?? []).Select(l => l.Trim()).Where(l => l.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return this with
        {
            Locations = Clean(Locations).Select(PathTools.Normalize).ToList(),
            PreferredFolders = Clean(PreferredFolders).Select(PathTools.Normalize).ToList(),
            TemporaryWords = Clean(TemporaryWords),
            SkipFolderNames = Clean(SkipFolderNames),
        };
    }
}

/// <summary>A scan with its decisions in one file, to open on this computer or keep as a copy.</summary>
public sealed record SavedList(ScanResult Scan, SavedDecisions? Decisions);

/// <summary>What the last move, check, trim, delete or restore did, for the page to tell.</summary>
public sealed record TaskReport(string Kind, MoveOutcome? Move = null, CheckOutcome? Check = null, DeleteOutcome? Delete = null, RestoreOutcome? Restore = null, TrimOutcome? Trim = null);

/// <summary>The request can't be done right now, with a reason for the person.</summary>
public sealed class BusyException(string message) : Exception(message);

/// <summary>Everything the app knows, and the rule that only one long task runs at a time.</summary>
public sealed class AppState : IDisposable
{
    private sealed record Unfinished(IReadOnlyList<string> Locations);

    private readonly object _gate = new();
    private readonly HashCache _cache;
    private readonly Mover _mover;
    private readonly PauseSwitch _pause = new();
    private CancellationTokenSource? _stop;
    private Task _task = Task.CompletedTask;
    private readonly Task _tidy;
    private string _busy = "";           // "", "scan", "move", "check", "trim", "delete" or "restore"
    private MovePlan? _plan;
    private ScanProgress? _scanProgress;
    private MoveProgress? _moveProgress;
    private TaskReport? _moveResult;
    private string? _message;
    private readonly Stopwatch _clock = new();

    public string DataFolder { get; }
    /// <summary>Everything in here can be deleted while the app is closed. It is made again when needed.</summary>
    public string CacheFolder { get; }
    public AppSettings Settings { get; private set; }
    public ReviewSession? Session { get; private set; }
    public MoveJournal Journal { get; }

    public AppState(string dataFolder, Func<string, string>? holdingRootFor = null)
    {
        DataFolder = dataFolder;
        CacheFolder = Path.Combine(dataFolder, "cache");
        Directory.CreateDirectory(CacheFolder);
        Settings = JsonStore.Load<AppSettings>(At("settings.json")) ?? new AppSettings();
        _cache = new HashCache(Path.Combine(CacheFolder, "hash-cache.jsonl"));
        Journal = new MoveJournal(At("moves"));
        _mover = new Mover(Journal, holdingRootFor) { LengthOf = VideoClips.LengthOf };
        _tidy = Task.Run(_mover.TidyFinished); // not here, because a sleeping drive takes seconds to answer
        try
        {
            if (JsonStore.Load<ScanResult>(At("scan.json")) is not { } scan) _message = File.Exists(At("scan.json")) ? DamagedList : null;
            else if (scan.Format > ScanResult.NewestFormat) _message = "The saved list was made by a newer version of OneToKeep. Use that version, or search again.";
            else if (!IsSound(scan)) _message = DamagedList;
            else Session = NewSession(scan);
        }
        catch (Exception e) when (e is NullReferenceException or ArgumentException or IndexOutOfRangeException or InvalidOperationException) { _message = DamagedList; }
    }

    private const string DamagedList = "The saved list is damaged. Please search again. Your files were not changed.";
    private string At(string name) => Path.Combine(DataFolder, name);
    private ReviewSession NewSession(ScanResult scan)
    {
        var (gone, moved) = Journal.WhereAre(scan.Id);
        return new ReviewSession(scan, Settings.Rules, gone, At("decisions.json"), moved, Journal.Grown(scan.Id));
    }

    private bool FilesAreMoving => _busy is "move" or "check" or "trim" or "delete" or "restore";

    public ReviewSession Current(string? scanId = null)
    {
        var session = Session ?? throw new BusyException("There is no scan yet.");
        if (scanId != null && scanId != session.Scan.Id) throw new BusyException("A newer scan has replaced this list. Reload to see it.");
        return session;
    }

    // ---- Long tasks ----

    private void Begin(string name, Action<CancellationToken> work)
    {
        lock (_gate)
        {
            if (_busy != "") throw new BusyException(_busy == "scan" ? "A scan is running. Stop it or wait until it is finished." : "Files are being moved. Please wait until that is finished.");
            _busy = name;
            _message = null;
            _stop = new CancellationTokenSource();
            var token = _stop.Token;
            _clock.Restart();
            _task = Task.Factory.StartNew(() =>
            {
                KeepAwake(true);
                Task.WaitAny(_tidy); // never while files move
                try { work(token); }
                catch (OperationCanceledException) { _message = "Stopped."; }
                catch (Exception e) { _message = e.Message; }
                finally { KeepAwake(false); _clock.Stop(); lock (_gate) _busy = ""; }
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }
    }

    /// <summary>Long tasks often run overnight, so the computer should not go to sleep meanwhile. The screen still may.</summary>
    private static void KeepAwake(bool on) => Desktop.KeepAwake(on);

    public void Stop() { lock (_gate) { _stop?.Cancel(); } }

    /// <summary>For tests and shutdown.</summary>
    public bool WaitUntilIdle(TimeSpan limit) => _task.Wait(limit);

    /// <summary>For tests.</summary>
    public bool WaitUntilTidy(TimeSpan limit) => _tidy.Wait(limit);

    // ---- Scan ----

    public void StartScan(IReadOnlyList<string> locations)
    {
        var tidy = PathTools.WithoutNested(locations.Where(l => l.Trim().Length > 0));
        if (tidy.Count == 0) throw new BusyException("Choose at least one folder or drive first.");
        StopWhenMissing();
        Begin("scan", stop =>
        {
            lock (_gate)
            {
                Settings = Settings with { Locations = tidy };
                JsonStore.Save(At("settings.json"), Settings);
            }
            JsonStore.Save(At("unfinished.json"), new Unfinished(tidy));
            _pause.Resume();
            _scanProgress = null;
            var options = new ScanOptions { Roots = tidy, SkipSystemFolders = Settings.SkipSystemFolders, SkipFolderNames = Settings.SkipFolderNames, SkipPaths = [DataFolder] };
            var result = new Scanner(options, _cache, _pause, p => _scanProgress = p).Run(stop);
            StopWhenMissing(); // the list and the choices stay as they are when a drive was unplugged meanwhile
            lock (_gate)
            {
                JsonStore.Save(At("scan.json"), result);
                var session = NewSession(result);
                if (Session != null) session.CarryOverFrom(Session);
                Session = session;
                _plan = null;
            }
            File.Delete(At("unfinished.json"));
            File.Delete(At("unfinished.json.previous"));
        });

        void StopWhenMissing() { foreach (string place in tidy) if (!Directory.Exists(place)) throw new BusyException(new PlaceGoneException(place).Message); }
    }

    public void PauseScan() { if (_busy == "scan") { _pause.Pause(); _clock.Stop(); } }
    public void ResumeScan() { if (_busy == "scan") { _pause.Resume(); _clock.Start(); } }

    public object ScanStatus()
    {
        var p = _scanProgress;
        bool running = _busy == "scan";
        return new
        {
            running, paused = running && _pause.IsPaused, message = running ? null : _message, seconds = _clock.Elapsed.TotalSeconds,
            phase = p?.Phase.ToString().ToLowerInvariant(), counts = p?.Counts, done = p?.Done ?? 0, total = p?.Total ?? 0, bytesDone = p?.BytesDone ?? 0, bytesTotal = p?.BytesTotal ?? 0, current = p?.Current,
            unfinished = running ? null : JsonStore.Load<Unfinished>(At("unfinished.json"))?.Locations,
            scanId = Session?.Scan.Id, busy = _busy,
        };
    }

    // ---- Decisions and rules ----

    private static bool IsFromAnotherSystem(ScanResult s) => ((IEnumerable<ScanRoot?>?)s.Roots ?? []).Any(r => r?.Path is { Length: > 1 } p && (p[0] == '/') != (Path.DirectorySeparatorChar == '/'));

    /// <summary>Opens a list that was saved to a file. It takes the place of the current scan.</summary>
    public void OpenList(string path)
    {
        var list = JsonStore.Load<SavedList>(path);
        if (list?.Scan is not { } scan) throw new BusyException("That file is not a OneToKeep list.");
        if (scan.Format > ScanResult.NewestFormat) throw new BusyException("That list was made by a newer version of OneToKeep.");
        if (IsFromAnotherSystem(scan))
            throw new BusyException("That list was made on a " + (Path.DirectorySeparatorChar == '/' ? "Windows computer" : "Mac") + ". The same places have other names here, so please search them again.");
        if (!IsSound(scan) || list.Decisions is { Files: null }) throw new BusyException("That file is not a OneToKeep list.");
        lock (_gate)
        {
            if (_busy != "") throw new BusyException("Please wait until the running task is finished.");
            if (Session?.Scan.Id == scan.Id) return; // already open, and the decisions here may be newer
            try
            {
                if (list.Decisions != null) JsonStore.Save(At("opening.json"), list.Decisions);
                _ = new ReviewSession(scan, Settings.Rules, [], list.Decisions != null ? At("opening.json") : null); // before anything is replaced
            }
            catch (Exception e) when (e is NullReferenceException or ArgumentException or IndexOutOfRangeException or InvalidOperationException) { throw new BusyException("That file is not a OneToKeep list."); }
            finally { foreach (string f in new[] { At("opening.json"), At("opening.json.previous") }) File.Delete(f); }
            if (list.Decisions is { } d && d.ScanId == scan.Id) JsonStore.Save(At("decisions.json"), d);
            JsonStore.Save(At("scan.json"), scan);
            Settings = Settings with { Locations = PathTools.WithoutNested(scan.Roots.Select(r => r.Path)) };
            JsonStore.Save(At("settings.json"), Settings);
            Session = NewSession(scan);
            _plan = null;
        }
    }

    public void SaveList(string path)
    {
        var s = Current();
        lock (s.Lock) JsonStore.Save(path, new SavedList(s.Scan, new SavedDecisions(s.Scan.Id, new(s.Decisions), new(s.Choices), s.Places.ToList(), new(s.Trims), s.SuggestedMarks.Order().ToList())));
    }

    private static bool IsSound(ScanResult s) =>
        s is { Id: not null, Roots: not null, Folders: not null, Files: not null, Hashes: not null, WholeFolders: not null, Problems: not null, Counts: not null } && s.Id.Length is > 0 and < 100 && s.Roots.All(r => Path.IsPathFullyQualified(r.Path))
        && s.Folders.All(f => f.Root >= 0 && f.Root < s.Roots.Count && Path.IsPathFullyQualified(f.Path))
        && s.Files.All(f => f.Folder >= 0 && f.Folder < s.Folders.Count && f.Group >= 0 && f.Group < s.Hashes.Count && f.Name.Length > 0 && IsName(f.Name));

#if MAC
    private static bool IsName(string name) => PathTools.IsPlainName(name);
#else
    private static bool IsName(string name) => name.IndexOfAny(['\\', '/', ':']) < 0;
#endif

    public DecideResult Decide(string scanId, IReadOnlyDictionary<int, string?> changes, IReadOnlyDictionary<int, FolderChoice?>? folders = null, IReadOnlyDictionary<int, TrimChoice?>? trims = null, IReadOnlySet<int>? suggested = null)
    {
        lock (_gate)
        {
            if (FilesAreMoving) throw new BusyException("Files are being moved or checked. Decisions can be changed again when that is finished.");
            return Current(scanId).Decide(changes, folders, trims, suggested);
        }
    }

    public void SaveSettings(AppSettings settings)
    {
        var tidy = settings.Checked() with { Theme = Settings.Theme, View = Settings.View, CleanView = Settings.CleanView, RemindAfterUtc = Settings.RemindAfterUtc };
        lock (_gate)
        {
            if (_busy != "") throw new BusyException("Rules can be changed when the running task is finished.");
            JsonStore.Save(At("settings.json"), tidy);
            Settings = tidy;
            _plan = null;
            Session?.SetRules(tidy.Rules);
        }
    }

    /// <summary>Remembers how the page looks. Allowed at any time.</summary>
    public void SaveLook(string? theme, string? view, string? cleanView)
    {
        lock (_gate)
        {
            Settings = Settings with { Theme = theme is "light" or "dark" ? theme : Settings.Theme, View = view is { Length: < 20 } ? view : Settings.View, CleanView = cleanView is "folders" or "grid" or "list" ? cleanView : Settings.CleanView };
            JsonStore.Save(At("settings.json"), Settings);
        }
    }

    /// <summary>"Keep waiting": the reminder about the holding folder comes back after 30 days.</summary>
    public void RemindLater()
    {
        lock (_gate)
        {
            Settings = Settings with { RemindAfterUtc = DateTime.UtcNow.AddDays(30) };
            JsonStore.Save(At("settings.json"), Settings);
        }
    }

    // ---- Move, check, delete and restore ----

    public MovePlan MakePlan(string scanId, IReadOnlySet<int>? only = null)
    {
        ReviewSession session;
        lock (_gate) session = Ready();
        var plan = _mover.Plan(session, only); // can take a while, so nothing is held up meanwhile
        lock (_gate) return ReferenceEquals(Ready(), session) ? _plan = plan : throw new BusyException("The list has changed. Please try again.");

        ReviewSession Ready() => FilesAreMoving ? throw new BusyException("Files are being moved or checked. Please wait until that is finished.") : Current(scanId);
    }

    public void StartMove(string planId)
    {
        var plan = _plan;
        var session = Current();
        if (plan == null || plan.Id != planId || plan.ScanId != session.Scan.Id) throw new BusyException("Please make a new plan first.");
        Begin("move", stop =>
        {
            _moveResult = null;
            _moveProgress = null;
            MoveOutcome moved;
            var stay = plan.Trims.Where(t => t.Problem == null && session.StaysInMerge(t.FileId)).Select(t => t.Path).ToList();
            try { moved = _mover.Execute(plan, session, p => _moveProgress = p, stop); _moveResult = new TaskReport("move", moved); }
            finally { _plan = null; AfterFilesMoved(session); }
            if (moved.Stopped) return;
            _busy = "check"; // the same task carries on, so nothing else can start in between
            var run = Journal.Runs.First(r => r.Id == moved.RunId);
            if (!CheckRun(run, moved, stop)) return;
            if (plan.Only == null) _mover.EndFinishedMerges(session);
            if (plan.Trims.Count == 0) return;
            _busy = "trim"; // last, because the extra copies are compared with the full video first
            _moveProgress = null;
            if (stay.Count > 0) session.ForgetPlaces(stay); // a trimmed video is a new file, so the merge would not know any more that it was chosen to stay
            try { _moveResult = _moveResult! with { Trim = _mover.Trim(run, plan, session, p => _moveProgress = p, stop) }; }
            finally { AfterFilesMoved(session); }
        });
    }

    /// <summary>Compares everything in the holding folder with the copy that stayed, then removes folders that became empty.</summary>
    public void StartCheck(string runId)
    {
        var run = Run(runId);
        Begin("check", stop => { _moveResult = null; CheckRun(run, null, stop); });
    }

    /// <returns>False when it was stopped before the end.</returns>
    private bool CheckRun(MoveRun run, MoveOutcome? moved, CancellationToken stop)
    {
        _moveProgress = null;
        try
        {
            var check = _mover.Check(run, OtherCopies, p => _moveProgress = p, stop);
            _moveResult = new TaskReport("check", moved, check);
            if (check.Stopped) return false;
            int folders = _mover.RemoveEmptyFolders(run, Session?.Scan.Roots.Select(r => r.Path));
            _moveResult = new TaskReport("check", moved, check with { FoldersRemoved = folders });
            return true;
        }
        finally { if (Session is { } session) AfterFilesMoved(session); }

        IEnumerable<string> OtherCopies(MovedItem item) =>
            Session is { } s && s.Scan.Id == run.ScanId && item.FileId >= 0 && item.FileId < s.Files.Count
                ? s.Present(s.Files[item.FileId].Group).Where(i => i != item.FileId && !s.IsRemoved(i)).Select(s.PathOf).ToList() : [];
    }

    /// <summary>Deletes checked files from the holding folder. Each approval must match exactly what the person saw.</summary>
    public void StartDelete(IReadOnlyList<(string Run, string Approval)> approved)
    {
        var runs = approved.Select(a => (Run: Run(a.Run), a.Approval)).ToList();
        if (runs.Count == 0 || runs.Any(r => r.Approval != Mover.ApprovalFor(r.Run) && r.Approval != Mover.ApprovalFor(r.Run, true))) throw new BusyException("The list has changed. Please look at it again. Nothing was deleted.");
        Begin("delete", stop =>
        {
            _moveResult = null;
            _moveProgress = null;
            var total = new DeleteOutcome(0, 0, [], false);
            try
            {
                foreach (var (run, approval) in runs)
                {
                    var one = _mover.Delete(run, approval, p => _moveProgress = p, stop);
                    total = new DeleteOutcome(total.Deleted + one.Deleted, total.Bytes + one.Bytes, [.. total.Problems, .. one.Problems], one.Stopped);
                    if (one.Stopped) break;
                }
            }
            finally
            {
                _moveResult = new TaskReport("delete", Delete: total);
                if (Session is { } session) AfterFilesMoved(session);
            }
        });
    }

    private MoveRun Run(string runId) => Journal.Runs.FirstOrDefault(r => r.Id == runId) ?? throw new BusyException("That entry was not found.");

    public void StartRestore(string runId, IReadOnlyCollection<int>? numbers)
    {
        var run = Run(runId);
        Begin("restore", stop =>
        {
            _moveResult = null;
            _moveProgress = null;
            // First, so that a power cut or a full disk cannot leave files that are back with a merge that would move them again.
            var back = run.Items.Where(i => i.State == MoveState.Held && i.Kind != MoveKind.Folder && (numbers == null || numbers.Contains(i.Number))).ToList();
            Session?.ForgetPlaces(back.Select(i => i.From), run.ScanId == Session.Scan.Id ? back.Select(i => i.FileId).ToHashSet() : null);
            try { _moveResult = new TaskReport("restore", Restore: _mover.Restore(run, numbers, p => _moveProgress = p, stop)); }
            finally { if (Session is { } session) AfterFilesMoved(session); }
        });
    }

    private void AfterFilesMoved(ReviewSession session)
    {
        Journal.Settle();
        var (gone, moved) = Journal.WhereAre(session.Scan.Id);
        session.SetGone(gone, Settings.Rules, moved, Journal.Grown(session.Scan.Id));
    }

    public object MoveStatus()
    {
        bool running = FilesAreMoving;
        return new { running, kind = _busy, message = running ? null : _message, progress = _moveProgress, result = running ? null : _moveResult };
    }

    public void Dispose()
    {
        _pause.Resume();
        Stop();
        try { _task.Wait(TimeSpan.FromSeconds(20)); } catch (AggregateException) { }
        _cache.Dispose();
    }
}
