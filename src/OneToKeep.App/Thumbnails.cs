using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using OneToKeep.Core;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;

namespace OneToKeep.App;

/// <summary>
/// Preview pictures come from Windows itself, so anything File Explorer can show (HEIC, RAW, video, PDF) shows here too.
/// They are kept in the app's own data folder, never beside the person's files.
/// </summary>
internal sealed class Thumbnails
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
            worker.SetApartmentState(ApartmentState.STA);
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
            try { result = (IsOldVideo(job.Path) ? null : Create(job.Path, job.Size)) ?? (IsVideo(job.Path) ? Frame(job.Path, job.Size) : null); }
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

    /// <summary>Windows can hang while making a picture of these, so it is never asked.</summary>
    private static bool IsOldVideo(string path) => Path.GetExtension(path).ToLowerInvariant() is ".mpg" or ".mpeg";

    private static bool IsVideo(string path) => Path.GetExtension(path).ToLowerInvariant() is ".mpg" or ".mpeg" or ".vob" or ".m2ts" or ".mts" or ".ts" or ".avi" or ".wmv" or ".mp4" or ".m4v" or ".mov" or ".3gp" or ".mkv";

    /// <summary>File Explorer has no picture for some videos, such as MPG. Then the first seconds become a small clip, and that gives the picture.</summary>
    private byte[]? Frame(string path, int size)
    {
        string name = Guid.NewGuid().ToString("N") + ".frame.mp4", clip = Path.Combine(_folder, name);
        try { return Task.Run(() => FirstSeconds(path, name)).GetAwaiter().GetResult() ? Create(clip, size) : null; }
        finally { File.Delete(clip); }
    }

    private async Task<bool> FirstSeconds(string path, string name)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var from = await StorageFile.GetFileFromPathAsync(path).AsTask(limit.Token);
        var to = await (await StorageFolder.GetFolderFromPathAsync(_folder).AsTask(limit.Token)).CreateFileAsync(name).AsTask(limit.Token);
        var transcoder = new MediaTranscoder { HardwareAccelerationEnabled = true, TrimStopTime = TimeSpan.FromSeconds(4) };
        var ready = await transcoder.PrepareFileTranscodeAsync(from, to, MediaEncodingProfile.CreateMp4(VideoEncodingQuality.Wvga)).AsTask(limit.Token);
        if (!ready.CanTranscode) return false;
        await ready.TranscodeAsync().AsTask(limit.Token);
        return true;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeSize { public int Width, Height; }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(NativeSize size, int flags, out IntPtr bitmap);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr context, in Guid interfaceId, [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory item);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr handle);

    private static byte[]? Create(string path, int size)
    {
        const int thumbnailOnly = 8;
        if (SHCreateItemFromParsingName(path, IntPtr.Zero, typeof(IShellItemImageFactory).GUID, out var item) != 0) return null;
        IntPtr handle = IntPtr.Zero;
        try
        {
            if (item.GetImage(new NativeSize { Width = size, Height = size }, thumbnailOnly, out handle) != 0 || handle == IntPtr.Zero) return null;
            using var bitmap = Image.FromHbitmap(handle);
            using var memory = new MemoryStream();
            bitmap.Save(memory, ImageFormat.Jpeg);
            return memory.ToArray();
        }
        finally
        {
            if (handle != IntPtr.Zero) DeleteObject(handle);
            Marshal.ReleaseComObject(item);
        }
    }
}
