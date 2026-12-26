using System.Text;
using OneToKeep.Core;

namespace OneToKeep.Tests;

public sealed class MoverTests : IDisposable
{
    private readonly Sandbox _box = new();
    public void Dispose() => _box.Dispose();

    private sealed class PowerCut : Exception;

    private (ReviewSession Session, string Keep, string Extra) Pair(string content = "the same contents")
    {
        string keep = _box.Write(@"keep\photo.jpg", content), extra = _box.Write(@"extra\photo.jpg", content);
        var s = _box.Session();
        Sandbox.Decide(s, (extra, "r"));
        return (s, keep, extra);
    }

    private MoveOutcome Move(ReviewSession s) => _box.Mover.Execute(_box.Mover.Plan(s), s);
    private MovedItem Only() => Assert.Single(_box.Journal.Runs.SelectMany(r => r.Items));
    private string LogFile => Directory.GetFiles(Path.Combine(_box.Data, "moves")).Single();

    /// <summary>Removes the last records, as if the power went off before they were written.</summary>
    private void ForgetLastLines(int n) { string f = LogFile; File.WriteAllLines(f, File.ReadAllLines(f).SkipLast(n)); }

    // ---- Dry run ----

    [Fact]
    public void Dry_run_changes_nothing()
    {
        var (s, _, extra) = Pair();
        var before = Directory.GetFileSystemEntries(_box.Root, "*", SearchOption.AllDirectories).Order().ToList();
        var plan = _box.Mover.Plan(s);
        Assert.Equal(extra, Assert.Single(plan.Moves).From);
        Assert.Equal(1, plan.Ready);
        Assert.Equal(before, Directory.GetFileSystemEntries(_box.Root, "*", SearchOption.AllDirectories).Order().ToList());
    }

    [Fact]
    public void Plan_contains_only_approved_files()
    {
        _box.Write("a.txt", "1"); _box.Write("b.txt", "1");
        Assert.Empty(_box.Mover.Plan(_box.Session()).Moves);
    }

    [Fact]
    public void An_old_plan_is_refused_after_decisions_change()
    {
        var (s, keep, extra) = Pair();
        var plan = _box.Mover.Plan(s);
        Sandbox.Decide(s, (extra, ""), (keep, "r"));
        Assert.Throws<InvalidOperationException>(() => _box.Mover.Execute(plan, s));
        Assert.True(File.Exists(keep) && File.Exists(extra));
    }

    // ---- Move and restore ----

