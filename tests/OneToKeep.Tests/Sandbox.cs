using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using OneToKeep.Core;

namespace OneToKeep.Tests;

/// <summary>A folder of made-up files for one test. Everything a test touches is inside it.</summary>
public sealed class Sandbox : IDisposable
{
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "OneToKeepTests", Guid.NewGuid().ToString("N"));
    public string Files => Path.Combine(Root, "files");
    public string Holding => Path.Combine(Root, PathTools.HoldingFolderName);
    public string Data => Path.Combine(Root, "data");
    public MoveJournal Journal { get; private set; }
    public Mover Mover { get; private set; }

    public Sandbox()
    {
        Directory.CreateDirectory(Files);
        Reopen();
    }

    /// <summary>What happens when the app is started again: the log is read from disk.</summary>
    [System.Diagnostics.CodeAnalysis.MemberNotNull(nameof(Journal), nameof(Mover))]
    public void Reopen()
    {
        Journal = new MoveJournal(Path.Combine(Data, "moves"));
        Mover = new Mover(Journal, _ => Holding);
    }

    /// <summary>Tests write paths the Windows way. This gives them the separator of this system.</summary>
#if MAC
    public static string Local(string path) => (path.Length > 1 && path[1] == ':' ? "/Volumes/" + path[0] + path[2..] : path).Replace('\\', '/');
#else
    public static string Local(string path) => path;
#endif

    public string PathOf(string name) => Path.Combine(Files, Local(name));

    public string Write(string name, string content, DateTime? modifiedUtc = null) => Write(name, Encoding.UTF8.GetBytes(content), modifiedUtc);

    public string Write(string name, byte[] content, DateTime? modifiedUtc = null)
    {
        string path = PathOf(name);
        Directory.CreateDirectory(PathTools.Long(Path.GetDirectoryName(path)!));
        File.WriteAllBytes(PathTools.Long(path), content);
        if (modifiedUtc != null) File.SetLastWriteTimeUtc(PathTools.Long(path), modifiedUtc.Value);
        return path;
    }

    public ScanResult Scan(HashCache? cache = null) => new Scanner(new ScanOptions { Roots = [Files] }, cache).Run();

    public ReviewSession Session(ScanResult? scan = null)
    {
        scan ??= Scan();
        var (gone, moved) = Journal.WhereAre(scan.Id);
        return new ReviewSession(scan, new SuggestionRules { TemporaryWords = [] }, gone, null, moved);
    }

    public static int Id(ReviewSession session, string path) => Enumerable.Range(0, session.Scan.Files.Count).Single(i => session.Scan.PathOf(i).Equals(path, StringComparison.OrdinalIgnoreCase));

    public static DecideResult Decide(ReviewSession session, params (string Path, string Value)[] choices) =>
        session.Decide(choices.ToDictionary(c => Id(session, c.Path), c => (string?)c.Value));

    /// <summary>Contents of every file under a folder, to prove that nothing was lost or changed.</summary>
    public static List<string> Contents(params string[] folders) => folders.Where(Directory.Exists)
        .SelectMany(f => Directory.EnumerateFiles(PathTools.Long(f), "*", SearchOption.AllDirectories))
        .Where(f => Path.GetFileName(f) != "What was moved.txt")
        .Select(f => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f)))).Order().ToList();

    public static byte[] Random(int length, int seed) { var b = new byte[length]; new Random(seed).NextBytes(b); return b; }

#if MAC
    [DllImport("libc", SetLastError = true)]
    private static extern int link([MarshalAs(UnmanagedType.LPUTF8Str)] string existing, [MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    private static bool CreateHardLinkW(string name, string existing, IntPtr security) => link(existing, name) == 0;
#else
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern bool CreateHardLinkW(string link, string existing, IntPtr security);
#endif

    public string HardLink(string name, string existing)
    {
        string path = PathOf(name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (!CreateHardLinkW(path, existing, IntPtr.Zero)) throw new IOException("Hard link failed: " + Marshal.GetLastWin32Error());
        return path;
    }

    /// <summary>A junction needs no administrator rights, unlike a symbolic link on Windows.</summary>
    public static void Junction(string link, string target)
    {
#if MAC
        Directory.CreateSymbolicLink(link, target);
#else
        using var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { CreateNoWindow = true, RedirectStandardOutput = true })!;
        p.WaitForExit();
        if (p.ExitCode != 0) throw new IOException("Junction failed");
#endif
    }

    /// <summary>Removes only the link.</summary>
    public static void RemoveJunction(string link)
    {
#if MAC
        File.Delete(link);
#else
        Directory.Delete(link);
#endif
    }

    public void Dispose()
    {
        try
        {
            foreach (string f in Directory.EnumerateFiles(PathTools.Long(Root), "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint })) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(PathTools.Long(Root), recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
