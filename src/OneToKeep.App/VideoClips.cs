using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using OneToKeep.Core;

namespace OneToKeep.App;

/// <summary>
/// Camcorder and older videos can't play in a web page. The system makes a small preview of the first two minutes instead.
/// Previews are kept in the app's own data folder. The original is only read.
/// </summary>
internal sealed partial class VideoClips
{
    private const long CacheLimit = 2L << 30;
    private static readonly TimeSpan Longest = TimeSpan.FromMinutes(2);

    private readonly string _folder;
    public PreviewFolder Folder { get; }
    private readonly SemaphoreSlim _slots = new(3);
    private readonly ConcurrentDictionary<string, object> _locks = new();
    private readonly ConcurrentDictionary<string, DateTime> _failed = new();

    public VideoClips(string folder)
    {
        _folder = folder;
        Folder = new PreviewFolder(folder, CacheLimit);
    }

    /// <summary>The path of the preview, made now when needed, or null when the system can't open this video.</summary>
    public string? Get(string path)
    {
        string key = $"{path.ToLowerInvariant()}|{File.GetLastWriteTimeUtc(PathTools.Long(path)).Ticks}";
        string name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..40], done = Path.Combine(_folder, name + ".mp4");
        lock (_locks.GetOrAdd(name, _ => new object()))
        {
            if (File.Exists(done)) return done;
            if (_failed.TryGetValue(name, out var when) && DateTime.UtcNow - when < TimeSpan.FromMinutes(5)) return null;
            if (PathTools.ForShell(path) is not { } readable) return null;
            _slots.Wait();
            string part = Path.Combine(_folder, name + ".part.mp4");
            try
            {
                if (Make(readable, part).GetAwaiter().GetResult() && new FileInfo(part).Length > 1000)
                {
                    File.Move(part, done, overwrite: true);
                    return done;
                }
            }
            catch (Exception e) when (e is COMException or IOException or UnauthorizedAccessException or OperationCanceledException or ArgumentException or InvalidOperationException) { }
            finally { _slots.Release(); }
            _failed[name] = DateTime.UtcNow;
            try { File.Delete(part); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return null;
        }
    }
}
