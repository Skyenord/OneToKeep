using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using OneToKeep.App;
using OneToKeep.Core;

namespace OneToKeep.Tests;

/// <summary>Tries to lose a file: power cuts at every step, damaged logs, the same file under two names, and things that change at the worst moment.</summary>
public sealed class SafetyTests : IDisposable
{
    private readonly Sandbox _box = new();
    public void Dispose() { JsonLines<MoveJournal.Line>.BeforeWrite = null; _box.Dispose(); }
    private MoveRun Run => _box.Journal.Runs[^1];
    private static void Choose(ReviewSession s, string folder, FolderChoice choice) => s.Decide(new Dictionary<int, string?>(), new Dictionary<int, FolderChoice?> { [s.FolderNumber(folder)] = choice });
    private string Log => Directory.GetFiles(Path.Combine(_box.Data, "moves")).Order().Last();

    private (ReviewSession S, string Keep, string Extra) Moved(string content = "version 1")
    {
        string keep = _box.Write(@"keep\photo.jpg", content), extra = _box.Write(@"extra\photo.jpg", content);
        var s = _box.Session();
        Sandbox.Decide(s, (extra, "r"));
        Assert.Equal(1, _box.Mover.Execute(_box.Mover.Plan(s), s).Moved);
        return (s, keep, extra);
    }

    [Fact]
    public async Task A_photo_that_arrives_while_empty_folders_are_removed_is_never_deletable()
    {
        _box.Write(@"keep\a.txt", "x");
        string extra = _box.Write(@"old\a.txt", "x");
        for (int i = 0; i < 300; i++) _box.Write($@"old\s{i:000}\Thumbs.db", "junk");
        string late = _box.PathOf(@"old\zz\new photo.jpg");
        Directory.CreateDirectory(Path.GetDirectoryName(late)!);
        var s = _box.Session();
        Sandbox.Decide(s, (extra, "r"));
        _box.Mover.Execute(_box.Mover.Plan(s), s);
        _box.Mover.Check(Run);
        var camera = Task.Run(() =>
        {
            while (File.Exists(_box.PathOf(@"old\s000\Thumbs.db"))) Thread.Yield(); // the removal has begun
            File.WriteAllText(late, "exists nowhere else");
        });
        _box.Mover.RemoveEmptyFolders(Run, [_box.Files]);
        await camera;
        var item = Run.Items.FirstOrDefault(i => i.From == late);
        _box.Mover.Delete(Run, Mover.ApprovalFor(Run));
        Assert.True(File.Exists(late) || (item != null && File.Exists(item.Held)), "The new photo was deleted. Its journal entry: " + item?.Kind + " " + item?.State);
        Assert.True(item == null, "The new photo was treated as a leftover.");
    }

    [Fact]
    public void Nothing_is_deleted_when_the_kept_copy_changed_but_kept_its_size_and_date()
    {
        var (_, keep, _) = Moved();
        Assert.Equal(1, _box.Mover.Check(Run).Confirmed);
        var date = File.GetLastWriteTimeUtc(keep);
        File.WriteAllText(keep, "damaged!!"); // same length
        File.SetLastWriteTimeUtc(keep, date);
        _box.Mover.Delete(Run, Mover.ApprovalFor(Run));
        Assert.Contains("version 1", Directory.GetFiles(_box.Root, "*.jpg", SearchOption.AllDirectories).Select(File.ReadAllText));
    }

    [Fact]
    public void Undoing_a_merge_never_moves_a_file_that_came_later()
    {
        _box.Write(@"a\dup.txt", "x"); _box.Write(@"b\dup2.txt", "x"); _box.Write(@"c\dup3.txt", "x"); _box.Write(@"d\dup4.txt", "x");
        _box.Write(@"a\IMG_1.jpg", "picture A");
        var s = _box.Session();
        Choose(s, _box.PathOf("a"), new FolderChoice("both", "move:" + s.FolderNumber(_box.PathOf("b"))));
        _box.Mover.Execute(_box.Mover.Plan(s), s);
        var first = Run;
        s = _box.Session();
        Choose(s, _box.PathOf("b"), new FolderChoice("both", "move:" + s.FolderNumber(_box.PathOf("c"))));
        _box.Mover.Execute(_box.Mover.Plan(s), s);
        _box.Write(@"d\IMG_1.jpg", "picture D");
        s = _box.Session();
        Choose(s, _box.PathOf("d"), new FolderChoice("both", "move:" + s.FolderNumber(_box.PathOf("b"))));
        _box.Mover.Execute(_box.Mover.Plan(s), s);
        Assert.Equal("picture D", File.ReadAllText(_box.PathOf(@"b\IMG_1.jpg")));
        var r = _box.Mover.Restore(first); // "put back" on the first clean-up
        Assert.False(File.Exists(_box.PathOf(@"a\IMG_1.jpg")), "Folder a got: " + (File.Exists(_box.PathOf(@"a\IMG_1.jpg")) ? File.ReadAllText(_box.PathOf(@"a\IMG_1.jpg")) : ""));
    }

