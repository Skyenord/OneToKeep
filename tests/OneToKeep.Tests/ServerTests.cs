using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using OneToKeep.App;
using OneToKeep.Core;

namespace OneToKeep.Tests;

/// <summary>Runs the real local server and talks to it the way the page does.</summary>
public sealed class ServerTests : IDisposable
{
    private readonly Sandbox _box = new();
    private readonly AppState _state;
    private readonly LocalServer _server;
    private readonly HttpClient _page;

    public ServerTests()
    {
        _state = new AppState(Path.Combine(_box.Root, "app data"), _ => _box.Holding);
        _server = new LocalServer(_state);
        _page = new HttpClient(new HttpClientHandler { CookieContainer = new CookieContainer() }) { BaseAddress = new Uri(_server.Origin) };
        _page.DefaultRequestHeaders.Add("X-Review", "1");
        _page.GetAsync(_server.StartUrl).Result.EnsureSuccessStatusCode();
    }

    public void Dispose() { _page.Dispose(); _server.Dispose(); _state.Dispose(); _box.Dispose(); }

    private async Task<JsonElement> Get(string url) => await _page.GetFromJsonAsync<JsonElement>(url);
    private async Task<JsonElement> Post(string url, object body)
    {
        var r = await _page.PostAsJsonAsync(url, body);
        Assert.True(r.IsSuccessStatusCode, url + ": " + await r.Content.ReadAsStringAsync());
        return await r.Content.ReadFromJsonAsync<JsonElement>();
    }
    private async Task<string> Scan()
    {
        await Post("/api/scan/start", new { locations = new[] { _box.Files } });
        Assert.True(_state.WaitUntilIdle(TimeSpan.FromSeconds(30)));
        return (await Get("/api/data")).GetProperty("id").GetString()!;
    }

    [Fact]
    public async Task Whole_run_scan_review_move_restore()
    {
        string keep = _box.Write(@"Album\a.txt", "hello"), extra = _box.Write(@"To sort\a.txt", "hello");
        string scan = await Scan();
        var data = await Get("/api/data");
        var files = data.GetProperty("files").EnumerateArray().ToList();
        int extraId = files.FindIndex(f => f[5].GetInt32() == (int)Role.Extra), keepId = 1 - extraId;
        Assert.EndsWith("To sort", data.GetProperty("folders")[files[extraId][1].GetInt32()].GetString());

        var both = await Post("/api/decide", new { scan, files = new Dictionary<int, string> { [extraId] = "r", [keepId] = "r" } });
        Assert.Single(both.GetProperty("lastCopy").EnumerateArray());
        await Post("/api/decide", new { scan, files = new Dictionary<int, string> { [extraId] = "r", [keepId] = "k" } });

        var plan = await Post("/api/plan", new { scan });
        Assert.Equal(1, plan.GetProperty("ready").GetInt32());
        Assert.True(File.Exists(extra));
        await Post("/api/move/start", new { plan = plan.GetProperty("id").GetString() });
        Assert.True(_state.WaitUntilIdle(TimeSpan.FromSeconds(30)));
        Assert.False(File.Exists(extra));
        Assert.True(File.Exists(keep));
        Assert.Equal(extraId, Assert.Single((await Get("/api/data")).GetProperty("gone").EnumerateArray()).GetInt32());
        Assert.Single((await Post("/api/decide", new { scan, files = new Dictionary<int, string> { [keepId] = "r" } })).GetProperty("lastCopy").EnumerateArray());

        var run = Assert.Single((await Get("/api/history")).EnumerateArray());
        await Post("/api/restore", new { run = run.GetProperty("id").GetString() });
        Assert.True(_state.WaitUntilIdle(TimeSpan.FromSeconds(30)));
        Assert.Equal("hello", File.ReadAllText(extra));
        Assert.Empty((await Get("/api/data")).GetProperty("gone").EnumerateArray());
    }

