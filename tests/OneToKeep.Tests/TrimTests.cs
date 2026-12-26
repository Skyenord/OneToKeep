using System.Buffers.Binary;
using System.Text;
using OneToKeep.Core;

namespace OneToKeep.Tests;

/// <summary>Trims small made-up videos. They have the structure of real ones, with numbered bytes in place of pictures.</summary>
public sealed class TrimTests : IDisposable
{
    private readonly Sandbox _box = new();
    public void Dispose() => _box.Dispose();

    // ---- A made-up video: 10 seconds, 30 pictures each second, a full picture each second, and sound ----

    private static byte[] Box(string type, params byte[][] parts)
    {
        byte[] data = parts.SelectMany(p => p).ToArray(), b = new byte[data.Length + 8];
        BinaryPrimitives.WriteInt32BigEndian(b, b.Length);
        Encoding.Latin1.GetBytes(type, b.AsSpan(4));
        data.CopyTo(b, 8);
        return b;
    }
    private static byte[] N(params int[] values) { var b = new byte[values.Length * 4]; for (int i = 0; i < values.Length; i++) BinaryPrimitives.WriteInt32BigEndian(b.AsSpan(i * 4), values[i]); return b; }

    internal static byte[] Video(int seed = 1, bool audio = true, int hiddenStart = 0, byte[]? extraTable = null, byte[]? end = null, int seconds = 10, bool early = false)
    {
        var random = new Random(seed);
        int frames = seconds * 30, sounds = seconds * 50;
        byte[][] pictures = Enumerable.Range(0, frames).Select(i => { var p = new byte[(i % 30 == 0 ? 900 : 90) + i % 7]; random.NextBytes(p); return p; }).ToArray();
        byte[][] sound = Enumerable.Range(0, sounds).Select(i => { var p = new byte[20 + i % 5]; random.NextBytes(p); return p; }).ToArray();
        byte[] type = Box("ftyp", "qt  "u8.ToArray(), N(0), "qt  "u8.ToArray());
        var media = new MemoryStream();
        var pictureAt = new List<int>(); var soundAt = new List<int>();
        int start = type.Length + 8;
        for (int c = 0; c < seconds * 2; c++) // half a second of pictures, then half a second of sound
        {
            pictureAt.Add(start + (int)media.Length);
            foreach (var p in pictures.Skip(c * 15).Take(15)) media.Write(p);
            soundAt.Add(start + (int)media.Length);
            foreach (var p in sound.Skip(c * 25).Take(25)) media.Write(p);
        }
        byte[] Track(int id, string handler, int scale, int step, byte[][] samples, List<int> at, int perChunk, params byte[][] more) => Box("trak",
            Box("tkhd", N(0, 0, 0, id, 0, seconds * 600, 0, 0)),
            Box("edts", Box("elst", N(0, 1, seconds * 600 - hiddenStart * 600 / scale, id == 1 ? hiddenStart : 0, 0x10000))),
            Box("mdia", Box("mdhd", N(0, 0, 0, scale, samples.Length * step, 0)), Box("hdlr", N(0, 0), Encoding.Latin1.GetBytes(handler), N(0, 0, 0)),
                Box("minf", Box("stbl", [Box("stsd", N(0, 0)), Box("stts", N(0, 1, samples.Length, step)), Box("stsc", N(0, 1, 1, perChunk, 1)), Box("stsz", N(0, 0, samples.Length), N(samples.Select(s => s.Length).ToArray())), Box("stco", N(0, at.Count), N(at.ToArray())), .. more]))));
        // With "early", three pictures right after each full one are shown before it, as in newer phone videos.
        int[] shifts = Enumerable.Range(0, frames).SelectMany(i => new[] { 1, !early ? i % 3 == 0 ? 20 : 40 : i < 30 || i % 30 > 3 ? 0 : i % 30 == 0 ? 60 : -20 }).ToArray();
        var tracks = new List<byte[]> { Track(1, "vide", 600, 20, pictures, pictureAt, 15, [Box("stss", N(0, seconds), N(Enumerable.Range(0, seconds).Select(s => s * 30 + 1).ToArray())), Box("ctts", N(0, frames), N(shifts)), .. extraTable == null ? Array.Empty<byte[]>() : [extraTable]]) };
        if (audio) tracks.Add(Track(2, "soun", 48000, 960, sound, soundAt, 25));
        return [.. type, .. Box("mdat", media.ToArray()), .. Box("moov", [Box("mvhd", N(0, 0, 0, 600, seconds * 600, 0)), .. tracks, Box("udta", Box("©xyz", "+12.3400-056.7800/"u8.ToArray()), N(0))]), .. end ?? []];
    }

