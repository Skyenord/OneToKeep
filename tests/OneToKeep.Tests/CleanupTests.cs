using OneToKeep.Core;

namespace OneToKeep.Tests;

/// <summary>Merging folders, the check in the holding folder, empty folders, and deleting.</summary>
public sealed class CleanupTests : IDisposable
{
    private readonly Sandbox _box = new();
    public void Dispose() => _box.Dispose();

    private MoveRun Run => _box.Journal.Runs[^1];

    private (ReviewSession Session, string Keep, string Extra) Moved(string content = "the same contents")
    {
        string keep = _box.Write(@"keep\photo.jpg", content), extra = _box.Write(@"extra\photo.jpg", content);
        var s = _box.Session();
        Sandbox.Decide(s, (extra, "r"));
        Assert.Equal(1, _box.Mover.Execute(_box.Mover.Plan(s), s).Moved);
        return (s, keep, extra);
    }

    private DeleteOutcome Delete() => _box.Mover.Delete(Run, Mover.ApprovalFor(Run));
    private static void Choose(ReviewSession s, string folder, FolderChoice choice) =>
        s.Decide(new Dictionary<int, string?>(), new Dictionary<int, FolderChoice?> { [s.FolderNumber(folder)] = choice });

    // ---- Copies on two drives ----

    /// <summary>Two places that count as two drives.</summary>
    private ReviewSession TwoDrives()
    {
        var scan = new Scanner(new ScanOptions { Roots = [_box.PathOf("main"), _box.PathOf("other drive")] }).Run();
        scan.Roots[1] = scan.Roots[1] with { Volume = scan.Roots[0].Volume + 1 };
        return _box.Session(scan);
    }

    [Theory]
    [InlineData("main", "other drive")]
    [InlineData("other drive", "main")]
    public void A_copy_can_be_removed_from_either_drive_but_never_from_both(string from, string staysOn)
    {
        string gone = _box.Write(from + @"\photo.jpg", "the same contents"), kept = _box.Write(staysOn + @"\photo.jpg", "the same contents");
        var s = TwoDrives();
        Assert.DoesNotContain(Role.Extra, s.Roles); // nothing is suggested, and both can be chosen
        Sandbox.Decide(s, (gone, "r"));
        Assert.True(s.IsRemoved(Sandbox.Id(s, gone)));
        Assert.Single(Sandbox.Decide(s, (kept, "r")).LastCopy);
        Assert.Equal(1, _box.Mover.Execute(_box.Mover.Plan(s), s).Moved);
        Assert.Equal((1, 0, 0), (_box.Mover.Check(Run).Confirmed, Run.Items.Count(i => i.State == MoveState.Restored), _box.Mover.Check(Run).Waiting));
        Assert.Equal((false, true), (File.Exists(gone), File.Exists(kept)));
    }

    // ---- Check and delete ----

    [Fact]
    public void Checked_files_are_deleted_and_the_kept_copy_stays()
    {
        var (_, keep, extra) = Moved();
        var check = _box.Mover.Check(Run);
        Assert.Equal((1, 0, 0), (check.Confirmed, check.PutBack, check.Waiting));
        _box.Reopen(); // the check is remembered
        var r = Delete();
        Assert.Equal((1, 17L, 0), (r.Deleted, r.Bytes, r.Problems.Count));
        Assert.Equal("the same contents", File.ReadAllText(keep));
        Assert.False(File.Exists(extra) || Directory.Exists(_box.Holding)); // nothing is left behind
        _box.Reopen();
        Assert.Equal(MoveState.Deleted, Run.Items.Single().State);
    }

    [Fact]
    public void Nothing_is_left_behind_when_the_check_puts_every_file_back()
    {
        var (_, keep, extra) = Moved();
        File.WriteAllText(keep, "other contents now");
        Assert.Equal(1, _box.Mover.Check(Run).PutBack);
        Assert.Equal((true, false), (File.Exists(extra), Directory.Exists(_box.Holding)));
    }

