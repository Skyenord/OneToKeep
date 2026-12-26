using System.Text;
using System.Text.Json;

namespace OneToKeep.Core;

/// <summary>Small JSON files that are always either the old version or the new version, never half of one.</summary>
public static class JsonStore
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public static T? Load<T>(string path) where T : class
    {
        foreach (string candidate in new[] { path, path + ".previous" })
        {
            try
            {
                if (File.Exists(candidate) && JsonSerializer.Deserialize<T>(File.ReadAllText(candidate, Encoding.UTF8), Options) is { } value) return value;
            }
            catch (JsonException) { } // damaged file: fall back to the previous version
        }
        return null;
    }

    public static void Save<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string fresh = path + ".new";
        using (var stream = new FileStream(fresh, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(stream, value, Options);
            stream.Flush(flushToDisk: true);
        }
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                if (File.Exists(path)) File.Replace(fresh, path, path + ".previous", ignoreMetadataErrors: true);
                else File.Move(fresh, path);
                return;
            }
            // Another program, such as a virus scanner, can have the file open for a moment.
            catch (Exception e) when (attempt < 8 && File.Exists(fresh) && e is IOException or UnauthorizedAccessException) { Thread.Sleep(50 * attempt); }
        }
    }
}

/// <summary>A file with one JSON record per line. A line cut short by a crash is ignored when reading.</summary>
public sealed class JsonLines<T> : IDisposable where T : class
{
    private readonly FileStream _stream;

    /// <summary>Tests use this to cut the power before, during or after any line. Only for the thread that sets it.</summary>
    [ThreadStatic] internal static Action<FileStream, byte[]>? BeforeWrite;

    public JsonLines(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        _stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
        _stream.Seek(0, SeekOrigin.End);
        if (_stream.Length == 0) return;
        _stream.Seek(-1, SeekOrigin.End);
        if (_stream.ReadByte() != '\n') _stream.WriteByte((byte)'\n');
    }

    public void Append(T record, bool flushToDisk)
    {
        byte[] line = JsonSerializer.SerializeToUtf8Bytes(record, JsonStore.Options);
        var withEnd = new byte[line.Length + 1];
        line.CopyTo(withEnd, 0);
        withEnd[^1] = (byte)'\n';
        BeforeWrite?.Invoke(_stream, withEnd);
        _stream.Write(withEnd);
        if (flushToDisk) _stream.Flush(flushToDisk: true);
    }

    public static IEnumerable<T> Read(string path)
    {
        if (!File.Exists(path)) yield break;
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        while (reader.ReadLine() is { } line)
        {
            T? value = null;
            try { value = JsonSerializer.Deserialize<T>(line, JsonStore.Options); } catch (JsonException) { }
            if (value != null) yield return value;
        }
    }

    public void Dispose() => _stream.Dispose();
}