    private static (byte[] Data, TrimResult Result) Trim(byte[] video, double start, double end)
    {
        using var from = new MemoryStream(video);
        using var to = new MemoryStream();
        var trimmer = new VideoTrimmer(from);
        var look = trimmer.Look(start, end);
        var result = trimmer.Write(to, start, end); // compares every sample with the original itself
        Assert.Equal(look, result);
        Assert.Equal(to.Length, result.Size);
        return (to.ToArray(), result);
    }

    [Fact]
    public void Keeps_the_chosen_part_and_starts_at_the_full_picture_before_it()
    {
        byte[] video = Video();
        var (data, r) = Trim(video, 3.5, 7.2);
        Assert.InRange(r.Start, 3.0, 3.1);
        Assert.Equal(7.2, r.End, 3);
        Assert.InRange(data.Length, video.Length * 0.38, video.Length * 0.47); // about 4.2 of 10 seconds
        var again = new VideoTrimmer(new MemoryStream(data));
        Assert.Equal(r.End - r.Start, again.Length, 1);
        Assert.True(data.AsSpan().IndexOf("+12.3400-056.7800/"u8) > 0); // the place is still in the file
    }

    [Fact]
    public void Keeps_everything_when_nothing_is_cut()
    {
        byte[] video = Video();
        var (data, r) = Trim(video, 0, 100);
        Assert.Equal((0d, 10d), (r.Start, r.End));
        Assert.InRange(data.Length, video.Length - 1000, video.Length); // the lists are stored more briefly
    }

    [Theory]
    [InlineData(0, 4)]
    [InlineData(5, 10)]
    [InlineData(9.2, 10)]
    [InlineData(2, 2.4)]
    public void Can_cut_only_the_start_or_the_end(double start, double end) => Assert.InRange(Trim(Video(audio: start != 5), start, end).Result.End, end - 0.001, end + 0.001);

    [Fact]
    public void Works_on_a_video_that_was_trimmed_before()
    {
        var (once, _) = Trim(Video(hiddenStart: 300), 2, 8);
        var (twice, r) = Trim(once, 1.5, 3);
        Assert.True(twice.Length < once.Length);
        Assert.InRange(r.Start, 0.4, 1.5);
    }

