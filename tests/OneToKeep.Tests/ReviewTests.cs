using OneToKeep.Core;

namespace OneToKeep.Tests;

public sealed class SuggestionTests
{
    private static readonly DateTime Day = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static Dictionary<int, Role> Suggest(SuggestionRules rules, params (int, string, string, uint, DateTime, int)[] copies) =>
        new Suggester(rules with { PreferredFolders = rules.PreferredFolders.Select(Sandbox.Local).ToList() }).Suggest(copies.Select(c => (c.Item1, Sandbox.Local(c.Item2), c.Item3, c.Item4, c.Item5, c.Item6)).ToList());

    [Fact]
    public void Preferred_folders_win_in_the_order_given()
    {
        var rules = new SuggestionRules { PreferredFolders = [@"C:\Best", @"C:\Good"] };
        var r = Suggest(rules, (0, @"C:\Other", "a", 1, Day, 1), (1, @"C:\Good\x", "a", 1, Day, 1), (2, @"C:\Best", "a", 1, Day.AddYears(1), 1));
        Assert.Equal((Role.Extra, Role.Extra, Role.Keep), (r[0], r[1], r[2]));
    }

    [Fact]
    public void Temporary_words_match_whole_words_only()
    {
        var rules = new SuggestionRules { TemporaryWords = ["copy"] };
        var r = Suggest(rules, (0, @"C:\Copy of photos", "a", 1, Day, 1), (1, @"C:\Copyright", "a", 1, Day.AddYears(1), 1));
        Assert.Equal(Role.Keep, r[1]);
        Assert.Equal(Role.Extra, r[0]);
    }

    [Fact]
    public void Another_drive_is_a_backup_unless_switched_off()
    {
        (int, string, string, uint, DateTime, int)[] copies = [(0, @"C:\a", "a", 1, Day, 1), (1, @"X:\a", "a", 2, Day, 1), (2, @"X:\b", "a", 2, Day.AddDays(1), 1)];
        var on = Suggest(new SuggestionRules(), copies);
        Assert.Equal((Role.Keep, Role.LeaveAlone, Role.Extra), (on[0], on[1], on[2]));
        var off = Suggest(new SuggestionRules { OtherDrivesAreBackups = false }, copies);
        Assert.Equal((Role.Keep, Role.Extra, Role.Extra), (off[0], off[1], off[2]));
    }

    [Fact]
    public void Names_that_look_like_copies_are_extras()
    {
        var r = Suggest(new SuggestionRules(), (0, @"C:\a", "photo (1).jpg", 1, Day, 1), (1, @"C:\a", "photo.jpg", 1, Day.AddDays(3), 1), (2, @"C:\a", "photo - Copy.jpg", 1, Day, 1));
        Assert.Equal(Role.Keep, r[1]);
    }

    [Fact]
    public void A_folder_with_a_name_wins_over_a_camera_folder()
    {
        var r = Suggest(new SuggestionRules(), (0, @"C:\Pictures\101MSDCF", "a", 1, Day, 1), (1, @"C:\Pictures\Wedding", "a", 1, Day.AddDays(5), 1));
        Assert.Equal((Role.Extra, Role.Keep), (r[0], r[1]));
        // Filed under a year, a camera folder is a place like any other.
        r = Suggest(new SuggestionRules(), (0, @"C:\Pictures\2020\101MSDCF", "a", 1, Day.AddMonths(3), 1), (1, @"C:\Desktop things", "a", 1, Day.AddMonths(4), 1));
        Assert.Equal(Role.Keep, r[0]);
    }

    [Fact]
    public void Files_with_several_names_are_never_extras()
    {
        var r = Suggest(new SuggestionRules { PreferredFolders = [@"C:\Best"] }, (0, @"C:\Best", "a", 1, Day, 1), (1, @"C:\x", "a", 1, Day, 2));
        Assert.Equal(Role.LeaveAlone, r[1]);
    }

    [Fact]
    public void Always_exactly_one_keep_whatever_the_order()
    {
        var random = new Random(5);
        for (int n = 0; n < 200; n++)
        {
            var copies = Enumerable.Range(0, random.Next(1, 7)).Select(i => (i, $@"C:\f{random.Next(3)}\temp{random.Next(2)}", $"n{random.Next(3)}{i}", (uint)random.Next(1, 3), Day.AddDays(random.Next(3)), random.Next(1, 3))).ToArray();
            var a = Suggest(new SuggestionRules(), copies);
            var b = Suggest(new SuggestionRules(), copies.OrderBy(_ => random.Next()).ToArray());
            Assert.Single(a.Values, Role.Keep);
            Assert.Equal(a.OrderBy(x => x.Key), b.OrderBy(x => x.Key));
        }
    }
}