    [Fact]
    public async Task Whole_clean_up_with_merge_check_and_delete()
    {
        string keep = _box.Write(@"Album\a.txt", "hello"), extra = _box.Write(@"Old backup\a.txt", "hello");
        _box.Write(@"Old backup\single.txt", "only here");
        string scan = await Scan();
        var data = await Get("/api/data");
        var files = data.GetProperty("files").EnumerateArray().ToList();
        int extraId = files.FindIndex(f => f[5].GetInt32() == (int)Role.Extra), from = files[extraId][1].GetInt32(), to = files[1 - extraId][1].GetInt32();
        var choice = new Dictionary<int, object?> { [from] = new { outcome = "merge", left = "move:" + to, note = "" } };
        await Post("/api/decide", new { scan, files = new Dictionary<int, string> { [extraId] = "r" }, folders = choice });
        Assert.Equal("merge", (await Get("/api/state")).GetProperty("folders").GetProperty(from.ToString()).GetProperty("outcome").GetString());

        var plan = await Post("/api/plan", new { scan });
        Assert.Equal((2, 1), (plan.GetProperty("ready").GetInt32(), plan.GetProperty("places").GetInt32()));
        await Post("/api/move/start", new { plan = plan.GetProperty("id").GetString() });
        Assert.True(_state.WaitUntilIdle(TimeSpan.FromSeconds(30)));
        var result = (await Get("/api/move")).GetProperty("result");
        Assert.Equal((1, 1), (result.GetProperty("check").GetProperty("confirmed").GetInt32(), result.GetProperty("check").GetProperty("foldersRemoved").GetInt32()));
        Assert.Equal("only here", File.ReadAllText(_box.PathOf(@"Album\single.txt")));
        Assert.False(Directory.Exists(_box.PathOf("Old backup")));

        var run = Assert.Single((await Get("/api/history")).EnumerateArray());
        string id = run.GetProperty("id").GetString()!;
        Assert.Equal(1, run.GetProperty("canDelete").GetInt32());
        Assert.Equal(HttpStatusCode.Conflict, (await _page.PostAsJsonAsync("/api/delete/start", new { runs = new[] { new { run = id, approval = "DELETE" } } })).StatusCode);
        Assert.True(Directory.Exists(_box.Holding));
        var held = await Get("/api/held");
        Assert.Equal((1, 0, false), (held.GetProperty("files").GetInt32(), held.GetProperty("days").GetInt32(), held.GetProperty("remind").GetBoolean()));
        await Post("/api/delete/start", new { runs = held.GetProperty("delete").EnumerateArray().Select(d => new { run = d.GetProperty("run").GetString(), approval = d.GetProperty("approval").GetString() }).ToArray() });
        Assert.True(_state.WaitUntilIdle(TimeSpan.FromSeconds(30)));
        Assert.False(Directory.Exists(_box.Holding));
        Assert.Equal("hello", File.ReadAllText(keep));
        Assert.False(File.Exists(extra));
    }

    [Fact]
    public async Task One_folder_can_go_first_and_the_rest_stays_marked()
    {
        string keep1 = _box.Write(@"Album\1.txt", "one"), keep2 = _box.Write(@"Album\2.txt", "two");
        string extra1 = _box.Write(@"Temp\first\1.txt", "one"), extra2 = _box.Write(@"Temp\second\2.txt", "two");
        string scan = await Scan();
        var data = await Get("/api/data");
        var folders = data.GetProperty("folders").EnumerateArray().Select(f => f.GetString()!).ToList();
        var marks = data.GetProperty("files").EnumerateArray().Select((f, i) => (i, Role: f[5].GetInt32())).ToDictionary(f => f.i, f => f.Role == (int)Role.Extra ? "r" : "k");
        await Post("/api/decide", new { scan, files = marks, suggested = marks.Keys });
        Assert.Equal(4, (await Get("/api/state")).GetProperty("suggested").GetArrayLength());

        await Post("/api/plan", new { scan });
        var plan = await Post("/api/plan", new { scan, only = new[] { folders.FindIndex(f => f.EndsWith("first")) } });
        Assert.Equal(1, plan.GetProperty("ready").GetInt32());
        await Post("/api/move/start", new { plan = plan.GetProperty("id").GetString() });
        Assert.True(_state.WaitUntilIdle(TimeSpan.FromSeconds(30)));
        Assert.Equal((false, true, true, true), (File.Exists(extra1), File.Exists(extra2), File.Exists(keep1), File.Exists(keep2)));
        Assert.Contains("r", (await Get("/api/state")).GetProperty("files").EnumerateObject().Select(f => f.Value.GetString()));
        Assert.Equal(1, (await Post("/api/plan", new { scan })).GetProperty("ready").GetInt32());

        // Only a holding folder can be opened in File Explorer, not any other path the page asks for.
        Assert.Equal(_box.Holding, Assert.Single((await Get("/api/held")).GetProperty("holding").EnumerateArray()).GetString());
        var folder = Assert.Single(Assert.Single((await Get("/api/history")).EnumerateArray()).GetProperty("holding").EnumerateArray()).GetString()!;
        Assert.True(Directory.Exists(folder) && PathTools.ParentOf(folder) == _box.Holding);
        foreach (string other in new[] { _box.Files, folder + Sandbox.Local(@"\.."), Sandbox.Local(@"C:\Windows\notepad.exe") }) Assert.Equal(HttpStatusCode.NotFound, (await _page.PostAsJsonAsync("/api/holding/open", new { path = other })).StatusCode);

        // A second clean-up, and then one click empties both.
        plan = await Post("/api/plan", new { scan });
        await Post("/api/move/start", new { plan = plan.GetProperty("id").GetString() });
        Assert.True(_state.WaitUntilIdle(TimeSpan.FromSeconds(30)));
        var held = await Get("/api/held");
        Assert.Equal((2, 2), (held.GetProperty("files").GetInt32(), held.GetProperty("delete").GetArrayLength()));
        await Post("/api/delete/start", new { runs = held.GetProperty("delete").EnumerateArray().Select(d => new { run = d.GetProperty("run").GetString(), approval = d.GetProperty("approval").GetString() }).ToArray() });
        Assert.True(_state.WaitUntilIdle(TimeSpan.FromSeconds(30)));
        Assert.Equal(2, (await Get("/api/move")).GetProperty("result").GetProperty("delete").GetProperty("deleted").GetInt32());
        Assert.Equal(("one", "two", false), (File.ReadAllText(keep1), File.ReadAllText(keep2), Directory.Exists(_box.Holding)));
    }