    [Fact]
    public void Moves_and_restores_with_contents_and_dates_intact()
    {
        var (s, keep, extra) = Pair();
        var date = new DateTime(2011, 5, 6, 7, 8, 9, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(extra, date);
        var outcome = Move(s);
        Assert.Equal((1, 0), (outcome.Moved, outcome.Skipped));
        Assert.True(File.Exists(keep));
        Assert.False(File.Exists(extra));
        var item = Only();
        Assert.Equal("the same contents", File.ReadAllText(item.Held));
        Assert.StartsWith(_box.Holding, item.Held);
        Assert.Contains(extra, File.ReadAllText(Directory.GetFiles(_box.Holding, "What was moved.txt", SearchOption.AllDirectories).Single()));
        Assert.Contains(Sandbox.Id(s, extra), _box.Journal.GoneFrom(s.Scan.Id));

        _box.Reopen(); // restoring works after the app was closed
        var restored = _box.Mover.Restore(_box.Journal.Runs.Single());
        Assert.Equal((1, 0), (restored.Restored, restored.Renamed));
        Assert.Equal(date, File.GetLastWriteTimeUtc(extra));
        Assert.Empty(_box.Journal.GoneFrom(s.Scan.Id));
    }

    [Fact]
    public void Restore_makes_the_folder_again_when_it_was_removed()
    {
        var (s, _, extra) = Pair();
        Move(s);
        Directory.Delete(Path.GetDirectoryName(extra)!);
        Assert.Equal(1, _box.Mover.Restore(_box.Journal.Runs.Single()).Restored);
        Assert.True(File.Exists(extra));
    }

    [Fact]
    public void Read_only_files_and_long_paths_work_both_ways()
    {
        string deep = string.Join('\\', Enumerable.Repeat(new string('d', 60), 6)) + @"\photo.jpg";
        _box.Write("keep.jpg", "x");
        string extra = _box.Write(deep, "x");
        File.SetAttributes(PathTools.Long(extra), FileAttributes.ReadOnly);
        var s = _box.Session();
        Sandbox.Decide(s, (extra, "r"));
        Assert.Equal(1, Move(s).Moved);
        Assert.False(PathTools.FileExists(extra));
        Assert.Equal(1, _box.Mover.Restore(_box.Journal.Runs.Single()).Restored);
        Assert.True(File.GetAttributes(PathTools.Long(extra)).HasFlag(FileAttributes.ReadOnly));
    }

    [Fact]
    public void One_file_can_be_restored_from_a_larger_move()
    {
        _box.Write("k.txt", "x");
        string a = _box.Write("a.txt", "x"), b = _box.Write("b.txt", "x");
        var s = _box.Session();
        Sandbox.Decide(s, (a, "r"), (b, "r"));
        Assert.Equal(2, Move(s).Moved);
        var run = _box.Journal.Runs.Single();
        _box.Mover.Restore(run, [run.Items.Single(i => i.From == b).Number]);
        Assert.True(File.Exists(b));
        Assert.False(File.Exists(a));
    }

    // ---- The check right before each move ----

    [Fact]
    public void Nothing_moves_when_the_kept_copy_changed()
    {
        var (s, keep, extra) = Pair("version 1");
        var modified = File.GetLastWriteTimeUtc(keep);
        File.WriteAllText(keep, "version 2"); // same size and same date, so only the contents tell
        File.SetLastWriteTimeUtc(keep, modified);
        Assert.Equal((0, 1), (Move(s).Moved, _box.Journal.Runs.Single().Skipped.Count));
        Assert.True(File.Exists(extra));
    }

    [Fact]
    public void Nothing_moves_when_the_extra_copy_changed()
    {
        var (s, _, extra) = Pair("version 1");
        File.WriteAllText(extra, "version 3");
        Assert.Equal(0, Move(s).Moved);
        Assert.Equal("version 3", File.ReadAllText(extra));
    }

    [Fact]
    public void Nothing_moves_when_the_kept_copy_is_gone_or_locked()
    {
        var (s, keep, extra) = Pair();
        using (new FileStream(keep, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) Assert.Equal(0, Move(s).Moved);
        File.Delete(keep);
        Assert.Equal(0, _box.Mover.Plan(s).Ready);
        Assert.Equal(0, Move(s).Moved);
        Assert.True(File.Exists(extra));
    }

    [Fact]
    public void Another_kept_copy_is_used_when_the_first_is_gone()
    {
        string a = _box.Write("a.txt", "x"), b = _box.Write("b.txt", "x"), c = _box.Write("c.txt", "x");
        var s = _box.Session();
        Sandbox.Decide(s, (c, "r"));
        File.Delete(a);
        Assert.Equal(1, Move(s).Moved);
        Assert.Equal(b, Only().KeptCopy);
    }

    [Fact]
    public void Nothing_moves_when_the_kept_path_leads_to_the_same_file()
    {
        // After the scan, the folder of the kept copy is replaced by a link to the folder of the extra copy.
        var (s, keep, extra) = Pair();
        Directory.Delete(Path.GetDirectoryName(keep)!, recursive: true);
        Sandbox.Junction(Path.GetDirectoryName(keep)!, Path.GetDirectoryName(extra)!);
        Assert.True(File.Exists(keep));
        Assert.Equal(0, Move(s).Moved);
        Assert.True(File.Exists(extra));
        Sandbox.RemoveJunction(Path.GetDirectoryName(keep)!);
    }

    [Fact]
    public void Nothing_moves_when_the_extra_got_a_second_name()
    {
        var (s, _, extra) = Pair();
        _box.HardLink("second name.jpg", extra);
        Assert.Equal(0, Move(s).Moved);
        Assert.True(File.Exists(extra));
    }

#if !MAC // macOS can't lock a file for all programs. MacTests has the checks that take the place of this.
    [Fact]
    public void Both_copies_are_locked_at_the_moment_of_the_move()
    {
        var (s, keep, extra) = Pair();
        bool tried = false;
        _box.Mover.BeforeRename = _ =>
        {
            tried = true;
            Assert.ThrowsAny<IOException>(() => File.WriteAllText(keep, "changed"));
            Assert.ThrowsAny<IOException>(() => File.Delete(keep));
            // Even a program that is willing to share the file with everyone gets no access.
            foreach (var access in new[] { FileAccess.Read, FileAccess.Write })
                Assert.ThrowsAny<IOException>(() => new FileStream(extra, FileMode.Open, access, FileShare.ReadWrite | FileShare.Delete).Dispose());
        };
        Assert.Equal(1, Move(s).Moved);
        Assert.True(tried);
    }
#endif

    [Fact]
    public void Holding_folder_that_is_a_link_is_refused()
    {
        var (s, _, extra) = Pair();
        string elsewhere = Path.Combine(_box.Root, "elsewhere");
        Directory.CreateDirectory(elsewhere);
        Sandbox.Junction(_box.Holding, elsewhere);
        Assert.Equal(0, Move(s).Moved);
        Assert.True(File.Exists(extra));
        Sandbox.RemoveJunction(_box.Holding);
    }

    // ---- Name collisions ----

    [Fact]
    public void A_name_taken_in_the_holding_folder_is_never_overwritten()
    {
        var (s, _, extra) = Pair();
        string? taken = null;
        _box.Mover.BeforeRename = _ =>
        {
            // The worst moment: the name was free when checked and is taken just before the move.
            if (taken != null) return;
            taken = File.ReadAllLines(LogFileShared()).Select(l => System.Text.Json.JsonDocument.Parse(l).RootElement).Last(e => e.GetProperty("kind").GetString() == "moving").GetProperty("to").GetString()!;
            File.WriteAllText(taken, "someone else's file");
        };
        Assert.Equal(1, Move(s).Moved);
        Assert.Equal("someone else's file", File.ReadAllText(taken!));
        var item = _box.Journal.Runs.Single().Items.Single(i => i.State == MoveState.Held);
        Assert.EndsWith("photo (2).jpg", item.Held);
        Assert.Equal("the same contents", File.ReadAllText(item.Held));
        Assert.False(File.Exists(extra));
    }

    private string LogFileShared()
    {
        string copy = Path.Combine(_box.Root, "log copy.jsonl");
        using var from = new FileStream(LogFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var to = File.Create(copy);
        from.CopyTo(to);
        return copy;
    }

    [Fact]
    public void Restore_never_overwrites_a_new_file_at_the_old_place()
    {
        var (s, _, extra) = Pair();
        Move(s);
        File.WriteAllText(extra, "a new file");
        File.WriteAllText(_box.PathOf(@"extra\photo (restored).jpg"), "also taken");
        var r = _box.Mover.Restore(_box.Journal.Runs.Single());
        Assert.Equal((1, 1), (r.Restored, r.Renamed));
        Assert.Equal("a new file", File.ReadAllText(extra));
        Assert.Equal("also taken", File.ReadAllText(_box.PathOf(@"extra\photo (restored).jpg")));
        Assert.Equal("the same contents", File.ReadAllText(_box.PathOf(@"extra\photo (restored 2).jpg")));
        Assert.Contains(Sandbox.Id(s, extra), _box.Journal.GoneFrom(s.Scan.Id)); // it is not at its old path
    }

    [Fact]
    public void Two_moves_in_the_same_second_get_their_own_log_and_folder()
    {
        _box.Write("k.txt", "x");
        string a = _box.Write("a.txt", "x");
        var s = _box.Session();
        for (int i = 0; i < 3; i++)
        {
            Sandbox.Decide(s, (a, "r"));
            Assert.Equal(1, Move(s).Moved);
            Assert.Equal(1, _box.Mover.Restore(_box.Journal.Runs[^1]).Restored);
        }
        Assert.Equal(3, _box.Journal.Runs.Select(r => r.Id).Distinct().Count());
        _box.Reopen();
        Assert.Empty(_box.Journal.GoneFrom(s.Scan.Id));
    }

    [Fact]
    public void Numbered_names_stay_within_the_limit()
    {
        string name = PathTools.Numbered(Sandbox.Local(@"C:\x\") + new string('a', 251) + ".jpg", "2");
        Assert.Equal(255, PathTools.NameOf(name).Length);
        Assert.EndsWith(" (2).jpg", name);
        Assert.Equal(Sandbox.Local(@"C:\x\.hidden (2)").Length, PathTools.Numbered(Sandbox.Local(@"C:\x\.hidden"), "2").Length);
    }

    // ---- Interrupted moves ----

    [Fact]
    public void Power_cut_before_the_file_moved()
    {
        var (s, keep, extra) = Pair();
        _box.Mover.BeforeRename = _ => throw new PowerCut();
        Assert.Throws<PowerCut>(() => Move(s));
        Assert.True(File.Exists(extra) && File.Exists(keep));
        _box.Reopen();
        Assert.Equal(MoveState.NotMoved, Only().State);
        Assert.Empty(_box.Journal.GoneFrom(s.Scan.Id));
        Assert.Equal(1, Move(s).Moved); // and it can simply be done again
    }

    [Fact]
    public void Power_cut_after_the_file_moved()
    {
        var (s, _, extra) = Pair();
        Move(s);
        ForgetLastLines(1);
        File.AppendAllText(LogFile, "{\"kind\":\"mov"); // half a record
        _box.Reopen();
        Assert.Equal(MoveState.Held, Only().State);
        Assert.Contains(Sandbox.Id(s, extra), _box.Journal.GoneFrom(s.Scan.Id));
        Assert.Equal(1, _box.Mover.Restore(_box.Journal.Runs.Single()).Restored);
        Assert.True(File.Exists(extra));
    }

    [Fact]
    public void Power_cut_after_the_move_and_then_a_new_file_at_the_old_place()
    {
        var (s, _, extra) = Pair();
        Move(s);
        ForgetLastLines(1);
        File.WriteAllText(extra, "a new file");
        _box.Reopen();
        Assert.Equal(MoveState.Held, Only().State); // recognized by its identity on the disk
    }

    [Fact]
    public void Power_cut_during_restore()
    {
        var (s, _, extra) = Pair();
        Move(s);
        string held = Only().Held;
        _box.Mover.Restore(_box.Journal.Runs.Single());
        ForgetLastLines(1);
        _box.Reopen();
        Assert.Equal(MoveState.Restored, Only().State); // the file did get back

        ForgetLastLines(1);
        Directory.CreateDirectory(Path.GetDirectoryName(held)!); // the empty holding folder was tidied away
        File.Move(extra, held); // as if it had not got back yet
        _box.Reopen();
        Assert.Equal(MoveState.Held, Only().State);
        Assert.Equal(1, _box.Mover.Restore(_box.Journal.Runs.Single()).Restored);
        Assert.True(File.Exists(extra));
    }

    [Fact]
    public void A_held_file_someone_removed_is_reported_and_does_not_stop_the_rest()
    {
        _box.Write("k.txt", "x");
        string a = _box.Write("a.txt", "x"), b = _box.Write("b.txt", "x");
        var s = _box.Session();
        Sandbox.Decide(s, (a, "r"), (b, "r"));
        Move(s);
        File.Delete(_box.Journal.Runs.Single().Items.Single(i => i.From == a).Held);
        var r = _box.Mover.Restore(_box.Journal.Runs.Single());
        Assert.Equal((1, 1), (r.Restored, r.Problems.Count));
        Assert.True(File.Exists(b));
    }

    [Fact]
    public void Stop_ends_between_files()
    {
        for (int i = 0; i < 5; i++) { _box.Write($@"k\{i}.txt", "x" + i); _box.Write($@"x\{i}.txt", "x" + i); }
        var s = _box.Session();
        Sandbox.Decide(s, Enumerable.Range(0, 5).Select(i => (_box.PathOf($@"x\{i}.txt"), "r")).ToArray());
        using var stop = new CancellationTokenSource();
        _box.Mover.BeforeRename = _ => stop.Cancel();
        var r = _box.Mover.Execute(_box.Mover.Plan(s), s, null, stop.Token);
        Assert.Equal((1, true), (r.Moved, r.Stopped));
        Assert.Equal(4, Directory.GetFiles(_box.PathOf("x")).Length);
    }

    [Fact]
    public void Moving_stops_when_the_log_cannot_be_written()
    {
        var (s, _, extra) = Pair();
        var plan = _box.Mover.Plan(s);
        Directory.Delete(Path.Combine(_box.Data, "moves"));
        File.WriteAllText(Path.Combine(_box.Data, "moves"), "a file where the log folder should be");
        Assert.ThrowsAny<Exception>(() => _box.Mover.Execute(plan, s));
        Assert.True(File.Exists(extra));
    }

    // ---- Nothing is ever lost ----

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void Random_runs_never_lose_a_file(int seed)
    {
        var random = new Random(seed);
        for (int i = 0; i < 60; i++) _box.Write($@"f{random.Next(5)}\sub{random.Next(2)}\n{random.Next(40)}.txt", "content " + random.Next(12));
        var before = Sandbox.Contents(_box.Files);
        var s = _box.Session();
        for (int n = 0; n < 40; n++) s.Decide(Enumerable.Range(0, 8).Select(_ => random.Next(s.Scan.Files.Count)).Distinct().ToDictionary(i => i, _ => (string?)(random.Next(4) == 0 ? "k" : "r")));
        int cutAt = random.Next(3, 9), count = 0;
        _box.Mover.BeforeRename = _ => { if (++count == cutAt) throw new PowerCut(); };
        try { Move(s); } catch (PowerCut) { }
        _box.Reopen();
        s.SetGone(_box.Journal.GoneFrom(s.Scan.Id), new SuggestionRules());

        Assert.Equal(before, Sandbox.Contents(_box.Files, _box.Holding));                          // every file still exists
        Assert.Equal(before.Distinct(), Sandbox.Contents(_box.Files).Distinct());                  // one of each is still in place
        foreach (var run in _box.Journal.Runs) Assert.Empty(_box.Mover.Restore(run).Problems);
        Assert.Equal(before, Sandbox.Contents(_box.Files));                                        // and all of them come back
    }

    [Fact]
    public void Default_holding_folder_is_on_the_same_drive()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Assert.Equal(Path.Combine(home, PathTools.HoldingFolderName), Mover.DefaultHoldingRoot(Path.Combine(home, "Pictures", "a.jpg")));
#if !MAC
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        Assert.Equal(Path.GetPathRoot(windows) + PathTools.HoldingFolderName, Mover.DefaultHoldingRoot(Path.Combine(windows, "a.jpg")));
#endif
        Assert.NotEmpty(Encoding.UTF8.GetBytes(PathTools.HoldingFolderName));
    }
}