/// <summary>A folder that is only a copy goes as a whole.</summary>
public sealed class FolderFirstTests : IDisposable
{
    private readonly Sandbox _box = new();
    public void Dispose() => _box.Dispose();

    private static readonly DateTime Day = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static Role RoleOf(ReviewSession s, string path) => s.Roles[Sandbox.Id(s, path)];

    /// <summary>The same files in two folders. Which one is older changes from file to file.</summary>
    private void Twins(string a, string b, int files, int olderInB)
    {
        for (int i = 0; i < files; i++)
        {
            _box.Write($@"{a}\{i}.jpg", "photo " + i, i < olderInB ? Day.AddDays(1) : Day);
            _box.Write($@"{b}\{i}.jpg", "photo " + i, i < olderInB ? Day : Day.AddDays(1));
        }
    }

    [Fact]
    public void Of_two_twin_folders_one_goes_and_one_stays_complete()
    {
        Twins("Album", "Old disk", 9, 4);
        var s = _box.Session();
        Assert.All(Enumerable.Range(0, 9), i => Assert.Equal((Role.Keep, Role.Extra), (RoleOf(s, _box.PathOf($@"Album\{i}.jpg")), RoleOf(s, _box.PathOf($@"Old disk\{i}.jpg")))));
        Assert.Equal(_box.PathOf("Old disk"), s.FolderPath(Assert.Single(s.QuickFolders)));
        Assert.Equal("folder", s.Reasons[Sandbox.Id(s, _box.PathOf(@"Album\0.jpg"))]);
    }

    [Fact]
    public void Subfolders_go_together_with_their_folder()
    {
        Twins(@"Album\one", @"Album - Copy\one", 4, 2); Twins(@"Album\two", @"Album - Copy\two", 0, 0);
        for (int i = 0; i < 4; i++) { _box.Write($@"Album\two\{i}.jpg", "other " + i, Day.AddDays(i % 2)); _box.Write($@"Album - Copy\two\{i}.jpg", "other " + i, Day.AddDays(1 - i % 2)); }
        var s = _box.Session();
        Assert.Equal(_box.PathOf("Album - Copy"), s.FolderPath(Assert.Single(s.QuickFolders)));
    }

    [Fact]
    public void A_folder_with_one_file_that_exists_nowhere_else_is_not_suggested_as_a_whole()
    {
        Twins("Album", "Old disk", 6, 2);
        _box.Write(@"Old disk\only here.jpg", "the only one");
        var s = _box.Session();
        Assert.DoesNotContain(s.QuickFolders, f => s.FolderPath(f) == _box.PathOf("Old disk"));
    }

    [Fact]
    public void A_folder_to_keep_is_never_the_one_that_goes()
    {
        Twins("Album", "Old disk", 9, 2);
        var scan = _box.Scan();
        var s = new ReviewSession(scan, new SuggestionRules { TemporaryWords = [], PreferredFolders = [_box.PathOf("Old disk")] }, []);
        Assert.Equal(_box.PathOf("Album"), s.FolderPath(Assert.Single(s.QuickFolders)));
    }

    [Fact]
    public void A_file_with_several_names_holds_its_folder_back()
    {
        Twins("Album", "Old disk", 4, 1);
        _box.HardLink(@"zz\second name.jpg", _box.PathOf(@"Old disk\2.jpg"));
        var s = _box.Session();
        Assert.DoesNotContain(s.QuickFolders, f => s.FolderPath(f) == _box.PathOf("Old disk"));
        Assert.NotEqual(Role.Extra, RoleOf(s, _box.PathOf(@"Old disk\2.jpg")));
    }

    [Fact]
    public void Three_copies_of_a_folder_leave_one_that_is_complete()
    {
        for (int i = 0; i < 9; i++) foreach (var (folder, n) in new[] { ("a", 0), ("b", 1), ("c", 2) }) _box.Write($@"{folder}\{i}.jpg", "photo " + i, Day.AddDays((i + n) % 3));
        var s = _box.Session();
        var kept = Enumerable.Range(0, s.Files.Count).Where(i => s.Roles[i] == Role.Keep).Select(i => s.Files[i].Folder).Distinct();
        Assert.Single(kept);
        Assert.Equal(2, s.QuickFolders.Count);
    }

