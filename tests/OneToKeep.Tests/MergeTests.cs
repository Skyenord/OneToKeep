using OneToKeep.App;
using OneToKeep.Core;

namespace OneToKeep.Tests;

/// <summary>Merges and new places: files move only when that was chosen, and what was put back stays.</summary>
public sealed class MergeTests : IDisposable
{
    private readonly Sandbox _box = new();
    private readonly List<AppState> _open = [];
    public void Dispose() { foreach (var s in _open) s.Dispose(); _box.Dispose(); }
    private static readonly TimeSpan Long = TimeSpan.FromMinutes(5); // only against waiting forever; test computers can be very slow
    private string Data => Path.Combine(_box.Root, "app data");
    private AppState Open() { var s = new AppState(Data, _ => _box.Holding); _open.Add(s); return s; }
    private AppState Scanned() { var s = Open(); s.StartScan([_box.Files]); Assert.True(s.WaitUntilIdle(Long)); return s; }
    private int Folder(AppState s, string name) => s.Current().FolderNumber(_box.PathOf(name));
    private int Id(AppState s, string name) => Sandbox.Id(s.Current(), _box.PathOf(name));
    private static void Choose(AppState s, int folder, FolderChoice? choice, Dictionary<int, string?>? files = null) => s.Decide(s.Current().Scan.Id, files ?? [], new Dictionary<int, FolderChoice?> { [folder] = choice });
    private static void Move(AppState s) { s.StartMove(s.MakePlan(s.Current().Scan.Id).Id); Assert.True(s.WaitUntilIdle(Long)); }
    private static void PutBack(AppState s, MoveRun run, params int[] numbers) { s.StartRestore(run.Id, numbers.Length > 0 ? numbers : null); Assert.True(s.WaitUntilIdle(Long)); }
    private static List<string> Planned(AppState s) => s.MakePlan(s.Current().Scan.Id).Moves.Where(m => m.Kind == MoveKind.Place).Select(m => m.From + " > " + m.To).ToList();
    private static string Text(object status) => System.Text.Json.JsonSerializer.Serialize(status);

    /// <summary>old: one copy and two files that exist nowhere else. main: the twin.</summary>
    private void OldAndMain()
    {
        _box.Write(@"old\dup.jpg", "x"); _box.Write(@"main\dup.jpg", "x");
        _box.Write(@"old\only 1.jpg", "one"); _box.Write(@"old\only 2.jpg", "two");
    }

    [Theory]
    [InlineData("merge")]
    [InlineData(null)] // "Move them to ..." under "No exact copy"
    [InlineData("both")]
    public void Files_put_back_do_not_move_again(string? outcome)
    {
        OldAndMain();
        var s = Scanned();
        Choose(s, Folder(s, "old"), new FolderChoice(outcome, "move:" + Folder(s, "main")));
        Move(s);
        PutBack(s, s.Journal.Runs.Single());
        Assert.True(File.Exists(_box.PathOf(@"old\only 1.jpg")));
        Assert.Empty(Planned(s));
    }

    [Fact]
    public void Files_that_are_back_stay_when_the_app_is_killed_halfway()
    {
        OldAndMain();
        for (int i = 0; i < 400; i++) _box.Write($@"old\many {i:000}.jpg", "many " + i);
        var s = Scanned();
        Choose(s, Folder(s, "old"), new FolderChoice("merge", "move:" + Folder(s, "main")));
        Move(s);
        // What is on the disk when the app is killed after the first files are back: the log and the decisions of that moment.
        string image = Path.Combine(_box.Root, "app data when killed"), log = Directory.GetFiles(Path.Combine(Data, "moves")).Single();
        Directory.CreateDirectory(Path.Combine(image, "moves"));
        void Take(string file, string to) { using var from = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); using var copy = File.Create(Path.Combine(image, to)); from.CopyTo(copy); }
        s.StartRestore(s.Journal.Runs.Single().Id, null);
        Assert.True(SpinWait.SpinUntil(() => Directory.Exists(_box.PathOf("old")) && Directory.EnumerateFiles(_box.PathOf("old")).Skip(20).Any(), Long));
        Take(log, Path.Combine("moves", Path.GetFileName(log)));
        Take(Path.Combine(Data, "decisions.json"), "decisions.json");
        Take(Path.Combine(Data, "scan.json"), "scan.json");
        Assert.True(s.WaitUntilIdle(Long));

