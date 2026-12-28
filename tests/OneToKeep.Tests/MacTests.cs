using System.Diagnostics;
using System.Runtime.InteropServices;
using OneToKeep.App;
using OneToKeep.Core;

namespace OneToKeep.Tests;

/// <summary>What is different on a Mac: no real file locks, libraries that look like files, other kinds of drives.</summary>
[System.Runtime.Versioning.SupportedOSPlatform("macos")]
public sealed class MacTests : IDisposable
{
    private readonly Sandbox _box = new();
    public void Dispose() => _box.Dispose();

    private MoveRun Run => _box.Journal.Runs[^1];

    private (ReviewSession Session, string Keep, string Extra) Pair(string text = "the same contents")
    {
        string keep = _box.Write(@"keep\photo.jpg", text), extra = _box.Write(@"extra\photo.jpg", text);
        var s = _box.Session();
        Sandbox.Decide(s, (extra, "r"));
        return (s, keep, extra);
    }

    // ---- Things that must be left alone ----

    [Theory]
    [InlineData("Photos Library.photoslibrary", true)] [InlineData("Old.aplibrary", true)] [InlineData("Holiday.imovielibrary", true)]
    [InlineData("Game.app", false)] [InlineData("Text.pages", false)] [InlineData(".hidden", false)]
    public void Libraries_programs_and_hidden_folders_are_not_looked_into(string name, bool told)
    {
        string inside = _box.Write(name + @"\originals\0\a.jpg", "a photo"); _box.Write("a.jpg", "a photo");
        var r = _box.Scan();
        Assert.Empty(r.Files);
        Assert.Equal(1, r.Counts.Files);
        Assert.Equal(told ? 1 : 0, r.Problems.Count);
        Assert.True(File.Exists(inside));
    }

    [Fact]
    public void Any_folder_that_is_a_program_is_not_looked_into()
    {
        _box.Write(@"Something.plugin\Contents\Info.plist", "x"); _box.Write(@"Something.plugin\Contents\a.jpg", "a photo"); _box.Write("a.jpg", "a photo");
        Assert.Empty(_box.Scan().Files);
    }

    [Fact]
    public void A_file_that_is_still_in_iCloud_is_counted_and_not_listed()
    {
        _box.Write(".b.jpg.icloud", "a photo"); _box.Write("a.jpg", "a photo"); _box.Write("c.jpg", "a photo");
        var r = _box.Scan();
        Assert.Equal((2, 1), (r.Files.Count, r.Counts.CloudOnly));
    }

