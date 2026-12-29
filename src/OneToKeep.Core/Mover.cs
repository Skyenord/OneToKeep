using System.Security.Cryptography;
using System.Text;

namespace OneToKeep.Core;

/// <param name="FileId">The file's number in the scan, or -1 for a file without copies that only gets a new place.</param>
/// <param name="To">The new place of a file that changes folders. Empty for an extra copy, which goes to the holding folder.</param>
/// <param name="Problem">Why this file will probably be skipped, or null when it looks ready.</param>
public sealed record PlannedMove(int FileId, string From, string To, string KeptCopy, List<int> Keepers, long Size, string? Problem, MoveKind Kind = MoveKind.Extra);

/// <param name="Start">Where the trimmed video will really start: the last full picture at or before the chosen moment.</param>
public sealed record PlannedTrim(int FileId, string Path, double Start, double End, double Length, long Size, long NewSize, string? Problem);

/// <param name="Only">When set, only copies in these folders are removed, and nothing else changes.</param>
public sealed record MovePlan(string Id, string ScanId, List<PlannedMove> Moves, List<PlannedTrim> Trims, IReadOnlySet<int>? Only = null)
{
    public int Ready => Moves.Count(m => m.Problem == null);
    /// <summary>Extra copies only, because a file that changes folders frees no space.</summary>
    public long Bytes => Moves.Where(m => m.Problem == null && m.Kind == MoveKind.Extra).Sum(m => m.Size);
    public int Places => Moves.Count(m => m.Problem == null && m.Kind == MoveKind.Place);
}

public sealed record MoveProgress(int Done, int Total, long BytesDone, long BytesTotal, string Current);

public sealed record MoveOutcome(string RunId, int Moved, int Skipped, long Bytes, bool Stopped);

public sealed record RestoreOutcome(int Restored, int Renamed, List<ScanProblem> Problems);

/// <summary>
/// Moves approved extra copies to a holding folder on the same drive, and moves them back.
/// Every move is a rename on one drive: it either happens completely or not at all. A file is never replaced.
/// Deleting is a separate step in MoverCleanup.cs. It only touches files in the holding folder that passed a second check.
/// </summary>
public sealed partial class Mover(MoveJournal journal, Func<string, string>? holdingRootFor = null)
{
    /// <summary>Tests use this to act at the exact moment between the written intention and the move.</summary>
    internal Action<PlannedMove>? BeforeRename { get; set; }

    private readonly Func<string, string> _holdingRootFor = holdingRootFor ?? DefaultHoldingRoot;

    /// <summary>The user's own folder for the user's own files, so other accounts cannot read them. The top of the drive for all others.</summary>
    public static string DefaultHoldingRoot(string file)
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), drive = Native.VolumeRoot(file);
        bool own = home.Length > 0 && PathTools.IsSameOrInside(file, home) && string.Equals(Native.VolumeRoot(home), drive, StringComparison.OrdinalIgnoreCase);
#if MAC
        own = home.Length > 0 && Native.VolumeRoot(home) == drive; // the top of the startup disk belongs to macOS, so nothing can be made there
