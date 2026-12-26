using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace OneToKeep.Core;

/// <summary>Identifies the data on disk, whatever name or path was used to reach it.</summary>
public readonly record struct FileIdentity(uint Volume, ulong Index, int Links);

/// <summary>
/// The macOS side of <c>Native.cs</c>. macOS can't lock a file against all other programs and renames by path, not by open file.
/// So the state of a file is noted when it is opened, and looked at again right before and right after every step.
/// When anything is different, the step is refused, or taken back.
/// </summary>
internal static class Native
{
    internal const string SystemName = "macOS";

    private const int NotThere = 2, NoAccess = 13, NotPermitted = 1, Taken = 17, NotAFolder = 20, Invalid = 22, ReadOnlyDrive = 30, NotSupported = 45;
    /// <summary>Not an error number of macOS: the file at this path is not the one that was opened, or it changed.</summary>
    private const int Changed = -1;

    private const int KindMask = 0xF000, IsFile = 0x8000, IsFolder = 0x4000, IsSymbolicLink = 0xA000;
    private const uint Dataless = 0x40000000; // the contents are only in the cloud
    private const uint MountedReadOnly = 1;
    private const int CurrentFolder = -2;
    private const uint NeverReplace = 4;

    // ---- System calls. The Intel versions have another name, because an older layout has the plain one. ----

    private static readonly bool Intel = RuntimeInformation.ProcessArchitecture == Architecture.X64;

    [DllImport("libc", EntryPoint = "fstat", SetLastError = true)] private static extern int FStatArm(SafeFileHandle file, byte[] into);
    [DllImport("libc", EntryPoint = "fstat$INODE64", SetLastError = true)] private static extern int FStatIntel(SafeFileHandle file, byte[] into);
    [DllImport("libc", EntryPoint = "lstat", SetLastError = true)] private static extern int LStatArm([MarshalAs(UnmanagedType.LPUTF8Str)] string path, byte[] into);
    [DllImport("libc", EntryPoint = "lstat$INODE64", SetLastError = true)] private static extern int LStatIntel([MarshalAs(UnmanagedType.LPUTF8Str)] string path, byte[] into);
    [DllImport("libc", EntryPoint = "statfs", SetLastError = true)] private static extern int StatFsArm([MarshalAs(UnmanagedType.LPUTF8Str)] string path, byte[] into);
    [DllImport("libc", EntryPoint = "statfs$INODE64", SetLastError = true)] private static extern int StatFsIntel([MarshalAs(UnmanagedType.LPUTF8Str)] string path, byte[] into);
    [DllImport("libc", EntryPoint = "fstatfs", SetLastError = true)] private static extern int FStatFsArm(SafeFileHandle file, byte[] into);
    [DllImport("libc", EntryPoint = "fstatfs$INODE64", SetLastError = true)] private static extern int FStatFsIntel(SafeFileHandle file, byte[] into);

    [DllImport("libc", EntryPoint = "getattrlist", SetLastError = true)]
    private static extern int GetAttributes([MarshalAs(UnmanagedType.LPUTF8Str)] string path, uint[] wanted, byte[] into, nint size, uint options);

    [DllImport("libc", EntryPoint = "renameatx_np", SetLastError = true)]
    private static extern int RenameAt(int fromFolder, [MarshalAs(UnmanagedType.LPUTF8Str)] string from, int toFolder, [MarshalAs(UnmanagedType.LPUTF8Str)] string to, uint flags);

    [DllImport("libc", EntryPoint = "rename", SetLastError = true)]
    private static extern int RenameOver([MarshalAs(UnmanagedType.LPUTF8Str)] string from, [MarshalAs(UnmanagedType.LPUTF8Str)] string to);

    [DllImport("libc", EntryPoint = "unlink", SetLastError = true)]
    private static extern int Unlink([MarshalAs(UnmanagedType.LPUTF8Str)] string path);

    // ---- What a file looks like now ----

    /// <param name="Modified">When the contents changed, in nanoseconds.</param>
    /// <param name="Touched">When anything about the file changed, also when a program set the visible date back.</param>
    private readonly record struct Look(int Device, int Mode, int Links, ulong Index, long Modified, long Touched, long Size, uint Flags)
    {
        public bool IsSameFileAs(Look other) => Device == other.Device && Index == other.Index;
        public bool IsUnchangedSince(Look other) => IsSameFileAs(other) && Size == other.Size && Modified == other.Modified && Touched == other.Touched;
    }

