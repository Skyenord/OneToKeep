namespace OneToKeep.Core;

/// <param name="PutBack">Files that went back to their old place, because no identical copy was found.</param>
/// <param name="Waiting">Files that could not be checked now, for example because a drive is unplugged.</param>
/// <param name="FoldersRemoved">Folders that had become empty.</param>
public sealed record CheckOutcome(int Confirmed, int PutBack, int Waiting, int FoldersRemoved, List<ScanProblem> Problems, bool Stopped);

public sealed record DeleteOutcome(int Deleted, long Bytes, List<ScanProblem> Problems, bool Stopped);

// What happens around a move: giving files a new place, checking the holding folder, removing empty folders, and deleting.
public sealed partial class Mover
{
    private const string NoteName = "What was moved.txt";

    // ---- New places: merged folders and files that needed a home ----

    private static void PlanPlaces(ReviewSession session, List<PlannedMove> moves)
    {
        if (session.Choices.Count == 0) return;
        var listed = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < session.Files.Count; i++) if (!session.Gone.Contains(i)) listed[session.PathOf(i)] = i;
        var settled = new HashSet<string>(moves.Select(m => m.From), StringComparer.OrdinalIgnoreCase);
        var leaving = moves.Where(m => m.Problem == null).Select(m => m.From).ToHashSet(StringComparer.OrdinalIgnoreCase); // extra copies go first, so their names are free by then
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        string FreeName(string wanted)
        {
            string to = wanted;
            for (int n = 2; n < 1000 && (!taken.Add(to) || (!leaving.Contains(to) && (PathTools.FileExists(to) || Directory.Exists(PathTools.Long(to))))); n++) to = PathTools.Numbered(wanted, n.ToString());
            return to;
        }

        void Add(int id, string from, long size, int folder)
        {
            string to = session.FolderPath(folder);
            if (to.Equals(PathTools.ParentOf(from), StringComparison.OrdinalIgnoreCase) || !settled.Add(from)) return;
            string? problem = null;
            try
            {
                if (!Directory.Exists(PathTools.Long(to))) problem = "The chosen folder is no longer there.";
                else if (PathTools.IsInHolding(to + PathTools.Separator)) problem = "The chosen folder is inside the holding folder.";
                else if (!Native.SameDrive(from, to)) problem = "The chosen folder is on another drive.";
            }
            catch (Exception e) when (Scanner.IsReadError(e)) { problem = e.Message; }
            string wanted = PathTools.Join(to, PathTools.NameOf(from));
            moves.Add(new PlannedMove(id, from, problem == null ? FreeName(wanted) : wanted, "", [], size, problem, MoveKind.Place));
        }

        // A home chosen for one file wins over what was chosen for its folder.
        foreach (var (folder, choice) in session.Choices.OrderBy(c => c.Key))
            foreach (var (id, home) in (choice.Home ?? []).OrderBy(h => h.Key))
            {
                if (session.Gone.Contains(id) || session.Files[id].Folder != folder) continue; // it moved on already
                string from = session.PathOf(id);
                if (home < 0) settled.Add(from);
                else if (PathTools.FileExists(from)) Add(id, from, session.Files[id].Size, session.EndOf(home));
            }
        foreach (var (folder, choice) in session.Choices.OrderBy(c => c.Key))
        {
            string here = session.FolderPath(folder);
            if (choice.Target is not { } target || !Directory.Exists(PathTools.Long(here))) continue;
            int end = session.EndOf(target);
            if (end == folder) continue;
            foreach (var f in new DirectoryInfo(PathTools.Long(here)).EnumerateFiles().OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
            {
                string from = PathTools.Join(here, f.Name);
                if (PathTools.IsLeftover(f.Name) || PathTools.IsCloudOnly(f) || (f.Attributes.HasFlag(FileAttributes.ReparsePoint) && Native.IsLink(from))) continue;
                bool known = listed.TryGetValue(from, out int id);
                if (known && session.StaysInMerge(id)) continue;
                if (choice.IsMerge || !known) Add(known ? id : -1, from, f.Length, end);
            }
        }
    }

