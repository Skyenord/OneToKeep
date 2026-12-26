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
        string[] start = ["--duration", Longest.TotalSeconds.ToString(CultureInfo.InvariantCulture)];
        // A short video is also tried whole, because not every version of macOS can take only the start.
        foreach (var (kind, part) in new[] { (".mp4", start), (".mov", start), (".mov", []) })
        {
            if (part.Length == 0 && new FileInfo(source).Length > 200L << 20) continue;
            string made = target + kind;
            try
            {
                Desktop.Run(TimeSpan.FromMinutes(2), "/usr/bin/avconvert", ["--source", source, "--output", made, "--preset", "Preset640x480", "--replace", .. part]);
                if (!File.Exists(made) || new FileInfo(made).Length < 1000) continue;
                File.Move(made, target, overwrite: true);
                return Task.FromResult(true);
            }
            finally { File.Delete(made); }
        }
        return Task.FromResult(false);
    }
}