#endif
        return PathTools.Join(own ? home : drive, PathTools.HoldingFolderName);
    }

    // ---- Dry run ----

    /// <summary>Works out what would be moved. Changes nothing on disk.</summary>
    /// <param name="only">Folder numbers, to remove copies from these folders and leave everything else for later.</param>
    public MovePlan Plan(ReviewSession session, IReadOnlySet<int>? only = null) => Plan(session, only, look: true);

    /// <param name="look">False to leave out looking at each file, when only the identity of the plan matters.</param>
    private MovePlan Plan(ReviewSession session, IReadOnlySet<int>? only, bool look)
    {
        var scan = session.Scan;
        var chosen = new List<(PlannedMove Move, List<string> Keepers)>();
        lock (session.Lock)
            for (int g = 0; g < scan.Hashes.Count; g++)
            {
                var present = session.Present(g).ToList();
                var remove = present.Where(session.IsRemoved).ToList();
                if (remove.Count == 0) continue;
                var keepers = present.Except(remove).OrderBy(i => (int)session.Roles[i]).ToList();
                if (keepers.Count == 0) throw new InvalidOperationException("No copy would stay. The plan was stopped."); // ReviewSession makes this impossible
                var paths = keepers.Select(session.PathOf).ToList();
                foreach (int id in remove)
                    if (only == null || only.Contains(session.Files[id].Folder)) chosen.Add((new PlannedMove(id, session.PathOf(id), "", paths[0], keepers, scan.Files[id].Size, null), paths));
            }
        // Looking at tens of thousands of files takes a while on a slow drive. The lock is free meanwhile, so choices can still be saved.
        // Folder by folder, so stopping early leaves finished folders and not many half empty ones.
        var moves = new List<PlannedMove>(chosen.Count);
        // Each folder is read once. Asking for every file by itself takes minutes on an external drive.
        var sizes = new Dictionary<string, Dictionary<string, long>>(StringComparer.OrdinalIgnoreCase);
        string? Look(string path, long size)
        {
            string folder = PathTools.ParentOf(path);
            if (!sizes.TryGetValue(folder, out var files)) sizes[folder] = files = SizesIn(folder);
            return files.TryGetValue(PathTools.NameOf(path), out long found) && found == size ? null : QuickCheck(path, size);
        }
#if MAC
        var readOnly = new Dictionary<string, bool>();
        bool CanNotChange(string path)
        {
            string drive = PathTools.DriveRoot(path);
            return readOnly.TryGetValue(drive, out bool known) ? known : readOnly[drive] = PathTools.FileExists(path) && Native.IsReadOnly(path);
        }
#endif
        foreach (var (move, keepers) in chosen.OrderBy(m => PathTools.ParentOf(m.Move.From), StringComparer.OrdinalIgnoreCase).ThenBy(m => m.Move.From, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                string? problem = !look ? null : Look(move.From, move.Size) ?? (keepers.Any(k => Look(k, move.Size) == null) ? null : "No kept copy was found where the scan saw it.");
#if MAC
                if (look && problem == null && CanNotChange(move.From)) problem = Native.ReadOnlyWhy;
#endif
                moves.Add(move with { Problem = problem });
            }
            catch (Exception e) when (Scanner.IsReadError(e)) { moves.Add(move with { Problem = e.Message }); }
        }
        lock (session.Lock)
        {
            if (only == null) PlanPlaces(session, moves);
            var trims = only == null ? PlanTrims(session) : [];
            string content = scan.Id + "\n" + string.Concat(trims.Select(t => FormattableString.Invariant($"{t.FileId}:{t.Start}-{t.End}\n"))) + string.Join('\n', moves.Select(m => m.Kind == MoveKind.Extra ? $"{m.FileId}>{string.Join(',', m.Keepers.Order())}" : $"{m.From}>{PathTools.ParentOf(m.To)}"));
            return new MovePlan(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content)))[..32], scan.Id, moves, trims, only);
        }
    }

    private static Dictionary<string, long> SizesIn(string folder)
    {
        var sizes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        try { foreach (var f in new DirectoryInfo(PathTools.Long(folder)).EnumerateFiles()) sizes[f.Name] = f.Length; }
        catch (Exception e) when (Scanner.IsReadError(e)) { } // then each file is looked at by itself, which also gives the reason
        return sizes;
    }

    private static string? QuickCheck(ReviewSession session, int id) => QuickCheck(session.PathOf(id), session.Files[id].Size);

    private static string? QuickCheck(string path, long size)
    {
        var info = new FileInfo(PathTools.Long(path));
        if (!info.Exists) return "The file is no longer there.";
        return info.Length == size ? null : "The file has changed since the scan.";
    }

    private string HeldPath(string from, string runId)
    {
        string drive = PathTools.DriveRoot(from), rest = from[drive.Length..].TrimStart(PathTools.Separator);
#if MAC
        string driveName = drive == "/" ? "Startup disk" : PathTools.NameOf(drive);
#else
        string driveName = string.Concat(drive.Trim('\\').Select(c => c is '\\' or ':' ? '_' : c)).TrimEnd('_');
#endif
        return string.Join(PathTools.Separator, _holdingRootFor(from).TrimEnd(PathTools.Separator), runId, driveName, rest);
    }

    // ---- Move ----

    /// <summary>Carries out a plan the person has seen. Refuses when the decisions have changed since.</summary>
    public MoveOutcome Execute(MovePlan plan, ReviewSession session, Action<MoveProgress>? report = null, CancellationToken stop = default)
    {
        if (Plan(session, plan.Only, look: false).Id != plan.Id) throw new InvalidOperationException("The decisions have changed since this plan was made. Please make a new plan.");
        var scan = session.Scan;
        int done = 0, moved = 0, skipped = 0;
        long bytesDone = 0, bytesMoved = 0, bytesTotal = plan.Moves.Where(m => m.Kind == MoveKind.Extra).Sum(m => m.Size);
        bool stopped = false;
        var notes = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        using var log = journal.Begin(scan.Id);
        foreach (var move in plan.Moves)
        {
            if (stop.IsCancellationRequested) { stopped = true; break; }
            report?.Invoke(new MoveProgress(done, plan.Moves.Count, bytesDone, bytesTotal, move.From));
            long before = bytesDone;
            string? why;
            try
            {
                why = move.Kind == MoveKind.Place ? PlaceOne(move, log) : MoveOne(move, session, log, notes, n => { bytesDone = before + n; report?.Invoke(new MoveProgress(done, plan.Moves.Count, bytesDone, bytesTotal, move.From)); }, stop);
            }
            catch (OperationCanceledException) { stopped = true; break; }
            catch (Exception e) when (Scanner.IsReadError(e)) { why = e.Message; }
            if (why == null) { moved++; if (move.Kind == MoveKind.Extra) bytesMoved += move.Size; } else { skipped++; log.Skipped(move.From, why); }
            bytesDone = before + (move.Kind == MoveKind.Extra ? move.Size : 0);
            done++;
        }
        foreach (var (folder, lines) in notes) WriteNote(folder, lines);
        TidyHolding(log.Run); // a file that could not be moved leaves the folder that was made for it
        return new MoveOutcome(log.Run.Id, moved, skipped, bytesMoved, stopped);
    }

    /// <summary>Returns null when the file was moved, or the reason it was left alone.</summary>
    private string? MoveOne(PlannedMove move, ReviewSession session, MoveJournal.Writer log, Dictionary<string, List<string>> notes, Action<long> read, CancellationToken stop)
    {
        // From here until the end, nothing else can open or change the extra copy.
        using var extra = Native.OpenExclusiveForMove(move.From);
        var identity = Native.Identify(extra);
        if (File.GetAttributes(extra).HasFlag(FileAttributes.ReparsePoint) && Native.IsLink(move.From)) return "This is now a link, not a file.";
        if (identity.Links > 1) return "This file has more than one name on the disk.";
        using var extraStream = new FileStream(extra, FileAccess.Read, 0);
        if (extraStream.Length != move.Size) return "The file has changed since the scan.";

        string? why = null;
        foreach (int keeper in move.Keepers)
        {
            string kept = session.PathOf(keeper);
            try
            {
                // Others may read the kept copy meanwhile, but not change, rename or delete it.
                // If this path leads to the extra copy itself, opening it fails, because that one is locked.
                using var keptStream = new FileStream(PathTools.Long(kept), FileMode.Open, FileAccess.Read, FileShare.Read, 0, FileOptions.SequentialScan);
                var guard = new Native.Guard(keptStream);
                var other = Native.Identify(keptStream.SafeFileHandle);
                if (other.Volume == identity.Volume && other.Index == identity.Index) { why = "The kept copy is the same file on the disk."; continue; }
                if (!SameContents(extraStream, keptStream, read, stop)) { why = "The two copies are not identical any more."; continue; }
                if (guard.Problem is { } changed) { why = changed; continue; }
                return Rename(move, extra, identity, kept, log, notes);
            }
            catch (Exception e) when (Scanner.IsReadError(e)) { why = "The kept copy could not be checked: " + e.Message; }
        }
        return why ?? "No kept copy was found.";
    }

    private string? Rename(PlannedMove move, Microsoft.Win32.SafeHandles.SafeFileHandle extra, FileIdentity identity, string kept, MoveJournal.Writer log, Dictionary<string, List<string>> notes)
    {
        string holding = _holdingRootFor(move.From), wanted = HeldPath(move.From, log.Run.Id);
        try
        {
            if (Directory.Exists(PathTools.Long(holding)) && Native.IsLink(holding)) return "The holding folder is a link to another place.";
            Directory.CreateDirectory(PathTools.Long(PathTools.ParentOf(wanted)));
        }
        catch (Exception e) when (Scanner.IsReadError(e)) { return "The holding folder could not be made: " + e.Message; }

        string to = wanted;
        for (int n = 2; n < 1000; n++)
        {
            if (!PathTools.FileExists(to) && !Directory.Exists(PathTools.Long(to)))
            {
                var item = log.Moving(move.FileId, move.From, to, kept, move.Size, identity);
                BeforeRename?.Invoke(move);
                int error = Native.RenameWithoutReplacing(extra, to);
                if (error == 0)
                {
                    log.Moved(item, extra);
                    string runFolder = PathTools.Join(holding, log.Run.Id);
                    if (!notes.TryGetValue(runFolder, out var lines)) notes[runFolder] = lines = [];
                    lines.Add($"{move.From}\r\n    held as:   {to}\r\n    kept copy: {kept}\r\n");
                    return null;
                }
                string message = Native.ToException(error, move.From).Message;
                log.NotMoved(item, message);
                if (!Native.IsNameTaken(error)) return message;
            }
            to = PathTools.Numbered(wanted, n.ToString());
        }
        return "No free name was found in the holding folder.";
    }

    // Large blocks, because both files are often on the same hard disk. Only one long task runs at a time, so these can be shared.
    private const int Block = 1 << 23;
    private readonly byte[] _x = new byte[Block], _y = new byte[Block];

    private bool SameContents(FileStream a, FileStream b, Action<long> read, CancellationToken stop)
    {
        if (a.Length != b.Length) return false;
        a.Position = 0;
        const int size = Block;
        byte[] x = _x, y = _y;
        long total = 0;
        while (true)
        {
            stop.ThrowIfCancellationRequested();
            int n = a.ReadAtLeast(x, size, throwOnEndOfStream: false), m = b.ReadAtLeast(y, size, throwOnEndOfStream: false);
            if (n != m || !x.AsSpan(0, n).SequenceEqual(y.AsSpan(0, m))) return false;
            total += n;
            read(total);
            if (n < size) return total == a.Length;
        }
    }

    /// <summary>A plain text list beside the moved files, so the holding folder explains itself without this app.</summary>
    private static void WriteNote(string runFolder, List<string> lines)
    {
        try
        {
            string note = PathTools.Join(runFolder, NoteName);
            using var stream = new FileStream(PathTools.Long(note), FileMode.Append, FileAccess.Write);
            bool first = stream.Position == 0;
            using var writer = new StreamWriter(stream, new UTF8Encoding(true));
            if (first) writer.Write("OneToKeep moved these files here.\r\nTo put them back, or to delete them after a check, open OneToKeep and choose Removed files.\r\n\r\n");
            foreach (string l in lines) writer.Write(l + "\r\n");
        }
        catch (Exception e) when (Scanner.IsReadError(e)) { } // the app's own log is complete without this note
    }

    // ---- Restore ----

    /// <summary>Moves held files back. When something else is at the old place now, the file comes back beside it under a new name.</summary>
    public RestoreOutcome Restore(MoveRun run, IReadOnlyCollection<int>? numbers = null, Action<MoveProgress>? report = null, CancellationToken stop = default)
    {
        // Folders first, then the files in the opposite order of the move.
        var items = run.Items.Where(i => i.State == MoveState.Held && (numbers == null || numbers.Contains(i.Number)))
            .OrderBy(i => i.Kind == MoveKind.Folder ? i.From.Length : int.MaxValue).ThenByDescending(i => i.Number).ToList();
        var outcome = new RestoreOutcome(0, 0, []);
        using var log = journal.Reopen(run);
        int done = 0;
        foreach (var item in items)
        {
            if (stop.IsCancellationRequested) break;
            report?.Invoke(new MoveProgress(done++, items.Count, 0, 0, item.From));
            try
            {
                if (item.Kind == MoveKind.Folder)
                {
                    log.Restoring(item, item.From);
                    Directory.CreateDirectory(PathTools.Long(item.From));
                    log.Restored(item, item.From);
                    continue;
                }
                string? to = RestoreOne(item, log);
                if (to == null) outcome.Problems.Add(new ScanProblem(item.From, "No free name was found."));
                else outcome = outcome with { Restored = outcome.Restored + 1, Renamed = outcome.Renamed + (to == item.From ? 0 : 1) };
            }
            catch (Exception e) when (Scanner.IsReadError(e)) { outcome.Problems.Add(new ScanProblem(item.From, e.Message)); }
        }
        TidyHolding(run);
        return outcome;
    }

    private static string? RestoreOne(MovedItem item, MoveJournal.Writer log)
    {
        using var held = Native.OpenExclusiveForMove(item.Held);
        if (item.Kind == MoveKind.Place && !MoveJournal.IsSameFile(held, item)) throw new IOException("Another file is at " + item.Held + " now, so it was left alone. If a later clean-up moved this file on, put that one back first.");
        if (item.Kind == MoveKind.FullVideo) MakeRoom(item, log);
        Directory.CreateDirectory(PathTools.Long(PathTools.ParentOf(item.From)));
        string to = item.From;
        for (int n = 1; n < 1000; n++)
        {
            if (!PathTools.FileExists(to) && !Directory.Exists(PathTools.Long(to)))
            {
                log.Restoring(item, to);
                int error = Native.RenameWithoutReplacing(held, to);
                if (error == 0) { log.Restored(item, to); return to; }
                log.NotRestored(item);
                if (!Native.IsNameTaken(error)) throw Native.ToException(error, item.Held);
            }
            to = PathTools.Numbered(item.From, n == 1 ? "restored" : "restored " + n);
        }
        return null;
    }
}