    // "struct stat" with 64-bit file numbers: 144 bytes, the same on Apple and Intel processors.
    private static Look Read(byte[] b)
    {
        static long Time(byte[] b, int at) => BitConverter.ToInt64(b, at) * 1_000_000_000 + BitConverter.ToInt64(b, at + 8);
        return new Look(BitConverter.ToInt32(b, 0), BitConverter.ToUInt16(b, 4), BitConverter.ToUInt16(b, 6), BitConverter.ToUInt64(b, 8), Time(b, 48), Time(b, 64), BitConverter.ToInt64(b, 96), BitConverter.ToUInt32(b, 116));
    }

    private static Look LookAt(SafeFileHandle file)
    {
        var b = new byte[256];
        if ((Intel ? FStatIntel(file, b) : FStatArm(file, b)) != 0) throw ToException(Marshal.GetLastPInvokeError(), "");
        return Read(b);
    }

    /// <returns>0 or an error number. A link is looked at itself, not the place it leads to.</returns>
    private static int TryLookAt(string path, out Look look)
    {
        var b = new byte[256];
        bool ok = (Intel ? LStatIntel(path, b) : LStatArm(path, b)) == 0;
        look = ok ? Read(b) : default;
        return ok ? 0 : Marshal.GetLastPInvokeError();
    }

    private static Look LookAt(string path) => TryLookAt(path, out var look) is var error && error == 0 ? look : throw ToException(error, path);

    // "struct statfs" with 64-bit file numbers: size of a block at 0, number of blocks at 8, flags at 64, the kind of file system at 72, where it is mounted at 88.
    private readonly record struct Drive(string Root, string Kind, uint Flags, ulong Size);

    private static Drive ReadDrive(byte[] b)
    {
        static string Text(byte[] b, int at, int length) => Encoding.UTF8.GetString(b, at, Array.IndexOf(b, (byte)0, at, length) is var end && end < 0 ? length : end - at);
        return new Drive(Text(b, 88, 1024), Text(b, 72, 16), BitConverter.ToUInt32(b, 64), BitConverter.ToUInt32(b, 0) * BitConverter.ToUInt64(b, 8));
    }

    /// <summary>macOS only knows the drive of something that exists. For a file or folder that is gone, the nearest folder above it tells.</summary>
    private static Drive DriveOf(string path)
    {
        var b = new byte[4096];
        string top = PathTools.DriveRoot(path); // never above it, because an unplugged drive would then look like the startup disk
        for (string at = path; ; at = PathTools.ParentOf(at))
        {
            if ((Intel ? StatFsIntel(at, b) : StatFsArm(at, b)) == 0) return ReadDrive(b);
            int error = Marshal.GetLastPInvokeError();
            if (error is not (NotThere or NotAFolder) || at.Length <= top.Length) throw ToException(error, path);
        }
    }

    private static Drive DriveOf(SafeFileHandle file)
    {
        var b = new byte[4096];
        if ((Intel ? FStatFsIntel(file, b) : FStatFsArm(file, b)) != 0) throw ToException(Marshal.GetLastPInvokeError(), "");
        return ReadDrive(b);
    }

    // ---- Open files that are about to move ----

    private sealed class Opened(string path, Look look)
    {
        public string Path { get; set; } = path;
        public Look Look { get; set; } = look;
    }

    private static readonly ConditionalWeakTable<SafeFileHandle, Opened> _opened = [];