    [Fact]
    public void An_album_chosen_from_a_camera_folder_stays()
    {
        for (int i = 0; i < 12; i++) _box.Write($@"DCIM\101MSDCF\{i}.jpg", "photo " + i, Day);
        for (int i = 0; i < 5; i++) _box.Write($@"Wedding\{i}.jpg", "photo " + i, Day.AddDays(1));
        var s = _box.Session();
        Assert.All(Enumerable.Range(0, 5), i => Assert.Equal(Role.Keep, RoleOf(s, _box.PathOf($@"Wedding\{i}.jpg"))));
        Assert.Empty(s.QuickFolders);
    }

    [Fact]
    public void An_album_with_pictures_from_many_places_is_not_a_copy_of_them()
    {
        for (int i = 0; i < 9; i++)
        {
            _box.Write($@"Best of\{i}.jpg", "photo " + i, i < 6 ? Day.AddDays(1) : Day);
            _box.Write($@"Trip {i}\{i}.jpg", "photo " + i, i < 6 ? Day : Day.AddDays(1));
        }
        Assert.DoesNotContain(_box.Session() is var s ? s.QuickFolders : [], f => s.FolderPath(f) == _box.PathOf("Best of"));
    }

    [Fact]
    public void A_folder_that_received_a_file_without_a_copy_is_not_whole_any_more()
    {
        Twins("Album", "Old disk", 5, 1);
        var scan = _box.Scan();
        Assert.Single(new ReviewSession(scan, new SuggestionRules { TemporaryWords = [] }, []).QuickFolders);
        Assert.DoesNotContain(new ReviewSession(scan, new SuggestionRules { TemporaryWords = [] }, [], grown: [_box.PathOf("Old disk")]) is var s ? s.QuickFolders : [], f => s.FolderPath(f) == _box.PathOf("Old disk"));
    }

    [Fact]
    public void A_list_opens_while_a_drive_is_unplugged()
    {
        char letter = "ZYXWVUTSRQPONMLKJIHGFEB".First(c => !DriveInfo.GetDrives().Any(d => d.Name[0] == c));
        var scan = new ScanResult
        {
            Roots = [new ScanRoot(Sandbox.Local($@"{letter}:\Photos"), 7, $"{letter}:")], Folders = [new ScanFolder(Sandbox.Local($@"{letter}:\Photos\a"), 0, 1), new ScanFolder(Sandbox.Local($@"{letter}:\Photos\b"), 0, 1)],
            Files = [new ScanFile(0, 0, "x.jpg", 10, Day, 1), new ScanFile(0, 1, "x.jpg", 10, Day.AddDays(1), 1)], Hashes = ["hash"],
        };
        // The first file moved to a folder outside the search. That folder can't be looked at now.
        var s = new ReviewSession(scan, new SuggestionRules(), [], moved: new Dictionary<int, string> { [0] = Sandbox.Local($@"{letter}:\Sorted\x.jpg") });
        Assert.Equal(7u, s.VolumeOfFolder(s.Files[0].Folder));
        Assert.Single(s.Roles, r => r == Role.Extra);
    }