    /// <summary>Ends the merges that have nothing left to move, for example because the only files left were chosen to stay. A folder that is gone keeps its choice, so later merges into it still find the way.</summary>
    public void EndFinishedMerges(ReviewSession session)
    {
        lock (session.Lock)
        {
            var left = new List<PlannedMove>();
            PlanPlaces(session, left);
            var busy = left.Select(m => PathTools.ParentOf(m.From)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            session.EndPlaces(session.Choices.Where(c => c.Value.Target != null).Select(c => c.Key).Where(f => !busy.Contains(session.FolderPath(f)) && Directory.Exists(PathTools.Long(session.FolderPath(f)))).ToList());
        }
    }

    private string? PlaceOne(PlannedMove move, MoveJournal.Writer log)
    {
        if (move.Problem != null) return move.Problem;
        using var file = Native.OpenExclusiveForMove(move.From);
        if (File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint) && Native.IsLink(move.From)) return "This is now a link, not a file.";
        if (RandomAccess.GetLength(file) != move.Size) return "The file has changed since the plan was made.";
        if (!Directory.Exists(PathTools.Long(PathTools.ParentOf(move.To)))) return "The chosen folder is no longer there.";
        return RenameTo(file, move.FileId, move.From, PathTools.Join(PathTools.ParentOf(move.To), PathTools.NameOf(move.From)), move.Size, MoveKind.Place, log);
    }

    /// <summary>Records and renames an open file. When the name is taken, the file gets a number. Returns null or a reason.</summary>
    private static string? RenameTo(Microsoft.Win32.SafeHandles.SafeFileHandle file, int id, string from, string wanted, long size, MoveKind kind, MoveJournal.Writer log)
    {
        var identity = Native.Identify(file);
        string to = wanted;
        for (int n = 2; n < 1000; n++)
        {
            if (!PathTools.FileExists(to) && !Directory.Exists(PathTools.Long(to)))
            {
                var item = log.Moving(id, from, to, "", size, identity, kind);
                int error = Native.RenameWithoutReplacing(file, to);
                if (error == 0) { log.Moved(item, file); return null; }
                string message = Native.ToException(error, from).Message;
                log.NotMoved(item, message);
                if (!Native.IsNameTaken(error)) return message;
            }
            to = PathTools.Numbered(wanted, n.ToString());
        }
        return "No free name was found in the chosen folder.";
    }

    // ---- Check: is there really an identical copy in place? ----

    /// <summary>
    /// Reads every extra in the holding folder again and compares it with the copy that stayed, at the place where that copy is now.
    /// When no identical copy is found, the extra goes back to where it was. Nothing is deleted.
    /// </summary>
    /// <param name="others">More places where a copy is being kept, tried when the first one is not right.</param>
    public CheckOutcome Check(MoveRun run, Func<MovedItem, IEnumerable<string>>? others = null, Action<MoveProgress>? report = null, CancellationToken stop = default)
    {
        var items = run.Items.Where(i => i.Kind == MoveKind.Extra && i.State == MoveState.Held && i.CheckedCopy == null).OrderBy(i => i.KeptCopy, StringComparer.OrdinalIgnoreCase).ToList();
        int confirmed = 0, back = 0, waiting = 0, done = 0;
        long bytesDone = 0, bytesTotal = items.Sum(i => i.Size);
        var problems = new List<ScanProblem>();
        var places = journal.PlacesInOrder(); // read once, because a run can have tens of thousands of files
        using var log = journal.Reopen(run);
        foreach (var item in items)
        {
            if (stop.IsCancellationRequested) return new CheckOutcome(confirmed, back, waiting, 0, problems, true);
            long before = bytesDone;
            void Tell(long n) { bytesDone = before + n; report?.Invoke(new MoveProgress(done, items.Count, bytesDone, bytesTotal, item.From)); }
            Tell(0);
            try
            {
                string? why = CheckOne(item, places, others, log, Tell, stop, out bool later);
                if (why == null) confirmed++;
                else if (later) { waiting++; problems.Add(new ScanProblem(item.From, why)); }
                else
                {
                    string? to = RestoreOne(item, log);
                    if (to == null) { waiting++; problems.Add(new ScanProblem(item.Held, "This stays in the holding folder and will not be deleted: " + why)); }
                    else { back++; problems.Add(new ScanProblem(to, "Put back: " + why)); }
                }
            }
            catch (OperationCanceledException) { return new CheckOutcome(confirmed, back, waiting, 0, problems, true); }
            catch (Exception e) when (Scanner.IsReadError(e)) { waiting++; problems.Add(new ScanProblem(item.From, e.Message)); }
            bytesDone = before + item.Size;
            done++;
        }
        if (back > 0) TidyHolding(run);
        return new CheckOutcome(confirmed, back, waiting, 0, problems, false);
    }