    [Fact]
    public void Nothing_is_left_behind_when_a_move_fails()
    {
        string keep = _box.Write(@"keep\photo.jpg", "x"), extra = _box.Write(@"extra\photo.jpg", "x");
        var s = _box.Session();
        Sandbox.Decide(s, (extra, "r"));
        _box.Mover.BeforeRename = _ => Directory.Delete(Directory.GetDirectories(_box.Holding, "extra", SearchOption.AllDirectories).Single()); // the last folder is gone, so the rename fails, and the ones above it stay
        var plan = _box.Mover.Plan(s);
        Assert.Equal(0, _box.Mover.Execute(plan, s).Moved);
        Assert.False(Directory.Exists(_box.Holding));
        _box.Mover.BeforeRename = m => { foreach (string d in Directory.GetDirectories(_box.Holding, "extra", SearchOption.AllDirectories)) { Directory.Delete(d); File.WriteAllText(d, "in the way"); } };
        Assert.Equal(0, _box.Mover.Execute(_box.Mover.Plan(s), s).Moved);
        Assert.Equal("in the way", File.ReadAllText(Directory.GetFiles(_box.Holding, "extra", SearchOption.AllDirectories).Single())); // not made by the app, so it stays
        Assert.True(File.Exists(keep) && File.Exists(extra));
    }

    [Fact]
    public void Folders_that_were_missed_are_removed_at_the_next_start()
    {
        var (_, _, extra) = Moved();
        string folder = Path.Combine(_box.Holding, Run.Id), note = Path.Combine(folder, "What was moved.txt"), inside = Path.GetDirectoryName(Run.Items.Single().Held)!, text = File.ReadAllText(note);
        _box.Mover.Check(Run);
        Start(); // a file waits here, so nothing changes
        Assert.True(File.Exists(Run.Items.Single().Held) && File.Exists(note));
        Assert.Equal(1, Delete().Deleted);
        void Again() { Directory.CreateDirectory(inside); File.WriteAllText(note, text); } // as if the app was closed right after the last file
        Again();
        string own = Path.Combine(inside, "mine.txt");
        File.WriteAllText(own, "put here by the person");
        Start();
        Assert.True(File.Exists(own) && File.Exists(note));
        File.Delete(own);
        string other = Path.Combine(_box.Holding, "2020-01-01 00.00.00"); // not in the log
        Directory.CreateDirectory(other);
        Start();
        Assert.Equal((false, true), (Directory.Exists(folder), Directory.Exists(other)));
        Directory.Delete(other);
        Again();
        Start();
        Assert.Equal((false, false), (Directory.Exists(_box.Holding), File.Exists(extra)));

        void Start() { using var state = new OneToKeep.App.AppState(_box.Data, _ => _box.Holding); Assert.True(state.WaitUntilTidy(TimeSpan.FromSeconds(30))); }
    }

    [Fact]
    public void Nothing_is_deleted_without_a_check()
    {
        Moved();
        Assert.Equal(0, Delete().Deleted);
        Assert.True(File.Exists(Run.Items.Single().Held));
    }

    [Fact]
    public void Nothing_is_deleted_when_the_approval_is_for_another_list()
    {
        var (_, _, _) = Moved();
        string early = Mover.ApprovalFor(Run);
        _box.Mover.Check(Run);
        foreach (string wrong in new[] { early, "", "DELETE" }) Assert.Throws<InvalidOperationException>(() => _box.Mover.Delete(Run, wrong));
        Assert.True(File.Exists(Run.Items.Single().Held));
    }

    [Theory]
    [InlineData("gone")]
    [InlineData("changed")]
    public void A_file_without_an_identical_copy_goes_back(string what)
    {
        var (_, keep, extra) = Moved("version 1");
        var date = File.GetLastWriteTimeUtc(keep);
        if (what == "gone") File.Delete(keep); else { File.WriteAllText(keep, "version 2"); File.SetLastWriteTimeUtc(keep, date); }
        var check = _box.Mover.Check(Run);
        Assert.Equal((0, 1), (check.Confirmed, check.PutBack));
        Assert.Equal("version 1", File.ReadAllText(extra));
        Assert.Equal(0, Delete().Deleted);
    }

