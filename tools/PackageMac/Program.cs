// Makes the Mac version: an app for each processor type, packed as .tar.gz so that macOS sees which files are programs.
// Usage: dotnet run --project tools/PackageMac -- <folder for the results> [--kit <folder with sample files>]
// With --kit it makes one test kit instead: both apps, the checks, sample files and a script that starts it all. See docs/mac-test.txt.
using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;

if (args.Length is not (1 or 3) || (args.Length == 3 && args[1] != "--kit")) { Console.Error.WriteLine("Usage: PackageMac <folder for the results> [--kit <folder with sample files>]"); return 1; }
string target = Path.GetFullPath(args[0]), root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
while (!File.Exists(Path.Combine(root, "Directory.Build.props"))) root = Path.GetDirectoryName(root) ?? throw new DirectoryNotFoundException("The project was not found.");
string version = XDocument.Load(Path.Combine(root, "Directory.Build.props")).Descendants("Version").First().Value;
// The .NET tools that run this program also build the app.
string sdk = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(object).Assembly.Location)!, "..", "..", "..")), dotnet = Path.Combine(sdk, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet"), work = Path.Combine(target, "mac-work");
if (Directory.Exists(work)) Directory.Delete(work, recursive: true);
Directory.CreateDirectory(work);
var made = new List<string>();

(string Runtime, string Name)[] kinds = [("osx-arm64", "mac-apple-chip"), ("osx-x64", "mac-intel-chip")];
foreach (var (runtime, name) in kinds)
{
    string app = Path.Combine(work, runtime, "OneToKeep.app");
    MakeApp(app, runtime);
    if (args.Length == 1)
    {
        string folder = $"OneToKeep-{version}-{name}", file = Path.Combine(target, folder + ".tar.gz");
        using (var pack = new Pack(file))
        {
            pack.Folder(app, folder + "/OneToKeep.app");
            pack.Text(folder + "/Read me first.txt", File.ReadAllText(Path.Combine(root, "docs", "read-me-first-mac.txt")).Replace("{version}", version));
        }
        made.Add(file);
    }
    else Publish("tests/MacCheck/MacCheck.csproj", runtime, Path.Combine(work, runtime, "check"));
}
if (args.Length == 3)
{
    const string folder = "OneToKeep for Mac";
    string file = Path.Combine(target, folder + ".tar.gz");
    using (var pack = new Pack(file))
    {
        pack.Text(folder + "/Read me first.txt", File.ReadAllText(Path.Combine(root, "docs", "mac-test.txt")).Replace("{version}", version));
        pack.Text(folder + "/start.command", File.ReadAllText(Path.Combine(root, "tools", "PackageMac", "start.command")), program: true);
        pack.Folder(Path.GetFullPath(args[2]), folder + "/Sample files");
        foreach (var (runtime, _) in kinds) pack.Folder(Path.Combine(work, runtime), $"{folder}/parts/{runtime}");
    }
    made.Add(file);
}
Directory.Delete(work, recursive: true);
foreach (string file in made)
{
    using var s = File.OpenRead(file);
    Console.WriteLine($"{Convert.ToHexStringLower(SHA256.HashData(s))}  {Path.GetFileName(file)}  {s.Length / 1048576} MB");
}
return 0;

void Publish(string project, string runtime, string to, params string[] more)
{
    var start = new ProcessStartInfo(dotnet) { WorkingDirectory = root };
    foreach (string a in (string[])["publish", project, "-c", "Release", "-p:Mac=true", "-r", runtime, "--self-contained", "-v", "q", "-clp:NoSummary", "-o", to, .. more]) start.ArgumentList.Add(a);
    using var p = Process.Start(start)!;
    p.WaitForExit();
    if (p.ExitCode != 0) throw new InvalidOperationException($"Publishing {project} for {runtime} failed.");
}

void MakeApp(string app, string runtime)
{
    string contents = Path.Combine(app, "Contents"), programs = Path.Combine(contents, "MacOS"), resources = Path.Combine(contents, "Resources"), licences = Path.Combine(resources, "licences");
    Publish("src/OneToKeep.App/OneToKeep.App.csproj", runtime, programs, "-p:PublishSingleFile=true");
    if (!IsSigned(File.ReadAllBytes(Path.Combine(programs, "OneToKeep")))) throw new InvalidOperationException("The program has no signature. New Macs refuse to start it.");
    Directory.CreateDirectory(licences);
    File.WriteAllText(Path.Combine(contents, "Info.plist"), Plist());
    File.WriteAllText(Path.Combine(contents, "PkgInfo"), "APPL????");
    File.WriteAllBytes(Path.Combine(resources, "OneToKeep.icns"), Icon(File.ReadAllBytes(Path.Combine(root, "src", "OneToKeep.App", "app.ico"))));
    foreach (string f in new[] { "LICENSE", "THIRD-PARTY-NOTICES.md" }) File.Copy(Path.Combine(root, f), Path.Combine(licences, f));
    File.Copy(Path.Combine(root, "licences", "Apache-2.0.txt"), Path.Combine(licences, "Apache-2.0.txt"));
    foreach (var (from, to) in new[] { ("LICENSE.txt", "dotnet-LICENSE.txt"), ("ThirdPartyNotices.txt", "dotnet-ThirdPartyNotices.txt") })
        if (File.Exists(Path.Combine(sdk, from))) File.Copy(Path.Combine(sdk, from), Path.Combine(licences, to));
    // Without a signature over the whole app, macOS can call a downloaded app damaged and offer no way to open it. Only a Mac can add it.
    if (!OperatingSystem.IsMacOS()) { Console.WriteLine($"{runtime}: made without a signature over the whole app. Make the files for a release on a Mac."); return; }
    foreach (string[] a in new[] { new[] { "--force", "--deep", "--sign", "-", app }, ["--verify", "--deep", "--strict", app] })
    {
        using var p = Process.Start("/usr/bin/codesign", a);
        p.WaitForExit();
        if (p.ExitCode != 0) throw new InvalidOperationException($"Signing the app for {runtime} failed.");
    }
}

string Plist()
{
    var b = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<!DOCTYPE plist PUBLIC \"-//Apple//DTD PLIST 1.0//EN\" \"http://www.apple.com/DTDs/PropertyList-1.0.dtd\">\n<plist version=\"1.0\">\n<dict>\n");
    void Text(string key, string value) => b.Append($"  <key>{key}</key><string>{value}</string>\n");
    Text("CFBundleName", "OneToKeep"); Text("CFBundleDisplayName", "OneToKeep"); Text("CFBundleIdentifier", "com.skyenord.onetokeep"); Text("CFBundleExecutable", "OneToKeep");
    Text("CFBundleIconFile", "OneToKeep"); Text("CFBundlePackageType", "APPL"); Text("CFBundleInfoDictionaryVersion", "6.0"); Text("CFBundleShortVersionString", version); Text("CFBundleVersion", version);
    Text("LSMinimumSystemVersion", "14.0"); Text("LSApplicationCategoryType", "public.app-category.utilities"); Text("NSHumanReadableCopyright", "Copyright (c) 2026 Skyenord. MIT licence.");
    // macOS shows these when it asks the person for access.
    foreach (var (key, place) in new[] { ("Desktop", "on your desktop"), ("Documents", "in your Documents folder"), ("Downloads", "in your Downloads folder"), ("RemovableVolumes", "on this drive"), ("NetworkVolumes", "on this network drive") })
        Text($"NS{key}{(key.EndsWith("Volumes") ? "" : "Folder")}UsageDescription", $"OneToKeep looks for duplicate files {place}. It moves only files that you mark for removal.");
    b.Append("  <key>NSHighResolutionCapable</key><true/>\n");
    // The window shows a page that the app itself serves, on this computer only.
    b.Append("  <key>NSAppTransportSecurity</key><dict><key>NSAllowsLocalNetworking</key><true/><key>NSExceptionDomains</key><dict><key>localhost</key><dict><key>NSExceptionAllowsInsecureHTTPLoads</key><true/></dict></dict></dict>\n");
    return b.Append("</dict>\n</plist>\n").ToString();
}