        using var again = new AppState(image, _ => _box.Holding);
        var items = again.Journal.Runs.Single().Items;
        Assert.Contains(items, i => i.State == MoveState.Held); // it really was in the middle
        var back = items.Where(i => i.State == MoveState.Restored).Select(i => i.From).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.True(back.Count >= 20);
        int moveAgain = again.MakePlan(again.Current().Scan.Id).Moves.Count(m => back.Contains(m.From));
        Assert.True(moveAgain == 0, $"{moveAgain} of {back.Count} files that were put back would move again");
    }

    [Fact]
    public void Putting_back_can_be_tried_again_when_saving_failed()
    {
        OldAndMain();
        var s = Scanned();
        Choose(s, Folder(s, "old"), new FolderChoice("merge", "move:" + Folder(s, "main")));
        Move(s);
        using (new FileStream(Path.Combine(Data, "decisions.json"), FileMode.Open, FileAccess.Read, FileShare.None))
            PutBack(s, s.Journal.Runs.Single());
        string said = Text(s.MoveStatus());
        PutBack(s, s.Journal.Runs.Single()); // the person tries again
        Assert.True(File.Exists(_box.PathOf(@"old\only 1.jpg")), said);
        Assert.True(Planned(s).Count == 0, said + "\n" + string.Join('\n', Planned(s)));
    }

    [Fact]
    public void Putting_back_one_file_and_then_the_rest_leaves_nothing_planned()
    {
        OldAndMain();
        var s = Scanned();
        Choose(s, Folder(s, "old"), new FolderChoice("merge", "move:" + Folder(s, "main")));
        Move(s);
        var run = s.Journal.Runs.Single();
        PutBack(s, run, run.Items.First(i => i.Kind == MoveKind.Place).Number);
        Assert.Empty(Planned(s));
        PutBack(s, run);
        Assert.Empty(Planned(s));
        Assert.True(File.Exists(_box.PathOf(@"old\only 2.jpg")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // something else has the old name now
    public void A_file_with_a_chosen_home_that_was_put_back_stays(bool nameTaken)
    {
        _box.Write(@"inbox\a.jpg", "x"); _box.Write(@"spare\a.jpg", "x"); _box.Write(@"album\b.jpg", "y"); _box.Write(@"spare\b.jpg", "y");
        var s = Scanned();
        Choose(s, Folder(s, "inbox"), new FolderChoice(Home: new() { [Id(s, @"inbox\a.jpg")] = Folder(s, "album") }));
        Move(s);
        Assert.True(File.Exists(_box.PathOf(@"album\a.jpg")));
        if (nameTaken) _box.Write(@"inbox\a.jpg", "a new picture");
        PutBack(s, s.Journal.Runs.Single());
        Assert.Empty(Planned(s));
    }

    [Theory]
    [InlineData(true)]  // one other file is put back
    [InlineData(false)] // the person clears the merge
    public void A_file_that_moved_on_is_not_pulled_back_to_an_earlier_home(bool putBack)
    {
        _box.Write(@"inbox\a.jpg", "x"); _box.Write(@"spare\a.jpg", "x");
        _box.Write(@"album\b.jpg", "y"); _box.Write(@"spare\b.jpg", "y"); _box.Write(@"album\only.jpg", "only here");
        _box.Write(@"best\c.jpg", "z"); _box.Write(@"spare\c.jpg", "z");
        var s = Scanned();
        Choose(s, Folder(s, "inbox"), new FolderChoice(Home: new() { [Id(s, @"inbox\a.jpg")] = Folder(s, "album") }));
        Move(s);
        Choose(s, Folder(s, "album"), new FolderChoice("merge", "move:" + Folder(s, "best")));
        Move(s);
        Assert.True(File.Exists(_box.PathOf(@"best\a.jpg")));
        var run = s.Journal.Runs[^1];
        if (putBack) PutBack(s, run, run.Items.Single(i => i.From.EndsWith("only.jpg")).Number); else Choose(s, Folder(s, "album"), null);
        Assert.Empty(Planned(s)); // nobody asked for a.jpg to leave "best"
    }

    [Fact]
    public void A_copy_chosen_to_stay_stays_after_it_was_trimmed()
    {
        byte[] video = TrimTests.Video();
        string stay = _box.Write(@"old\v.mov", video); _box.Write(@"main\v.mov", video);
        var s = Scanned();
        int id = Id(s, @"old\v.mov");
        s.Decide(s.Current().Scan.Id, new Dictionary<int, string?> { [id] = "k" }, new Dictionary<int, FolderChoice?> { [Folder(s, "old")] = new("merge", "move:" + Folder(s, "main")) }, new Dictionary<int, TrimChoice?> { [s.Current().Files[id].Group] = new(3, 6) });
        Move(s);
        Assert.True(File.Exists(stay) && new FileInfo(stay).Length < video.Length, Text(s.MoveStatus()));
        Assert.Empty(Planned(s));
    }

    [Fact]
    public void A_merge_ends_when_only_copies_that_stay_are_left()
    {
        OldAndMain();
        var s = Scanned();
        int old = Folder(s, "old");
        Choose(s, old, new FolderChoice("merge", "move:" + Folder(s, "main"), "a note"), new() { [Id(s, @"old\dup.jpg")] = "k" });
        using (new FileStream(_box.PathOf(@"old\only 1.jpg"), FileMode.Open, FileAccess.Read, FileShare.Read)) Move(s);
        Assert.True(s.Current().Choices[old].IsMerge); // one file was in use, so there is still something to do
        Assert.Single(Planned(s));
        Move(s);
        Assert.Equal(new FolderChoice(null, null, "a note"), s.Current().Choices[old]);
        Assert.True(File.Exists(_box.PathOf(@"old\dup.jpg")));
    }

    [Fact]
    public void Removing_from_one_folder_leaves_the_merge_of_another_waiting()
    {
        OldAndMain();
        _box.Write(@"extra\dup 2.jpg", "x");
        var s = Scanned();
        int old = Folder(s, "old");
        Choose(s, old, new FolderChoice("merge", "move:" + Folder(s, "main")), new() { [Id(s, @"extra\dup 2.jpg")] = "r" });
        s.StartMove(s.MakePlan(s.Current().Scan.Id, new HashSet<int> { Folder(s, "extra") }).Id);
        Assert.True(s.WaitUntilIdle(Long));
        Assert.True(s.Current().Choices[old].IsMerge);
        Assert.Equal(3, Planned(s).Count);
    }

    [Fact]
    public void The_plan_shows_the_names_that_files_really_get()
    {
        _box.Write(@"old\a.jpg", "old a"); _box.Write(@"older\a.jpg", "older a"); _box.Write(@"main\a.jpg", "main a");
        _box.Write(@"old\b.jpg", "old b"); _box.Write(@"main\b.jpg", "x"); _box.Write(@"spare\b.jpg", "x");
        var s = Scanned();
        int main = Folder(s, "main");
        Choose(s, Folder(s, "old"), new FolderChoice("merge", "move:" + main), new() { [Id(s, @"main\b.jpg")] = "r" });
        Choose(s, s.Current().FolderNumber(_box.PathOf("older")), new FolderChoice("merge", "move:" + main));
        var places = s.MakePlan(s.Current().Scan.Id).Moves.Where(m => m.Kind == MoveKind.Place).ToList();
        Assert.Contains(places, m => m.To == _box.PathOf(@"main\b.jpg")); // the extra copy with that name leaves first
        var expected = places.ToDictionary(m => m.To, m => File.ReadAllText(m.From));
        Move(s);
        Assert.Equal(3, expected.Count);
        Assert.All(expected, e => Assert.Equal(e.Value, File.ReadAllText(e.Key)));
        Assert.Equal("main a", File.ReadAllText(_box.PathOf(@"main\a.jpg")));
    }

    [Fact]
    public void The_number_of_files_in_a_folder_follows_every_move()
    {
        OldAndMain();
        _box.Write(@"old\dup 2.jpg", "x");
        var s = Scanned();
        var scan = s.Current().Scan;
        void Right(params string[] names)
        {
            var changes = s.Journal.FolderChanges(scan.Id);
            foreach (string name in names)
            {
                var folder = scan.Folders.Single(f => f.Path == _box.PathOf(name));
                Assert.Equal(Directory.Exists(folder.Path) ? Directory.GetFiles(folder.Path).Length : 0, folder.FileCount + changes.GetValueOrDefault(folder.Path));
            }
        }
        Right("old", "main");
        Choose(s, Folder(s, "old"), new FolderChoice("merge", "move:" + Folder(s, "main")), new() { [Id(s, @"old\dup 2.jpg")] = "r" });
        Move(s);
        Right("old", "main");
        var run = s.Journal.Runs.Single();
        PutBack(s, run, run.Items.First(i => i.Kind == MoveKind.Place).Number);
        Right("old", "main");
        PutBack(s, run);
        Right("old", "main");
    }

    [Theory]
    [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(4)] [InlineData(5)] [InlineData(6)]
    public void Random_merges_keep_every_file_and_leave_k_copies(int seed)
    {
        var r = new Random(seed);
        string[] names = ["a", "b", "c", "d", "e"];
        foreach (string f in names) { _box.Write($@"{f}\only {f}.txt", "only " + f + seed); _box.Write($@"{f}\same.txt", "same name " + f); }
        for (int i = 0; i < 25; i++) foreach (string f in names.OrderBy(_ => r.Next()).Take(r.Next(2, 5))) _box.Write($@"{f}\{(r.Next(3) == 0 ? "same " : "")}{i}.txt", "content " + i);
        var s = Scanned();
        var all = Sandbox.Contents(_box.Files).Distinct().ToList();
        for (int round = 0; round < 6; round++)
        {
            var session = s.Current();
            var files = Enumerable.Range(0, session.Files.Count).Where(i => !session.Gone.Contains(i) && r.Next(2) == 0).ToDictionary(i => i, _ => (string?)(r.Next(2) == 0 ? "k" : "r"));
            s.Decide(session.Scan.Id, files);
            foreach (string f in names) try { Choose(s, Folder(s, f), r.Next(3) == 0 ? null : new FolderChoice("merge", "move:" + Folder(s, names[r.Next(5)]))); } catch (ArgumentException) { }
            var leave = Enumerable.Range(0, session.Files.Count).Where(i => !session.Gone.Contains(i) && session.StaysInMerge(i)).Select(session.PathOf).ToList();
            var plan = s.MakePlan(session.Scan.Id);
            Assert.Empty(plan.Moves.Select(m => m.From).Intersect(leave));
            Move(s);
            Assert.All(leave, p => Assert.True(File.Exists(p), p));
            Assert.Equal(all, Sandbox.Contents(_box.Files).Distinct().ToList()); // every content still outside the holding folder
            if (r.Next(2) == 0)
            {
                var run = s.Journal.Runs[r.Next(s.Journal.Runs.Count)];
                PutBack(s, run);
                Assert.Equal(all, Sandbox.Contents(_box.Files).Distinct().ToList());
            }
        }
    }
}