    [Fact]
    public void Undoing_a_merge_out_of_order_works_once_the_later_one_is_back()
    {
        _box.Write(@"a\dup.txt", "x"); _box.Write(@"b\dup2.txt", "x"); _box.Write(@"a\IMG_1.jpg", "picture A"); _box.Write(@"c\dup3.txt", "x");
        var s = _box.Session();
        Choose(s, _box.PathOf("a"), new FolderChoice("both", "move:" + s.FolderNumber(_box.PathOf("b"))));
        _box.Mover.Execute(_box.Mover.Plan(s), s);
        var first = Run;
        s = _box.Session();
        Choose(s, _box.PathOf("b"), new FolderChoice("both", "move:" + s.FolderNumber(_box.PathOf("c"))));
        _box.Mover.Execute(_box.Mover.Plan(s), s);
        Assert.Single(_box.Mover.Restore(first).Problems);
        Assert.Empty(_box.Mover.Restore(Run).Problems);
        Assert.Empty(_box.Mover.Restore(first).Problems);
        Assert.Equal("picture A", File.ReadAllText(_box.PathOf(@"a\IMG_1.jpg")));
    }

    [Theory]
    [InlineData("first")] [InlineData("moving")] [InlineData("moved")] [InlineData("checked")]
    public void One_damaged_line_in_the_log_does_not_hide_a_held_file(string which)
    {
        Moved();
        _box.Mover.Check(Run);
        var lines = File.ReadAllLines(Log);
        int n = which == "first" ? 0 : Array.FindIndex(lines, l => l.Contains($"\"kind\":\"{which}\""));
        lines[n] = new string('\0', lines[n].Length);
        File.WriteAllLines(Log, lines);
        _box.Reopen();
        Assert.Contains(_box.Journal.Runs.SelectMany(r => r.Items), i => i.State == MoveState.Held);
    }

    [Fact]
    public void A_file_on_a_missing_volume_is_not_written_down_as_deleted()
    {
        Moved();
        _box.Mover.Check(Run);
        string held = Run.Items.Single().Held;
        File.AppendAllText(Log, "{\"kind\":\"deleting\",\"n\":1}\n"); // power cut right before the file was deleted
        // Another drive has this letter now: the volume number differs and the file is not on it.
        string volume = $"\"volume\":{Run.Items.Single().Volume},";
        File.WriteAllText(Log, File.ReadAllText(Log).Replace(volume, "\"volume\":12345,"));
        Directory.Move(_box.Holding, _box.Holding + " away");
        _box.Reopen();
        File.WriteAllText(Log, File.ReadAllText(Log).Replace("\"volume\":12345,", volume)); // and later the right drive is back
        Directory.Move(_box.Holding + " away", _box.Holding);
        _box.Reopen();
        Assert.True(File.Exists(held));
        Assert.Equal(MoveState.Held, Run.Items.Single().State);
    }

    [Theory]
    [InlineData("\"group\":0", "\"group\":7")]
    [InlineData("\"folders\":[", "\"folders\":null,\"old\":[")]
    public void A_damaged_scan_file_does_not_stop_the_app_from_starting(string from, string to)
    {
        _box.Write("a.txt", "x"); _box.Write("b.txt", "x");
        string data = Path.Combine(_box.Root, "app data");
        JsonStore.Save(Path.Combine(data, "scan.json"), _box.Scan());
        string f = Path.Combine(data, "scan.json"), text = File.ReadAllText(f);
        Assert.Contains(from, text);
        File.WriteAllText(f, text.Replace(from, to));
        using var state = new AppState(data, _ => _box.Holding);
    }

