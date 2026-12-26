namespace OneToKeep.Core;

public static class PathTools
{
    public const string HoldingFolderName = "OneToKeep Holding";
#if MAC
    public const char Separator = '/';
#else
    public const char Separator = '\\';
#endif

    /// <summary>Files that Windows and macOS make by themselves. A folder with nothing else in it counts as empty.</summary>
#if MAC
    // On drives that can't hold Mac details, macOS writes them to a second file that starts with "._" and moves the two together.
    public static bool IsLeftover(string name) => name.ToLowerInvariant() is "thumbs.db" or "desktop.ini" or ".ds_store" or ".localized" or "icon\r" || name.StartsWith("._", StringComparison.Ordinal);
#else
    public static bool IsLeftover(string name) => name.ToLowerInvariant() is "thumbs.db" or "desktop.ini" or ".ds_store";
#endif

    /// <summary>True for a file that this app put in the holding folder during the given move.</summary>
    public static bool IsHeldBy(string path, string runId) => path.Contains($"{Separator}{HoldingFolderName}{Separator}{runId}{Separator}", StringComparison.OrdinalIgnoreCase);

    public static bool IsInHolding(string path) => path.Contains($"{Separator}{HoldingFolderName}{Separator}", StringComparison.OrdinalIgnoreCase);

#if MAC
    public static string Long(string path) => path;

    public static string Plain(string path) => path;
#else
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
#endif

    public static string Join(string folder, string name) => folder.EndsWith(Separator) ? folder + name : folder + Separator + name;

    public static string ParentOf(string path)
    {
        int i = path.LastIndexOf(Separator);
#if MAC
        return i < 0 ? path : i == 0 ? "/" : path[..i];
#else
        string parent = i <= 0 ? path : path[..i];
        return parent.Length == 2 && parent[1] == ':' ? parent + "\\" : parent;
#endif
    }

    public static string NameOf(string path) => path[(path.LastIndexOf(Separator) + 1)..];

    /// <summary>The part of a path that says which drive it is on, also when that drive is not plugged in.</summary>
    public static string DriveRoot(string path)
    {
#if MAC
        const string others = "/Volumes/";
        if (!path.StartsWith(others, StringComparison.Ordinal) || path.Length == others.Length) return "/";
        int end = path.IndexOf('/', others.Length);
        return end < 0 ? path : path[..end];
#else
        return Path.GetPathRoot(path) ?? "";
#endif
    }

    /// <summary>True when the drive that this path is on is plugged in.</summary>
    public static bool HasDrive(string path) => Directory.Exists(DriveRoot(path));

    /// <summary>True for a whole drive, which is never removed as an empty folder.</summary>
#if MAC
    public static bool IsDrive(string path) => path is "/" or "/Volumes" or "/Users" || DriveRoot(path) == path;
#else
    public static bool IsDrive(string path) => path.Length <= 3;
#endif

    /// <summary>True for a name that can only mean a file directly in its folder.</summary>
#if MAC
    public static bool IsPlainName(string name) => name is not ("" or "." or "..") && name.IndexOfAny(['/', '\0']) < 0;
#else
    public static bool IsPlainName(string name) => name is not ("" or "." or "..") && name.IndexOfAny(['\\', '/', ':', '"', '<', '>', '|', '*', '?']) < 0;
#endif

    /// <summary>Turns what a person typed or picked into one tidy full path. Throws when it is not a full path.</summary>
    public static string Normalize(string path)
    {
#if MAC
        path = path.Trim().Trim('"');
        if (path == "~" || path.StartsWith("~/", StringComparison.Ordinal)) path = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + path[1..];
        if (!Path.IsPathFullyQualified(path)) throw new ArgumentException("Please give a full path, such as /Users/me/Pictures.");
        path = Path.GetFullPath(path);
        return path.Length > 1 ? path.TrimEnd('/') : path;
#else
        path = path.Trim().Trim('"').Replace('/', '\\');
        if (path.Length == 2 && path[1] == ':') path += "\\";
        if (!Path.IsPathFullyQualified(path)) throw new ArgumentException("Please give a full path, such as C:\\Photos.");
        path = Plain(Path.GetFullPath(path));
        return path.Length > 3 ? path.TrimEnd('\\') : path;
#endif
    }

    public static bool IsSameOrInside(string path, string folder)
    {
        if (path.Equals(folder, StringComparison.OrdinalIgnoreCase)) return true;
        string start = folder.EndsWith(Separator) ? folder : folder + Separator;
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
#if MAC
        // Some drives count the bytes of a name, and letters with accents take more than one.
        while (stem.Length > 1 && System.Text.Encoding.UTF8.GetByteCount(stem + tail) > 255) stem = stem[..^(char.IsLowSurrogate(stem[^1]) ? 2 : 1)];
#endif
        return Join(ParentOf(path), stem + tail);
    }

    public static bool FileExists(string path) => File.Exists(Long(path));

    /// <summary>A path that older Windows components can open, or null when there is none.</summary>
    public static string? ForShell(string path) => path.Length < 260 ? path : Native.ShortPath(path) is { Length: < 260 } s ? s : null;

    /// <summary>True when reading the file would make OneDrive, iCloud or a similar service download it first.</summary>
    public static bool IsCloudOnly(FileSystemInfo entry) => Native.IsCloudOnly(entry);

    public static bool IsCloudOnly(FileAttributes attributes) => ((int)attributes & (0x1000 | 0x40000 | 0x400000)) != 0;
}