// The Mac icon format is a list of PNG pictures, and the Windows icon already has them in the right sizes.
static byte[] Icon(byte[] ico)
{
    var pictures = Enumerable.Range(0, BitConverter.ToUInt16(ico, 4)).Select(i => 6 + 16 * i).ToDictionary(at => ico[at] == 0 ? 256 : ico[at], at => ico.AsSpan(BitConverter.ToInt32(ico, at + 12), BitConverter.ToInt32(ico, at + 8)).ToArray());
    using var m = new MemoryStream();
    void Number(int n) => m.Write([(byte)(n >> 24), (byte)(n >> 16), (byte)(n >> 8), (byte)n]);
    m.Write("icns"u8); Number(0);
    foreach (var (kind, size) in new[] { ("icp4", 16), ("ic11", 32), ("icp5", 32), ("ic12", 64), ("ic07", 128), ("ic13", 256), ("ic08", 256) })
    {
        m.Write(Encoding.ASCII.GetBytes(kind)); Number(pictures[size].Length + 8); m.Write(pictures[size]);
    }
    m.Position = 4; Number((int)m.Length);
    return m.ToArray();
}

static bool IsSigned(byte[] program)
{
    for (int i = 0, at = 32, n = BitConverter.ToInt32(program, 16); i < n; i++, at += BitConverter.ToInt32(program, at + 4))
        if (BitConverter.ToUInt32(program, at) == 0x1D) return true;
    return false;
}

sealed class Pack(string file) : IDisposable
{
    private readonly TarWriter _tar = new(new GZipStream(File.Create(file), CompressionLevel.Optimal), TarEntryFormat.Pax, leaveOpen: false);
    private const UnixFileMode Plain = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead, Program = Plain | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;

    public void Text(string name, string text, bool program = false) => Add(name, new MemoryStream(Encoding.UTF8.GetBytes(text.Replace("\r\n", "\n"))), program, DateTimeOffset.UtcNow);

    public void Folder(string from, string name)
    {
        _tar.WriteEntry(new PaxTarEntry(TarEntryType.Directory, name + "/") { Mode = Program });
        foreach (string d in Directory.GetDirectories(from).Order(StringComparer.Ordinal)) Folder(d, name + "/" + Path.GetFileName(d));
        foreach (string f in Directory.GetFiles(from).Order(StringComparer.Ordinal))
            if (Path.GetExtension(f) != ".pdb") using (var s = File.OpenRead(f)) Add(name + "/" + Path.GetFileName(f), s, IsProgram(s), File.GetLastWriteTimeUtc(f));
    }

    private static bool IsProgram(FileStream s)
    {
        var start = new byte[4];
        int n = s.Read(start);
        s.Position = 0;
        return n == 4 && BitConverter.ToUInt32(start) is 0xFEEDFACF or 0xBEBAFECA;
    }

    private void Add(string name, Stream content, bool program, DateTimeOffset modified) => _tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, name) { DataStream = content, Mode = program ? Program : Plain, ModificationTime = modified });

    public void Dispose() => _tar.Dispose();
}
