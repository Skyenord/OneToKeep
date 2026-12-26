using System.Security.Cryptography;

namespace OneToKeep.Core;

/// <summary>
/// Finds files with identical contents. Reads only, never changes anything.
/// Files are grouped by size, then by a fingerprint of the first 64 KB, then by SHA-256 of the whole file.
/// </summary>
public sealed class Scanner(ScanOptions options, HashCache? cache = null, PauseSwitch? pause = null, Action<ScanProgress>? report = null)
{
    public const int StartLength = 65536;
    public const int MaxListedProblems = 2000;

    private sealed class Candidate
    {
        public required int Folder;
        public required string Name;
        public required string Path;
        public required long Size;
        public required DateTime Modified;
        public DateTime Added;
        public required uint Volume;
        public FileIdentity Identity;
        public string? Start, Full;
    }

    private static readonly string[] SystemFolderNames = ["$RECYCLE.BIN", "System Volume Information", "$WinREAgent", "Recovery", "Config.Msi"];

    private readonly PauseSwitch _pause = pause ?? new PauseSwitch();
    private readonly List<ScanRoot> _roots = [];
    private readonly List<(string Path, int Root)> _folders = [];
    private readonly List<int> _folderFiles = [];
    private readonly List<(int Parent, int Real, bool Unsure)> _folderFacts = []; // for finding folders that are complete copies
    private readonly List<ScanProblem> _problems = [];
    private readonly object _lock = new();
    private long _files, _bytes, _empty, _links, _cloud, _hardLinkNames, _problemCount;
    private long _done, _total, _bytesDone, _bytesTotal, _lastReport;
    private ScanPhase _phase;

    public ScanResult Run(CancellationToken stop = default)
    {
        var bySize = List(stop);

        // Same size. Read the start of each file and find out which names are really the same file.
        _phase = ScanPhase.Comparing;
        var candidates = bySize.Values.Where(l => l.Count > 1).SelectMany(l => l).ToList();
        bySize.Clear();
        (_done, _total) = (0, candidates.Count);
        ForEachByDrive(candidates, ReadStart, stop);
        var alike = Distinct(candidates.Where(c => c.Start != null).GroupBy(c => (c.Size, c.Start)));

        // Same start. Read the whole file, unless the start already was the whole file.
        _phase = ScanPhase.Confirming;
        var whole = new List<Candidate>();
        foreach (var c in alike.SelectMany(g => g))
        {
            if (c.Size <= StartLength) c.Full = c.Start;
            else if (c.Full == null) whole.Add(c);
        }
        (_done, _total, _bytesDone, _bytesTotal) = (0, whole.Count, 0, whole.Sum(c => c.Size));
        ForEachByDrive(whole, ReadWhole, stop);
        var same = Distinct(alike.SelectMany(g => g).Where(c => c.Full != null).GroupBy(c => (c.Size, c.Full)));

        var result = Build(same);
        _phase = ScanPhase.Done;
        Report("", force: true);
        return result;
    }

    // ---- Step 1: list ----

