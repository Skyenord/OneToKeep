using System.Diagnostics;
using System.Runtime.InteropServices;
using OneToKeep.Core;

namespace OneToKeep.App;

internal sealed record DriveFacts(string Path, string Label, long Total, long Free, string Kind);

/// <summary>What the app asks of Windows outside its own window.</summary>
internal static class Desktop
{
    public const string Name = "windows";

    public static void OpenFolder(string path) => Process.Start("explorer.exe", $"\"{path}\"")?.Dispose();
    public static void ShowFile(string file) => Process.Start("explorer.exe", $"/select,\"{file}\"")?.Dispose();
    public static void OpenFile(string file) => Process.Start(new ProcessStartInfo(file) { UseShellExecute = true })?.Dispose();

    public static IEnumerable<DriveFacts> Drives() => DriveInfo.GetDrives().Where(d => d.IsReady).Select(d => new DriveFacts(d.Name, d.VolumeLabel, d.TotalSize, d.AvailableFreeSpace, d.DriveType.ToString()));

    /// <summary>True for links. Folders that a cloud service manages are real folders.</summary>
    public static bool LeadsElsewhere(FileSystemInfo entry, string path) => entry.Attributes.HasFlag(FileAttributes.ReparsePoint) && !PathTools.IsCloudOnly(entry);

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);

    public static void KeepAwake(bool on) => _ = SetThreadExecutionState(0x80000000 | (on ? 1u : 0u));
}