    [Fact]
    public void Small_files_of_Finder_are_not_duplicates()
    {
        foreach (string f in new[] { ".DS_Store", "._photo.jpg", "Icon\r" }) { _box.Write(@"a\" + f, "x"); _box.Write(@"b\" + f, "x"); }
        Assert.Empty(_box.Scan().Files);
    }

    [Fact]
    public void A_folder_without_permission_is_reported()
    {
        _box.Write("a.txt", "x"); _box.Write("b.txt", "x"); string closed = Path.GetDirectoryName(_box.Write(@"closed\c.txt", "x"))!;
        File.SetUnixFileMode(closed, UnixFileMode.None);
        try
        {
            var r = _box.Scan();
            Assert.Equal(2, r.Files.Count);
            Assert.Contains("System Settings", Assert.Single(r.Problems).Reason);
            Assert.Throws<PlaceGoneException>(() => new Scanner(new ScanOptions { Roots = [closed] }).Run());
        }
        finally { File.SetUnixFileMode(closed, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }
    }

    // ---- Another program interferes at the worst moment ----

    /// <summary>Writes the way other programs do: without asking for a lock.</summary>
    private static void ShellWrite(string path, string text) => Shell("/bin/sh", "-c", "printf %s \"$1\" > \"$2\"", "sh", text, path);

    private static string Shell(string program, params string[] arguments)
    {
        var start = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string a in arguments) start.ArgumentList.Add(a);
        using var p = Process.Start(start)!;
        var error = p.StandardError.ReadToEndAsync();
        string output = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return p.ExitCode == 0 ? output : throw new IOException(program + ": " + error.Result);
    }

    [Theory]
    [InlineData("changed")] [InlineData("replaced")] [InlineData("replaced, same contents")]
    public void An_extra_copy_that_changes_right_before_the_move_stays(string what)
    {
        var (s, _, extra) = Pair("version 1");
        _box.Mover.BeforeRename = _ =>
        {
            if (what != "changed") File.Delete(extra);
            ShellWrite(extra, what.EndsWith("contents") ? "version 1" : "version 2");
        };
        Assert.Equal(0, _box.Mover.Execute(_box.Mover.Plan(s), s).Moved);
        Assert.Equal(what.EndsWith("contents") ? "version 1" : "version 2", File.ReadAllText(extra));
        Assert.Equal(MoveState.NotMoved, Run.Items.Single().State);
    }

    [Theory]
    [InlineData("changed")] [InlineData("replaced")] [InlineData("gone")]
    public void A_held_file_that_changes_right_before_it_is_deleted_stays(string what)
    {
        var (s, keep, _) = Pair("version 1");
        _box.Mover.Execute(_box.Mover.Plan(s), s);
        _box.Mover.Check(Run);
        string held = Run.Items.Single().Held;
        using (var f = Native.OpenExclusiveForMove(held))
        {
            if (what == "changed") ShellWrite(held, "version 2 is longer");
            if (what == "replaced") { File.Delete(held); ShellWrite(held, "version 1"); }
            if (what == "gone") File.Delete(held);
            Assert.NotEqual(0, Native.DeleteOpen(f));
        }
        Assert.Equal(what != "gone", File.Exists(held));
        Assert.True(File.Exists(keep));
    }

    [Theory]
    [InlineData("changed", true)] [InlineData("replaced", true)] [InlineData("gone", true)] [InlineData("date set back", true)] [InlineData("read", false)]
    public void A_kept_copy_that_changes_meanwhile_does_not_count(string what, bool noticed)
    {
        string keep = _box.Write("keep.jpg", "version 1");
        using var stream = new FileStream(keep, FileMode.Open, FileAccess.Read, FileShare.Read);
        var guard = new Native.Guard(stream);
        Assert.Null(guard.Problem);
        var date = File.GetLastWriteTimeUtc(keep);
        switch (what)
        {
            case "changed": ShellWrite(keep, "version 2"); break;
            case "date set back": ShellWrite(keep, "version 2"); File.SetLastWriteTimeUtc(keep, date); break;
            case "replaced": File.Delete(keep); ShellWrite(keep, "version 1"); break;
            case "gone": File.Delete(keep); break;
            default: Shell("/bin/cat", keep); break;
        }
        Assert.Equal(noticed, guard.Problem != null);
    }

    [Fact]
    public void The_app_respects_its_own_locks()
    {
        string file = _box.Write("a.txt", "x");
        using var f = Native.OpenExclusiveForMove(file);
        Assert.ThrowsAny<IOException>(() => File.OpenRead(file).Dispose());
        Assert.ThrowsAny<IOException>(() => Native.OpenExclusiveForMove(file).Dispose());
    }

    [Fact]
    public void A_file_that_was_locked_in_Finder_stays_with_a_reason()
    {
        var (s, _, extra) = Pair();
        Shell("/usr/bin/chflags", "uchg", extra);
        try
        {
            Assert.Equal(0, _box.Mover.Execute(_box.Mover.Plan(s), s).Moved);
            Assert.Contains("permission", Run.Skipped.Single().Reason);
            Assert.True(File.Exists(extra));
        }
        finally { Shell("/usr/bin/chflags", "nouchg", extra); }
    }

    // ---- What belongs to a file goes with it ----

    [Fact]
    public void Details_and_dates_survive_holding_and_putting_back()
    {
        var (s, _, extra) = Pair();
        Shell("/usr/bin/xattr", "-w", "com.example.note", "attached", extra);
        var made = new DateTime(2004, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetCreationTimeUtc(extra, made); File.SetLastWriteTimeUtc(extra, made);
        File.SetUnixFileMode(extra, UnixFileMode.UserRead);
        Assert.Equal(1, _box.Mover.Execute(_box.Mover.Plan(s), s).Moved);
        Assert.False(File.Exists(extra));
        _box.Mover.Restore(Run);
        Assert.Equal(("attached", made, made, UnixFileMode.UserRead), (Shell("/usr/bin/xattr", "-p", "com.example.note", extra).Trim(), File.GetCreationTimeUtc(extra), File.GetLastWriteTimeUtc(extra), File.GetUnixFileMode(extra)));
    }

    [Fact]
    public void Looking_at_the_holding_folder_in_Finder_does_not_leave_it_behind()
    {
        var (s, _, _) = Pair();
        _box.Mover.Execute(_box.Mover.Plan(s), s);
        foreach (string f in new[] { _box.Holding, Path.Combine(_box.Holding, Run.Id), Path.GetDirectoryName(Run.Items.Single().Held)! }) File.WriteAllText(Path.Combine(f, ".DS_Store"), "x");
        _box.Mover.Check(Run);
        Assert.Equal(1, _box.Mover.Delete(Run, Mover.ApprovalFor(Run)).Deleted);
        Assert.False(Directory.Exists(Path.Combine(_box.Holding, Run.Id)));
    }

    [Fact]
    public void Folders_of_the_account_are_never_removed()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Assert.Contains(Path.Combine(home, "Pictures"), MacFolders.Standard());
        foreach (string f in new[] { "/", "/Users", "/Volumes", "/Volumes/Photos" }) Assert.True(PathTools.IsDrive(f));
        Assert.False(PathTools.IsDrive("/Volumes/Photos/2020"));
    }

    // ---- Drives. A disk image is a file that macOS treats as a drive that was plugged in. ----

    [Theory]
    [InlineData("ExFAT")] [InlineData("FAT32")] [InlineData("HFS+")] [InlineData("HFSX")] [InlineData("APFS")]
    public void Everything_works_on_other_kinds_of_drives(string kind)
    {
        using var drive = new Image(_box, kind);
        string keep = drive.Write("keep/photo.jpg", "the same contents"), extra = drive.Write("extra/photo.jpg", "the same contents"), second = drive.Write("extra/more.jpg", "the same contents");
        string holding = Mover.DefaultHoldingRoot(extra);
        Assert.True(PathTools.IsSameOrInside(holding, drive.Path), holding);
        var mover = new Mover(_box.Journal, Mover.DefaultHoldingRoot);
        var scan = new Scanner(new ScanOptions { Roots = [drive.Path] }).Run();
        Assert.Equal(3, scan.Files.Count);
        Assert.Contains(MacFolders.Drives(), d => d.Path == drive.Path && d.Label == drive.Name);
        var s = new ReviewSession(scan, new SuggestionRules(), []);
        Sandbox.Decide(s, (extra, "r"), (second, "r"));

        // The name in the holding folder is taken in the last moment. That file must not be replaced.
        string? taken = null;
        mover.BeforeRename = m => { if (taken != null) return; taken = Path.Combine(holding, _box.Journal.Runs[^1].Id, drive.Name, "extra", Path.GetFileName(m.From)); File.WriteAllText(taken, "someone else's file"); };
        var outcome = mover.Execute(mover.Plan(s), s);
        mover.BeforeRename = null;
        Assert.True(outcome.Moved == 2, string.Join("; ", Run.Skipped));
        Assert.Equal("someone else's file", File.ReadAllText(taken!));
        File.Delete(taken!);

        Assert.Equal((2, 0), (mover.Restore(Run).Restored, Run.Items.Count(i => i.State == MoveState.Held)));
        Assert.True(File.Exists(extra) && File.Exists(second) && File.Exists(keep));
        s.SetGone(_box.Journal.GoneFrom(s.Scan.Id), new SuggestionRules());
        Sandbox.Decide(s, (extra, "r"), (second, "r"));
        Assert.Equal(2, mover.Execute(mover.Plan(s), s).Moved);

        // Unplugged and plugged in again, and the app is started again: the same drive is recognised.
        drive.Unplug(); _box.Reopen();
        Assert.Equal(2, Run.Items.Count(i => i.State == MoveState.Held));
        drive.Plug(); _box.Reopen();
        mover = new Mover(_box.Journal, Mover.DefaultHoldingRoot);
        Assert.Equal(2, mover.Check(Run).Confirmed);
        string known = string.Join("; ", Run.Items.Where(i => i.State == MoveState.Held).Select(i => { using var f = File.OpenHandle(i.Held); return $"log {i.Volume}/{i.Index}, now {Native.Identify(f)}"; }));
        var end = mover.Delete(Run, Mover.ApprovalFor(Run));
        Assert.True(end.Deleted == 2, string.Join("; ", end.Problems) + " " + known);
        Assert.Equal("the same contents", File.ReadAllText(keep));
        Assert.False(File.Exists(extra) || File.Exists(second));
    }

    [Theory]
    [InlineData("FAT32")] [InlineData("ExFAT")] [InlineData("APFS")]
    public void Another_file_in_the_holding_folder_is_not_deleted_after_the_drive_was_unplugged(string kind)
    {
        using var drive = new Image(_box, kind);
        drive.Write("keep/photo.jpg", "the same contents"); string extra = drive.Write("extra/photo.jpg", "the same contents");
        var mover = new Mover(_box.Journal, Mover.DefaultHoldingRoot);
        var s = new ReviewSession(new Scanner(new ScanOptions { Roots = [drive.Path] }).Run(), new SuggestionRules(), []);
        Sandbox.Decide(s, (extra, "r"));
        Assert.Equal(1, mover.Execute(mover.Plan(s), s).Moved);
        Assert.Equal(1, mover.Check(Run).Confirmed);
        drive.Unplug(); drive.Plug(); _box.Reopen();
        string held = Run.Items.Single().Held;
        var date = File.GetLastWriteTimeUtc(held);
        File.WriteAllText(held, "other, same size!"); File.SetLastWriteTimeUtc(held, date);
        Assert.Equal(0, new Mover(_box.Journal, Mover.DefaultHoldingRoot).Delete(Run, Mover.ApprovalFor(Run)).Deleted);
        Assert.Equal("other, same size!", File.ReadAllText(held));
    }

    [Theory]
    [InlineData(true)] [InlineData(false)]
    public void A_cut_while_deleting_on_a_fat_drive_is_settled_only_on_the_right_drive(bool right)
    {
        using var drive = new Image(_box, "FAT32");
        drive.Write("keep/photo.jpg", "x"); string extra = drive.Write("extra/photo.jpg", "x");
        var mover = new Mover(_box.Journal, Mover.DefaultHoldingRoot);
        var s = new ReviewSession(new Scanner(new ScanOptions { Roots = [drive.Path] }).Run(), new SuggestionRules(), []);
        Sandbox.Decide(s, (extra, "r"));
        mover.Execute(mover.Plan(s), s);
        mover.Check(Run);
        string log = Directory.GetFiles(Path.Combine(_box.Data, "moves")).Single(), folder = Path.GetDirectoryName(Run.Items.Single().Held)!;
        mover.Delete(Run, Mover.ApprovalFor(Run));
        File.WriteAllLines(log, File.ReadAllLines(log).SkipLast(1)); // "deleting" was written, "deleted" was not
        if (right) Directory.CreateDirectory(folder); // a real cut leaves the folder of the move; another stick of the same name and size does not have it
        _box.Reopen();
        Assert.Equal(right ? MoveState.Deleted : MoveState.Held, Run.Items.Single().State);
    }

    [Theory]
    [InlineData("FAT32")] [InlineData("ExFAT")]
    public void A_merge_is_undone_after_the_drive_was_unplugged(string kind)
    {
        using var drive = new Image(_box, kind);
        drive.Write("old/photo.jpg", "x"); drive.Write("main/photo.jpg", "x");
        string only = drive.Write("old/only.jpg", "nowhere else");
        string data = Path.Combine(_box.Root, "app data");
        void Wait(AppState a) => Assert.True(a.WaitUntilIdle(TimeSpan.FromMinutes(5)));
        using (var app = new AppState(data))
        {
            app.StartScan([drive.Path]); Wait(app);
            var now = app.Current();
            app.Decide(now.Scan.Id, new Dictionary<int, string?>(), new Dictionary<int, FolderChoice?> { [now.FolderNumber(Path.GetDirectoryName(only)!)] = new("merge", "move:" + now.FolderNumber(Path.Combine(drive.Path, "main"))) });
            app.StartMove(app.MakePlan(now.Scan.Id).Id); Wait(app);
            Assert.False(File.Exists(only));
            Assert.True(File.Exists(Path.Combine(drive.Path, "main", "only.jpg")));
        }
        drive.Unplug(); drive.Plug();
        using (var app = new AppState(data))
        {
            app.StartRestore(app.Journal.Runs.Single().Id, null); Wait(app);
            Assert.True(File.Exists(only), string.Join("; ", app.Journal.Runs.Single().Items.Select(i => $"{i.From} {i.State} {i.Reason}")));
        }
    }

    [Fact]
    public void A_drive_that_can_only_be_read_is_searched_and_never_changed()
    {
        using var drive = new Image(_box, "HFS+");
        drive.Write("keep/photo.jpg", "x"); string extra = drive.Write("extra/photo.jpg", "x");
        drive.Unplug(); drive.Plug(readOnly: true); // like a drive with the Windows format NTFS
        var mover = new Mover(_box.Journal, Mover.DefaultHoldingRoot);
        var s = new ReviewSession(new Scanner(new ScanOptions { Roots = [drive.Path] }).Run(), new SuggestionRules(), []);
        Sandbox.Decide(s, (extra, "r"));
        var plan = mover.Plan(s);
        Assert.Contains("NTFS", Assert.Single(plan.Moves).Problem);
        Assert.Equal(0, mover.Execute(plan, s).Moved);
        Assert.True(File.Exists(extra));
    }

    [Fact]
    public void Drives_in_the_list_and_drives_inside_folders()
    {
        Assert.Contains(MacFolders.Drives(), d => d.Path == Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) && d.Label.Length > 0 && d.Facts.TotalSize > 0);
        using var drive = new Image(_box, "HFS+", _box.PathOf("mounted here"));
        drive.Write("a.jpg", "x"); _box.Write("a.jpg", "x");
        var r = _box.Scan();
        Assert.Equal((0, 1), (r.Files.Count, r.Counts.Links)); // it is another drive, and it can be chosen by itself
    }

    private sealed class Image : IDisposable
    {
        private readonly string _file;
        private readonly string? _at;
        private string _device = "";
        private bool _onlyUnmounted;
        public string Name { get; } = "OTK" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant(); // short and in capital letters, for FAT
        public string Path => _at ?? "/Volumes/" + Name;

        public Image(Sandbox box, string kind, string? at = null)
        {
            _file = System.IO.Path.Combine(box.Root, "drive.dmg");
            if ((_at = at) != null) Directory.CreateDirectory(at!);
            Shell("/usr/bin/hdiutil", "create", "-size", "60m", "-fs", kind, "-volname", Name, "-o", _file);
            Plug();
        }

        public void Plug(bool readOnly = false)
        {
            string[] mode = readOnly ? ["-readonly"] : [], place = _at != null ? ["-mountpoint", _at] : [];
            string said = _onlyUnmounted && !readOnly && _at == null ? Shell("/usr/sbin/diskutil", "mountDisk", _device) : Patiently(() => Shell("/usr/bin/hdiutil", ["attach", "-nobrowse", .. mode, .. place, _file]));
            if (!_onlyUnmounted) _device = said.Split([' ', '\t', '\n'], 2)[0];
            _onlyUnmounted = false;
            // The folder can be there a moment before the drive is. Writing to it then is refused.
            for (int i = 0; !IsThere(); i++)
            {
                if (i == 300) throw new IOException("The test drive did not appear at " + Path + ": " + said);
                Thread.Sleep(100);
            }
        }

        private bool IsThere()
        {
            try { return Directory.Exists(Path) && Native.VolumeRoot(Path).EndsWith(Path, StringComparison.Ordinal); }
            catch (Exception e) when (Scanner.IsReadError(e)) { return false; }
        }

        /// <summary>The drive leaves its folder at once, but a busy Mac sometimes needs longer to let go of the disk image.</summary>
        public void Unplug()
        {
            try { Patiently(() => Shell("/usr/bin/hdiutil", "detach", "-force", _device)); }
            catch (IOException e) when (e.Message.Contains("busy") && !IsThere()) { _onlyUnmounted = true; } // it is gone for every program, and Plug mounts it again
        }

        /// <summary>Only for hdiutil itself, never for what is tested.</summary>
        private static string Patiently(Func<string> what)
        {
            for (int i = 0; ; i++)
            {
                try { return what(); }
                catch (IOException e) when (i < 8 && (e.Message.Contains("busy") || e.Message.Contains("no mountable"))) { Thread.Sleep(2000); }
            }
        }

        public string Write(string name, string text)
        {
            string path = System.IO.Path.Combine(Path, name);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
            return path;
        }

        public void Dispose() { try { Unplug(); } catch (IOException) { } }
    }

    // ---- Previews ----

    [Fact]
    public void Previews_are_made_by_macOS()
    {
        string picture = _box.PathOf("a.bmp");
        using (var w = new BinaryWriter(File.Create(picture)))
        {
            // A small picture in the simplest format there is.
            w.Write((ushort)0x4D42); w.Write(54 + 64 * 64 * 3); w.Write(0); w.Write(54); w.Write(40); w.Write(64); w.Write(64); w.Write((ushort)1); w.Write((ushort)24); w.Write(new byte[24]);
            w.Write(Sandbox.Random(64 * 64 * 3, 1));
        }
        var made = new Thumbnails(Path.Combine(_box.Root, "previews")).Get(picture, File.GetLastWriteTimeUtc(picture), 40);
        Assert.NotNull(made);
        Assert.Equal((0xFF, 0xD8), (made[0], made[1]));
    }

    [Fact]
    public void The_length_of_a_file_that_is_no_video_is_unknown() => Assert.Null(VideoClips.LengthOf(_box.Write("a.mov", "not a video")));
}
