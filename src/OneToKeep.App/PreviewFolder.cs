using System.Text.RegularExpressions;

namespace OneToKeep.App;

/// <summary>
/// A folder of preview files that can always be made again. Only files with the names that this app gives its previews
/// are ever deleted, in case something else was put in the folder.
/// </summary>
internal sealed partial class PreviewFolder
{
    [GeneratedRegex(@"^[0-9A-F]{40}\.(jpg|mp4)$")]
    private static partial Regex Finished();
    [GeneratedRegex(@"^([0-9A-F]{40}\.(jpg\.\d+|part\.mp4)|[0-9a-f]{32}\.frame\.mp4)$")]
    private static partial Regex Unfinished();

    public string Path { get; }

    /// <summary>Removes what a crash left half made, and the oldest previews above the limit.</summary>
    public PreviewFolder(string path, long limit)
    {
        Path = path;
        Directory.CreateDirectory(path);
        foreach (var f in Files(Unfinished())) Delete(f);
        Task.Run(() => Trim(limit));
    }

    public long Size => Files(Finished()).Sum(f => f.Length);

    public void Clear() { foreach (var f in Files(Finished())) Delete(f); }

    internal void Trim(long limit)
    {
        long total = 0;
        foreach (var f in Files(Finished()).OrderByDescending(f => f.LastWriteTimeUtc)) if ((total += f.Length) > limit) Delete(f);
    }

    private List<FileInfo> Files(Regex names)
    {
        try { return new DirectoryInfo(Path).EnumerateFiles().Where(f => names.IsMatch(f.Name)).ToList(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    private static void Delete(FileInfo file)
    {
        try { file.Delete(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // in use, so it goes next time
    }
}