    [Fact]
    public void Leaves_out_pictures_that_belong_before_the_start()
    {
        var (data, r) = Trim(Video(early: true), 3.5, 7.2);
        Assert.Equal(3.1, r.Start, 3); // the full picture of second 3 is shown as number 93
        int sizes = data.AsSpan().IndexOf("stsz"u8), shifts = data.AsSpan().IndexOf("ctts"u8);
        Assert.Equal(216 - 93, BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(sizes + 12))); // pictures 93 to 215, without the three before
        Assert.Equal(0, BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(shifts + 16)));      // and the first is shown right away
        Assert.True(Trim(data, 1, 3).Data.Length < data.Length);
    }

    [Fact]
    public void Shortens_the_compact_group_list_of_iphones()
    {
        // 300 samples: the pattern 1, 2 for 200 of them, then 3. Numbers of 4 bits.
        byte[] list = Box("csgm", N(0), "tscl"u8.ToArray(), N(0, 4, 2, 2, 200, 1, 100), [0x12, 0x30]);
        Assert.True(Trim(Video(extraTable: list), 3, 8).Data.Length > 0);
        byte[] wrong = Box("csgm", N(0), "tscl"u8.ToArray(), N(0, 4, 1, 1, 999), [0x10]);
        Assert.Throws<TrimException>(() => Trim(Video(extraTable: wrong), 3, 8));
    }

    [Fact]
    public void Refuses_what_it_does_not_understand()
    {
        Assert.Throws<TrimException>(() => Trim(Video(extraTable: Box("what", N(1))), 1, 5));
        Assert.Throws<TrimException>(() => Trim(Video(end: [1, 2, 3, 4, 5]), 1, 5));
        Assert.Throws<TrimException>(() => Trim(Video(end: Box("moof", N(1))), 1, 5));
        Assert.Throws<TrimException>(() => Trim(Encoding.UTF8.GetBytes("this is not a video at all"), 1, 5));
        Assert.Throws<TrimException>(() => Trim(Video()[..5000], 1, 5));
        Assert.Throws<TrimException>(() => Trim(Video(), 5, 5));
        Assert.Throws<TrimException>(() => Trim(Video(), double.NaN, 5));
    }

    [Fact]
    public void Survives_damaged_lists()
    {
        byte[] good = Video(seconds: 2);
        int lists = good.AsSpan().IndexOf("moov"u8);
        var random = new Random(4);
        for (int i = 0; i < 1500; i++)
        {
            byte[] bad = [.. good];
            bad[random.Next(lists, bad.Length)] = (byte)random.Next(256);
            try { Trim(bad, 0.5, 1.5); } catch (TrimException) { } // any other kind of failure is a bug
        }
    }

    // ---- In the app: choose, clean up, put back, delete ----

    private (ReviewSession Session, string Keep, string Extra, byte[] Full) Chosen(double start = 2, double end = 6)
    {
        byte[] full = Video();
        string keep = _box.Write(@"Album\film.mov", full, new DateTime(2019, 5, 4, 3, 2, 1, DateTimeKind.Utc)), extra = _box.Write(@"Backup\film.mov", full);
        var session = _box.Session();
        Sandbox.Decide(session, (keep, "k"), (extra, "r"));
        session.Decide(new Dictionary<int, string?>(), null, new Dictionary<int, TrimChoice?> { [0] = new(start, end) });
        return (session, keep, extra, full);
    }

    private (MoveRun Run, TrimOutcome Outcome) CleanUp(ReviewSession session)
    {
        var plan = _box.Mover.Plan(session);
        var moved = _box.Mover.Execute(plan, session);
        var run = _box.Journal.Runs.Single(r => r.Id == moved.RunId);
        Refresh(session);
        _box.Mover.Check(run);
        var outcome = _box.Mover.Trim(run, plan, session);
        Refresh(session);
        return (run, outcome);
    }

    private void Refresh(ReviewSession session)
    {
        var (gone, moved) = _box.Journal.WhereAre(session.Scan.Id);
        session.SetGone(gone, new SuggestionRules { TemporaryWords = [] }, moved);
    }

    [Fact]
    public void Choosing_changes_no_file()
    {
        var (session, keep, extra, full) = Chosen();
        var plan = _box.Mover.Plan(session);
        var trim = Assert.Single(plan.Trims);
        Assert.Null(trim.Problem);
        Assert.True(trim.NewSize < trim.Size);
        Assert.Equal(full, File.ReadAllBytes(keep));
        Assert.Equal(full, File.ReadAllBytes(extra));
        Assert.False(Directory.Exists(_box.Holding));
    }

    [Fact]
    public void The_full_video_waits_and_can_be_put_back()
    {
        var (session, keep, extra, full) = Chosen();
        var (run, outcome) = CleanUp(session);
        Assert.Equal((1, 0), (outcome.Trimmed, outcome.Problems.Count));
        Assert.True(new FileInfo(keep).Length < full.Length);
        Assert.Equal(new DateTime(2019, 5, 4, 3, 2, 1, DateTimeKind.Utc), File.GetLastWriteTimeUtc(keep));
        var held = run.Items.Single(i => i.Kind == MoveKind.FullVideo);
        Assert.Equal(full, File.ReadAllBytes(held.Held));
        Assert.Empty(Directory.GetFiles(_box.Holding, "*unfinished*", SearchOption.AllDirectories));

        _box.Reopen();
        var back = _box.Mover.Restore(_box.Journal.Runs.Single());
        Assert.Equal((2, 0, 0), (back.Restored, back.Renamed, back.Problems.Count));
        Assert.Equal(full, File.ReadAllBytes(keep));
        Assert.Equal(full, File.ReadAllBytes(extra));
        Assert.False(Directory.Exists(_box.Holding));
    }

    [Fact]
    public void A_trimmed_video_that_was_changed_later_is_not_removed_by_putting_back()
    {
        var (session, keep, _, full) = Chosen();
        var (run, _) = CleanUp(session);
        File.WriteAllText(keep, "edited by someone");
        _box.Mover.Restore(run);
        Assert.Equal("edited by someone", File.ReadAllText(keep));
        Assert.Equal(full, File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(keep)!, "film (restored).mov")));
    }

    [Fact]
    public void Full_videos_need_an_approval_of_their_own()
    {
        var (session, keep, _, _) = Chosen();
        var (run, _) = CleanUp(session);
        var held = run.Items.Single(i => i.Kind == MoveKind.FullVideo);
        var first = _box.Mover.Delete(run, Mover.ApprovalFor(run));
        Assert.Equal((1, 0), (first.Deleted, first.Problems.Count)); // the extra copy, compared with the full video in the holding folder
        Assert.True(File.Exists(held.Held));
        var second = _box.Mover.Delete(run, Mover.ApprovalFor(run, true));
        Assert.Equal((1, 0), (second.Deleted, second.Problems.Count));
        Assert.True(File.Exists(keep));
        Assert.False(Directory.Exists(_box.Holding));
    }

    [Fact]
    public void The_order_of_deleting_does_not_matter()
    {
        var (session, keep, _, _) = Chosen();
        var (run, _) = CleanUp(session);
        Assert.Equal(1, _box.Mover.Delete(run, Mover.ApprovalFor(run, true)).Deleted);
        Assert.Equal(1, _box.Mover.Delete(run, Mover.ApprovalFor(run)).Deleted);
        Assert.True(File.Exists(keep));
    }

    [Fact]
    public void Nothing_full_is_deleted_when_the_trimmed_video_is_missing()
    {
        var (session, keep, _, full) = Chosen();
        var (run, _) = CleanUp(session);
        File.Delete(keep);
        Assert.Equal(0, _box.Mover.Delete(run, Mover.ApprovalFor(run, true)).Deleted);
        Assert.Equal(full, File.ReadAllBytes(run.Items.Single(i => i.Kind == MoveKind.FullVideo).Held));
    }

    [Fact]
    public void A_power_cut_between_the_two_steps_brings_the_full_video_back()
    {
        var (session, keep, _, full) = Chosen();
        _box.Mover.BeforeTrimmed = () => throw new InvalidOperationException("power cut");
        Assert.Throws<InvalidOperationException>(() => CleanUp(session));
        Assert.False(File.Exists(keep));
        _box.Reopen();
        Assert.Equal(full, File.ReadAllBytes(keep));
        Assert.Equal(MoveState.Restored, _box.Journal.Runs.Single().Items.Single(i => i.Kind == MoveKind.FullVideo).State);
    }

    [Fact]
    public void A_wrong_length_or_a_changed_file_leaves_the_original_alone()
    {
        var (session, keep, _, full) = Chosen();
        _box.Mover.LengthOf = _ => 99;
        var (_, outcome) = CleanUp(session);
        Assert.Equal(0, outcome.Trimmed);
        Assert.Equal(full, File.ReadAllBytes(keep));
        Assert.Empty(Directory.GetFiles(_box.Holding, "*unfinished*", SearchOption.AllDirectories));
    }

    [Fact]
    public void The_choice_is_remembered_and_one_copy_always_stays()
    {
        string save = Path.Combine(_box.Root, "decisions.json");
        byte[] full = Video();
        string a = _box.Write(@"A\film.mov", full), b = _box.Write(@"B\film.mov", full);
        var scan = _box.Scan();
        var session = new ReviewSession(scan, new SuggestionRules(), [], save);
        session.Decide(new Dictionary<int, string?>(), null, new Dictionary<int, TrimChoice?> { [0] = new(1, 2) });
        Sandbox.Decide(session, (b, "r"));
        var again = new ReviewSession(scan, new SuggestionRules(), [], save);
        Assert.Equal(new TrimChoice(1, 2), again.Trims[0]);
        again.SetGone([Sandbox.Id(again, a)], new SuggestionRules()); // the copy that stayed was trimmed, so B counts again
        Assert.False(again.IsRemoved(Sandbox.Id(again, b)));
        Assert.Throws<ArgumentException>(() => session.Decide(new Dictionary<int, string?>(), null, new Dictionary<int, TrimChoice?> { [0] = new(5, 2) }));
    }

    private sealed class Cut : Exception;

    [Fact]
    public void A_power_cut_right_after_the_trimmed_video_took_the_place()
    {
        var (session, keep, _, full) = Chosen();
        JsonLines<MoveJournal.Line>.BeforeWrite = (_, line) => { if (System.Text.Encoding.UTF8.GetString(line).Contains("\"kind\":\"trimmed\"")) throw new Cut(); };
        try { Assert.Throws<Cut>(() => CleanUp(session)); } finally { JsonLines<MoveJournal.Line>.BeforeWrite = null; }
        _box.Reopen();
        var item = _box.Journal.Runs.Single().Items.Single(i => i.Kind == MoveKind.FullVideo);
        Assert.Equal(full, File.ReadAllBytes(item.State == MoveState.Held ? item.Held : keep)); // nothing is lost
        Assert.True(item.State != MoveState.Held || item.IsReplaced, $"The full video is {item.State}, but the app does not know that a trimmed one is in its place.");
    }

    [Theory]
    [InlineData("before")] [InlineData("half")] [InlineData("after")]
    public void A_kill_at_every_step_of_a_trim_loses_nothing(string mode)
    {
        for (int step = 0; ; step++)
        {
            using var other = new TrimTests();
            var (session, keep, extra, full) = other.Chosen();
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
            try { other.CleanUp(session); other._box.Mover.Restore(other._box.Journal.Runs.Single()); } catch (Cut) { }
            JsonLines<MoveJournal.Line>.BeforeWrite = null;
            other._box.Reopen();
            string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(full));
            Assert.True(Sandbox.Contents(other._box.Files, other._box.Holding).Count(h => h == hash) == 2, $"{mode} {step}");
            foreach (var run in other._box.Journal.Runs) Assert.Empty(other._box.Mover.Restore(run).Problems);
            Assert.True(Sandbox.Contents(other._box.Files).Count(h => h == hash) == 2, $"{mode} {step}");
            if (!cut) return;
        }
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void the_full_video_is_not_deleted_when_the_trimmed_one_was_damaged(bool longAgo)
    {
        var (session, keep, _, full) = Chosen();
        var (run, _) = CleanUp(session);
        byte[] good = File.ReadAllBytes(keep);
        var date = File.GetLastWriteTimeUtc(keep);
        using (var f = new FileStream(keep, FileMode.Open, FileAccess.Write)) f.Write(new byte[good.Length]); // a bad disk: same size, same date, only zeros
        File.SetLastWriteTimeUtc(keep, date);
        if (longAgo)
        {
            string log = Directory.GetFiles(Path.Combine(_box.Data, "moves")).Single();
            File.WriteAllText(log, System.Text.RegularExpressions.Regex.Replace(File.ReadAllText(log), "\"at\":\"20\\d\\d", "\"at\":\"2020"));
            _box.Reopen(); run = _box.Journal.Runs.Single();
        }
        _box.Mover.Delete(run, Mover.ApprovalFor(run, true));
        _box.Mover.Delete(run, Mover.ApprovalFor(run));
        string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(full));
        Assert.True(Sandbox.Contents(_box.Files, _box.Holding).Contains(hash), "Only zeros are left of this video.");
    }

    [Fact]
    public void another_drive_with_the_same_files_does_not_settle_a_trim()
    {
        var (session, keep, _, _) = Chosen();
        JsonLines<MoveJournal.Line>.BeforeWrite = (_, line) => { if (System.Text.Encoding.UTF8.GetString(line).Contains("\"kind\":\"trimmed\"")) throw new InvalidOperationException("cut"); };
        try { Assert.Throws<InvalidOperationException>(() => CleanUp(session)); } finally { JsonLines<MoveJournal.Line>.BeforeWrite = null; }
        string log = Directory.GetFiles(Path.Combine(_box.Data, "moves")).Single(), volume = $"\"volume\":{_box.Journal.Runs.Single().Items.Single(i => i.Kind == MoveKind.FullVideo).Volume},";
        File.WriteAllText(log, File.ReadAllText(log).Replace(volume, "\"volume\":12345,")); // the backup drive has the letter now, with a copy of the trimmed video
        string real = keep + ".real";
        File.Move(keep, real); File.Copy(real, keep);
        _box.Reopen();
        File.WriteAllText(log, File.ReadAllText(log).Replace("\"volume\":12345,", volume)); // the right drive is back
        File.Delete(keep); File.Move(real, keep);
        _box.Reopen();
        var run = _box.Journal.Runs.Single();
        var r = _box.Mover.Delete(run, Mover.ApprovalFor(run, true));
        Assert.True(r.Deleted == 1, "The full video can never be emptied: " + r.Problems.FirstOrDefault()?.Reason);
    }
}