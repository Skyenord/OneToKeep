using System.Globalization;

namespace OneToKeep.Core;

public enum MoveState
{
    /// <summary>The app stopped between writing its intention and recording the outcome.</summary>
    Unclear,
    NotMoved,
    /// <summary>In the holding folder.</summary>
    Held,
    Restored,
    /// <summary>Not at its old place and not in the holding folder.</summary>
    Missing,
    /// <summary>Deleted from the holding folder after the person approved it.</summary>
    Deleted,
}

/// <summary>Written to the log as a number, so new kinds go at the end and the order never changes.</summary>
public enum MoveKind
{
    /// <summary>An extra copy, moved to the holding folder.</summary>
    Extra,
    /// <summary>A file without another copy that got a new place, for example when two folders were merged. "Held" is its new place.</summary>
    Place,
    /// <summary>A file such as Thumbs.db that was the last thing in a folder. It goes to the holding folder too.</summary>
    Leftover,
    /// <summary>A folder that became empty and was removed.</summary>
    Folder,
    /// <summary>The full-length original of a video that was trimmed. The trimmed video took its place, and this one waits in the holding folder.</summary>
    FullVideo,
}

public sealed class MovedItem
{
    public required int Number { get; init; }
    public required int FileId { get; init; }
    public required string From { get; init; }
    public required string Held { get; init; }
    public required string KeptCopy { get; init; }
    public required long Size { get; init; }
    public MoveKind Kind { get; init; }
    public uint Volume { get; init; }
    public ulong Index { get; internal set; }
    public MoveState State { get; internal set; }
    public string? RestoredTo { get; internal set; }
    public string? Reason { get; internal set; }
    /// <summary>The copy that was read and found identical while this file was in the holding folder, or null when not checked yet.</summary>
    public string? CheckedCopy { get; internal set; }
    internal DateTime CheckedUtc { get; set; }
    internal long CheckedCopyTime { get; set; }
    internal long HeldTime { get; set; }
    /// <summary>What <see cref="Native.ChangeTime"/> said about both files at the check, or 0 when it is not known.</summary>
    internal long CheckedCopyChange { get; set; }
    internal long HeldChange { get; set; }
    internal DateTime ChangedUtc { get; set; }
    internal bool Restoring { get; set; }
    internal bool Deleting { get; set; }
    /// <summary>For a full-length original: the size of the trimmed video that took its place, or null when that step was not finished.</summary>
    public long? TrimmedSize { get; internal set; }
    /// <summary>The size of the trimmed video that is about to take the place. Written down first, so a power cut leaves no doubt.</summary>
    internal long NextSize { get; set; }
    internal long TrimmedTime { get; set; }
    internal ulong TrimmedIndex { get; set; }
    internal string? TrimmedHash { get; set; }
    /// <summary>A full-length original that can be deleted, but only with an approval of its own, because part of it exists nowhere else.</summary>
    public bool IsReplaced => State == MoveState.Held && Kind == MoveKind.FullVideo && TrimmedSize != null;
    public bool CanBeDeleted => State == MoveState.Held && (Kind == MoveKind.Leftover || (Kind == MoveKind.Extra && CheckedCopy != null));
}

public sealed class MoveRun
{
    public required string Id { get; init; }
    public required string ScanId { get; init; }
    public required DateTime StartedUtc { get; init; }
    public List<MovedItem> Items { get; } = [];
    public List<ScanProblem> Skipped { get; } = [];
}

/// <summary>
/// The log of every move. The intention is written to disk before a file is touched and the outcome after,
/// so a power cut at any moment leaves enough information to know where every file is.
/// </summary>
public sealed class MoveJournal
{
    internal sealed record Line(string Kind)
    {
        public string? ScanId { get; init; }
        public DateTime? At { get; init; }
        public int N { get; init; }
        public int File { get; init; }
        public string? From { get; init; }
        public string? To { get; init; }
        public string? Kept { get; init; }
        public long Size { get; init; }
        public uint Volume { get; init; }
        public ulong Index { get; init; }
        public string? Why { get; init; }
        public MoveKind What { get; init; }
        public long KeptTime { get; init; }
        public long HeldTime { get; init; }
        public long KeptChange { get; init; }
        public long HeldChange { get; init; }
        public string? Hash { get; init; }
    }

    private readonly string _folder;
    private readonly List<MoveRun> _runs = [];