    private string? CheckOne(MovedItem item, List<MovedItem> places, Func<MovedItem, IEnumerable<string>>? others, MoveJournal.Writer log, Action<long> read, CancellationToken stop, out bool later)
    {
        later = false;
        using var held = Native.OpenExclusiveForMove(item.Held);
        using var heldStream = new FileStream(held, FileAccess.Read, 0);
        var identity = Native.Identify(held);
        string why = "No kept copy was found.";
        foreach (string copy in new[] { MoveJournal.Follow(item.KeptCopy, places) }.Concat(others?.Invoke(item) ?? []).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (PathTools.IsInHolding(copy)) continue;
            if (!PathTools.HasDrive(copy)) { later = true; why = "The drive with the kept copy is not plugged in."; continue; }
            try
            {
                using var stream = new FileStream(PathTools.Long(copy), FileMode.Open, FileAccess.Read, FileShare.Read, 0, FileOptions.SequentialScan);
                var guard = new Native.Guard(stream);
                var other = Native.Identify(stream.SafeFileHandle);
                if (other.Volume == identity.Volume && other.Index == identity.Index) { why = "The kept copy is the same file on the disk."; continue; }
                if (!SameContents(heldStream, stream, read, stop)) { why = "The kept copy is not identical."; continue; }
                if (guard.Problem is { } changed) { why = changed; continue; }
                log.Checked(item, copy, TimesOf(stream.SafeFileHandle), TimesOf(held));
                later = false;
                return null;
            }
            catch (Exception e) when (Scanner.IsReadError(e)) { why = "The kept copy could not be read: " + e.Message; }
        }
        return why;
    }

    private static (long Time, long Change) TimesOf(Microsoft.Win32.SafeHandles.SafeFileHandle file) => (File.GetLastWriteTimeUtc(file).Ticks, Native.ChangeTime(file));

    // ---- Empty folders ----

    /// <summary>Removes folders that this move left empty, and folders above them that are empty too. Can be undone.</summary>
    /// <param name="stay">Folders that are never removed, such as the locations that were scanned.</param>
    public int RemoveEmptyFolders(MoveRun run, IEnumerable<string>? stay = null)
    {
        var keep = new HashSet<string>(stay ?? [], StringComparer.OrdinalIgnoreCase);
        foreach (var f in Enum.GetValues<Environment.SpecialFolder>()) if (Environment.GetFolderPath(f) is { Length: > 0 } p) keep.Add(p);
        keep.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"));
#if MAC
        keep.UnionWith(MacFolders.Standard());
#endif
        keep.UnionWith(run.Items.Where(i => i.Kind == MoveKind.Place && i.State == MoveState.Held).Select(i => PathTools.ParentOf(i.Held)));
        var start = run.Items.Where(i => i.State == MoveState.Held && i.Kind is MoveKind.Extra or MoveKind.Place).Select(i => PathTools.ParentOf(i.From)).Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(p => p.Length).ToList();
        int removed = 0;
        using var log = journal.Reopen(run);
        foreach (string first in start)
        {
            for (string folder = first; ; folder = PathTools.ParentOf(folder))
            {
                if (PathTools.IsDrive(folder) || keep.Contains(folder) || PathTools.ParentOf(folder).Length >= folder.Length) break;
                try
                {
                    if (!Directory.Exists(PathTools.Long(folder))) continue; // already removed, look above it
                    if (!IsHollow(folder, keep) || !RemoveHollow(folder, keep, log, ref removed)) break;
                }
                catch (Exception e) when (Scanner.IsReadError(e)) { break; }
            }
        }
        return removed;
    }