    [Theory]
    [InlineData("gone")]
    [InlineData("changed")]
    [InlineData("same file")]
    public void Nothing_is_deleted_when_the_kept_copy_changed_after_the_check(string what)
    {
        var (_, keep, extra) = Moved("version 1");
        _box.Mover.Check(Run);
        string held = Run.Items.Single().Held;
        if (what == "changed") File.WriteAllText(keep, "version 2"); else File.Delete(keep);
        if (what == "same file") Assert.ThrowsAny<IOException>(() => { _box.HardLink(@"keep\photo.jpg", held); using var _ = new FileStream(held, FileMode.Open, FileAccess.Read, FileShare.None); using var two = File.OpenRead(keep); });
        var r = Delete();
        Assert.Equal((0, 1), (r.Deleted, r.Problems.Count));
        Assert.Equal("version 1", File.ReadAllText(held));
        if (what == "same file") return;
        Assert.Equal(1, _box.Mover.Check(Run).PutBack); // it has to be checked again, and then it goes back
        Assert.Equal("version 1", File.ReadAllText(extra));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_change_that_keeps_the_date_and_size_is_noticed_before_deleting(bool keptCopy)
    {
        var (_, keep, _) = Moved("version 1");
        _box.Mover.Check(Run);
        string held = Run.Items.Single().Held, changed = keptCopy ? keep : held;
        var date = File.GetLastWriteTimeUtc(changed);
        File.WriteAllText(changed, "version 2");
        File.SetLastWriteTimeUtc(changed, date);
        _box.Reopen();
        var r = Delete();
        Assert.Equal((0, 1), (r.Deleted, r.Problems.Count));
        Assert.True(File.Exists(held) && File.Exists(keep));
    }

    [Fact]
    public void A_kept_copy_that_only_got_another_mark_is_compared_again_and_still_counts()
    {
        var (_, keep, _) = Moved();
        _box.Mover.Check(Run);
        File.SetAttributes(keep, FileAttributes.Hidden);
        Assert.Equal(1, Delete().Deleted);
        Assert.Equal("the same contents", File.ReadAllText(keep));
    }

    [Fact]
    public void Nothing_is_deleted_when_the_held_file_was_replaced()
    {
        Moved("version 1");
        _box.Mover.Check(Run);
        string held = Run.Items.Single().Held;
        File.Delete(held);
        File.WriteAllText(held, "something");
        Assert.Equal(0, Delete().Deleted);
        Assert.Equal("something", File.ReadAllText(held));
    }

    [Fact]
    public void Another_kept_copy_can_confirm_a_file()
    {
        var (_, keep, _) = Moved();
        string other = _box.Write("somewhere else.jpg", "the same contents");
        File.Delete(keep);
        Assert.Equal(1, _box.Mover.Check(Run, _ => [other]).Confirmed);
        Assert.Equal(1, Delete().Deleted);
        Assert.True(File.Exists(other));
    }

    [Fact]
    public void A_copy_in_the_holding_folder_never_counts()
    {
        var (_, keep, extra) = Moved();
        string inside = Path.Combine(_box.Holding, "copy.jpg");
        File.Move(keep, inside);
        Assert.Equal(1, _box.Mover.Check(Run, _ => [inside]).PutBack);
        Assert.True(File.Exists(extra));
    }

    [Fact]
    public void Read_only_files_can_be_deleted_after_the_check()
    {
        _box.Write("k.txt", "x");
        string a = _box.Write(@"x\a.txt", "x");
        File.SetAttributes(a, FileAttributes.ReadOnly);
        var s = _box.Session();
        Sandbox.Decide(s, (a, "r"));
        _box.Mover.Execute(_box.Mover.Plan(s), s);
        _box.Mover.Check(Run);
        Assert.Equal(1, Delete().Deleted);
    }

    [Fact]
    public void A_stopped_check_carries_on_where_it_was()
    {
        for (int i = 0; i < 4; i++) { _box.Write($@"k\{i}.txt", "x" + i); _box.Write($@"x\{i}.txt", "x" + i); }
        var s = _box.Session();
        Sandbox.Decide(s, Enumerable.Range(0, 4).Select(i => (_box.PathOf($@"x\{i}.txt"), "r")).ToArray());
        _box.Mover.Execute(_box.Mover.Plan(s), s);
        using var stop = new CancellationTokenSource();
        var first = _box.Mover.Check(Run, null, p => { if (p.Done == 2) stop.Cancel(); }, stop.Token);
        Assert.True(first.Stopped);
        Assert.Equal(4, first.Confirmed + _box.Mover.Check(Run).Confirmed);
    }

    [Fact]
    public void Power_cut_while_deleting_is_settled_from_the_disk()
    {
        Moved();
        _box.Mover.Check(Run);
        Delete();
        string log = Directory.GetFiles(Path.Combine(_box.Data, "moves")).Single();
        File.WriteAllLines(log, File.ReadAllLines(log).SkipLast(1)); // "deleting" was written, "deleted" was not
        _box.Reopen();
        Assert.Equal(MoveState.Deleted, Run.Items.Single().State);
    }

    // ---- Folders ----

    [Fact]
    public void Emptied_folders_go_away_and_come_back()
    {
        _box.Write(@"keep\a.txt", "x");
        string extra = _box.Write(@"old\deep\a.txt", "x");
        _box.Write(@"old\deep\Thumbs.db", "junk");
        Directory.CreateDirectory(_box.PathOf(@"old\deep\nothing in here"));
        _box.Write(@"busy\b.txt", "x");
        _box.Write(@"busy\only here.txt", "unique");
        var s = _box.Session();
        Sandbox.Decide(s, (extra, "r"), (_box.PathOf(@"busy\b.txt"), "r"));
        _box.Mover.Execute(_box.Mover.Plan(s), s);
        _box.Mover.Check(Run);
        Assert.Equal(3, _box.Mover.RemoveEmptyFolders(Run, [_box.Files]));
        Assert.False(Directory.Exists(_box.PathOf("old")));
        Assert.True(File.Exists(_box.PathOf(@"busy\only here.txt")));

        _box.Reopen();
        Assert.Empty(_box.Mover.Restore(Run).Problems);
        Assert.Equal("junk", File.ReadAllText(_box.PathOf(@"old\deep\Thumbs.db")));
        Assert.True(File.Exists(extra) && Directory.Exists(_box.PathOf(@"old\deep\nothing in here")));
        Assert.False(Directory.Exists(_box.Holding));
    }

    [Fact]
    public void A_scanned_location_is_never_removed()
    {
        string a = _box.Write("a.txt", "x");
        string other = Path.Combine(_box.Root, "other");
        Directory.CreateDirectory(other);
        File.WriteAllText(Path.Combine(other, "k.txt"), "x");
        var s = _box.Session(new Scanner(new ScanOptions { Roots = [_box.Files, other] }).Run());
        Sandbox.Decide(s, (a, "r"));
        _box.Mover.Execute(_box.Mover.Plan(s), s);
        Assert.Equal(0, _box.Mover.RemoveEmptyFolders(Run, s.Scan.Roots.Select(r => r.Path)));
        Assert.True(Directory.Exists(_box.Files));
    }

    // ---- Merging and new homes ----

    [Fact]
    public void Merging_moves_everything_that_stays_and_can_be_undone()
    {
        _box.Write(@"main\a.txt", "x");
        string dup = _box.Write(@"backup\a.txt", "x"), unique = _box.Write(@"backup\only.txt", "unique");
        _box.Write(@"main\only.txt", "a different file with the same name");
        var before = Sandbox.Contents(_box.Files);
        var s = _box.Session();
        Sandbox.Decide(s, (dup, "r"));
        Choose(s, _box.PathOf("backup"), new FolderChoice("merge", "move:" + s.FolderNumber(_box.PathOf("main"))));
        var plan = _box.Mover.Plan(s);
        Assert.Equal((2, 1), (plan.Ready, plan.Places));
        _box.Mover.Execute(plan, s);
        Assert.Equal("unique", File.ReadAllText(_box.PathOf(@"main\only (2).txt")));
        Assert.Equal("a different file with the same name", File.ReadAllText(_box.PathOf(@"main\only.txt")));
        _box.Mover.Check(Run);
        Assert.Equal(1, _box.Mover.RemoveEmptyFolders(Run, [_box.Files]));

        Assert.Empty(_box.Mover.Restore(Run).Problems);
        Assert.Equal("unique", File.ReadAllText(unique));
        Assert.Equal(before, Sandbox.Contents(_box.Files));
    }

    [Fact]
    public void A_copy_that_was_chosen_to_stay_does_not_move_with_its_folder()
    {
        foreach (string name in new[] { "leave", "last", "open" }) { _box.Write($@"old\{name}.jpg", name); _box.Write($@"main\{name}.jpg", name); }
        string only = _box.Write(@"old\only.jpg", "only here");
        var s = _box.Session();
        Sandbox.Decide(s, (_box.PathOf(@"old\leave.jpg"), "k"), (_box.PathOf(@"old\last.jpg"), "k"), (_box.PathOf(@"main\last.jpg"), "r"));
        Choose(s, _box.PathOf("old"), new FolderChoice("merge", "move:" + s.FolderNumber(_box.PathOf("main"))));
        var before = Sandbox.Contents(_box.Files);
        _box.Mover.Execute(_box.Mover.Plan(s), s);
        Assert.True(File.Exists(_box.PathOf(@"old\leave.jpg")));                                                  // its twin stays, so it was left alone
        Assert.False(File.Exists(_box.PathOf(@"old\last.jpg")) || File.Exists(only) || File.Exists(_box.PathOf(@"old\open.jpg"))); // nothing was said about the others, or they are the last copy
        Assert.Equal(before, Sandbox.Contents(_box.Files, _box.Holding));
    }

    [Fact]
    public void Putting_files_back_cancels_their_merge()
    {
        _box.Write(@"old\dup.jpg", "x"); _box.Write(@"main\dup.jpg", "x"); _box.Write(@"old\only.jpg", "only here"); _box.Write(@"other\only 2.jpg", "2");
        using var state = new OneToKeep.App.AppState(Path.Combine(_box.Root, "app data"), _ => _box.Holding);
        state.StartScan([_box.Files]);
        Assert.True(state.WaitUntilIdle(TimeSpan.FromSeconds(30)));
        var s = state.Current();
        int old = s.FolderNumber(_box.PathOf("old")), main = s.FolderNumber(_box.PathOf("main")), other = s.FolderNumber(_box.PathOf("other"));
        state.Decide(s.Scan.Id, new Dictionary<int, string?> { [Sandbox.Id(s, _box.PathOf(@"old\dup.jpg"))] = "r" }, new Dictionary<int, FolderChoice?> { [old] = new("merge", "move:" + main), [other] = new("merge", "move:" + main, "a note") });
        state.StartMove(state.MakePlan(s.Scan.Id).Id);
        Assert.True(state.WaitUntilIdle(TimeSpan.FromSeconds(30)));
        var run = state.Journal.Runs.Single();
        state.StartRestore(run.Id, run.Items.Where(i => i.From.Contains(Sandbox.Local(@"\old\"))).Select(i => i.Number).ToList());
        Assert.True(state.WaitUntilIdle(TimeSpan.FromSeconds(30)));
        Assert.Equal([other], s.Choices.Keys);
        Assert.DoesNotContain(state.MakePlan(s.Scan.Id).Moves, m => m.From.Contains(Sandbox.Local(@"\old\")));
        state.StartRestore(run.Id, null);
        Assert.True(state.WaitUntilIdle(TimeSpan.FromSeconds(30)));
        Assert.Equal(new FolderChoice(null, null, "a note"), s.Choices[other]);
    }

    [Fact]
    public void A_merge_follows_the_next_merge_and_a_chosen_home_wins()
    {
        _box.Write(@"one\a.txt", "x"); string b = _box.Write(@"two\b.txt", "x"); _box.Write(@"three\c.txt", "x"); _box.Write(@"home\d.txt", "x");
        _box.Write(@"one\u.txt", "u");
        var s = _box.Session();
        int one = s.FolderNumber(_box.PathOf("one")), two = s.FolderNumber(_box.PathOf("two")), three = s.FolderNumber(_box.PathOf("three")), home = s.FolderNumber(_box.PathOf("home"));
        Choose(s, _box.PathOf("one"), new FolderChoice("merge", "move:" + two));
        Choose(s, _box.PathOf("two"), new FolderChoice("merge", "move:" + three, null, new() { [Sandbox.Id(s, b)] = home }));
        Assert.Throws<ArgumentException>(() => Choose(s, _box.PathOf("three"), new FolderChoice("merge", "move:" + one))); // would go round in circles
        _box.Mover.Execute(_box.Mover.Plan(s), s);
        Assert.True(File.Exists(_box.PathOf(@"three\u.txt")) && File.Exists(_box.PathOf(@"three\a.txt")) && File.Exists(_box.PathOf(@"home\b.txt")));
    }

    [Fact]
    public void A_moved_file_is_still_known_and_still_confirms_its_extra()
    {
        string keep = _box.Write(@"inbox\a.txt", "x"), extra = _box.Write(@"extra\a.txt", "x");
        _box.Write(@"album\other.txt", "y"); _box.Write(@"extra\other.txt", "y");
        var s = _box.Session();
        Sandbox.Decide(s, (extra, "r"));
        int id = Sandbox.Id(s, keep);
        Choose(s, _box.PathOf("inbox"), new FolderChoice(Home: new() { [id] = s.FolderNumber(_box.PathOf("album")) }));
        _box.Mover.Execute(_box.Mover.Plan(s), s);
        _box.Reopen();
        var again = _box.Session(s.Scan);
        Assert.Equal(_box.PathOf(@"album\a.txt"), again.PathOf(id));
        Assert.Equal(1, _box.Mover.Check(Run).Confirmed);
        Assert.Equal(1, Delete().Deleted);
        Assert.Equal("x", File.ReadAllText(again.PathOf(id)));
    }

    [Fact]
    public void Files_without_a_copy_can_move_while_the_folder_stays()
    {
        _box.Write(@"a\dup.txt", "x"); _box.Write(@"b\dup.txt", "x"); _box.Write(@"a\single.txt", "s");
        var s = _box.Session();
        Choose(s, _box.PathOf("a"), new FolderChoice("both", "move:" + s.FolderNumber(_box.PathOf("b"))));
        _box.Mover.Execute(_box.Mover.Plan(s), s);
        Assert.True(File.Exists(_box.PathOf(@"b\single.txt")) && File.Exists(_box.PathOf(@"a\dup.txt")));
    }

    // ---- Quick clear ----

    [Fact]
    public void Quick_clear_offers_only_complete_copies()
    {
        for (int i = 0; i < 3; i++) { _box.Write($@"album\{i}.txt", "x" + i, DateTime.UnixEpoch); _box.Write($@"share\in\{i}.txt", "x" + i); _box.Write($@"partly\{i}.txt", "x" + i); }
        _box.Write(@"partly\only here.txt", "unique");
        _box.Write(@"share\Thumbs.db", "junk");
        var s = _box.Session();
        Assert.Equal(_box.PathOf("share"), s.FolderPath(Assert.Single(s.QuickFolders)));
    }

    // ---- Nothing is ever lost, also with everything together ----

    [Theory]
    [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(4)] [InlineData(5)] [InlineData(6)]
    public void Random_cleanups_keep_one_of_every_file(int seed)
    {
        var random = new Random(seed);
        for (int i = 0; i < 70; i++) _box.Write($@"f{random.Next(5)}\sub{random.Next(3)}\n{random.Next(40)}.txt", "content " + random.Next(18));
        var before = Sandbox.Contents(_box.Files);
        for (int round = 0; round < 3; round++)
        {
            var s = _box.Session();
            if (s.Files.Count == 0) break; // everything is tidy already
            for (int n = 0; n < 30; n++) s.Decide(Enumerable.Range(0, 6).Select(_ => random.Next(s.Files.Count)).Distinct().ToDictionary(i => i, _ => (string?)(random.Next(4) == 0 ? "k" : "r")));
            for (int n = 0; n < 6; n++)
            {
                int from = random.Next(s.Scan.Folders.Count), to = random.Next(s.Scan.Folders.Count);
                try { s.Decide(new Dictionary<int, string?>(), new Dictionary<int, FolderChoice?> { [from] = new(random.Next(2) == 0 ? "merge" : "both", "move:" + to, null, new() { [random.Next(s.Files.Count)] = to }) }); }
                catch (ArgumentException) { } // a circle or the same folder
            }
            _box.Mover.Execute(_box.Mover.Plan(s), s);
            _box.Reopen();
            _box.Mover.Check(Run);
            _box.Mover.RemoveEmptyFolders(Run, [_box.Files]);
            Assert.Equal(before.Distinct(), Sandbox.Contents(_box.Files).Distinct());
            if (random.Next(3) == 0) Assert.Empty(_box.Mover.Restore(Run).Problems); else Assert.Empty(Delete().Problems);
            Assert.Equal(before.Distinct(), Sandbox.Contents(_box.Files).Distinct());
        }
    }
}