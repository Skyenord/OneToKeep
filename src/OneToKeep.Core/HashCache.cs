using System.Collections.Concurrent;

namespace OneToKeep.Core;

/// <summary>
/// Remembers fingerprints of files that have not changed, so a scan that was stopped can carry on where it was.
/// It only saves time while scanning. Before any move the real contents are read and compared again.
/// </summary>
public sealed class HashCache : IDisposable
{
    public sealed record Entry(string P, long S, long M, string? Start, string? Full);

    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly string _path;
    private readonly object _writeLock = new();
    private JsonLines<Entry>? _log;

    public HashCache(string path)
    {
        _path = path;
        int lines = 0;
        foreach (var e in JsonLines<Entry>.Read(path)) { _entries[e.P] = e; lines++; }
        if (lines > 20000 && lines > _entries.Count * 2) Compact();
        _log = new JsonLines<Entry>(path);
    }

    public Entry? Find(string path, long size, DateTime modifiedUtc) =>
        _entries.TryGetValue(path, out var e) && e.S == size && e.M == modifiedUtc.Ticks ? e : null;

    public void Store(string path, long size, DateTime modifiedUtc, string start, string? full)
    {
        var entry = new Entry(path, size, modifiedUtc.Ticks, start, full);
        if (_entries.TryGetValue(path, out var old) && old == entry) return;
        _entries[path] = entry;
        lock (_writeLock) _log?.Append(entry, flushToDisk: false);
    }

    private void Compact()
    {
        string fresh = _path + ".new";
        File.Delete(fresh);
        using (var log = new JsonLines<Entry>(fresh)) foreach (var e in _entries.Values) log.Append(e, flushToDisk: false);
        File.Move(fresh, _path, overwrite: true);
    }

    public void Dispose()
    {
        lock (_writeLock) { _log?.Dispose(); _log = null; }
    }
}
