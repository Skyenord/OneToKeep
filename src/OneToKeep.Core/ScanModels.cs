namespace OneToKeep.Core;

/// <summary>One copy of a duplicated file.</summary>
/// <param name="Links">How many names (hard links) this one file has on the disk. More than 1 means it is never moved.</param>
/// <param name="AddedUtc">When this copy arrived on its drive, as Windows recorded it.</param>
public sealed record ScanFile(int Group, int Folder, string Name, long Size, DateTime ModifiedUtc, int Links, DateTime? AddedUtc = null);

/// <param name="Root">Index of the chosen location this folder was found in.</param>
/// <param name="FileCount">Every file seen in the folder, including those without a copy.</param>
public sealed record ScanFolder(string Path, int Root, int FileCount);

/// <param name="Name">What to call this part in the lists, when a path would not say enough.</param>
public sealed record ScanRoot(string Path, uint Volume, string VolumeName, string? Name = null);

/// <summary>Suggestions that came with a list made by another tool. Used until the person turns them off in Rules.</summary>
/// <param name="Roles">One <see cref="Role"/> number for each file.</param>
/// <param name="Reasons">A reason code for each file, or null. See <see cref="Suggester"/>.</param>
/// <param name="Homes">Folders whose kept copies still need a better place.</param>
public sealed record ListSuggestions(List<int> Roles, List<string?> Reasons, List<int> Homes);

public sealed record ScanProblem(string Path, string Reason);

/// <summary>A chosen drive or folder is not there (any more), so a search would give the wrong result.</summary>
public sealed class PlaceGoneException(string place, string? why = null) : Exception(place + (why == null ? " was not found. Plug the drive in, or" : " can't be searched (" + why.TrimEnd('.') + "). Check the drive, or") + " take this place off the list. Your list and choices did not change.");

public sealed class ScanResult
{
    /// <summary>Goes up when an older version of the app could misread the file.</summary>
    public const int NewestFormat = 1;
    public int Format { get; init; } = NewestFormat;
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public DateTime FinishedUtc { get; init; }
    public List<ScanRoot> Roots { get; init; } = [];
    public List<ScanFolder> Folders { get; init; } = [];
    public List<ScanFile> Files { get; init; } = [];
    /// <summary>SHA-256 of the contents, one per group.</summary>
    public List<string> Hashes { get; init; } = [];
    /// <summary>The first problems found, up to <see cref="Scanner.MaxListedProblems"/>.</summary>
    public List<ScanProblem> Problems { get; init; } = [];
    public ScanCounts Counts { get; init; } = new();
    /// <summary>Folders in which every file, subfolders included, has another copy somewhere.</summary>
    public List<int> WholeFolders { get; init; } = [];
    public ListSuggestions? Suggested { get; init; }

    public string PathOf(int file) => PathTools.Join(Folders[Files[file].Folder].Path, Files[file].Name);
    public uint VolumeOf(int file) => Roots[Folders[Files[file].Folder].Root].Volume;
}

public sealed record ScanCounts
{
    public long Files { get; init; }
    public long Folders { get; init; }
    public long Bytes { get; init; }
    public long EmptyFiles { get; init; }
    public long Links { get; init; }
    public long CloudOnly { get; init; }
    public long HardLinkNames { get; init; }
    public long Problems { get; init; }
}

public enum ScanPhase { Listing, Comparing, Confirming, Done }

public sealed record ScanProgress(ScanPhase Phase, ScanCounts Counts, long Done, long Total, long BytesDone, long BytesTotal, string Current);

public sealed record ScanOptions
{
    public required IReadOnlyList<string> Roots { get; init; }
    public bool SkipSystemFolders { get; init; } = true;
    public IReadOnlyList<string> SkipFolderNames { get; init; } = [];
    /// <summary>Folders never looked into, such as this app's own data folder.</summary>
    public IReadOnlyList<string> SkipPaths { get; init; } = [];
}

/// <summary>Lets a running scan be paused between small reads.</summary>
public sealed class PauseSwitch
{
    private readonly ManualResetEventSlim _go = new(true);
    public bool IsPaused => !_go.IsSet;
    public void Pause() => _go.Reset();
    public void Resume() => _go.Set();
    public void WaitWhilePaused(CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        if (!_go.IsSet) _go.Wait(stop);
    }
}
