using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using OneToKeep.Core;

namespace OneToKeep.App;

/// <summary>
/// Preview pictures come from the system itself, so anything File Explorer or Finder can show (HEIC, RAW, video, PDF) shows here too.
/// They are kept in the app's own data folder, never beside the person's files.
/// </summary>
internal sealed partial class Thumbnails
{
    private const long CacheLimit = 2L << 30;

    private sealed class Job(string path, string cacheName, int size)
    {
        public string Path { get; } = path;
        public string CacheName { get; } = cacheName;
        public int Size { get; } = size;
        public TaskCompletionSource<byte[]?> Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly string _folder;
    public PreviewFolder Folder { get; }
    // Newest first, so what is on screen now loads first.
    private readonly BlockingCollection<Job> _jobs = new(new ConcurrentStack<Job>());

    public Thumbnails(string folder)
    {
        _folder = folder;
        Folder = new PreviewFolder(folder, CacheLimit);
        for (int i = 0; i < 3; i++)
        {
            var worker = new Thread(Work) { IsBackground = true, Name = "Previews" };
            if (OperatingSystem.IsWindows()) worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
        }
    }

    public byte[]? Get(string path, DateTime modifiedUtc, int size)
    {
        string key = $"{path.ToLowerInvariant()}|{modifiedUtc.Ticks}|{size}";
        string cached = Path.Combine(_folder, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..40] + ".jpg");
        if (File.Exists(cached)) return File.ReadAllBytes(cached);
        if (PathTools.ForShell(path) is not { } shellPath) return null;
        var job = new Job(shellPath, cached, size);
        _jobs.Add(job);
        return job.Done.Task.Wait(TimeSpan.FromSeconds(60)) ? job.Done.Task.Result : null;
    }

    private void Work()
    {
        foreach (var job in _jobs.GetConsumingEnumerable())
        {
            byte[]? result = null;
            try { result = Picture(job.Path, job.Size); }
            catch (Exception e) when (e is COMException or ExternalException or ArgumentException or IOException or InvalidCastException or UnauthorizedAccessException or OperationCanceledException or InvalidOperationException) { }
            job.Done.TrySetResult(result);
            if (result == null || job.Size > 480) continue;
            try
            {
                string fresh = job.CacheName + "." + Environment.CurrentManagedThreadId;
                File.WriteAllBytes(fresh, result);
                File.Move(fresh, job.CacheName, overwrite: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
