namespace OneToKeep.Core;

/// <param name="Saved">Bytes that become free once the full-length originals are deleted.</param>
public sealed record TrimOutcome(int Trimmed, long Saved, List<ScanProblem> Problems, bool Stopped);

// Trimming: the shorter video takes the place of the full one, and the full one waits in the holding folder.
public sealed partial class Mover
{
    private const string Unfinished = ".onetokeep-unfinished";

    /// <summary>Asks Windows how long a video is, as a second opinion on the trimmed file. Null when it can't tell.</summary>
    public Func<string, double?>? LengthOf { get; set; }

    private static List<PlannedTrim> PlanTrims(ReviewSession session)
    {
        var trims = new List<PlannedTrim>();
        foreach (var (g, choice) in session.Trims.OrderBy(t => t.Key))
            foreach (int id in session.Present(g).Where(i => !session.IsRemoved(i)))
            {
                string path = session.PathOf(id);
                long size = session.Files[id].Size;
                try
                {
                    string? problem = QuickCheck(session, id) ?? (session.Files[id].Links > 1 ? "This file has more than one name on the disk." : null);
                    if (problem != null) { trims.Add(new PlannedTrim(id, path, choice.Start, choice.End, 0, size, size, problem)); continue; }
                    using var stream = new FileStream(PathTools.Long(path), FileMode.Open, FileAccess.Read, FileShare.Read);
                    var video = new VideoTrimmer(stream);
                    var look = video.Look(choice.Start, choice.End);
                    trims.Add(new PlannedTrim(id, path, look.Start, look.End, video.Length, size, look.Size, look.Size >= size ? "Trimming would not make this file smaller." : null));
                }
                catch (Exception e) when (e is TrimException || Scanner.IsReadError(e)) { trims.Add(new PlannedTrim(id, path, choice.Start, choice.End, 0, size, size, e.Message)); }
            }
        return trims;
    }

    /// <summary>
    /// Makes the trimmed videos of a plan. Call this after <see cref="Check"/>, because extra copies are compared with the full video.
    /// Each new file is complete, read back and compared before the original leaves its place.
    /// </summary>
    public TrimOutcome Trim(MoveRun run, MovePlan plan, ReviewSession session, Action<MoveProgress>? report = null, CancellationToken stop = default)
    {
        var todo = plan.Trims.Where(t => t.Problem == null).ToList();
        int trimmed = 0, done = 0;
        long saved = 0, bytes = 0, all = todo.Sum(t => t.NewSize);
        var problems = new List<ScanProblem>();
        bool stopped = false;
        var notes = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (string holding in todo.Select(t => _holdingRootFor(session.PathOf(t.FileId))).Distinct(StringComparer.OrdinalIgnoreCase)) RemoveUnfinished(holding);
        using var log = journal.Reopen(run);
        foreach (var t in todo)
        {
            if (stop.IsCancellationRequested) { stopped = true; break; }
            string path = session.PathOf(t.FileId); // it may be in another folder since the plan was made
            void Tell(long n) => report?.Invoke(new MoveProgress(done, todo.Count, bytes + n, all, path));
            Tell(0);
            string? why;
            long size = 0;
            try { why = TrimOne(t, path, session, log, notes, Tell, stop, out size); }
            catch (OperationCanceledException) { stopped = true; break; }
            catch (Exception e) when (e is TrimException || Scanner.IsReadError(e)) { why = e.Message; }
            if (why == null) { trimmed++; saved += t.Size - size; }
            else { problems.Add(new ScanProblem(path, why)); log.Skipped(path, "Not trimmed: " + why); }
            bytes += t.NewSize;
            done++;
        }
        foreach (var (folder, lines) in notes) WriteNote(folder, lines);
        TidyHolding(run, todo.Select(t => PathTools.Join(_holdingRootFor(session.PathOf(t.FileId)), run.Id)));
        return new TrimOutcome(trimmed, saved, problems, stopped);
    }

    /// <summary>Removes half-made videos that a power cut left behind. Their originals never moved.</summary>
    private static void RemoveUnfinished(string folder)
    {
        try { foreach (string f in Directory.EnumerateFiles(PathTools.Long(folder), "*" + Unfinished + ".*", SearchOption.AllDirectories).ToList()) File.Delete(f); }
        catch (Exception e) when (Scanner.IsReadError(e)) { }
    }