    private Dictionary<long, List<Candidate>> List(CancellationToken stop)
    {
        var bySize = new Dictionary<long, List<Candidate>>();
        var skipNames = new HashSet<string>(options.SkipFolderNames, StringComparer.OrdinalIgnoreCase) { PathTools.HoldingFolderName };
        var skipPaths = options.SkipPaths.Select(PathTools.Normalize).ToList();
        if (options.SkipSystemFolders)
        {
            skipNames.UnionWith(SystemFolderNames);
        }
        var chosenSkips = skipPaths;

        foreach (string root in PathTools.WithoutNested(options.Roots))
        {
            stop.ThrowIfCancellationRequested();
            if (!Directory.Exists(PathTools.Long(root))) { Problem(root, "This location was not found."); continue; }
            skipPaths = options.SkipSystemFolders ? [.. chosenSkips, .. Native.SystemFolders(root)] : chosenSkips;
            int rootIndex = _roots.Count;
            uint volume;
            try
            {
                string volumeRoot = Native.VolumeRoot(root);
                (volume, string label) = Native.VolumeInfo(volumeRoot);
                _roots.Add(new ScanRoot(root, volume, Native.DriveName(volumeRoot, label)));
            }
            catch (Exception e) when (IsReadError(e)) { throw new PlaceGoneException(root, e.Message); }

            var todo = new Stack<(string Path, int Parent)>();
            todo.Push((root, -1));
            while (todo.TryPop(out var next))
            {
                string folder = next.Path;
                int real = 0;
                bool unsure = next.Parent < 0; // a chosen location is never offered as a whole
                var found = new List<Candidate>();
                var names = new List<string>();
                _pause.WaitWhilePaused(stop);
                int folderIndex = _folders.Count, count = 0;
                _folders.Add((folder, rootIndex));
                _folderFiles.Add(0);
                Report(folder);
                try
                {
                    foreach (var entry in new DirectoryInfo(PathTools.Long(folder)).EnumerateFileSystemInfos("*", new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false }))
                    {
                        stop.ThrowIfCancellationRequested();
                        string path = PathTools.Join(folder, entry.Name);
                        try
                        {
                            if (Native.LeadsElsewhere(entry, path)) { _links++; unsure = true; continue; }
                            if (entry is DirectoryInfo)
                            {
#if MAC
                                if (MacFolders.IsHidden(entry.Name) && options.SkipSystemFolders) { unsure = true; continue; }
                                if (MacFolders.WhyLeftAlone(path) is { } package)
                                {
                                    unsure = true;
                                    if (package.Length > 0) Problem(path, package);
                                    continue;
                                }
#endif
                                if (!skipNames.Contains(entry.Name) && !skipPaths.Any(s => PathTools.IsSameOrInside(path, s))) todo.Push((path, folderIndex));
                                else unsure = true;
                                continue;
                            }
                            if (options.SkipSystemFolders && entry.Attributes.HasFlag(FileAttributes.System)) { unsure |= !PathTools.IsLeftover(entry.Name); continue; }
                            names.Add(entry.Name);
                            long size = ((FileInfo)entry).Length;
                            count++; _files++; _bytes += size;
                            if (!PathTools.IsLeftover(entry.Name)) real++;
                            if (PathTools.IsCloudOnly(entry)) { _cloud++; continue; }
#if MAC
                            if (PathTools.IsLeftover(entry.Name)) continue; // these belong to the folder or to the file beside them
#endif
                            if (size == 0) { _empty++; continue; }
                            found.Add(new Candidate { Folder = folderIndex, Name = entry.Name, Path = path, Size = size, Modified = entry.LastWriteTimeUtc, Added = entry.CreationTimeUtc, Volume = volume });
                        }
                        catch (Exception e) when (IsReadError(e)) { unsure = true; StopWhenGone(root); Problem(path, WhyNot(e)); }
                    }
                }
#if MAC
                // macOS asks the person first. After "Don't Allow", the list would be empty without a word.
                catch (UnauthorizedAccessException e) when (folder == root) { throw new PlaceGoneException(root, WhyNot(e)); }
#endif
                catch (Exception e) when (IsReadError(e)) { unsure = true; StopWhenGone(root); Problem(folder, WhyNot(e)); }
                var twins = CaseTwins(names);
                if (twins.Count > 0) unsure = true;
                foreach (string twin in twins) Problem(PathTools.Join(folder, twin), "Another file here has the same name apart from capital letters. " + Native.SystemName + " can mix the two up, so both are left alone.");
                foreach (var c in found)
                {
                    if (twins.Contains(c.Name)) continue;
                    if (!bySize.TryGetValue(c.Size, out var list)) bySize[c.Size] = list = new List<Candidate>(1);
                    list.Add(c);
                }
                _folderFiles[folderIndex] = count;
                _folderFacts.Add((next.Parent, real, unsure));
            }
        }
        return bySize;
    }

    /// <summary>
    /// Names in one folder that differ only in capital letters, as other systems can write them. Opening either name in Windows
    /// can lead to the same file, so two different photos could look identical. Such files are never listed, removed or kept as the copy.
    /// </summary>
    internal static HashSet<string> CaseTwins(IEnumerable<string> names) =>
        names.GroupBy(n => n, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).SelectMany(g => g).ToHashSet(StringComparer.Ordinal);

    // ---- Steps 2 and 3: read ----

    private void ReadStart(Candidate c, byte[] buffer, CancellationToken stop)
    {
        using var stream = Open(c);
        c.Identity = Native.Identify(stream.SafeFileHandle);
        var known = cache?.Find(c.Path, c.Size, c.Modified);
        if (known?.Start != null) { (c.Start, c.Full) = (known.Start, known.Full); return; }
        int want = (int)Math.Min(StartLength, c.Size), got = stream.ReadAtLeast(buffer.AsSpan(0, want), want, throwOnEndOfStream: false);
        if (got != want || Changed(c, stream)) throw new IOException("The file changed while it was being read.");
        c.Start = Convert.ToHexString(SHA256.HashData(buffer.AsSpan(0, got)));
        cache?.Store(c.Path, c.Size, c.Modified, c.Start, null);
    }

    private void ReadWhole(Candidate c, byte[] buffer, CancellationToken stop)
    {
        long counted = 0;
        try
        {
            using var stream = Open(c);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            int n;
            while ((n = stream.Read(buffer)) > 0)
            {
                _pause.WaitWhilePaused(stop);
                hash.AppendData(buffer, 0, n);
                counted += n;
                Interlocked.Add(ref _bytesDone, n);
                Report(c.Path);
            }
            if (counted != c.Size || Changed(c, stream)) throw new IOException("The file changed while it was being read.");
            c.Full = Convert.ToHexString(hash.GetHashAndReset());
            cache?.Store(c.Path, c.Size, c.Modified, c.Start!, c.Full);
        }
        catch (Exception e) when (IsReadError(e))
        {
            Interlocked.Add(ref _bytesDone, c.Size - counted); // keep the progress bar honest when a file is skipped
            throw;
        }
    }

    private static FileStream Open(Candidate c) =>
        new(PathTools.Long(c.Path), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 0, FileOptions.SequentialScan);

    private static bool Changed(Candidate c, FileStream stream) =>
        stream.Length != c.Size || File.GetLastWriteTimeUtc(stream.SafeFileHandle) != c.Modified;

    /// <summary>Works on different drives at the same time, but reads one file at a time from each, which suits hard disks.</summary>
    private void ForEachByDrive(List<Candidate> files, Action<Candidate, byte[], CancellationToken> work, CancellationToken stop)
    {
        var perDrive = files.GroupBy(c => c.Volume).Select(g => g.OrderBy(c => c.Path, StringComparer.OrdinalIgnoreCase).ToList()).ToList();
        if (perDrive.Count == 0) return;
        try
        {
            Parallel.ForEach(perDrive, new ParallelOptions { MaxDegreeOfParallelism = perDrive.Count, CancellationToken = stop }, (list, state) =>
            {
                var buffer = new byte[1 << 20];
                foreach (var c in list)
                {
                    _pause.WaitWhilePaused(stop);
                    if (state.ShouldExitCurrentIteration) return; // another drive is gone
                    Report(c.Path);
                    try { work(c, buffer, stop); }
                    catch (Exception e) when (IsReadError(e)) { StopWhenGone(_roots[_folders[c.Folder].Root].Path); Problem(c.Path, WhyNot(e)); }
                    Interlocked.Increment(ref _done);
                }
            });
        }
        catch (AggregateException e) when (e.Flatten().InnerExceptions.All(i => i is OperationCanceledException))
        {
            throw new OperationCanceledException(stop);
        }
        catch (AggregateException e) when (e.Flatten().InnerExceptions.OfType<PlaceGoneException>().FirstOrDefault() is { } gone) { throw gone; }
    }

    /// <summary>An unplugged drive would look like thousands of files that can't be read, and the result would be an empty list.</summary>
    private static void StopWhenGone(string root) { if (!Directory.Exists(PathTools.Long(root))) throw new PlaceGoneException(root); }

    // ---- Results ----

    /// <summary>Several names of one file on disk count once. Groups with fewer than two real files are dropped.</summary>
    private List<List<Candidate>> Distinct<TKey>(IEnumerable<IGrouping<TKey, Candidate>> groups)
    {
        var result = new List<List<Candidate>>();
        long extraNames = 0;
        foreach (var g in groups)
        {
            var real = g.GroupBy(c => (c.Identity.Volume, c.Identity.Index)).Select(s => s.OrderBy(c => c.Path, StringComparer.OrdinalIgnoreCase).First()).ToList();
            extraNames += g.Count() - real.Count;
            if (real.Count > 1) result.Add(real);
        }
        _hardLinkNames += extraNames;
        return result;
    }

    private ScanResult Build(List<List<Candidate>> groups)
    {
        var folders = new List<ScanFolder>();
        var folderIds = new Dictionary<int, int>();
        var files = new List<ScanFile>();
        var hashes = new List<string>();
        int Number(int folder)
        {
            if (folderIds.TryGetValue(folder, out int id)) return id;
            folderIds[folder] = id = folders.Count;
            folders.Add(new ScanFolder(_folders[folder].Path, _folders[folder].Root, _folderFiles[folder]));
            return id;
        }
        foreach (var group in groups.OrderByDescending(g => g[0].Size * (g.Count - 1)).ThenBy(g => g[0].Path, StringComparer.OrdinalIgnoreCase))
        {
            foreach (var c in group.OrderBy(c => c.Path, StringComparer.OrdinalIgnoreCase))
            {
                files.Add(new ScanFile(hashes.Count, Number(c.Folder), c.Name, c.Size, c.Modified, c.Identity.Links, c.Added));
            }
            hashes.Add(group[0].Full!);
        }
        var whole = WholeFolders(groups).Select(Number).ToList();
        return new ScanResult { FinishedUtc = DateTime.UtcNow, Roots = _roots, Folders = folders, Files = files, Hashes = hashes, Problems = _problems, Counts = Counts(), WholeFolders = whole };
    }

    /// <summary>Folders in which every file has a copy. Subfolders count, and one unreadable or skipped thing rules a folder out.</summary>
    private List<int> WholeFolders(List<List<Candidate>> groups)
    {
        var copied = new int[_folders.Count];
        foreach (var c in groups.SelectMany(g => g)) copied[c.Folder]++;
        var real = _folderFacts.Select(f => f.Real).ToArray();
        var unsure = _folderFacts.Select(f => f.Unsure).ToArray();
        var whole = new List<int>();
        for (int i = _folders.Count - 1; i >= 0; i--) // a folder always comes after its parent
        {
            if (!unsure[i] && real[i] > 0 && real[i] == copied[i]) whole.Add(i);
            int parent = _folderFacts[i].Parent;
            if (parent < 0) continue;
            real[parent] += real[i];
            copied[parent] += copied[i];
            unsure[parent] |= unsure[i];
        }
        return whole;
    }

    private ScanCounts Counts() => new()
    {
        Files = _files, Folders = _folders.Count, Bytes = _bytes, EmptyFiles = _empty, Links = _links,
        CloudOnly = _cloud, HardLinkNames = _hardLinkNames, Problems = Interlocked.Read(ref _problemCount),
    };

    private void Problem(string path, string reason)
    {
        lock (_lock) { _problemCount++; if (_problems.Count < MaxListedProblems) _problems.Add(new ScanProblem(path, reason)); }
    }

    private void Report(string current, bool force = false)
    {
        if (report == null) return;
        long now = Environment.TickCount64, last = Interlocked.Read(ref _lastReport);
        if (!force && (now - last < 100 || Interlocked.CompareExchange(ref _lastReport, now, last) != last)) return;
        report(new ScanProgress(_phase, Counts(), Interlocked.Read(ref _done), _total, Interlocked.Read(ref _bytesDone), _bytesTotal, current));
    }

#if MAC
    private static string WhyNot(Exception e) => e is UnauthorizedAccessException ? Native.NoPermissionWhy : e.Message;
#else
    private static string WhyNot(Exception e) => e.Message;
#endif

    internal static bool IsReadError(Exception e) => e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or System.Security.SecurityException;
}