    [Fact]
    public void A_bad_list_is_refused_and_the_app_still_starts()
    {
        _box.Write("a.txt", "x"); _box.Write("b.txt", "x");
        string data = Path.Combine(_box.Root, "app data"), list = Path.Combine(_box.Root, "x.onetokeep");
        JsonStore.Save(list, new SavedList(_box.Scan(), null));
        string text = File.ReadAllText(list);
        string id = System.Text.Json.JsonDocument.Parse(text).RootElement.GetProperty("scan").GetProperty("id").GetString()!;
        File.WriteAllText(list, text.Replace("\"decisions\":null", "\"decisions\":{\"scanId\":\"" + id + "\"}"));
        using (var state = new AppState(data, _ => _box.Holding)) { try { state.OpenList(list); } catch (Exception) { } }
        using var again = new AppState(data, _ => _box.Holding);
    }

    // ---- Kill at every step ----

    private sealed class Cut : Exception;

    [Theory]
    [InlineData("before")] [InlineData("half")] [InlineData("after")]
    public void A_kill_at_every_step_loses_nothing(string mode)
    {
        for (int step = 0; ; step++)
        {
            using var box = new Sandbox();
            box.Write(@"keep\1.txt", "one"); box.Write(@"keep\2.txt", "two");
            string e1 = box.Write(@"old\1.txt", "one"), e2 = box.Write(@"old\2.txt", "two");
            box.Write(@"old\single.txt", "single"); box.Write(@"keep\single.txt", "other single"); box.Write(@"old\sub\Thumbs.db", "junk"); box.Write(@"old\sub\1.txt", "one");
            File.SetAttributes(e2, FileAttributes.ReadOnly | FileAttributes.Hidden);
            var before = Sandbox.Contents(box.Files);
            var s = box.Session();
            Sandbox.Decide(s, (e1, "r"), (e2, "r"), (box.PathOf(@"old\sub\1.txt"), "r"));
            Choose(s, box.PathOf("old"), new FolderChoice("merge", "move:" + s.FolderNumber(box.PathOf("keep"))));
            var plan = box.Mover.Plan(s);
            int n = 0; bool cut = false, dead = false;
            void Power(FileStream f, byte[] line)
            {
                if (dead) throw new Cut();
                if (n++ != step) return;
                dead = cut = true;
                if (mode == "half") { f.Write(line, 0, line.Length / 2); f.Flush(true); }
                if (mode == "after") { f.Write(line); f.Flush(true); }
                throw new Cut();
            }
            JsonLines<MoveJournal.Line>.BeforeWrite = Power;
            string at = "";
            try
            {
                at = "move"; box.Mover.Execute(plan, s);
                at = "check"; box.Mover.Check(box.Journal.Runs[^1]);
                at = "folders"; box.Mover.RemoveEmptyFolders(box.Journal.Runs[^1], [box.Files]);
                at = "restore half"; box.Mover.Restore(box.Journal.Runs[^1], [1, 4]);
                at = "restore"; box.Mover.Restore(box.Journal.Runs[^1]);
            }
            catch (Cut) { }
            JsonLines<MoveJournal.Line>.BeforeWrite = null;
            box.Reopen();
            Assert.Equal(before, Sandbox.Contents(box.Files, box.Holding));
            foreach (var run in box.Journal.Runs)
            {
                Assert.DoesNotContain(run.Items, i => i.State is MoveState.Unclear or MoveState.Missing);
                var r = box.Mover.Restore(run);
                Assert.True(r.Problems.Count == 0 && r.Renamed == 0, $"{mode} {step} {at}: {string.Join("; ", r.Problems)}");
            }
            Assert.True(before.SequenceEqual(Sandbox.Contents(box.Files)), $"{mode} {step} {at}");
            Assert.True(File.Exists(e1) && File.Exists(e2) && File.Exists(box.PathOf(@"old\single.txt")) && File.Exists(box.PathOf(@"old\sub\Thumbs.db")), $"{mode} {step} {at}");
            if (!cut) { Assert.True(step > 20); return; }
        }
    }