    [Fact]
    public void Suggestions_always_leave_a_copy_on_the_same_drive()
    {
        var random = new Random(11);
        for (int round = 0; round < 150; round++)
        {
            // Made-up lists: some folders inside others, two drives, and any mix of "whole" folders.
            string[] paths = [@"C:\a", @"C:\a\b", @"C:\a\b\c", @"C:\d", @"C:\d (1)", @"C:\temp\e", @"X:\a", @"X:\a\b", @"X:\f"];
            var files = new List<ScanFile>();
            int groups = random.Next(1, 25);
            for (int g = 0; g < groups; g++)
                for (int n = random.Next(2, 6), i = 0; i < n; i++) files.Add(new ScanFile(g, random.Next(paths.Length), $"g{g} {i}.jpg", 10, Day.AddDays(random.Next(4)), random.Next(12) == 0 ? 2 : 1));
            var scan = new ScanResult
            {
                Roots = [new ScanRoot(Sandbox.Local(@"C:\"), 1, "C:"), new ScanRoot(Sandbox.Local(@"X:\"), 2, "X:")], Folders = paths.Select(p => new ScanFolder(Sandbox.Local(p), p[0] == 'C' ? 0 : 1, 1)).ToList(), Files = files,
                Hashes = Enumerable.Range(0, groups).Select(g => "hash" + g).ToList(), WholeFolders = Enumerable.Range(0, paths.Length).Where(_ => random.Next(3) > 0).ToList(),
            };
            var gone = Enumerable.Range(0, files.Count).Where(_ => random.Next(10) == 0).ToList();
            var s = new ReviewSession(scan, new SuggestionRules(), gone);
            for (int g = 0; g < groups; g++)
            {
                var here = s.Present(g).ToList();
                if (here.Count == 0) continue;
                Assert.Single(here, i => s.Roles[i] == Role.Keep);
                foreach (int i in here.Where(i => s.Roles[i] == Role.Extra))
                {
                    Assert.Equal(1, files[i].Links);
                    Assert.Contains(here, j => s.Roles[j] != Role.Extra && s.VolumeOfFolder(files[j].Folder) == s.VolumeOfFolder(files[i].Folder));
                }
            }
        }
    }
}

public sealed class LastCopyTests : IDisposable
{
    private readonly Sandbox _box = new();
    public void Dispose() => _box.Dispose();

    /// <summary>A made-up scan: one group for each number, with that many copies.</summary>
    private static ScanResult Made(params int[] groups)
    {
        var files = new List<ScanFile>();
        for (int g = 0; g < groups.Length; g++) for (int i = 0; i < groups[g]; i++) files.Add(new ScanFile(g, i, $"g{g}.txt", 10, DateTime.UnixEpoch, 1));
        return new ScanResult { Roots = [new ScanRoot(Sandbox.Local(@"C:\x"), 1, "C:")], Folders = Enumerable.Range(0, 9).Select(i => new ScanFolder(Sandbox.Local($@"C:\x\{i}"), 0, 1)).ToList(), Files = files, Hashes = groups.Select((_, i) => "hash" + i).ToList() };
    }

    private static Dictionary<int, string?> Change(params (int Id, string? Value)[] c) => c.ToDictionary(x => x.Id, x => x.Value);

    [Fact]
    public void Marking_every_copy_at_once_leaves_one()
    {
        var s = new ReviewSession(Made(3), new SuggestionRules(), []);
        var r = s.Decide(Change((0, "r"), (1, "r"), (2, "r")));
        Assert.Equal([2], r.LastCopy);
        Assert.False(s.IsRemoved(2));
    }

    [Fact]
    public void Marking_copies_one_by_one_leaves_one()
    {
        var s = new ReviewSession(Made(2), new SuggestionRules(), []);
        Assert.Empty(s.Decide(Change((1, "r"))).LastCopy);
        Assert.Equal([0], s.Decide(Change((0, "r"))).LastCopy);
        Assert.Empty(s.Decide(Change((0, "r"), (1, "k"))).LastCopy); // swapping in one step is fine
        Assert.True(s.IsRemoved(0) && !s.IsRemoved(1));
        Assert.Empty(s.Decide(Change((0, "k"), (1, "r"))).LastCopy);
        Assert.Empty(s.Decide(Change((1, null), (0, "r"))).LastCopy);
        Assert.True(s.IsRemoved(0));
        Assert.False(s.IsRemoved(1));
    }

    [Fact]
    public void A_copy_in_the_holding_folder_does_not_count()
    {
        var s = new ReviewSession(Made(3), new SuggestionRules(), gone: [1]);
        Assert.Equal([2], s.Decide(Change((0, "r"), (2, "r"))).LastCopy);
        s.SetGone([0, 1], new SuggestionRules());
        Assert.Equal([2], s.Decide(Change((2, "r"))).LastCopy);
        Assert.Equal(Role.Keep, s.Roles[2]);
    }

    [Fact]
    public void Random_requests_never_remove_every_copy()
    {
        var random = new Random(42);
        int[] sizes = Enumerable.Range(0, 30).Select(_ => random.Next(2, 6)).ToArray();
        var scan = Made(sizes);
        var gone = Enumerable.Range(0, scan.Files.Count).GroupBy(i => scan.Files[i].Group).SelectMany(g => g.Take(random.Next(0, g.Count()))).ToHashSet();
        var s = new ReviewSession(scan, new SuggestionRules(), gone);
        string?[] values = ["r", "r", "r", "k", null, ""];
        for (int n = 0; n < 3000; n++)
        {
            var change = Enumerable.Range(0, random.Next(1, 25)).Select(_ => random.Next(scan.Files.Count)).Distinct().ToDictionary(i => i, _ => values[random.Next(values.Length)]);
            s.Decide(change);
            for (int g = 0; g < sizes.Length; g++) Assert.Contains(s.Present(g), i => !s.IsRemoved(i));
        }
    }

    [Theory]
    [InlineData(-1, "r")]
    [InlineData(99, "r")]
    [InlineData(0, "delete")]
    public void Nonsense_is_refused_without_changing_anything(int id, string value)
    {
        var s = new ReviewSession(Made(2), new SuggestionRules(), []);
        var change = new Dictionary<int, string?> { [1] = "r", [id] = value };
        Assert.Throws<ArgumentException>(() => s.Decide(change));
        Assert.Empty(s.Decisions);
    }

    [Fact]
    public void Decisions_survive_a_restart_and_a_damaged_file()
    {
        string path = Path.Combine(_box.Data, "decisions.json");
        var scan = Made(2, 2);
        var s = new ReviewSession(scan, new SuggestionRules(), [], path);
        s.Decide(Change((0, "r")));
        s.Decide(Change((2, "r")));
        Assert.True(new ReviewSession(scan, new SuggestionRules(), [], path).IsRemoved(2));
        File.WriteAllText(path, "{ half a file");
        var after = new ReviewSession(scan, new SuggestionRules(), [], path);
        Assert.True(after.IsRemoved(0)); // from the previous version of the file
    }

    [Fact]
    public void A_saved_file_that_removes_everything_is_corrected_when_loaded()
    {
        string path = Path.Combine(_box.Data, "decisions.json");
        var scan = Made(2);
        JsonStore.Save(path, new SavedDecisions(scan.Id, new() { [0] = "r", [1] = "r", [77] = "r" }));
        var s = new ReviewSession(scan, new SuggestionRules(), [], path);
        Assert.Single(s.Decisions);
    }

    [Fact]
    public void A_failed_save_changes_nothing()
    {
        string path = Path.Combine(_box.Data, "decisions.json");
        var s = new ReviewSession(Made(2), new SuggestionRules(), [], path);
        s.Decide(Change((0, "k")));
        using (new FileStream(path + ".new", FileMode.Create, FileAccess.Write, FileShare.None))
            Assert.ThrowsAny<IOException>(() => s.Decide(Change((1, "r"))));
        Assert.False(s.IsRemoved(1));
    }

    [Fact]
    public void Decisions_carry_over_to_a_new_scan_only_for_unchanged_files()
    {
        string a = _box.Write("a.txt", "one"), b = _box.Write("b.txt", "one"), c = _box.Write("c.txt", "two"), d = _box.Write("d.txt", "two");
        var first = _box.Session();
        Sandbox.Decide(first, (b, "r"), (d, "r"));
        File.WriteAllText(c, "new"); File.WriteAllText(d, "new");
        var second = _box.Session();
        second.CarryOverFrom(first);
        Assert.True(second.IsRemoved(Sandbox.Id(second, b)));
        Assert.False(second.IsRemoved(Sandbox.Id(second, d)));
        Assert.False(second.IsRemoved(Sandbox.Id(second, a)));
    }

    [Fact]
    public void Suggested_marks_are_told_apart_from_choices_made_by_hand()
    {
        string path = Path.Combine(_box.Data, "decisions.json");
        var scan = Made(2, 2);
        var s = new ReviewSession(scan, new SuggestionRules(), [], path);
        s.Decide(Change((0, "k"), (1, "r"), (2, "k"), (3, "r")), suggested: new HashSet<int> { 0, 1, 2, 3 });
        s.Decide(Change((3, "k"))); // changed by hand
        Assert.Equal([0, 1, 2], new ReviewSession(scan, new SuggestionRules(), [], path).SuggestedMarks.Order());
        s.SetGone([1], new SuggestionRules()); // removed
        Assert.DoesNotContain(1, s.SuggestedMarks);
        s.Decide(Change((2, null)));
        Assert.Equal([0], new ReviewSession(scan, new SuggestionRules(), [1], path).SuggestedMarks);
    }

    [Fact]
    public void Suggested_marks_carry_over_to_a_new_scan()
    {
        string a = _box.Write("a.txt", "one"), b = _box.Write("b.txt", "one");
        var first = _box.Session();
        first.Decide(Change((Sandbox.Id(first, a), "k"), (Sandbox.Id(first, b), "r")), suggested: new HashSet<int> { Sandbox.Id(first, b) });
        _box.Write("0 new.txt", "one"); // gives the files other numbers
        var second = _box.Session();
        second.CarryOverFrom(first);
        Assert.Equal([Sandbox.Id(second, b)], second.SuggestedMarks);
    }

    [Fact]
    public void Files_with_several_names_cannot_be_marked()
    {
        string a = _box.Write("a.txt", "x"), b = _box.Write("b.txt", "x");
        _box.HardLink("a2.txt", a);
        var s = _box.Session();
        Assert.Equal([Sandbox.Id(s, a)], Sandbox.Decide(s, (a, "r")).Linked);
        Assert.Empty(s.Decisions);
    }
}
