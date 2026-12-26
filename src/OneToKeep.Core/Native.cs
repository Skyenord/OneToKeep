using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace OneToKeep.Core;

/// <summary>Identifies the data on disk, whatever name or path was used to reach it.</summary>
public readonly record struct FileIdentity(uint Volume, ulong Index, int Links);

internal static class Native
{
    private const uint GenericRead = 0x80000000;
    private const uint Delete = 0x00010000;
    private const uint OpenExisting = 3;
    private const uint OpenReparsePoint = 0x00200000;
    private const uint SequentialScan = 0x08000000;
    private const uint NameSurrogate = 0x20000000;

    internal const string SystemName = "Windows";

    private const int ErrorFileExists = 80;
    private const int ErrorAlreadyExists = 183;

    internal static bool IsNameTaken(int error) => error is ErrorAlreadyExists or ErrorFileExists;

    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public uint Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Created, Accessed, Written;
        public uint VolumeSerial, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FindData
    {
        public uint Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Created, Accessed, Written;
        public uint SizeHigh, SizeLow, ReparseTag, Reserved;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)] public string ShortName;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out ByHandleFileInformation info);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int infoClass, byte[] info, int size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern IntPtr FindFirstFileW(string name, out FindData data);

    [DllImport("kernel32.dll")]
    private static extern bool FindClose(IntPtr handle);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern bool GetVolumePathNameW(string path, StringBuilder root, int length);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern bool GetVolumeInformationW(string root, StringBuilder? label, int labelLength, out uint serial, out uint maxComponent, out uint flags, StringBuilder? fileSystem, int fileSystemLength);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern uint GetShortPathNameW(string path, StringBuilder shortPath, int length);

    /// <summary>
    /// Opens a file so that nothing else can read, change, rename or delete it until the handle is closed.
    /// The handle itself can rename the file, which leaves no gap between checking a file and moving it.
    /// </summary>
    internal static SafeFileHandle OpenExclusiveForMove(string path)
    {
        var handle = CreateFileW(PathTools.Long(path), GenericRead | Delete, 0, IntPtr.Zero, OpenExisting, OpenReparsePoint | SequentialScan, IntPtr.Zero);
        if (!handle.IsInvalid) return handle;
        int error = Marshal.GetLastWin32Error();
        handle.Dispose();
        throw ToException(error, path);
    }

    internal static FileIdentity Identify(SafeFileHandle handle)
    {
        if (!GetFileInformationByHandle(handle, out var i)) throw new Win32Exception(Marshal.GetLastWin32Error());
        return new FileIdentity(i.VolumeSerial, ((ulong)i.IndexHigh << 32) | i.IndexLow, (int)i.Links);
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int infoClass, long[] info, int size);

    /// <summary>
    /// When anything about the file last changed, also when a program set the visible date back. 0 when the drive does not keep it.
    /// </summary>
    internal static long ChangeTime(SafeFileHandle handle)
    {
        var info = new long[5]; // FILE_BASIC_INFO: created, read, written, changed, attributes
        return GetFileInformationByHandleEx(handle, 0, info, info.Length * sizeof(long)) ? info[3] : 0;
    }

    /// <summary>Every drive has a number on Windows.</summary>
    internal static bool IsKnownForSure(string path) => true;

    /// <summary>Windows gives a file the same number after its drive was unplugged, on every kind of drive.</summary>
    internal static bool KeepsNumbers(SafeFileHandle handle) => true;

    /// <summary>Renames an open file. Never replaces an existing file. Returns 0 or the Windows error code.</summary>
    internal static int RenameWithoutReplacing(SafeFileHandle handle, string destination)
    {
        // FILE_RENAME_INFO: replace flag (padded to pointer size), root handle, name length in bytes, name.
        byte[] name = Encoding.Unicode.GetBytes(PathTools.Long(destination));
        int nameAt = IntPtr.Size * 2 + 4;
        var info = new byte[nameAt + name.Length + 2];
        BitConverter.TryWriteBytes(info.AsSpan(IntPtr.Size * 2), name.Length);
        name.CopyTo(info, nameAt);
        return SetFileInformationByHandle(handle, 3, info, info.Length) ? 0 : Marshal.GetLastWin32Error();
    }

    /// <summary>Deletes an open file. It is gone when the handle is closed. Returns 0 or the Windows error code.</summary>
    internal static int DeleteOpen(SafeFileHandle handle) => SetFileInformationByHandle(handle, 4, [1], 1) ? 0 : Marshal.GetLastWin32Error();

    /// <summary>True for symbolic links, junctions and mounted folders. False for OneDrive folders, which are real folders.</summary>
    internal static bool IsLink(string path)
    {
        IntPtr find = FindFirstFileW(PathTools.Long(path), out var data);
        if (find == new IntPtr(-1)) throw ToException(Marshal.GetLastWin32Error(), path);
        FindClose(find);
        return (data.Attributes & (uint)FileAttributes.ReparsePoint) != 0 && (data.ReparseTag & NameSurrogate) != 0;
    }

    internal static string VolumeRoot(string path)
    {
        var root = new StringBuilder(Math.Max(261, path.Length + 10));
        if (!GetVolumePathNameW(PathTools.Long(path), root, root.Capacity)) throw ToException(Marshal.GetLastWin32Error(), path);
        return PathTools.Plain(root.ToString());
    }

    internal static bool SameDrive(string a, string b) => VolumeRoot(a).Equals(VolumeRoot(b), StringComparison.OrdinalIgnoreCase);

    internal static (uint Serial, string Label) VolumeInfo(string root)
    {
        var label = new StringBuilder(261);
        if (!GetVolumeInformationW(root.EndsWith('\\') ? root : root + "\\", label, label.Capacity, out uint serial, out _, out _, null, 0))
            throw ToException(Marshal.GetLastWin32Error(), root);
        return (serial, label.ToString());
    }

    /// <summary>True when an entry of a folder leads to another place, so looking inside would find files twice.</summary>
    internal static bool LeadsElsewhere(FileSystemInfo entry, string path) => entry.Attributes.HasFlag(FileAttributes.ReparsePoint) && IsLink(path);

    internal static bool IsCloudOnly(FileSystemInfo entry) => PathTools.IsCloudOnly(entry.Attributes);

    internal static long FreeSpace(string path) => Path.GetPathRoot(path) is { Length: 3 } root ? new DriveInfo(root).AvailableFreeSpace : long.MaxValue;

    internal static string DriveName(string root, string label) => label.Length > 0 ? $"{root.TrimEnd('\\')} ({label})" : root.TrimEnd('\\');

    /// <summary>Folders that belong to Windows and to programs.</summary>
    internal static IEnumerable<string> SystemFolders(string root) =>
        new[] { Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.CommonApplicationData }.Select(Environment.GetFolderPath).Where(p => p.Length > 0);

    /// <summary>Always fine on Windows, because an open file can't be changed, renamed or deleted by others. See the macOS version of this file.</summary>
    internal readonly struct Guard
    {
        public Guard(FileStream file) => _ = file;
        public string? Problem => null;
    }

    internal static string? ShortPath(string path)
    {
        var result = new StringBuilder(1024);
        uint length = GetShortPathNameW(PathTools.Long(path), result, result.Capacity);
        return length == 0 || length >= result.Capacity ? null : PathTools.Plain(result.ToString());
    }

    internal static Exception ToException(int error, string path)
    {
        string message = new Win32Exception(error).Message;
        return error switch
        {
            2 => new FileNotFoundException(message, path),
            3 => new DirectoryNotFoundException(message),
            5 => new UnauthorizedAccessException(message),
            _ => new IOException(message, unchecked((int)0x80070000) | error),
        };
    }
}