    [Theory]
    [InlineData("before")] [InlineData("half")] [InlineData("after")]
    public void A_kill_at_every_step_of_deleting_loses_nothing(string mode)
    {
        for (int step = 0; ; step++)
        {
            using var box = new Sandbox();
            for (int i = 0; i < 3; i++) { box.Write($@"keep\{i}.txt", "x" + i); box.Write($@"old\{i}.txt", "x" + i); }
            var before = Sandbox.Contents(box.Files).Distinct().ToList();
            var s = box.Session();
            Sandbox.Decide(s, Enumerable.Range(0, 3).Select(i => (box.PathOf($@"old\{i}.txt"), "r")).ToArray());
            box.Mover.Execute(box.Mover.Plan(s), s);
            box.Mover.Check(box.Journal.Runs[^1]);
            int n = 0; bool cut = false;
            JsonLines<MoveJournal.Line>.BeforeWrite = (f, line) =>
            {
                if (cut) throw new Cut();
                if (n++ != step) return;
                cut = true;
                if (mode == "half") { f.Write(line, 0, line.Length / 2); f.Flush(true); }
                if (mode == "after") { f.Write(line); f.Flush(true); }
                throw new Cut();
            };
            try { box.Mover.Delete(box.Journal.Runs[^1], Mover.ApprovalFor(box.Journal.Runs[^1])); } catch (Cut) { }
            JsonLines<MoveJournal.Line>.BeforeWrite = null;
            box.Reopen();
            Assert.Equal(before, Sandbox.Contents(box.Files).Distinct());
            var run = box.Journal.Runs[^1];
            foreach (var i in run.Items) Assert.Equal(i.State == MoveState.Held, File.Exists(i.Held));
            Assert.Empty(box.Mover.Delete(run, Mover.ApprovalFor(run)).Problems);
            Assert.All(run.Items, i => Assert.Equal(MoveState.Deleted, i.State));
            if (!cut) return;
        }
    }

    // ---- The same file seen twice ----

#if !MAC
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool DefineDosDeviceW(uint flags, string name, string? target);

    [Fact]
    public void A_substituted_drive_is_not_a_second_copy()
    {
        string only = _box.Write("a.jpg", "only one");
        string letter = "ZYXWVUTSRQ".Select(c => c + ":").First(d => !Directory.Exists(d + "\\"));
        Assert.True(DefineDosDeviceW(0, letter, _box.Files));
        try
        {
            Assert.Throws<PlaceGoneException>(() => new Scanner(new ScanOptions { Roots = [_box.Files, letter + "\\"] }).Run()); // Windows gives no details for such a drive
            // and when a list claims the two are copies
            var forged = new ScanResult { Roots = [new(_box.Files, 1, "C:")], Folders = [new(_box.Files, 0, 1), new(letter + "\\", 0, 1)], Files = [new(0, 0, "a.jpg", 8, DateTime.UtcNow, 1), new(0, 1, "a.jpg", 8, DateTime.UtcNow, 1)], Hashes = ["00"] };
            foreach (int id in new[] { 0, 1 })
            {
                var s = new ReviewSession(forged, new SuggestionRules(), []);
                s.Decide(new Dictionary<int, string?> { [id] = "r" });
                Assert.Equal(0, _box.Mover.Execute(_box.Mover.Plan(s), s).Moved);
            }
            Assert.Equal("only one", File.ReadAllText(only));
        }
        finally { DefineDosDeviceW(2 | 4, letter, _box.Files); }
    }
#endif

