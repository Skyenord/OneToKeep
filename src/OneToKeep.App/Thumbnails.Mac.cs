namespace OneToKeep.App;

internal sealed partial class Thumbnails
{
    /// <summary>"sips" is quick and knows photos, HEIC and RAW too. For everything else Quick Look makes the picture, the same as in Finder.</summary>
    private static byte[]? Picture(string path, int size)
    {
        string work = Path.Combine(Path.GetTempPath(), "onetokeep-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            if (IsPhoto(path) && ToJpeg(path, size, work) is { } photo) return photo;
            Desktop.Run(TimeSpan.FromSeconds(30), "/usr/bin/qlmanage", "-t", "-s", size.ToString(), "-o", work, path);
            return Directory.EnumerateFiles(work, "*.png").FirstOrDefault() is { } picture ? ToJpeg(picture, size, work) : null;
        }
        finally { try { Directory.Delete(work, recursive: true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
    }

    private static bool IsPhoto(string path) => Path.GetExtension(path).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".gif" or ".bmp" or ".heic" or ".heif" or ".tif" or ".tiff" or ".webp" or ".avif" or ".cr2" or ".cr3" or ".nef" or ".arw" or ".dng" or ".rw2";

    private static byte[]? ToJpeg(string path, int size, string work)
    {
        string made = Path.Combine(work, "preview.jpg");
        Desktop.Run(TimeSpan.FromSeconds(30), "/usr/bin/sips", "-s", "format", "jpeg", "-s", "formatOptions", "80", "-Z", size.ToString(), path, "--out", made);
        return File.Exists(made) && new FileInfo(made).Length > 0 ? File.ReadAllBytes(made) : null;
    }
}
