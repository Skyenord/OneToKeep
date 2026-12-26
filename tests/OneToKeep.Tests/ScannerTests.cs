using OneToKeep.Core;

namespace OneToKeep.Tests;

public sealed class ScannerTests : IDisposable
{
    private readonly Sandbox _box = new();
    public void Dispose() => _box.Dispose();

    private static List<string> Names(ScanResult r) => r.Files.Select(f => f.Name).Order().ToList();

    [Fact]
    public void Finds_identical_files_and_ignores_the_rest()
    {
        _box.Write(@"a\one.txt", "same");
        _box.Write(@"b\two.txt", "same");
        _box.Write(@"b\same size.txt", "diff");
        _box.Write(@"b\other.txt", "something else");
        _box.Write(@"a\empty.txt", "");
        _box.Write(@"b\empty.txt", "");
        var r = _box.Scan();
        Assert.Equal(["one.txt", "two.txt"], Names(r));
        Assert.Single(r.Hashes);
        Assert.Equal(6, r.Counts.Files);
        Assert.Equal(2, r.Counts.EmptyFiles);
        Assert.Equal(4, r.Folders.Single(f => f.Path.EndsWith(Sandbox.Local(@"\b"))).FileCount);
    }

    [Fact]
    public void Files_that_differ_only_at_the_end_are_not_duplicates()
    {
        byte[] a = Sandbox.Random(300_000, 1), b = (byte[])a.Clone();
        b[^1] ^= 1;
        _box.Write("a.bin", a); _box.Write("b.bin", b); _box.Write("c.bin", a);
        Assert.Equal(["a.bin", "c.bin"], Names(_box.Scan()));
    }

    [Fact]
    public void Names_that_differ_only_in_capital_letters_are_left_alone()
    {
        Assert.Equal(["IMG_1.JPG", "IMG_1.jpg"], Scanner.CaseTwins(["IMG_1.jpg", "b.jpg", "IMG_1.JPG", "c.jpg"]).Order(StringComparer.Ordinal));
        string folder = _box.PathOf("phone");
        Directory.CreateDirectory(folder);
#if !MAC
        using (var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("fsutil.exe", $"file setCaseSensitiveInfo \"{folder}\" enable") { CreateNoWindow = true, RedirectStandardOutput = true })!) p.WaitForExit();
#endif
        File.WriteAllText(Path.Combine(folder, "IMG_1.jpg"), "one photo");
        File.WriteAllText(Path.Combine(folder, "IMG_1.JPG"), "two photo"); // the same length on purpose
        if (Directory.GetFiles(folder).Length < 2) return; // this computer can't make such a folder
        _box.Write(@"other\copy.jpg", "one photo"); _box.Write(@"other\second copy.jpg", "two photo");
        var r = _box.Scan();
        Assert.Empty(r.Files);
        Assert.Empty(r.WholeFolders);
        Assert.Equal(2, r.Problems.Count(p => p.Reason.Contains("capital letters")));
    }

    [Fact]
    public void Several_names_of_one_file_count_as_one_file()
    {
        string a = _box.Write("a.txt", "linked");
        _box.HardLink("a2.txt", a);
        var alone = _box.Scan();
        Assert.Empty(alone.Files);

        _box.Write("b.txt", "linked");
        var r = _box.Scan();
        Assert.Equal(["a.txt", "b.txt"], Names(r));
        Assert.Equal(2, r.Files.Single(f => f.Name == "a.txt").Links);
        Assert.Equal(1, r.Counts.HardLinkNames);
    }

    [Fact]
    public void Links_to_folders_are_skipped()
    {
        _box.Write(@"real\a.txt", "content");
        Sandbox.Junction(_box.PathOf("shortcut"), _box.PathOf("real"));
        var r = _box.Scan();
        Assert.Empty(r.Files);
        Assert.Equal(1, r.Counts.Links);
        Assert.Equal(1, r.Counts.Files);
    }

#if !MAC
    [Fact]
    public void Cloud_only_files_are_never_opened()
    {
        string a = _box.Write("a.txt", "cloud");
        _box.Write("b.txt", "cloud");
        File.SetAttributes(a, FileAttributes.Offline);
        var r = _box.Scan();
        Assert.Empty(r.Files);
        Assert.Equal(1, r.Counts.CloudOnly);
    }