    [Theory]
    [InlineData("case")] [InlineData("short")] [InlineData("prefix")] [InlineData("junction")] [InlineData("dot")] [InlineData("unc")]
    public void Another_spelling_of_the_same_file_is_not_a_kept_copy(string how)
    {
        string folder = _box.PathOf("A long folder name"), only = _box.Write(@"A long folder name\a.jpg", "only one");
        string link = _box.PathOf("link");
        if (how == "junction") Sandbox.Junction(link, folder);
        string other = how switch { "case" => folder.ToUpperInvariant(), "short" => (Native.ShortPath(folder) ?? folder + "~1"), "prefix" => @"\\?\" + folder, "junction" => link, "dot" => folder + ".", _ => @"\\localhost\C$" + folder[2..] };
        if (how == "unc" && !Directory.Exists(other)) return; // this computer has no such share
        try
        {
            var list = new ScanResult { Roots = [new(_box.Files, 1, "C:")], Folders = [new(folder, 0, 1), new(other, 0, 1)], Files = [new(0, 0, "a.jpg", 8, DateTime.UtcNow, 1), new(0, 1, "a.jpg", 8, DateTime.UtcNow, 1)], Hashes = ["00"] };
            foreach (int id in new[] { 0, 1 })
            {
                var s = new ReviewSession(list, new SuggestionRules(), []);
                s.Decide(new Dictionary<int, string?> { [id] = "r" });
                Assert.Equal(0, _box.Mover.Execute(_box.Mover.Plan(s), s).Moved);
            }
            Assert.Equal("only one", File.ReadAllText(only));
        }
        finally { if (how == "junction") Sandbox.RemoveJunction(link); }
    }

    // ---- Clean-ups that depend on each other ----

    [Fact]
    public void Two_cleanups_that_keep_each_others_copy_leave_one()
    {
        string a = _box.Write(@"a\p.jpg", "x"), b = _box.Write(@"b\p.jpg", "x");
        var s = _box.Session();
        Sandbox.Decide(s, (a, "r"));
        _box.Mover.Execute(_box.Mover.Plan(s), s);
        _box.Mover.Check(Run);
        var first = Run;
        _box.Write(@"c\p.jpg", "x");
        s = _box.Session();
        Sandbox.Decide(s, (b, "r"));
        _box.Mover.Execute(_box.Mover.Plan(s), s);
        _box.Mover.Check(Run);
        File.Delete(_box.PathOf(@"c\p.jpg"));
        foreach (var run in new[] { first, Run, first }) _box.Mover.Delete(run, Mover.ApprovalFor(run));
        Assert.Equal(2, Directory.GetFiles(_box.Holding, "p.jpg", SearchOption.AllDirectories).Length);
        foreach (var run in _box.Journal.Runs) _box.Mover.Check(run);
        Assert.NotEmpty(Directory.GetFiles(_box.Files, "p.jpg", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Two_windows_removing_each_others_kept_copy_leave_one()
    {
        for (int round = 0; round < 40; round++)
        {
            using var box = new Sandbox();
            string a = box.Write(@"a\p.jpg", "x"), b = box.Write(@"b\p.jpg", "x");
            var other = new Mover(new MoveJournal(Path.Combine(box.Root, "data 2")), _ => box.Holding);
            var s1 = box.Session(); var s2 = box.Session();
            Sandbox.Decide(s1, (a, "r")); Sandbox.Decide(s2, (b, "r"));
            var p1 = box.Mover.Plan(s1); var p2 = other.Plan(s2);
            await Task.WhenAll(Task.Run(() => box.Mover.Execute(p1, s1)), Task.Run(() => other.Execute(p2, s2)));
            Assert.True(File.Exists(a) || File.Exists(b));
        }
    }

    [Fact]
    public void A_stale_fingerprint_never_moves_a_different_file()
    {
        var date = DateTime.UnixEpoch.AddYears(40);
        byte[] one = Sandbox.Random(100000, 1), two = Sandbox.Random(100000, 2);
        _box.Write("a.bin", one, date); string b = _box.Write("b.bin", one, date);
        using var cache = new HashCache(Path.Combine(_box.Root, "cache.jsonl"));
        _box.Scan(cache);
        _box.Write("b.bin", two, date);
        var s = _box.Session(_box.Scan(cache));
        Assert.Equal(2, s.Files.Count); // the scan is fooled
        Sandbox.Decide(s, (b, "r"));
        Assert.Equal(0, _box.Mover.Execute(_box.Mover.Plan(s), s).Moved);
        Assert.Equal(two, File.ReadAllBytes(b));
    }

    [Fact]
    public void Names_that_look_the_same_stay_apart_in_a_merge()
    {
        _box.Write(@"a\d.txt", "x"); _box.Write(@"b\d.txt", "x");
        _box.Write("a\\caf\u00e9.jpg", "composed"); _box.Write("b\\cafe\u0301.jpg", "decomposed"); _box.Write("a\\zero.txt", ""); _box.Write("b\\zero.txt", "");
        var before = Sandbox.Contents(_box.Files);
        var s = _box.Session();
        Choose(s, _box.PathOf("a"), new FolderChoice("merge", "move:" + s.FolderNumber(_box.PathOf("b"))));
        _box.Mover.Execute(_box.Mover.Plan(s), s);
        Assert.Equal(before, Sandbox.Contents(_box.Files));
        Assert.Equal(6, Directory.GetFiles(_box.PathOf("b")).Length);
        Assert.Empty(_box.Mover.Restore(Run).Problems);
        Assert.Equal(before, Sandbox.Contents(_box.Files));
    }

#if !MAC // see Details_and_dates_survive_holding_and_putting_back in MacTests
    [Fact]
    public void Streams_and_dates_survive_holding_and_putting_back()
    {
        string extra = _box.Write(@"extra\a.jpg", "x"); _box.Write(@"keep\a.jpg", "x");
        File.WriteAllText(extra + ":note", "attached");
        var made = new DateTime(2004, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetCreationTimeUtc(extra, made); File.SetLastWriteTimeUtc(extra, made);
        File.SetAttributes(extra, FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReadOnly);
        var scan = new Scanner(new ScanOptions { Roots = [_box.Files], SkipSystemFolders = false }).Run();
        var s = _box.Session(scan);
        Sandbox.Decide(s, (extra, "r"));
        Assert.Equal(1, _box.Mover.Execute(_box.Mover.Plan(s), s).Moved);
        _box.Mover.Restore(Run);
        Assert.Equal(("attached", made, made), (File.ReadAllText(extra + ":note"), File.GetCreationTimeUtc(extra), File.GetLastWriteTimeUtc(extra)));
        Assert.True(File.GetAttributes(extra).HasFlag(FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReadOnly));
    }
#endif

    [Fact]
    public void Every_possible_cut_of_the_log_is_read_without_an_error()
    {
        Moved();
        _box.Mover.Check(Run);
        byte[] all = File.ReadAllBytes(Log);
        string held = Run.Items.Single().Held, log = Log;
        for (int n = 0; n < all.Length; n += 3)
        {
            File.WriteAllBytes(log, [.. all[..n], .. new byte[n % 5]]);
            _box.Reopen();
            Assert.True(File.Exists(held));
            Assert.DoesNotContain(_box.Journal.Runs.SelectMany(r => r.Items), i => i.State != MoveState.Held);
        }
    }

    [Fact]
    public void A_file_without_a_copy_never_gets_a_new_home_in_the_holding_folder()
    {
        _box.Write(@"a\dup.txt", "x"); _box.Write(@"b\dup2.txt", "x"); _box.Write(@"a\only.jpg", "only one");
        string inside = Path.Combine(_box.Holding, "2026-01-01 00.00.00");
        Directory.CreateDirectory(inside);
        var s = _box.Session();
        Choose(s, _box.PathOf("a"), new FolderChoice("both", "move:" + s.FolderNumber(inside)));
        _box.Mover.Execute(_box.Mover.Plan(s), s);
        Assert.True(File.Exists(_box.PathOf(@"a\only.jpg")), "Now at " + Directory.GetFiles(_box.Holding, "only.jpg", SearchOption.AllDirectories).FirstOrDefault());
    }

    [Theory]
    [InlineData("locked")] [InlineData("moved")] [InlineData("read-only")] [InlineData("junction to holding")]
    public void Emptying_waits_for_a_kept_copy_that_is_really_there(string what)
    {
        var (_, keep, _) = Moved();
        _box.Mover.Check(Run);
        string held = Run.Items.Single().Held, folder = Path.GetDirectoryName(keep)!;
        FileStream? hold = what == "locked" ? new FileStream(keep, FileMode.Open, FileAccess.ReadWrite, FileShare.None) : null;
        if (what == "moved") Directory.Move(folder, folder + " 2");
        if (what == "read-only") File.SetAttributes(keep, FileAttributes.ReadOnly);
        if (what == "junction to holding") { Directory.Delete(folder, true); Sandbox.Junction(folder, Path.GetDirectoryName(held)!); }
        var r = _box.Mover.Delete(Run, Mover.ApprovalFor(Run));
        hold?.Dispose();
        if (what == "junction to holding") Sandbox.RemoveJunction(folder);
        Assert.Equal(what == "read-only" ? 1 : 0, r.Deleted);
        Assert.Equal(what != "read-only", File.Exists(held));
    }

    [Theory]
    [InlineData("hidden")] [InlineData("cloud")] [InlineData("empty")] [InlineData("link")] [InlineData("deep")]
    public void A_folder_with_anything_real_in_it_stays(string what)
    {
        _box.Write(@"keep\a.txt", "x"); string extra = _box.Write(@"old\a.txt", "x"), there = _box.PathOf(@"old\real.jpg"), link = _box.PathOf(@"old\link");
        if (what == "link") { _box.Write(@"target\t.txt", "t"); Sandbox.Junction(link, _box.PathOf("target")); }
        else if (what == "deep") there = _box.Write(@"old\1\2\3\real.jpg", "r");
        else { _box.Write(@"old\real.jpg", what == "empty" ? "" : "r"); if (what != "empty") File.SetAttributes(there, what == "hidden" ? FileAttributes.Hidden | FileAttributes.System : FileAttributes.Offline); }
        var s = _box.Session();
        Sandbox.Decide(s, (extra, "r"));
        _box.Mover.Execute(_box.Mover.Plan(s), s);
        _box.Mover.Check(Run);
        Assert.Equal(0, _box.Mover.RemoveEmptyFolders(Run, [_box.Files]));
        Assert.True(what == "link" ? Directory.Exists(link) && File.Exists(_box.PathOf(@"target\t.txt")) : File.Exists(there));
        if (what == "link") Sandbox.RemoveJunction(link);
    }

    [Fact]
    public async Task The_server_gives_nothing_to_strangers()
    {
        _box.Write(@"a\x.txt", "same"); _box.Write(@"b\x.txt", "same");
        File.WriteAllText(Path.Combine(_box.Root, "secret.txt"), "secret");
        using var state = new AppState(Path.Combine(_box.Root, "app data"), _ => _box.Holding);
        using var server = new LocalServer(state);
        state.StartScan([_box.Files]);
        Assert.True(state.WaitUntilIdle(TimeSpan.FromSeconds(30)));
        using var page = new HttpClient(new HttpClientHandler { CookieContainer = new() }) { BaseAddress = new Uri(server.Origin) };
        (await page.GetAsync(server.StartUrl)).EnsureSuccessStatusCode();
        foreach (string kind in new[] { "/file?", "/thumb?s=200&", "/clip?", "/api/trim?" })
            foreach (string bad in new[] { "f=0&n=..%5C..%5Csecret.txt", "f=0&n=..%2F..%2Fsecret.txt", "f=0&n=%2E%2E%5Csecret.txt", "f=-1&n=x.txt", "f=9999&n=x.txt", "f=0&n=x.txt%3A%3A%24DATA", "f=0&n=" })
                Assert.False((await page.GetAsync(kind + bad)).IsSuccessStatusCode, kind + bad);
        foreach (string bad in new[] { "/api/folder?i=-1", "/api/folder?i=9999", "/api/tree?i=9999", "/api/tree?i=..", "/../secret.txt", "/%2e%2e/secret.txt" }) Assert.False((await page.GetAsync(bad)).IsSuccessStatusCode, bad);
        foreach (string host in new[] { "evil.example:" + new Uri(server.Origin).Port, "127.0.0.1:" + new Uri(server.Origin).Port, "localhost" })
        {
            var q = new HttpRequestMessage(HttpMethod.Get, "/api/data"); q.Headers.Host = host;
            try { Assert.False((await page.SendAsync(q)).IsSuccessStatusCode, host); }
            catch (HttpRequestException) { } // on a Mac, .NET itself refuses a wrong address, and can drop the connection before its answer is read
        }
        Assert.False((await page.PostAsync("/api/move/stop", new StringContent("{}", Encoding.UTF8, "text/plain"))).IsSuccessStatusCode);
        Assert.False((await new HttpClient { BaseAddress = new Uri(server.Origin) }.GetAsync("/api/state")).IsSuccessStatusCode);
    }

    // ---- Older logs and other kinds of drives ----

    [Fact]
    public void Files_that_waited_for_long_are_compared_again()
    {
        Moved();
        _box.Mover.Check(Run);
        var lines = File.ReadAllLines(Log);
        int n = Array.FindIndex(lines, l => l.Contains("\"kind\":\"checked\""));
        lines[n] = System.Text.RegularExpressions.Regex.Replace(lines[n], "\"at\":\"[^\"]+\"", "\"at\":\"" + DateTime.UtcNow.AddDays(-40).ToString("O") + "\"");
        File.WriteAllLines(Log, lines);
        _box.Reopen();
        long read = 0;
        Assert.Equal(1, _box.Mover.Delete(Run, Mover.ApprovalFor(Run), p => read = Math.Max(read, p.BytesDone)).Deleted);
        Assert.True(read > 0);
    }

    [Fact]
    public void A_file_that_got_another_number_by_moving_can_still_be_deleted()
    {
        Moved(); // on a FAT or exFAT drive the number of a file depends on where it is
        string index = $"\"index\":{Run.Items.Single().Index},";
        var lines = File.ReadAllLines(Log);
        int n = Array.FindIndex(lines, l => l.Contains("\"kind\":\"moving\""));
        Assert.Contains(index, lines[n]);
        lines[n] = lines[n].Replace(index, "\"index\":77,");
        File.WriteAllLines(Log, lines);
        _box.Reopen();
        _box.Mover.Check(Run);
        Assert.Equal(1, _box.Mover.Delete(Run, Mover.ApprovalFor(Run)).Deleted);
    }

    [Fact]
    public void A_real_file_that_an_older_version_called_a_leftover_is_not_deleted()
    {
        Moved();
        _box.Mover.Check(Run);
        string late = Path.Combine(_box.Holding, Run.Id, "late.jpg");
        File.WriteAllText(late, "exists nowhere else");
        using (var f = Native.OpenExclusiveForMove(late))
        {
            var id = Native.Identify(f);
            using var log = _box.Journal.Reopen(Run);
            log.Moved(log.Moving(-1, _box.PathOf(@"extra\late.jpg"), late, "", RandomAccess.GetLength(f), id, MoveKind.Leftover), f);
        }
        Assert.Single(_box.Mover.Delete(Run, Mover.ApprovalFor(Run)).Problems);
        Assert.True(File.Exists(late));
    }

    // ---- A drive that is not there ----

    [Fact]
    public void An_unplugged_drive_never_replaces_the_list()
    {
        string first = _box.PathOf("first"), second = _box.PathOf("second");
        for (int i = 0; i < 400; i++) { _box.Write($@"first\{i}.bin", Sandbox.Random(70000, i)); _box.Write($@"second\{i}.bin", Sandbox.Random(70000, i)); }
        using var state = new AppState(Path.Combine(_box.Root, "app data"), _ => _box.Holding);
        state.StartScan([first, second]);
        Assert.True(state.WaitUntilIdle(TimeSpan.FromSeconds(60)));
        string scan = state.Current().Scan.Id;
        state.Decide(scan, new Dictionary<int, string?> { [0] = "r" });

        Directory.Move(second, second + " away");
        Assert.Contains("second", Assert.Throws<BusyException>(() => state.StartScan([first, second])).Message);
        Directory.Move(second + " away", second);

        foreach (string f in Directory.GetFiles(second)) File.SetLastWriteTimeUtc(f, DateTime.UtcNow.AddDays(-3)); // so they are read again
        state.StartScan([first, second]);
        while (Directory.Exists(second))
        {
            state.PauseScan(); // while it is paused, the folder goes away. When a file is just open, it reads on for a moment first
            try { Thread.Sleep(2); Directory.Move(second, second + " away"); } catch (IOException) { state.ResumeScan(); Thread.Yield(); }
        }
        state.ResumeScan();
        Assert.True(state.WaitUntilIdle(TimeSpan.FromSeconds(60)));
        Assert.Equal((scan, 800, true), (state.Current().Scan.Id, state.Current().Scan.Files.Count, state.Current().IsRemoved(0)));
        Assert.Contains("second was not found", JsonSerializer.Serialize(state.ScanStatus()));
        Assert.Contains("unfinished\":[", JsonSerializer.Serialize(state.ScanStatus())); // "Continue the search" is offered
    }

    [Fact]
    public void A_data_file_that_is_open_for_a_moment_is_still_saved()
    {
        string file = Path.Combine(_box.Root, "settings.json");
        JsonStore.Save(file, new AppSettings { Theme = "dark" });
        var hold = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None);
        var free = new Thread(() => { Thread.Sleep(150); hold.Dispose(); }); // its own thread: the shared ones can start too late on a busy computer
        free.Start();
        JsonStore.Save(file, new AppSettings { Theme = "light" });
        free.Join();
        Assert.Equal("light", JsonStore.Load<AppSettings>(file)!.Theme);
    }

    [Fact]
    public void A_list_from_another_system_is_refused_with_a_reason()
    {
        _box.Write("a.txt", "x"); _box.Write("b.txt", "x");
        string list = Path.Combine(_box.Root, "x.onetokeep"), other = Path.DirectorySeparatorChar == '/' ? @"D:\Photos" : "/Volumes/Photos";
        var scan = _box.Scan();
        JsonStore.Save(list, new SavedList(new ScanResult { Roots = [scan.Roots[0] with { Path = other }], Folders = scan.Folders, Files = scan.Files, Hashes = scan.Hashes }, null));
        using var state = new AppState(Path.Combine(_box.Root, "app data"), _ => _box.Holding);
        Assert.Contains("was made on a", Assert.Throws<BusyException>(() => state.OpenList(list)).Message);
    }

    [Fact]
    public void A_list_from_a_newer_version_is_refused_with_a_reason()
    {
        _box.Write("a.txt", "x"); _box.Write("b.txt", "x");
        string list = Path.Combine(_box.Root, "x.onetokeep");
        JsonStore.Save(list, new SavedList(_box.Scan(), null));
        File.WriteAllText(list, File.ReadAllText(list).Replace("\"format\":1", "\"format\":2"));
        using var state = new AppState(Path.Combine(_box.Root, "app data"), _ => _box.Holding);
        Assert.Contains("newer version", Assert.Throws<BusyException>(() => state.OpenList(list)).Message);
    }
}