    [Fact]
    public async Task The_reminder_comes_after_thirty_days_and_deletes_nothing()
    {
        _box.Write(@"Album\a.txt", "hello"); _box.Write(@"Temp\a.txt", "hello");
        string scan = await Scan();
        var files = (await Get("/api/data")).GetProperty("files").EnumerateArray().ToList();
        await Post("/api/decide", new { scan, files = new Dictionary<int, string> { [files.FindIndex(f => f[5].GetInt32() == (int)Role.Extra)] = "r" } });
        await Post("/api/move/start", new { plan = (await Post("/api/plan", new { scan })).GetProperty("id").GetString() });
        Assert.True(_state.WaitUntilIdle(TimeSpan.FromSeconds(30)));
        async Task<bool> Reminds() => (await Get("/api/held")).GetProperty("remind").GetBoolean();
        var run = Assert.Single(_state.Journal.Runs);
        void Started(int daysAgo) => typeof(MoveRun).GetProperty("StartedUtc")!.SetValue(run, DateTime.UtcNow.AddDays(-daysAgo));
        Started(29); Assert.False(await Reminds());
        Started(31); Assert.True(await Reminds());
        await Post("/api/later", new { });
        Assert.False(await Reminds());
        await Post("/api/settings", _state.Settings with { RemindAfterUtc = null }); // saving the rules does not bring it back
        Assert.False(await Reminds());
        Assert.Equal(1, (await Get("/api/held")).GetProperty("files").GetInt32());
    }