    private static FileSystemInfo[] Inside(string folder) =>
        new DirectoryInfo(PathTools.Long(folder)).GetFileSystemInfos("*", new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false });

    /// <summary>True when there is no real file anywhere in the folder, only empty folders and leftovers such as Thumbs.db.</summary>
    private static bool IsHollow(string folder, HashSet<string> keep) =>
        !keep.Contains(folder) && !PathTools.NameOf(folder).Equals(PathTools.HoldingFolderName, StringComparison.OrdinalIgnoreCase)
        && !Native.LeadsElsewhere(new DirectoryInfo(PathTools.Long(folder)), folder)
        && Inside(folder).All(e => e is DirectoryInfo ? IsHollow(PathTools.Join(folder, e.Name), keep) : PathTools.IsLeftover(e.Name));

    private bool RemoveHollow(string folder, HashSet<string> keep, MoveJournal.Writer log, ref int removed)
    {
        var info = new DirectoryInfo(PathTools.Long(folder));
        foreach (var e in Inside(folder))
        {
            if (e is DirectoryInfo)
            {
                string sub = PathTools.Join(folder, e.Name);
                if (!IsHollow(sub, keep) || !RemoveHollow(sub, keep, log, ref removed)) return false;
                continue;
            }
            if (!PathTools.IsLeftover(e.Name)) return false; // it arrived after the first look, so the folder stays
            string from = PathTools.Join(folder, e.Name), wanted = HeldPath(from, log.Run.Id);
            using var file = Native.OpenExclusiveForMove(from);
            Directory.CreateDirectory(PathTools.Long(PathTools.ParentOf(wanted)));
            if (RenameTo(file, -1, from, wanted, ((FileInfo)e).Length, MoveKind.Leftover, log) != null) return false;
        }
        var item = log.Moving(-1, folder, "", "", 0, default, MoveKind.Folder);
        try
        {
            if (info.Attributes.HasFlag(FileAttributes.ReadOnly)) info.Attributes &= ~FileAttributes.ReadOnly;
            Directory.Delete(PathTools.Long(folder)); // the system refuses when anything is still inside
        }
        catch (Exception e) when (Scanner.IsReadError(e)) { log.NotMoved(item, e.Message); return false; }
        log.Moved(item, null);
        removed++;
        return true;
    }

    // ---- Delete ----

    /// <summary>What the person agrees to. It names the exact number of files, so an old approval never fits a newer list.</summary>
    /// <param name="fullVideos">True for the full-length originals of trimmed videos. They always need an approval of their own.</param>
    public static string ApprovalFor(MoveRun run, bool fullVideos = false)
    {
        var items = Deletable(run, fullVideos);
        return $"DELETE {items.Count} {(fullVideos ? "FULL VIDEOS" : "FILES")} {items.Sum(i => i.Size)} BYTES FROM {run.Id}";
    }

    private static List<MovedItem> Deletable(MoveRun run, bool fullVideos) => run.Items.Where(i => fullVideos ? i.IsReplaced : i.CanBeDeleted).ToList();

    /// <summary>
    /// Deletes files from the holding folder for good. Only files that passed <see cref="Check"/>, and only while
    /// the copy that stayed is open, still there and unchanged since that check. When the check was more than a day ago,
    /// or Windows can't tell for sure that nothing changed, both files are read and compared once more.
    /// </summary>
    public DeleteOutcome Delete(MoveRun run, string approval, Action<MoveProgress>? report = null, CancellationToken stop = default)
    {
        bool fullVideos = approval == ApprovalFor(run, true);
        if (!fullVideos && approval != ApprovalFor(run)) throw new InvalidOperationException("The list has changed since you approved it. Nothing was deleted.");
        var items = Deletable(run, fullVideos);
        int deleted = 0, done = 0;
        long bytes = 0, bytesDone = 0, bytesTotal = items.Sum(i => i.Size);
        bool stopped = false;
        var problems = new List<ScanProblem>();
        var originals = journal.FullVideos();
        using (var log = journal.Reopen(run))
            foreach (var item in items)
            {
                if (stop.IsCancellationRequested) { stopped = true; break; }
                void Tell(long read) => report?.Invoke(new MoveProgress(done, items.Count, bytesDone + read, bytesTotal, item.From));
                Tell(0);
                string? why;
                try { why = DeleteOne(item, run, originals, log, Tell, stop); }
                catch (OperationCanceledException) { stopped = true; break; }
                catch (Exception e) when (Scanner.IsReadError(e)) { why = e.Message; }
                if (why == null) { deleted++; bytes += item.Size; } else problems.Add(new ScanProblem(item.Held, why));
                bytesDone += item.Size;
                done++;
            }
        TidyHolding(run);
        return new DeleteOutcome(deleted, bytes, problems, stopped);
    }

    private string? DeleteOne(MovedItem item, MoveRun run, List<MovedItem> originals, MoveJournal.Writer log, Action<long> read, CancellationToken stop)
    {
        if (!PathTools.IsHeldBy(item.Held, run.Id)) return "This file is not in the holding folder.";
        using (var held = Native.OpenExclusiveForMove(item.Held))
        {
            var identity = Native.Identify(held);
            // Where file numbers do not last, an extra copy is always read and compared below. A full video is known by its date, which the trimmed one shares.
            bool known = identity.Index == item.Index || (!Native.KeepsNumbers(held) && (item.Kind != MoveKind.FullVideo || File.GetLastWriteTimeUtc(held).Ticks == item.TrimmedTime));
            if (!known || identity.Volume != item.Volume || RandomAccess.GetLength(held) != item.Size) return "This is not the file that was moved here.";
            if (item.Kind == MoveKind.Leftover) return PathTools.IsLeftover(PathTools.NameOf(item.From)) ? Erase(held, item, log) : "This is not a leftover file, so it was not deleted.";
            if (item.Kind == MoveKind.FullVideo)
            {
                using var trimmed = OpenTrimmed(item);
                var whole = trimmed == null ? default : new Native.Guard(trimmed);
                return trimmed == null || !IsWhole(trimmed, item) || whole.Problem != null ? "The trimmed video is missing or has changed, so the full one was not deleted." : Erase(held, item, log);
            }
            if (File.GetLastWriteTimeUtc(held).Ticks != item.HeldTime) return CheckAgain("This file changed after the check.");
            // Nothing can change, rename or delete the kept copy while it is open here.
            FileStream kept;
            try
            {
                string copy = item.CheckedCopy!;
                // The copy that stayed may have been trimmed since. Then its full-length original is the one to look at.
                if (MoveJournal.FullVideoAt(copy, originals) is { } full && full.Size == item.Size)
                {
                    using var trimmed = OpenTrimmed(full);
                    if (full.State == MoveState.Deleted && trimmed != null && new Native.Guard(trimmed) is var whole && IsWhole(trimmed, full) && whole.Problem == null) return Erase(held, item, log);
                    if (full.State == MoveState.Held) copy = full.Held;
                }
                kept = new FileStream(PathTools.Long(copy), FileMode.Open, FileAccess.Read, FileShare.Read, 0);
            }
            catch (Exception e) when (Scanner.IsReadError(e)) { return CheckAgain("The kept copy could not be opened: " + e.Message); }
            using var _ = kept;
            var guard = new Native.Guard(kept);
            var other = Native.Identify(kept.SafeFileHandle);
            if (other.Volume == identity.Volume && other.Index == identity.Index) return CheckAgain("The kept copy is the same file on the disk.");
            if (kept.Length != item.Size || File.GetLastWriteTimeUtc(kept.SafeFileHandle).Ticks != item.CheckedCopyTime) return CheckAgain("The kept copy changed after the check.");
            long keptChange = Native.ChangeTime(kept.SafeFileHandle), heldChange = Native.ChangeTime(held);
            bool fresh = DateTime.UtcNow - item.CheckedUtc is { TotalDays: >= 0 and < 1 }; // an old drive can go bad while files wait
            if (!fresh || keptChange == 0 || heldChange == 0 || keptChange != item.CheckedCopyChange || heldChange != item.HeldChange)
            {
                using var heldStream = new FileStream(held, FileAccess.Read, 0);
                try { if (!SameContents(heldStream, kept, read, stop)) return CheckAgain("The kept copy is not identical any more."); }
                catch (Exception e) when (Scanner.IsReadError(e)) { return CheckAgain("One of the two copies could not be read: " + e.Message); }
                return Finish(); // before the stream closes the held file
            }
            return Finish();

            string? Finish() => guard.Problem is { } changed ? CheckAgain(changed) : Erase(held, item, log);
        }

        string CheckAgain(string why)
        {
            log.Unchecked(item);
            return why + " It was not deleted, and needs to be checked again.";
        }
    }

    private static string? Erase(Microsoft.Win32.SafeHandles.SafeFileHandle held, MovedItem item, MoveJournal.Writer log)
    {
        if (File.GetAttributes(held).HasFlag(FileAttributes.ReadOnly)) File.SetAttributes(PathTools.Long(item.Held), FileAttributes.Normal);
        log.Deleting(item);
        int error = Native.DeleteOpen(held);
        if (error != 0) { log.NotDeleted(item); return Native.ToException(error, item.Held).Message; }
        held.Dispose();
        log.Deleted(item);
        return null;
    }

    /// <summary>
    /// Does the tidying that was missed, because the app was closed or a drive was unplugged right after the last file left the holding folder.
    /// Only for moves that are finished: a folder of an unfinished one tells <see cref="MoveJournal.Settle"/> that this is the right drive.
    /// </summary>
    public void TidyFinished()
    {
        foreach (var run in journal.Runs)
            if (run.Items.Where(i => i.Kind is MoveKind.Extra or MoveKind.Leftover or MoveKind.FullVideo).All(i => i.State is MoveState.NotMoved or MoveState.Restored or MoveState.Deleted && !i.Restoring && !i.Deleting)) TidyHolding(run);
    }

    /// <summary>Removes this app's own note and the empty folders of a move, once no moved file is left in the holding folder.</summary>
    /// <param name="more">Folders of this move that the log may not name, because the app made them before it wrote anything down.</param>
    private static void TidyHolding(MoveRun run, IEnumerable<string>? more = null)
    {
        string mark = string.Join(PathTools.Separator, "", PathTools.HoldingFolderName, run.Id, "");
        var folders = run.Items.Where(i => i.Kind is MoveKind.Extra or MoveKind.Leftover or MoveKind.FullVideo).Select(i => (i.Held, At: i.Held.IndexOf(mark, StringComparison.OrdinalIgnoreCase)))
            .Where(h => h.At >= 0).Select(h => h.Held[..(h.At + mark.Length - 1)]).Concat(more ?? []).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (string folder in folders)
        {
            try
            {
                if (!Directory.Exists(PathTools.Long(folder)) || Native.IsLink(folder)) continue;
                RemoveUnfinished(folder);
                string note = PathTools.Join(folder, NoteName);
#if MAC
                // Finder leaves its own small files in every folder that was looked at.
                var held = run.Items.Where(i => i.State == MoveState.Held).Select(i => i.Held).ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).All(f => !held.Contains(f) && (f == note || PathTools.NameOf(f) == ".DS_Store")))
                    foreach (string f in Directory.EnumerateFiles(folder, ".DS_Store", SearchOption.AllDirectories).ToList()) File.Delete(f);
#endif
                if (Directory.EnumerateFiles(PathTools.Long(folder), "*", SearchOption.AllDirectories).All(f => PathTools.Plain(f).Equals(note, StringComparison.OrdinalIgnoreCase)))
                    File.Delete(PathTools.Long(note));
                RemoveEmptyInside(folder);
                string holding = PathTools.ParentOf(folder);
                if (!Directory.EnumerateFileSystemEntries(PathTools.Long(holding)).Any()) Directory.Delete(PathTools.Long(holding));
            }
            catch (Exception e) when (Scanner.IsReadError(e)) { } // only tidiness, never a file
        }
    }

    private static void RemoveEmptyInside(string folder)
    {
        foreach (var d in new DirectoryInfo(PathTools.Long(folder)).GetDirectories()) if (!d.Attributes.HasFlag(FileAttributes.ReparsePoint)) RemoveEmptyInside(PathTools.Join(folder, d.Name));
        if (!Directory.EnumerateFileSystemEntries(PathTools.Long(folder)).Any()) Directory.Delete(PathTools.Long(folder));
    }
}