    private string? TrimOne(PlannedTrim t, string path, ReviewSession session, MoveJournal.Writer log, Dictionary<string, List<string>> notes, Action<long> written, CancellationToken stop, out long size)
    {
        size = 0;
        if (journal.HasUnchecked(session.Scan.Id, Enumerable.Range(0, session.Files.Count).Where(i => session.Files[i].Group == session.Files[t.FileId].Group).ToList()))
            return "An extra copy of this video has not passed the check yet.";
        string holding = _holdingRootFor(path), held = HeldPath(path, log.Run.Id), fresh = Path.ChangeExtension(held, null) + Unfinished + Path.GetExtension(held);
        if (Directory.Exists(PathTools.Long(holding)) && Native.IsLink(holding)) return "The holding folder is a link to another place.";
        if (PathTools.FileExists(held)) return "No free name was found in the holding folder.";
        double? before = LengthOf?.Invoke(path);
        Directory.CreateDirectory(PathTools.Long(PathTools.ParentOf(held)));
        try
        {
            // From here on, nothing else can open or change the original.
            using var original = Native.OpenExclusiveForMove(path);
            var identity = Native.Identify(original);
            if (File.GetAttributes(original).HasFlag(FileAttributes.ReparsePoint) && Native.IsLink(path)) return "This is now a link, not a file.";
            if (identity.Links > 1) return "This file has more than one name on the disk.";
            using var source = new FileStream(original, FileAccess.Read, 0);
            if (source.Length != t.Size) return "The file has changed since the scan.";
            if (Native.FreeSpace(PathTools.ParentOf(path)) < t.NewSize + (64L << 20)) return "There is not enough free space on this drive to make the trimmed video.";

            TrimResult made;
            string hash;
            using (var target = new FileStream(PathTools.Long(fresh), FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            {
                made = new VideoTrimmer(source).Write(target, t.Start, t.End, written, stop);
                target.Flush(flushToDisk: true);
                target.Position = 0;
                hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(target));
            }
            File.SetCreationTimeUtc(PathTools.Long(fresh), File.GetCreationTimeUtc(original));
            File.SetLastWriteTimeUtc(PathTools.Long(fresh), File.GetLastWriteTimeUtc(original));
            if (before > 0 && !(Math.Abs((LengthOf!(fresh) ?? 0) - (made.End - made.Start)) < 1)) return Native.SystemName + " could not confirm the length of the trimmed video, so it was not used.";

            using var next = Native.OpenExclusiveForMove(fresh);
            var item = log.Moving(t.FileId, path, held, path, t.Size, identity, MoveKind.FullVideo);
            log.Trimming(item, made.Size, File.GetLastWriteTimeUtc(next).Ticks, hash);
            int error = Native.RenameWithoutReplacing(original, held);
            if (error != 0) { string message = Native.ToException(error, path).Message; log.NotMoved(item, message); return message; }
            log.Moved(item, original);
            BeforeTrimmed?.Invoke();
            error = Native.RenameWithoutReplacing(next, path);
            if (error != 0)
            {
                log.Restoring(item, path);
                int back = Native.RenameWithoutReplacing(original, path);
                if (back == 0) log.Restored(item, path); else log.NotRestored(item);
                return Native.ToException(error, path).Message;
            }
            log.Trimmed(item, made.Size, File.GetLastWriteTimeUtc(next).Ticks, Native.Identify(next).Index);
            size = made.Size;
            string runFolder = PathTools.Join(holding, log.Run.Id);
            if (!notes.TryGetValue(runFolder, out var lines)) notes[runFolder] = lines = [];
            lines.Add($"{path}\r\n    full video held as: {held}\r\n    a trimmed video took its place\r\n");
            return null;
        }
        finally { try { File.Delete(PathTools.Long(fresh)); } catch (Exception e) when (Scanner.IsReadError(e)) { } }
    }

    /// <summary>Tests use this to stop at the worst moment: the full video has left and the trimmed one is not there yet.</summary>
    internal Action? BeforeTrimmed { get; set; }

    /// <summary>Opens the trimmed video that took the place of a full one. Null when it is missing or was changed.</summary>
    private FileStream? OpenTrimmed(MovedItem full)
    {
        FileStream file;
        try { file = new FileStream(PathTools.Long(journal.Follow(full.From)), FileMode.Open, FileAccess.Read, FileShare.Read, 0); }
        catch (Exception e) when (Scanner.IsReadError(e)) { return null; }
        if (IsTrimmed(file.SafeFileHandle, full)) return file;
        file.Dispose();
        return null;
    }

    /// <summary>Reads the whole trimmed video. A disk can go bad while the size and date stay the same.</summary>
    private static bool IsWhole(FileStream trimmed, MovedItem full) => full.TrimmedHash == null || Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(trimmed)) == full.TrimmedHash;

    private static bool IsTrimmed(Microsoft.Win32.SafeHandles.SafeFileHandle file, MovedItem full)
    {
        var id = Native.Identify(file);
        return id.Volume == full.Volume && RandomAccess.GetLength(file) == full.TrimmedSize && File.GetLastWriteTimeUtc(file).Ticks == full.TrimmedTime
            && (id.Index == full.TrimmedIndex || (!Native.KeepsNumbers(file) && full.TrimmedHash != null && HashOf(file) == full.TrimmedHash));
    }

    private static string HashOf(Microsoft.Win32.SafeHandles.SafeFileHandle file)
    {
        using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        var block = new byte[1 << 20];
        long at = 0;
        for (int n; (n = RandomAccess.Read(file, block, at)) > 0; at += n) hash.AppendData(block, 0, n);
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    /// <summary>
    /// The full video goes back to its place, so the trimmed one is not needed any more: every picture in it is also in the full video.
    /// If it was changed by someone, it stays, and the full video comes back beside it.
    /// </summary>
    private static void MakeRoom(MovedItem item, MoveJournal.Writer log)
    {
        if (item.TrimmedSize == null || !PathTools.FileExists(item.From)) return;
        using var trimmed = Native.OpenExclusiveForMove(item.From);
        if (!IsTrimmed(trimmed, item)) return;
        log.Restoring(item, item.From);
        int error = Native.DeleteOpen(trimmed);
        if (error != 0) { log.NotRestored(item); throw Native.ToException(error, item.From); }
    }
}
