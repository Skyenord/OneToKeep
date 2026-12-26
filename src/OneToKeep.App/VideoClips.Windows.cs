using System.Runtime.InteropServices;
using OneToKeep.Core;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;

namespace OneToKeep.App;

internal sealed partial class VideoClips
{
    /// <summary>The length of a video in seconds as Windows sees it, or null when it can't tell.</summary>
    public static double? LengthOf(string path)
    {
        if (PathTools.ForShell(path) is not { } readable) return null;
        try
        {
            return Task.Run(async () =>
            {
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                var file = await StorageFile.GetFileFromPathAsync(readable).AsTask(limit.Token);
                double seconds = (await file.Properties.GetVideoPropertiesAsync().AsTask(limit.Token)).Duration.TotalSeconds;
                return seconds > 0 ? seconds : (double?)null;
            }).GetAwaiter().GetResult();
        }
        catch (Exception e) when (e is COMException or IOException or UnauthorizedAccessException or OperationCanceledException or ArgumentException or InvalidOperationException) { return null; }
    }

    private async Task<bool> Make(string source, string target)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var from = await StorageFile.GetFileFromPathAsync(source).AsTask(limit.Token);
        var folder = await StorageFolder.GetFolderFromPathAsync(_folder).AsTask(limit.Token);
        var to = await folder.CreateFileAsync(Path.GetFileName(target), CreationCollisionOption.ReplaceExisting).AsTask(limit.Token);
        var profile = MediaEncodingProfile.CreateMp4(VideoEncodingQuality.Wvga);
        profile.Video.Bitrate = 1_600_000;
        var transcoder = new MediaTranscoder { HardwareAccelerationEnabled = true, TrimStopTime = Longest };
        var ready = await transcoder.PrepareFileTranscodeAsync(from, to, profile).AsTask(limit.Token);
        if (!ready.CanTranscode) return false;
        await ready.TranscodeAsync().AsTask(limit.Token);
        return true;
    }
}
