using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using OneToKeep.App;
using OneToKeep.Core;

namespace OneToKeep.Tests;

/// <summary>Putting back and recovery when something else happened in the meantime: files moved by hand, new files with old names, exchanged drives, bad lists.</summary>
public sealed class RecoveryTests : IDisposable
{
    private readonly Sandbox _box = new();
    private sealed class Cut : Exception;
    public void Dispose() { JsonLines<MoveJournal.Line>.BeforeWrite = null; _box.Dispose(); }
    private MoveRun Run => _box.Journal.Runs[^1];
    private static void Choose(ReviewSession s, string folder, FolderChoice choice) => s.Decide(new Dictionary<int, string?>(), new Dictionary<int, FolderChoice?> { [s.FolderNumber(folder)] = choice });
    private string Log => Directory.GetFiles(Path.Combine(_box.Data, "moves")).Order().Last();
    private MoveRun Merge(string from, string to)
    {
        var s = _box.Session();
        Choose(s, _box.PathOf(from), new FolderChoice("both", "move:" + s.FolderNumber(_box.PathOf(to))));
        _box.Mover.Execute(_box.Mover.Plan(s), s);
        return Run;
    }
    private void Dups(params string[] folders) { foreach (string f in folders) _box.Write($@"{f}\dup {f}.txt", "x"); }

    [Fact]
    public void put_back_after_the_person_moved_the_file_back_by_hand()
    {
        Dups("a", "b", "c");
        _box.Write(@"a\IMG_1.jpg", "picture A");
        var first = Merge("a", "b");
        var second = Merge("b", "c");
        File.Move(_box.PathOf(@"c\IMG_1.jpg"), _box.PathOf(@"b\IMG_1.jpg")); // in File Explorer
        var one = _box.Mover.Restore(second);
        var two = _box.Mover.Restore(first);
        _box.Reopen();
        var three = _box.Mover.Restore(_box.Journal.Runs[0]);
        Assert.True(File.Exists(_box.PathOf(@"a\IMG_1.jpg")), $"second: {one.Problems.FirstOrDefault()?.Reason} | first: {two.Problems.FirstOrDefault()?.Reason} | after a restart: {three.Problems.FirstOrDefault()?.Reason}");
    }

    [Theory]
    [InlineData("deleted by hand")] [InlineData("emptied by the app")]
    public void put_back_never_takes_a_new_file_with_the_same_name(string how)
    {
        Dups("a", "b");
        _box.Write(@"a\IMG_1.jpg", "picture A");
        var first = Merge("a", "b");
        string there = _box.PathOf(@"b\IMG_1.jpg");
        if (how == "deleted by hand") File.Delete(there);
        else
        {
            _box.Write(@"d\IMG_1.jpg", "picture A");
            var s = _box.Session();
            Sandbox.Decide(s, (there, "r"));
            _box.Mover.Execute(_box.Mover.Plan(s), s);
            _box.Mover.Check(Run);
            Assert.Equal(1, _box.Mover.Delete(Run, Mover.ApprovalFor(Run)).Deleted);
        }
        File.WriteAllText(there, "a new picture from the camera");
        _box.Mover.Restore(first);
        Assert.True(File.Exists(there), "The new picture was moved to folder a: " + File.Exists(_box.PathOf(@"a\IMG_1.jpg")));
    }

    [Fact]
    public void undoing_a_large_merge_is_not_slowed_down_by_the_log()
    {
        const int many = 40000;
        string moves = Path.Combine(_box.Data, "moves");
        using (var w = new StreamWriter(Path.Combine(moves, "2026-01-01 00.00.00.jsonl")))
        {
            w.WriteLine("{\"kind\":\"run\",\"scanId\":\"s\",\"at\":\"2026-01-01T00:00:00Z\"}");
            for (int i = 1; i <= many; i++)
            {
                string data = $"\"n\":{i},\"file\":{i},\"from\":\"C:\\\\Photos\\\\Old\\\\IMG_{i}.jpg\",\"to\":\"C:\\\\Photos\\\\New\\\\IMG_{i}.jpg\",\"kept\":\"\",\"size\":1,\"what\":1,\"volume\":1,\"index\":{i},\"at\":\"2026-01-01T00:00:00Z\"";
                if (Path.DirectorySeparatorChar == '/') data = data.Replace("C:\\\\", "/").Replace("\\\\", "/");
                w.WriteLine("{\"kind\":\"moving\"," + data + "}"); w.WriteLine("{\"kind\":\"moved\"," + data + "}");
            }
        }
        _box.Reopen();
        var run = _box.Journal.Runs.Single();
        double all = double.MaxValue;
        for (int round = 0; round < 5; round++) // the best of five, because other tests keep the computer busy
        {
            var clock = Stopwatch.StartNew();
            _box.Mover.Restore(run, Enumerable.Range(0, 100).Select(i => 1 + i * 300).ToHashSet()); // none of these files exist, so this is only the looking
            all = Math.Min(all, clock.Elapsed.TotalSeconds * many / 100);
        }
        Assert.True(all < 10, $"Only looking at the log takes {all:0} seconds for {many} files.");
    }

