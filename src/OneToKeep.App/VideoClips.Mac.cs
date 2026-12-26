using System.Globalization;

namespace OneToKeep.App;

internal sealed partial class VideoClips
{
    // The script gets the path as an argument, so nothing in a file name can become part of it.
    private const string LengthScript = "ObjC.import('AVFoundation'); ObjC.import('CoreMedia'); function run(a) { return String($.CMTimeGetSeconds($.AVURLAsset.URLAssetWithURLOptions($.NSURL.fileURLWithPath(a[0]), $()).duration)); }";

    /// <summary>The length of a video in seconds as macOS sees it, or null when it can't tell.</summary>
    public static double? LengthOf(string path) =>
        double.TryParse(Desktop.Run(TimeSpan.FromSeconds(30), "/usr/bin/osascript", "-l", "JavaScript", "-e", LengthScript, path)?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds) && seconds > 0 && double.IsFinite(seconds) ? seconds : null;

    private static Task<bool> Make(string source, string target)
    {
        string length = Longest.TotalSeconds.ToString(CultureInfo.InvariantCulture);
        foreach (string kind in new[] { ".mp4", ".mov" })
        {
            string made = target + kind;
            try
            {
                Desktop.Run(TimeSpan.FromMinutes(2), "/usr/bin/avconvert", "--source", source, "--output", made, "--preset", "Preset640x480", "--duration", length, "--replace");
                if (!File.Exists(made) || new FileInfo(made).Length < 1000) continue;
                File.Move(made, target, overwrite: true);
                return Task.FromResult(true);
            }
            finally { File.Delete(made); }
        }
        return Task.FromResult(false);
    }
}