    [Fact]
    public async Task Folders_can_be_explored_and_new_ones_chosen()
    {
        _box.Write(@"a\x.txt", "same"); _box.Write(@"b\x.txt", "same"); _box.Write(@"a\deep\y.txt", "not a copy");
        await Scan();
        int a = (await Get("/api/data")).GetProperty("folders").EnumerateArray().Select(f => f.GetString()!).ToList().FindIndex(f => f.EndsWith(Sandbox.Local(@"\a")));
        var tree = await Get("/api/tree?i=" + a);
        Assert.Equal(2, tree.GetProperty("files").GetArrayLength());
        int deep = int.Parse(tree.GetProperty("dirs").EnumerateObject().Single(d => d.Value.GetString()!.EndsWith("deep")).Name);
        Assert.Equal("not a copy", await _page.GetStringAsync($"/file?f={deep}&n=y.txt"));
        Directory.CreateDirectory(_box.PathOf("new"));
        Assert.EndsWith("new", (await Post("/api/place", new { path = _box.PathOf("new") + PathTools.Separator })).GetProperty("path").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await _page.PostAsJsonAsync("/api/exists", new { path = _box.PathOf("nothing") })).StatusCode);
    }

    [Fact]
    public async Task A_saved_list_opens_with_its_decisions_and_the_look_is_remembered()
    {
        _box.Write("a.txt", "x"); _box.Write("b.txt", "x");
        string scan = await Scan(), list = Path.Combine(_box.Root, "my.onetokeep");
        await Post("/api/decide", new { scan, files = new Dictionary<int, string> { [1] = "r" } });
        await Post("/api/look", new { theme = "light", view = "gallery" });
        Assert.Contains("class=\"light\"", await _page.GetStringAsync("/"));
        await Post("/api/look", new { cleanView = "grid" });
        await Post("/api/look", new { cleanView = "nothing like this" });
        await Post("/api/settings", _state.Settings with { CleanView = null }); // saving the rules does not change the view
        Assert.Equal(("light", "gallery", "grid"), (_state.Settings.Theme, _state.Settings.View, _state.Settings.CleanView));
        _state.SaveList(list);
        using var other = new AppState(Path.Combine(_box.Root, "second"));
        other.OpenList(list);
        Assert.Equal(scan, other.Session!.Scan.Id);
        Assert.True(other.Session.IsRemoved(1));
        File.WriteAllText(list, "{}");
        Assert.Throws<BusyException>(() => other.OpenList(list));
    }

    [Fact]
    public async Task Requests_without_the_secret_are_refused()
    {
        using var stranger = new HttpClient { BaseAddress = new Uri(_server.Origin) };
        foreach (string url in new[] { "/", "/api/data", "/api/history", "/?key=wrong", "/file?f=0&n=a.txt" })
            Assert.Equal(HttpStatusCode.Forbidden, (await stranger.GetAsync(url)).StatusCode);
    }

    [Fact]
    public async Task Other_websites_are_refused()
    {
        var cross = new HttpRequestMessage(HttpMethod.Get, "/api/data");
        cross.Headers.Add("Sec-Fetch-Site", "cross-site");
        Assert.Equal(HttpStatusCode.Forbidden, (await _page.SendAsync(cross)).StatusCode);
        using var noHeader = new HttpRequestMessage(HttpMethod.Post, "/api/move/stop") { Content = JsonContent.Create(new { }) };
        _page.DefaultRequestHeaders.Remove("X-Review");
        Assert.Equal(HttpStatusCode.Forbidden, (await _page.SendAsync(noHeader)).StatusCode);
    }

    [Fact]
    public async Task Only_files_in_scanned_folders_can_be_read()
    {
        _box.Write(@"a\x.txt", "0123456789"); _box.Write(@"b\x.txt", "0123456789");
        File.WriteAllText(Path.Combine(_box.Root, "secret.txt"), "secret");
        await Scan();
        Assert.Equal("0123456789", await _page.GetStringAsync("/file?f=0&n=x.txt"));
#if MAC
        string[] outside = ["..%2F..%2Fsecret.txt", "%2Fetc%2Fhosts", "x.txt%00"]; // a colon and a backslash are ordinary letters in a name on a Mac
#else
        string[] outside = ["..%5C..%5Csecret.txt", "..%2F..%2Fsecret.txt", "C%3A%5Csecret.txt", "x.txt%3Astream"];
#endif
        foreach (string bad in outside.Select(n => "/file?f=0&n=" + n).Concat(["/file?f=0&n=..", "/file?f=-1&n=x.txt", "/file?f=99&n=x.txt", "/file?f=0"]))
            Assert.Equal(HttpStatusCode.BadRequest, (await _page.GetAsync(bad)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _page.GetAsync("/file?f=0&n=nothing.txt")).StatusCode);
    }

    [Theory]
    [InlineData("bytes=2-4", 206, "234")]
    [InlineData("bytes=7-", 206, "789")]
    [InlineData("bytes=-2", 206, "89")]
    [InlineData("bytes=5-999", 206, "56789")]
    [InlineData("bytes=50-", 416, "")]
    public async Task Video_players_can_ask_for_parts(string range, int code, string expected)
    {
        _box.Write(@"a\x.txt", "0123456789"); _box.Write(@"b\x.txt", "0123456789");
        await Scan();
        var q = new HttpRequestMessage(HttpMethod.Get, "/file?f=0&n=x.txt");
        q.Headers.TryAddWithoutValidation("Range", range);
        var r = await _page.SendAsync(q);
        Assert.Equal((code, expected), ((int)r.StatusCode, await r.Content.ReadAsStringAsync()));
    }

    [Fact]
    public async Task An_old_page_cannot_change_a_newer_scan()
    {
        _box.Write("a.txt", "x"); _box.Write("b.txt", "x");
        string old = await Scan();
        await Scan();
        var r = await _page.PostAsJsonAsync("/api/decide", new { scan = old, files = new Dictionary<int, string> { [0] = "r" } });
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
    }

    [Fact]
    public async Task Rules_change_suggestions_without_a_new_scan()
    {
        _box.Write(@"one\a.txt", "x", DateTime.UnixEpoch); _box.Write(@"two\a.txt", "x");
        await Scan();
        async Task<string> Kept()
        {
            var d = await Get("/api/data");
            var f = d.GetProperty("files").EnumerateArray().Single(x => x[5].GetInt32() == 0);
            return Path.GetFileName(d.GetProperty("folders")[f[1].GetInt32()].GetString()!);
        }
        Assert.Equal("one", await Kept());
        await Post("/api/settings", new { preferredFolders = new[] { _box.PathOf("two"), "  " } });
        Assert.Equal("two", await Kept());
        Assert.Equal(HttpStatusCode.BadRequest, (await _page.PostAsJsonAsync("/api/settings", new { preferredFolders = new[] { "not a full path" } })).StatusCode);
    }

    [Fact]
    public async Task A_restart_brings_back_the_scan_and_the_decisions()
    {
        _box.Write("a.txt", "x"); _box.Write("b.txt", "x");
        string scan = await Scan();
        await Post("/api/decide", new { scan, files = new Dictionary<int, string> { [1] = "r" } });
        using var again = new AppState(Path.Combine(_box.Root, "second"));
        Assert.Null(again.Session);
        _state.Dispose();
        using var restarted = new AppState(Path.Combine(_box.Root, "app data"));
        Assert.Equal(scan, restarted.Session!.Scan.Id);
        Assert.True(restarted.Session.IsRemoved(1));
    }

    [Fact]
    public async Task Every_kind_of_choice_is_there_after_a_restart_and_so_is_clearing_them_all()
    {
        _box.Write(@"one\a.mp4", "x"); _box.Write(@"two\a.mp4", "x");
        string scan = await Scan(), data = Path.Combine(_box.Root, "app data"), copy = Path.Combine(_box.Root, "copy");
        AppState Restarted() // what the app finds on the disk, also when it had no time to close
        {
            Directory.CreateDirectory(copy);
            foreach (string f in new[] { "scan.json", "decisions.json" }) File.Copy(Path.Combine(data, f), Path.Combine(copy, f), overwrite: true);
            return new AppState(copy, _ => _box.Holding);
        }
        int folder = _state.Session!.Scan.Files[0].Folder;
        await Post("/api/decide", new { scan, files = new Dictionary<int, string> { [0] = "r", [1] = "k" }, folders = new Dictionary<int, object?> { [folder] = new { outcome = "both" } }, trims = new Dictionary<int, object?> { [0] = new { start = 1, end = 2 } }, suggested = new[] { 0 } });
        using (var again = Restarted())
        {
            Assert.Equal(["r", "k"], again.Session!.Decisions.OrderBy(d => d.Key).Select(d => d.Value));
            Assert.Equal("both", again.Session.Choices[folder].Outcome);
            Assert.Equal(new TrimChoice(1, 2), again.Session.Trims[0]);
            Assert.Equal([0], again.Session.SuggestedMarks);
        }
        await Post("/api/decide", new { scan, files = new Dictionary<int, string> { [0] = "", [1] = "" }, folders = new Dictionary<int, object?> { [folder] = null }, trims = new Dictionary<int, object?> { [0] = null } });
        using (var again = Restarted())
        {
            Assert.Equal(scan, again.Session!.Scan.Id);
            Assert.True(again.Session is { Decisions.Count: 0, Choices.Count: 0, Trims.Count: 0, SuggestedMarks.Count: 0 });
        }
    }

    [Fact]
    public async Task Page_is_locked_down_and_complete()
    {
        var r = await _page.GetAsync("/");
        Assert.Contains("default-src 'none'", r.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Contains("OneToKeep", await r.Content.ReadAsStringAsync());
        Assert.True((await _page.GetAsync("/app.js")).IsSuccessStatusCode);
        Assert.True((await _page.GetAsync("/app.css")).IsSuccessStatusCode);
    }
}