    [Fact]
    public void a_drive_that_is_gone_stops_the_search_at_once()
    {
        for (int i = 0; i < 10; i++) _box.Write($@"usb\{i}.bin", "u" + i % 5);
        for (int i = 0; i < 3000; i++) _box.Write($@"big\{i}.bin", "b" + i % 5);
        const BindingFlags any = BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Public;
        var scanner = new Scanner(new ScanOptions { Roots = [_box.PathOf("usb"), _box.PathOf("big")] });
        var bySize = (System.Collections.IDictionary)typeof(Scanner).GetMethod("List", any)!.Invoke(scanner, [CancellationToken.None])!;
        var type = typeof(Scanner).GetNestedType("Candidate", BindingFlags.NonPublic)!;
        var list = (System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(type))!;
        foreach (System.Collections.IList l in bySize.Values) foreach (var c in l) { if (((string)type.GetField("Path")!.GetValue(c)!).Contains(Sandbox.Local(@"\usb\"))) type.GetField("Volume")!.SetValue(c, 77u); list.Add(c); }
        var work = Delegate.CreateDelegate(typeof(Action<,,>).MakeGenericType(type, typeof(byte[]), typeof(CancellationToken)), scanner, typeof(Scanner).GetMethod("ReadStart", any)!);
        Directory.Delete(_box.PathOf("usb"), true); // unplugged
        var e = Assert.Throws<TargetInvocationException>(() => typeof(Scanner).GetMethod("ForEachByDrive", any)!.Invoke(scanner, [list, work, CancellationToken.None]));
        Assert.IsType<PlaceGoneException>(e.InnerException);
        long done = (long)typeof(Scanner).GetField("_done", any)!.GetValue(scanner)!;
        Assert.True(done < 2500, $"{done} of 3000 files on the other drive were still read before the message came.");
    }

    [Fact]
    public void a_bad_list_does_not_take_the_place_of_the_good_one()
    {
        _box.Write("a.txt", "x"); _box.Write("b.txt", "x");
        string data = Path.Combine(_box.Root, "app data"), list = Path.Combine(_box.Root, "x.onetokeep"), good;
        using (var state = new AppState(data, _ => _box.Holding))
        {
            state.StartScan([_box.Files]);
            Assert.True(state.WaitUntilIdle(TimeSpan.FromSeconds(30)));
            good = state.Session!.Scan.Id;
            state.Decide(good, new Dictionary<int, string?> { [1] = "r" });
            var other = _box.Scan();
            JsonStore.Save(list, new SavedList(other, new SavedDecisions(other.Id, [], new() { [0] = null! })));
            Assert.ThrowsAny<Exception>(() => state.OpenList(list));
        }
        using var again = new AppState(data, _ => _box.Holding);
        Assert.Equal(good, again.Session?.Scan.Id);
    }

    [Fact]
    public void after_a_cut_the_new_number_of_a_file_on_fat_is_learned()
    {
        // On FAT and exFAT the number changes with the move. Here the log is given another number, as such a drive would.
        string keep = _box.Write(@"keep\p.jpg", "x"), extra = _box.Write(@"extra\p.jpg", "x");
        var s = _box.Session();
        Sandbox.Decide(s, (extra, "r"));
        JsonLines<MoveJournal.Line>.BeforeWrite = (_, line) => { if (System.Text.Encoding.UTF8.GetString(line).Contains("\"kind\":\"moved\"")) throw new Cut(); };
        Assert.Throws<Cut>(() => _box.Mover.Execute(_box.Mover.Plan(s), s));
        JsonLines<MoveJournal.Line>.BeforeWrite = null;
        File.WriteAllText(Log, File.ReadAllText(Log).Replace($"\"index\":{Run.Items.Single().Index},", "\"index\":4242,"));
        _box.Reopen();
        Assert.Equal(MoveState.Held, Run.Items.Single().State);
        for (int i = 0; i < 2; i++) { _box.Mover.Check(Run); _box.Mover.Delete(Run, Mover.ApprovalFor(Run)); }
        var end = _box.Mover.Delete(Run, Mover.ApprovalFor(Run));
        Assert.True(Run.Items.Single().State == MoveState.Deleted, "Never leaves the holding folder: " + end.Problems.FirstOrDefault()?.Reason);
        Assert.True(File.Exists(keep));
    }

    [Theory]
    [InlineData("plain")] [InlineData("unc")] [InlineData("junction")]
    public void an_interrupted_move_is_settled_however_the_place_is_reached(string how)
    {
        if (how == "unc" && !Directory.Exists(@"\\localhost\C$" + _box.Root[2..])) return; // this computer has no such share
        string link = Path.Combine(Path.GetDirectoryName(_box.Root)!, Path.GetFileName(_box.Root) + " link");
        if (how == "junction") Sandbox.Junction(link, _box.Root);
        try
        {
            _box.Write(@"keep\p.jpg", "x"); _box.Write(@"extra\p.jpg", "x");
            string root = how switch { "unc" => @"\\localhost\C$" + _box.Root[2..], "junction" => link, _ => _box.Root }, moves = Path.Combine(_box.Root, "m");
            var mover = new Mover(new MoveJournal(moves), _ => Path.Combine(root, PathTools.HoldingFolderName));
            var scan = new Scanner(new ScanOptions { Roots = [Path.Combine(root, "files")] }).Run();
            Assert.True(scan.Files.Count == 2, "Not found: " + string.Join("; ", scan.Problems));
            var s = new ReviewSession(scan, new SuggestionRules(), []);
            Sandbox.Decide(s, (root + Sandbox.Local(@"\files\extra\p.jpg"), "r"));
            JsonLines<MoveJournal.Line>.BeforeWrite = (_, line) => { if (System.Text.Encoding.UTF8.GetString(line).Contains("\"kind\":\"moved\"")) throw new Cut(); };
            Assert.Throws<Cut>(() => mover.Execute(mover.Plan(s), s));
            JsonLines<MoveJournal.Line>.BeforeWrite = null;
            Assert.Equal(MoveState.Held, new MoveJournal(moves).Runs.Single().Items.Single().State);
        }
        finally { if (how == "junction") Sandbox.RemoveJunction(link); }
    }

    [Fact]
    public void a_new_disk_with_the_same_files_does_not_leave_a_move_open_for_good()
    {
        _box.Write(@"keep\p.jpg", "x"); string extra = _box.Write(@"extra\p.jpg", "x");
        var s = _box.Session();
        Sandbox.Decide(s, (extra, "r"));
        JsonLines<MoveJournal.Line>.BeforeWrite = (_, line) => { if (System.Text.Encoding.UTF8.GetString(line).Contains("\"kind\":\"moved\"")) throw new Cut(); };
        Assert.Throws<Cut>(() => _box.Mover.Execute(_box.Mover.Plan(s), s));
        JsonLines<MoveJournal.Line>.BeforeWrite = null;
        File.WriteAllText(Log, File.ReadAllText(Log).Replace($"\"volume\":{Run.Items.Single().Volume},", "\"volume\":12345,")); // everything was copied to a new disk with the old letter
        _box.Reopen(); _box.Reopen();
        _box.Mover.Restore(Run);
        Assert.True(File.Exists(extra), $"State {Run.Items.Single().State}. The file is still in the holding folder, and nothing in the app can put it back.");
    }

#if !MAC
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool DefineDosDeviceW(uint flags, string name, string? target);

    [Fact]
    public void a_place_that_can_not_be_searched_keeps_the_list()
    {
        _box.Write("a.txt", "x"); _box.Write("b.txt", "x");
        string letter = "ZYXWVUTSRQ".Select(c => c + ":").First(d => !Directory.Exists(d + "\\"));
        Assert.True(DefineDosDeviceW(0, letter, _box.Files));
        try
        {
            using var state = new AppState(Path.Combine(_box.Root, "app data"), _ => _box.Holding);
            state.StartScan([_box.Files]);
            Assert.True(state.WaitUntilIdle(TimeSpan.FromSeconds(30)));
            string good = state.Session!.Scan.Id;
            state.Decide(good, new Dictionary<int, string?> { [1] = "r" });
            state.StartScan([letter + "\\"]); // the place exists, but Windows gives no volume details for it
            Assert.True(state.WaitUntilIdle(TimeSpan.FromSeconds(30)));
            Assert.True(state.Session.Files.Count == 2, $"The list is empty now. Problems: {string.Join("; ", state.Session.Scan.Problems)}");
        }
        finally { DefineDosDeviceW(2 | 4, letter, _box.Files); }
    }
#endif
}