    public MoveJournal(string folder)
    {
        _folder = folder;
        Directory.CreateDirectory(folder);
        foreach (string file in Directory.GetFiles(folder, "*.jsonl"))
            if (Read(file) is { } run) _runs.Add(run);
        _runs.Sort((a, b) => a.StartedUtc.CompareTo(b.StartedUtc));
        Settle();
    }

    /// <summary>Settles steps that were interrupted. Runs when the app starts, and after a move that failed unexpectedly.</summary>
    public void Settle()
    {
        foreach (var run in Runs) Recover(run);
    }

    public IReadOnlyList<MoveRun> Runs { get { lock (_runs) return _runs.ToList(); } }

    /// <summary>Files of this scan that are not at their old place any more.</summary>
    public HashSet<int> GoneFrom(string scanId) => WhereAre(scanId).Gone;

    /// <summary>Where the files of a scan are now: gone, or at a new place. Files in neither list were not moved.</summary>
    public (HashSet<int> Gone, Dictionary<int, string> Moved) WhereAre(string scanId)
    {
        var at = new Dictionary<int, string?>();
        foreach (var i in Runs.Where(r => r.ScanId == scanId).SelectMany(ItemsOf).Where(i => i.FileId >= 0 && i.Kind is MoveKind.Extra or MoveKind.Place or MoveKind.FullVideo).OrderBy(i => i.ChangedUtc))
        {
            bool place = i.Kind == MoveKind.Place;
            if (i.State == MoveState.Held) at[i.FileId] = place ? i.Held : null;
            else if (i.State is MoveState.Missing or MoveState.Deleted) at[i.FileId] = null;
            else if (i.State == MoveState.Restored) at[i.FileId] = place || string.Equals(i.RestoredTo, i.From, StringComparison.OrdinalIgnoreCase) ? i.RestoredTo : null;
        }
        return (at.Where(a => a.Value == null).Select(a => a.Key).ToHashSet(), at.Where(a => a.Value != null).ToDictionary(a => a.Key, a => a.Value!));
    }

