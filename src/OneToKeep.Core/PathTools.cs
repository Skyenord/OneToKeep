namespace OneToKeep.Core;

public static class PathTools
{
    public const string HoldingFolderName = "OneToKeep Holding";

    /// <summary>Files that Windows and macOS make by themselves. A folder with nothing else in it counts as empty.</summary>
    public static bool IsLeftover(string name) => name.ToLowerInvariant() is "thumbs.db" or "desktop.ini" or ".ds_store";

    /// <summary>True for a file that this app put in the holding folder during the given move.</summary>
    public static bool IsHeldBy(string path, string runId) => path.Contains($"\\{HoldingFolderName}\\{runId}\\", StringComparison.OrdinalIgnoreCase);

    public static bool IsInHolding(string path) => path.Contains($"\\{HoldingFolderName}\\", StringComparison.OrdinalIgnoreCase);

    /// <summary>Adds the prefix that lifts the 260 character limit and stops Windows from "tidying" unusual names.</summary>
    public static string Long(string path)
    {
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal)) return path;
        return path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path[2..] : @"\\?\" + path;
    }

    public static string Plain(string path)
    {
        if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) return @"\\" + path[8..];
        return path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..] : path;
    }

    public static string Join(string folder, string name) => folder.EndsWith('\\') ? folder + name : folder + "\\" + name;

    public static string ParentOf(string path)
    {
        int i = path.LastIndexOf('\\');
        string parent = i <= 0 ? path : path[..i];
        return parent.Length == 2 && parent[1] == ':' ? parent + "\\" : parent;
    }

    public static string NameOf(string path) => path[(path.LastIndexOf('\\') + 1)..];

    /// <summary>Turns what a person typed or picked into one tidy full path. Throws when it is not a full path.</summary>
    public static string Normalize(string path)
    {
        path = path.Trim().Trim('"').Replace('/', '\\');
        if (path.Length == 2 && path[1] == ':') path += "\\";
        if (!Path.IsPathFullyQualified(path)) throw new ArgumentException("Please give a full path, such as C:\\Photos.");
        path = Plain(Path.GetFullPath(path));
        return path.Length > 3 ? path.TrimEnd('\\') : path;
    }

    public static bool IsSameOrInside(string path, string folder)
    {
        if (path.Equals(folder, StringComparison.OrdinalIgnoreCase)) return true;
        string start = folder.EndsWith('\\') ? folder : folder + "\\";
        return path.StartsWith(start, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Removes repeats and folders that are already covered by another chosen folder.</summary>
    public static List<string> WithoutNested(IEnumerable<string> folders)
    {
        var all = folders.Select(Normalize).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return all.Where(f => !all.Any(o => !o.Equals(f, StringComparison.OrdinalIgnoreCase) && IsSameOrInside(f, o))).ToList();
    }

    /// <summary>"photo.jpg" becomes "photo (2).jpg". Very long names are shortened to stay within the 255 character limit.</summary>
    public static string Numbered(string path, string mark)
    {
        string name = NameOf(path), ext = Path.GetExtension(name), stem = name[..^ext.Length], tail = " (" + mark + ")" + ext;
        if (tail.Length > 200) { stem = name; tail = " (" + mark + ")"; }
        if (stem.Length + tail.Length > 255)
        {
            int cut = 255 - tail.Length;
            if (char.IsHighSurrogate(stem[cut - 1])) cut--;
            stem = stem[..cut];
        }
        return Join(ParentOf(path), stem + tail);
    }

    public static bool FileExists(string path) => File.Exists(Long(path));

    /// <summary>A path that older Windows components can open, or null when there is none.</summary>
    public static string? ForShell(string path) => path.Length < 260 ? path : Native.ShortPath(path) is { Length: < 260 } s ? s : null;

    /// <summary>True when reading the file would make OneDrive or a similar service download it first.</summary>
    public static bool IsCloudOnly(FileAttributes attributes) => ((int)attributes & (0x1000 | 0x40000 | 0x400000)) != 0;
}
