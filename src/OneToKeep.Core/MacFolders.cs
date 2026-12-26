namespace OneToKeep.Core;

/// <summary>Folders on a Mac that need care. Finder shows some folders as if they were one file, and taking a file out of one can ruin it.</summary>
public static class MacFolders
{
    /// <summary>Libraries of photos, films and music. A person would like to know that these were not searched.</summary>
    private static readonly HashSet<string> Libraries = new(StringComparer.OrdinalIgnoreCase)
    {
        ".photoslibrary", ".photolibrary", ".aplibrary", ".migratedphotolibrary", ".migratedaplibrary", ".photoboothlibrary", ".lrlibrary",
        ".imovielibrary", ".imoviemobile", ".fcpbundle", ".tvlibrary", ".musiclibrary", ".theater", ".cocatalog", ".cosessiondb",
    };

    /// <summary>Programs, and documents that are really folders.</summary>
    private static readonly HashSet<string> Packages = new(StringComparer.OrdinalIgnoreCase)
    {
        ".app", ".appex", ".bundle", ".framework", ".plugin", ".kext", ".xpc", ".prefpane", ".qlgenerator", ".mdimporter", ".saver", ".wdgt", ".component", ".vst", ".vst3", ".pkg", ".mpkg", ".dsym",
        ".pages", ".numbers", ".key", ".rtfd", ".band", ".logicx", ".logic", ".sparsebundle", ".backupbundle", ".xcodeproj", ".xcworkspace", ".playground", ".xcarchive",
        ".vmwarevm", ".pvm", ".utm", ".scriv", ".graffle", ".oo3", ".oo4", ".ooutline", ".dvdmedia", ".download", ".motn", ".pvt", ".livephoto", ".webarchive", ".sketch", ".tmbundle", ".lproj", ".nib",
    };

    /// <returns>Null for an ordinary folder. For a folder that must stay whole: a sentence for the person, or "" when there is nothing worth telling.</returns>
    public static string? WhyLeftAlone(string folder)
    {
        string name = PathTools.NameOf(folder), kind = Path.GetExtension(name);
        if (name == "Backups.backupdb") return "This is a Time Machine backup, so it was left alone.";
        if (Libraries.Contains(kind) || name is "Photo Booth Library" or "iPhoto Library") return "This is a library of another program. Taking files out of it could damage it, so it was left alone.";
        if (kind.Length > 0 && Packages.Contains(kind)) return "";
        // Every other program and package has this file.
        return File.Exists(PathTools.Join(folder, "Contents/Info.plist")) ? "" : null;
    }

    /// <summary>Finder hides names that start with a dot. macOS and programs keep their own things there, such as the trash.</summary>
    public static bool IsHidden(string name) => name.StartsWith('.');

    /// <summary>Folders that come with every Mac account. They stay, also when they are empty.</summary>
    public static IEnumerable<string> Standard()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        yield return "/Users/Shared";
        foreach (string name in new[] { "Desktop", "Documents", "Downloads", "Movies", "Music", "Pictures", "Public", "Public/Drop Box", "Library", "Library/Mobile Documents", "Library/Mobile Documents/com~apple~CloudDocs", "Library/CloudStorage", "Applications", "Sites" })
            yield return PathTools.Join(home, name);
    }

    /// <summary>True for links, and for folders in which another drive shows up.</summary>
    public static bool LeadsElsewhere(FileSystemInfo entry, string path) => Native.LeadsElsewhere(entry, path);

    /// <summary>The drives a person can search. The startup disk stands for the person's own folder, because the rest of it belongs to macOS.</summary>
    public static List<(string Path, string Label, DriveInfo Facts)> Drives()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var found = new List<(string, string, DriveInfo)>();
        void Add(string path)
        {
            try
            {
                string root = Native.VolumeRoot(path);
                found.Add((path, Native.VolumeInfo(root).Label, new DriveInfo(root)));
            }
            catch (Exception e) when (Scanner.IsReadError(e)) { } // unplugged just now
        }
        Add(home);
        try
        {
            foreach (var d in new DirectoryInfo("/Volumes").EnumerateDirectories().OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase))
                if (!d.Name.StartsWith('.') && !d.Name.StartsWith("com.apple.", StringComparison.Ordinal) && !d.Attributes.HasFlag(FileAttributes.ReparsePoint) && Native.IsLink(d.FullName)) Add(d.FullName);
        }
        catch (Exception e) when (Scanner.IsReadError(e)) { }
        return found;
    }
}