    /// <summary>
    /// Opens a file to move or delete it. Other copies of this app, and programs that respect locks, can't open it meanwhile.
    /// For all others, every later step checks that this is still the same, unchanged file.
    /// </summary>
    internal static SafeFileHandle OpenExclusiveForMove(string path)
    {
        var before = LookAt(path);
        if ((before.Mode & KindMask) == IsSymbolicLink) throw new IOException("This is now a link, not a file.");
        if ((before.Mode & KindMask) != IsFile) throw new IOException("This is not a normal file.");
        if ((before.Flags & Dataless) != 0) throw new IOException("This file is only in the cloud now.");
        var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.None, FileOptions.SequentialScan);
        try
        {
            var now = LookAt(handle);
            if (!now.IsSameFileAs(before)) throw ToException(Changed, path);
            _opened.Add(handle, new Opened(path, now));
            return handle;
        }
        catch { handle.Dispose(); throw; }
    }

    internal static FileIdentity Identify(SafeFileHandle handle)
    {
        var look = LookAt(handle);
        return new FileIdentity(SerialOf(DriveOf(handle)), look.Index, look.Links);
    }

    /// <summary>
    /// When anything about the file last changed, also when a program set the visible date back. 0 when the drive does not keep it.
    /// </summary>
    internal static long ChangeTime(SafeFileHandle handle) => KeepsNumbers(handle) ? LookAt(handle).Touched : 0;

    /// <summary>False for drives such as FAT and exFAT, where macOS can give a file another number each time the drive is plugged in.</summary>
    internal static bool KeepsNumbers(SafeFileHandle handle) => DriveOf(handle).Kind is "apfs" or "hfs";

    /// <summary>Renames an open file. Never replaces an existing file. Returns 0 or an error code for <see cref="ToException"/>.</summary>
    internal static int RenameWithoutReplacing(SafeFileHandle handle, string destination)
    {
        if (!_opened.TryGetValue(handle, out var file)) return Invalid;
        var open = LookAt(handle);
        if (!open.IsUnchangedSince(file.Look)) return Changed;
        int error = TryLookAt(file.Path, out var there);
        if (error != 0) return error;
        if (!there.IsSameFileAs(open)) return Changed;

        error = Rename(file.Path, destination);
        if (error != 0) return error;
        // Another program may have put a different file at the old path in the last moment. Then that one was moved, and goes back.
        if (TryLookAt(destination, out var moved) != 0 || !moved.IsSameFileAs(LookAt(handle)))
        {
            Rename(destination, file.Path);
            return Changed;
        }
        (file.Path, file.Look) = (destination, LookAt(handle)); // the move itself counts as a change
        return 0;
    }

    private static int Rename(string from, string to)
    {
        if (RenameAt(CurrentFolder, from, CurrentFolder, to, NeverReplace) == 0) return 0;
        int error = Marshal.GetLastPInvokeError();
        if (error is not (NotSupported or Invalid)) return error;
        // Some drives, such as USB sticks with the FAT format, don't know "never replace".
        // An empty file takes the name first. That fails when the name exists, and afterwards only this empty file can be replaced.
        try { File.OpenHandle(to, FileMode.CreateNew, FileAccess.Write, FileShare.None).Dispose(); }
        catch (IOException) when (TryLookAt(to, out _) == 0) { return Taken; }
        catch (UnauthorizedAccessException) { return NoAccess; }
        catch (IOException) { return error; }
        if (RenameOver(from, to) == 0) return 0;
        error = Marshal.GetLastPInvokeError();
        if (TryLookAt(to, out var empty) == 0 && empty.Size == 0) Unlink(to);
        return error;
    }

    /// <summary>Deletes an open file. Returns 0 or an error code for <see cref="ToException"/>.</summary>
    internal static int DeleteOpen(SafeFileHandle handle)
    {
        if (!_opened.TryGetValue(handle, out var file)) return Invalid;
        var open = LookAt(handle);
        if (open.Size != file.Look.Size || open.Modified != file.Look.Modified) return Changed;
        int error = TryLookAt(file.Path, out var there);
        if (error != 0) return error;
        if (!there.IsSameFileAs(open)) return Changed;
        return Unlink(file.Path) == 0 ? 0 : Marshal.GetLastPInvokeError();
    }

    internal static bool IsNameTaken(int error) => error == Taken;

    /// <summary>Remembers how a copy that must stay looks when it is opened, because macOS does not stop other programs from changing or deleting it.</summary>
    internal readonly struct Guard
    {
        private readonly FileStream _file;
        private readonly Look _look;

        public Guard(FileStream file) { _file = file; _look = LookAt(file.SafeFileHandle); }

        /// <summary>Why the copy can't be relied on any more, or null when it is still in place and unchanged.</summary>
        public string? Problem =>
            TryLookAt(_file.Name, out var there) != 0 || !there.IsSameFileAs(_look) ? "The kept copy was moved or replaced meanwhile."
            : !LookAt(_file.SafeFileHandle).IsUnchangedSince(_look) ? "The kept copy changed meanwhile." : null;
    }

    // ---- Links and drives ----

    /// <summary>True for symbolic links, and for folders in which another drive shows up. An alias made in Finder is a normal small file.</summary>
    internal static bool IsLink(string path)
    {
        var look = LookAt(path);
        if ((look.Mode & KindMask) == IsSymbolicLink) return true;
        // At the very top, macOS joins its own system part and the part with the person's files. That is one drive to a person.
        string parent = PathTools.ParentOf(path);
        return (look.Mode & KindMask) == IsFolder && parent.Length > 1 && parent != path && TryLookAt(parent, out var above) == 0 && (above.Mode & KindMask) == IsFolder && above.Device != look.Device;
    }

    /// <summary>True when an entry of a folder leads to another place, so looking inside would find files twice.</summary>
    internal static bool LeadsElsewhere(FileSystemInfo entry, string path) => (entry.Attributes.HasFlag(FileAttributes.ReparsePoint) || entry is DirectoryInfo) && IsLink(path);

    internal static bool IsCloudOnly(FileSystemInfo entry) =>
        entry is FileInfo && ((entry.Name.StartsWith('.') && entry.Name.EndsWith(".icloud", StringComparison.OrdinalIgnoreCase)) || (TryLookAt(entry.FullName, out var look) == 0 && (look.Flags & Dataless) != 0));

    internal static string VolumeRoot(string path) => DriveOf(path).Root;

    internal static bool SameDrive(string a, string b) => VolumeRoot(a) == VolumeRoot(b);

    /// <summary>True for a drive that macOS can read but not change, such as one with the Windows format NTFS.</summary>
    internal static bool IsReadOnly(string path) => (DriveOf(path).Flags & MountedReadOnly) != 0;

    internal static long FreeSpace(string path) => new DriveInfo(VolumeRoot(path)).AvailableFreeSpace;

    internal static (uint Serial, string Label) VolumeInfo(string root) => (SerialOf(DriveOf(root)), LabelOf(root));

    internal static string DriveName(string root, string label) => label.Length > 0 ? label : root;

    /// <summary>The part of the startup disk that holds the person's files has a technical name. A person knows the disk by the name of the whole.</summary>
    private static string LabelOf(string root)
    {
        if (root is "/System/Volumes/Data") root = "/";
        var b = new byte[2048];
        // The answer: its length, then where the name starts (counted from here) and how long it is with the closing zero.
        if (Ask(root, 0x2000, b) && BitConverter.ToInt32(b, 4) is >= 8 and < 1024 and var offset && BitConverter.ToInt32(b, 8) is > 1 and < 1000 and var length)
            return Encoding.UTF8.GetString(b, 4 + offset, length - 1);
        return root == "/" ? "Startup disk" : PathTools.NameOf(root);
    }

    /// <summary>A number that stays the same when the drive is plugged in again. The number macOS gives a drive itself does not.</summary>
    private static uint SerialOf(Drive drive)
    {
        uint serial = BitConverter.ToUInt32(SHA256.HashData(LastingIdOf(drive) ?? Encoding.UTF8.GetBytes(FormattableString.Invariant($"{drive.Kind}|{drive.Root}|{drive.Size}"))));
        return serial == 0 ? 1 : serial;
    }

    /// <summary>The number of the drive itself, or null when it has none that lasts. FAT drives can get another one each time they are plugged in.</summary>
    private static byte[]? LastingIdOf(Drive drive)
    {
        var b = new byte[64];
        return drive.Kind != "msdos" && Ask(drive.Root, 0x40000, b) && b.AsSpan(4, 16).ContainsAnyExcept((byte)0) ? b[4..20] : null;
    }

    /// <summary>False when two drives with the same name and size would look the same to this app.</summary>
    internal static bool IsKnownForSure(string path) => LastingIdOf(DriveOf(path)) != null;

    /// <summary>Asks macOS for one fact about a drive.</summary>
    private static bool Ask(string root, uint what, byte[] into) => GetAttributes(root, [5, 0, 0x80000000 | what, 0, 0, 0], into, into.Length, 0) == 0;

    internal static string? ShortPath(string path) => null;

    /// <summary>Folders that belong to macOS and to programs. One that the person chose as a place to search, or that holds such a place, is not in the list.</summary>
    internal static IEnumerable<string> SystemFolders(string root)
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var all = new List<string> { "/System", "/Library", "/Applications", "/private", "/usr", "/bin", "/sbin", "/opt", "/cores", "/dev", "/etc", "/tmp", "/var", "/Volumes", "/Network", PathTools.Join(home, "Library"), PathTools.Join(home, "Applications") };
        try { all.AddRange(Directory.EnumerateDirectories("/Users").Select(u => PathTools.Join(u, "Library"))); }
        catch (Exception e) when (Scanner.IsReadError(e)) { }
        return all.Where(f => !PathTools.IsSameOrInside(root, f));
    }

    internal static Exception ToException(int error, string path)
    {
        string message = error switch
        {
            Changed => "The file was changed or replaced by another program meanwhile.",
            NotThere => "The file or folder was not found.",
            NoAccess or NotPermitted => NoPermissionWhy,
            ReadOnlyDrive => ReadOnlyWhy,
            _ => Marshal.GetPInvokeErrorMessage(error),
        };
        return error switch
        {
            NotThere => new FileNotFoundException(message, path),
            NoAccess or NotPermitted => new UnauthorizedAccessException(message),
            _ => new IOException(message),
        };
    }

    internal const string NoPermissionWhy = "macOS did not give permission. The file may be locked, or OneToKeep may need access in System Settings, under Privacy & Security, Files and Folders.";

    internal const string ReadOnlyWhy = "This drive can be read on a Mac, but not changed. Drives with the Windows format NTFS are like that. Use OneToKeep on a Windows computer for this drive.";
}