#endif

    [Fact]
    public void Works_with_paths_longer_than_260_characters()
    {
        string deep = string.Join('\\', Enumerable.Repeat(new string('d', 60), 6));
        _box.Write(deep + @"\a.txt", "deep");
        _box.Write("b.txt", "deep");
        Assert.Equal(["a.txt", "b.txt"], Names(_box.Scan()));
    }

    [Fact]
    public void Unreadable_files_are_reported_and_the_scan_goes_on()
    {
        string locked = _box.Write("locked.txt", "same");
        _box.Write("a.txt", "same"); _box.Write("b.txt", "same");
        using var hold = new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None);
        var r = _box.Scan();
        Assert.Equal(["a.txt", "b.txt"], Names(r));
        Assert.Equal(locked, Assert.Single(r.Problems).Path);
        Assert.Equal(1, r.Counts.Problems);
    }

    [Fact]
    public void Missing_location_is_reported()
    {
        var r = new Scanner(new ScanOptions { Roots = [_box.PathOf("nowhere")] }).Run();
        Assert.Single(r.Problems);
    }

    [Fact]
    public void Holding_folder_and_chosen_names_are_not_scanned()
    {
        _box.Write("a.txt", "x1");
        _box.Write(PathTools.HoldingFolderName + @"\a.txt", "x1");
        _box.Write(@"node_modules\a.txt", "x1");
        var r = new Scanner(new ScanOptions { Roots = [_box.Files], SkipFolderNames = ["NODE_MODULES"] }).Run();
        Assert.Empty(r.Files);
    }

    [Fact]
    public void Overlapping_locations_do_not_list_a_file_twice()
    {
        _box.Write(@"sub\a.txt", "once");
        var r = new Scanner(new ScanOptions { Roots = [_box.Files, _box.PathOf("sub"), _box.Files + PathTools.Separator] }).Run();
        Assert.Equal(1, r.Counts.Files);
        Assert.Empty(r.Files);
    }

    [Fact]
    public async Task Pause_holds_the_scan_until_resume()
    {
        _box.Write("a.txt", "same"); _box.Write("b.txt", "same");
        var pause = new PauseSwitch();
        pause.Pause();
        var scan = Task.Run(() => new Scanner(new ScanOptions { Roots = [_box.Files] }, null, pause).Run());
        Assert.NotSame(scan, await Task.WhenAny(scan, Task.Delay(300)));
        pause.Resume();
        var r = await scan.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(2, r.Files.Count);
    }

    [Fact]
    public void A_paused_scan_can_be_stopped()
    {
        _box.Write("a.txt", "same");
        var pause = new PauseSwitch();
        pause.Pause();
        using var stop = new CancellationTokenSource(100);
        Assert.ThrowsAny<OperationCanceledException>(() => new Scanner(new ScanOptions { Roots = [_box.Files] }, null, pause).Run(stop.Token));
    }

    [Fact]
    public void A_stopped_scan_continues_from_remembered_files()
    {
        for (int i = 0; i < 6; i++) _box.Write($"{i}.bin", Sandbox.Random(3_000_000, i / 2));
        string cachePath = Path.Combine(_box.Data, "hash-cache.jsonl");
        using (var stop = new CancellationTokenSource())
        using (var cache = new HashCache(cachePath))
        {
            var scanner = new Scanner(new ScanOptions { Roots = [_box.Files] }, cache, null, p => { if (p.Phase == ScanPhase.Confirming && p.Done >= 1) stop.Cancel(); });
            // The progress report is limited to ten a second, so a very fast scan may finish first. Both are fine here.
            try { scanner.Run(stop.Token); } catch (OperationCanceledException) { }
        }
        File.AppendAllText(cachePath, "{\"p\":\"cut short by a cra"); // a crash in the middle of a line does no harm
        using (var cache = new HashCache(cachePath))
        {
            var r = _box.Scan(cache);
            Assert.Equal(3, r.Hashes.Count);
            Assert.Equal(6, r.Files.Count);
        }
    }

    [Fact]
    public void Remembered_fingerprints_are_not_used_for_a_changed_file()
    {
        string a = _box.Write("a.txt", "same"), b = _box.Write("b.txt", "same");
        using var cache = new HashCache(Path.Combine(_box.Data, "hash-cache.jsonl"));
        Assert.Equal(2, _box.Scan(cache).Files.Count);
        File.WriteAllText(b, "diff");
        File.SetLastWriteTimeUtc(b, File.GetLastWriteTimeUtc(a).AddMinutes(1));
        Assert.Empty(_box.Scan(cache).Files);
    }
}