    /// <summary>Folders that received a file that has no copy, so they are not complete copies any more.</summary>
    public List<string> Grown(string scanId) =>
        Runs.Where(r => r.ScanId == scanId).SelectMany(ItemsOf).Where(i => i.Kind == MoveKind.Place && i.State == MoveState.Held && i.FileId < 0).Select(i => PathTools.ParentOf(i.Held)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>How many files each folder has more or less than at the time of the scan, because of moves by this app.</summary>
    public Dictionary<string, int> FolderChanges(string scanId)
    {
        var changes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        void Count(string file, int by) { string folder = PathTools.ParentOf(file); changes[folder] = changes.GetValueOrDefault(folder) + by; }
        foreach (var i in Runs.Where(r => r.ScanId == scanId).SelectMany(ItemsOf).Where(i => i.Kind is MoveKind.Extra or MoveKind.Place && i.State is MoveState.Held or MoveState.Deleted or MoveState.Missing))
        {
            Count(i.From, -1);
            if (i.Kind == MoveKind.Place && i.State == MoveState.Held) Count(i.Held, 1);
        }
        return changes;
    }

    /// <summary>All files that were given a new place, the earliest first. For <see cref="Follow(string, List{MovedItem})"/>.</summary>
    internal List<MovedItem> PlacesInOrder() => Runs.SelectMany(ItemsOf).Where(i => i.Kind == MoveKind.Place && i.State == MoveState.Held).OrderBy(i => i.ChangedUtc).ToList();

    /// <summary>Follows a file through later moves into other folders.</summary>
    public string Follow(string path) => Follow(path, PlacesInOrder());

    internal static string Follow(string path, List<MovedItem> places)
    {
        foreach (var i in places) if (i.From.Equals(path, StringComparison.OrdinalIgnoreCase)) path = i.Held;
        return path;
    }

    /// <summary>The full-length originals of all trimmed videos.</summary>
    internal List<MovedItem> FullVideos() => Runs.SelectMany(ItemsOf).Where(i => i.Kind == MoveKind.FullVideo && i.TrimmedSize != null).ToList();

    /// <summary>The full-length original that was at this place before a trimmed video took it, or null.</summary>
    internal static MovedItem? FullVideoAt(string path, List<MovedItem> fullVideos) =>
        fullVideos.Where(i => i.State is MoveState.Held or MoveState.Deleted && i.From.Equals(path, StringComparison.OrdinalIgnoreCase)).MaxBy(i => i.ChangedUtc);

    /// <summary>True when an extra copy with one of these numbers waits in the holding folder without having passed the check.</summary>
    internal bool HasUnchecked(string scanId, IReadOnlyCollection<int> files) =>
        Runs.Where(r => r.ScanId == scanId).SelectMany(ItemsOf).Any(i => i.Kind == MoveKind.Extra && i.State is MoveState.Held or MoveState.Unclear && i.CheckedCopy == null && files.Contains(i.FileId));

    private static List<MovedItem> ItemsOf(MoveRun run) { lock (run) return run.Items.ToList(); }

    private string FileOf(string runId) => Path.Combine(_folder, runId + ".jsonl");

    private static MoveRun? Read(string file)
    {
        MoveRun? run = null;
        var items = new Dictionary<int, MovedItem>();
        foreach (var l in JsonLines<Line>.Read(file))
        {
            if (l.Kind == "run") { run ??= new MoveRun { Id = Path.GetFileNameWithoutExtension(file), ScanId = l.ScanId ?? "", StartedUtc = l.At ?? default }; continue; }
            // A damaged line, also the first one, must not hide the files that the other lines tell about.
            run ??= new MoveRun { Id = Path.GetFileNameWithoutExtension(file), ScanId = "", StartedUtc = l.At ?? File.GetCreationTimeUtc(file) };
            if (l.From != null && l.To != null && (l.Kind == "moving" || (l.Kind == "moved" && !items.ContainsKey(l.N))))
            {
                if (items.ContainsKey(l.N)) run.Items.RemoveAll(i => i.Number == l.N);
                run.Items.Add(items[l.N] = new MovedItem { Number = l.N, FileId = l.File, From = l.From, Held = l.To, KeptCopy = l.Kept ?? "", Size = l.Size, Kind = l.What, Volume = l.Volume, Index = l.Index, ChangedUtc = l.At ?? run.StartedUtc });
                if (l.Kind == "moved") Replay(items[l.N], l);
            }
            else if (l.Kind == "skipped") run.Skipped.Add(new ScanProblem(l.From ?? "", l.Why ?? ""));
            else if (items.TryGetValue(l.N, out var item)) Replay(item, l);
        }
        return run;
    }

    private static void Replay(MovedItem item, Line l)
    {
        if (l.At is { } at) item.ChangedUtc = at;
        switch (l.Kind)
        {
            case "moved": item.State = MoveState.Held; if (l.Index != 0) item.Index = l.Index; if (l.HeldTime != 0) item.HeldTime = l.HeldTime; break;
            case "checked": item.CheckedCopy = l.Kept; item.CheckedCopyTime = l.KeptTime; item.HeldTime = l.HeldTime; item.CheckedCopyChange = l.KeptChange; item.HeldChange = l.HeldChange; item.CheckedUtc = l.At ?? default; break;
            case "trimming": item.NextSize = l.Size; item.TrimmedTime = l.KeptTime; item.TrimmedHash = l.Hash; break;
            case "trimmed": item.TrimmedSize = l.Size; item.TrimmedTime = l.KeptTime; item.TrimmedIndex = l.Index; break;
            case "unchecked": item.CheckedCopy = null; break;
            case "deleting": item.Deleting = true; break;
            case "deleted": item.State = MoveState.Deleted; item.Deleting = false; break;
            case "not-deleted": item.Deleting = false; break;
            case "not-moved": item.State = MoveState.NotMoved; item.Reason = l.Why; break;
            case "restoring": item.Restoring = true; item.RestoredTo = l.To; break;
            case "restored": item.State = MoveState.Restored; item.Restoring = false; item.RestoredTo = l.To; item.CheckedCopy = null; break;
            case "not-restored": item.Restoring = false; item.RestoredTo = null; break;
        }
    }

    /// <summary>Looks at the disk to settle every step that was interrupted, and records what it found.</summary>
    private void Recover(MoveRun run)
    {
        var open = ItemsOf(run).Where(i => i.State == MoveState.Unclear || i.Restoring || i.Deleting || (i.Kind == MoveKind.FullVideo && i.State == MoveState.Held && i.TrimmedSize == null)).ToList();
        if (open.Count == 0) return;
        using var log = new JsonLines<Line>(FileOf(run.Id));
        foreach (var item in open)
        {
            // An unplugged drive says nothing about where the file is. Try again next time.
            if (!PathTools.HasDrive(item.From)) continue;
            // On another drive only a file that is there tells something. One that is missing does not.
            if (!IsRightDrive(item) && (item.Restoring || !PathTools.FileExists(item.Held) || PathTools.FileExists(item.From))) continue;
            if (item.State == MoveState.Held && !item.Restoring && !item.Deleting) continue;
            if (item.Kind == MoveKind.Folder)
            {
                bool there = Directory.Exists(PathTools.Long(item.From));
                Write(log, item, item.State == MoveState.Unclear ? new Line(there ? "not-moved" : "moved") : there ? new Line("restored") { To = item.From } : new Line("not-restored"));
            }
            else if (item.Deleting) Write(log, item, new Line(PathTools.FileExists(item.Held) ? "not-deleted" : "deleted"));
            else if (item.State == MoveState.Unclear)
            {
                bool moved = PathTools.FileExists(item.Held) && (!PathTools.FileExists(item.From) || IsSameFile(item.Held, item));
                if (moved) Write(log, item, NumberAndTime(item.Held));
                else if (PathTools.FileExists(item.From)) Write(log, item, new Line("not-moved") { Why = "The app was closed before this file was moved." });
                else item.State = MoveState.Missing;
            }
            else if (PathTools.FileExists(item.Held)) Write(log, item, new Line("not-restored"));
            else if (PathTools.FileExists(item.RestoredTo!)) Write(log, item, new Line("restored") { To = item.RestoredTo });
            else item.State = MoveState.Missing;
        }
        // The app stopped after the full video left its place and before the trimmed one took it. Nothing is lost: it goes back.
        foreach (var item in open.Where(i => i.Kind == MoveKind.FullVideo && i.State == MoveState.Held && i.TrimmedSize == null && IsRightDrive(i)))
        {
            try
            {
                if (PathTools.FileExists(item.From))
                {
                    // Or it stopped right after: the trimmed video is in place, and only the last line of the log is missing.
                    using var now = File.OpenHandle(PathTools.Long(item.From), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    if (item.NextSize > 0 && RandomAccess.GetLength(now) == item.NextSize && File.GetLastWriteTimeUtc(now).Ticks == item.TrimmedTime)
                        Write(log, item, new Line("trimmed") { Size = item.NextSize, KeptTime = item.TrimmedTime, Index = Native.Identify(now).Index });
                    continue;
                }
                if (!IsSameFile(item.Held, item)) continue;
                Write(log, item, new Line("restoring") { To = item.From });
                File.Move(PathTools.Long(item.Held), PathTools.Long(item.From));
                Write(log, item, new Line("restored") { To = item.From });
            }
            catch (Exception e) when (Scanner.IsReadError(e)) { } // it stays in the holding folder, with a button to put it back
        }
    }

    /// <summary>False when another drive has this letter now.</summary>
    private static bool IsRightDrive(MovedItem item)
    {
        if (item.Kind == MoveKind.Folder) return true; // the log does not name the drive of a folder
        try
        {
            if (Native.VolumeInfo(Native.VolumeRoot(item.From)).Serial != item.Volume) return false;
            // Another drive can look the same. The folder that was made for this move is only on the right one.
            return Native.IsKnownForSure(item.From) || Directory.Exists(PathTools.Long(PathTools.ParentOf(item.Held)));
        }
        catch (Exception e) when (Scanner.IsReadError(e)) { return false; }
    }

    /// <summary>The number of a file now, because on FAT and exFAT it changes with the move. 0 when it can not be read.</summary>
    private static Line NumberAndTime(string path)
    {
        try { using var handle = File.OpenHandle(PathTools.Long(path), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); return new Line("moved") { Index = Native.Identify(handle).Index, HeldTime = File.GetLastWriteTimeUtc(handle).Ticks }; }
        catch (Exception e) when (Scanner.IsReadError(e)) { return new Line("moved"); }
    }

    private static bool IsSameFile(string path, MovedItem item)
    {
        try
        {
            using var handle = File.OpenHandle(PathTools.Long(path), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return IsSameFile(handle, item);
        }
        catch (Exception e) when (Scanner.IsReadError(e)) { return false; }
    }

    /// <summary>True when this is the file that was moved. Where file numbers do not last, its size and date tell.</summary>
    internal static bool IsSameFile(Microsoft.Win32.SafeHandles.SafeFileHandle file, MovedItem item)
    {
        var id = Native.Identify(file);
        if (id.Volume != item.Volume) return false;
        return id.Index == item.Index || (!Native.KeepsNumbers(file) && item.HeldTime != 0 && RandomAccess.GetLength(file) == item.Size && File.GetLastWriteTimeUtc(file).Ticks == item.HeldTime);
    }

    private static void Write(JsonLines<Line> log, MovedItem item, Line line)
    {
        line = line with { N = item.Number, At = DateTime.UtcNow };
        Append(log, line);
        Replay(item, line);
    }

    private static void Append(JsonLines<Line> log, Line line)
    {
        try { log.Append(line, flushToDisk: true); }
        catch (Exception e) when (Scanner.IsReadError(e)) { throw new JournalException(e); }
    }

    // ---- Writing, used by Mover ----

    internal Writer Begin(string scanId)
    {
        lock (_runs)
        {
            string stamp = DateTime.Now.ToString("yyyy-MM-dd HH.mm.ss", CultureInfo.InvariantCulture), id = stamp;
            for (int n = 2; File.Exists(FileOf(id)); n++) id = $"{stamp} ({n})";
            var run = new MoveRun { Id = id, ScanId = scanId, StartedUtc = DateTime.UtcNow };
            var log = new JsonLines<Line>(FileOf(id));
            try { log.Append(new Line("run") { ScanId = scanId, At = run.StartedUtc }, flushToDisk: true); }
            catch { log.Dispose(); throw; }
            _runs.Add(run);
            return new Writer(run, log);
        }
    }

    internal Writer Reopen(MoveRun run) => new(run, new JsonLines<Line>(FileOf(run.Id)));

    internal sealed class Writer : IDisposable
    {
        private readonly JsonLines<Line> _log;
        public MoveRun Run { get; }

        private int _last;

        internal Writer(MoveRun run, JsonLines<Line> log) { Run = run; _log = log; _last = run.Items.Count == 0 ? 0 : run.Items.Max(i => i.Number); }

        public MovedItem Moving(int file, string from, string to, string kept, long size, FileIdentity id, MoveKind kind = MoveKind.Extra)
        {
            var now = DateTime.UtcNow;
            var item = new MovedItem { Number = ++_last, FileId = file, From = from, Held = to, KeptCopy = kept, Size = size, Kind = kind, Volume = id.Volume, Index = id.Index, ChangedUtc = now };
            Append(_log, new Line("moving") { N = item.Number, File = file, From = from, To = to, Kept = kept, Size = size, What = kind, Volume = id.Volume, Index = id.Index, At = now });
            lock (Run) Run.Items.Add(item);
            return item;
        }

        /// <summary>Repeats what "moving" said, so one damaged line can't hide a file. On FAT and exFAT drives a file gets another number when it moves, so the new one counts.</summary>
        public void Moved(MovedItem item, Microsoft.Win32.SafeHandles.SafeFileHandle? file) => Write(_log, item, new Line("moved")
        {
            File = item.FileId, From = item.From, To = item.Held, Kept = item.KeptCopy, Size = item.Size, What = item.Kind, Volume = item.Volume, Index = file == null ? 0 : Native.Identify(file).Index, HeldTime = file == null ? 0 : File.GetLastWriteTimeUtc(file).Ticks,
        });
        public void NotMoved(MovedItem item, string why) => Write(_log, item, new Line("not-moved") { Why = why });
        public void Checked(MovedItem item, string copy, (long Time, long Change) kept, (long Time, long Change) held) => Write(_log, item, new Line("checked") { Kept = copy, KeptTime = kept.Time, HeldTime = held.Time, KeptChange = kept.Change, HeldChange = held.Change });
        public void Trimmed(MovedItem item, long size, long time, ulong index) => Write(_log, item, new Line("trimmed") { Size = size, KeptTime = time, Index = index });
        public void Trimming(MovedItem item, long size, long time, string hash) => Write(_log, item, new Line("trimming") { Size = size, KeptTime = time, Hash = hash });
        public void Unchecked(MovedItem item) => Write(_log, item, new Line("unchecked"));
        public void Deleting(MovedItem item) => Write(_log, item, new Line("deleting"));
        public void Deleted(MovedItem item) => Write(_log, item, new Line("deleted"));
        public void NotDeleted(MovedItem item) => Write(_log, item, new Line("not-deleted"));
        public void Restoring(MovedItem item, string to) => Write(_log, item, new Line("restoring") { To = to });
        public void Restored(MovedItem item, string to) => Write(_log, item, new Line("restored") { To = to });
        public void NotRestored(MovedItem item) => Write(_log, item, new Line("not-restored"));

        public void Skipped(string from, string why)
        {
            Append(_log, new Line("skipped") { From = from, Why = why });
            lock (Run) Run.Skipped.Add(new ScanProblem(from, why));
        }

        public void Dispose() => _log.Dispose();
    }
}

/// <summary>The log could not be written. Moving stops at once, because no file may move without a record.</summary>
public sealed class JournalException(Exception inner) : Exception("The log could not be written, so moving was stopped. " + inner.Message, inner);