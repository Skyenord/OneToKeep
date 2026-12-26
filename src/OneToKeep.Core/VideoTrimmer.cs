using System.Buffers.Binary;
using System.Text;

namespace OneToKeep.Core;

/// <summary>This video can't be trimmed without a risk, with a reason for the person.</summary>
public sealed class TrimException(string message) : Exception(message);

/// <param name="Start">Where the trimmed video really starts, in seconds. It is the last full picture at or before the wanted start.</param>
/// <param name="Size">The size of the trimmed file.</param>
public sealed record TrimResult(double Start, double End, long Size);

/// <summary>
/// Shortens MP4 and MOV files without encoding them again. The pictures and sound that stay are copied byte for byte,
/// and dates, places and other details stay as they are. Only the lists that say where each picture is are written again.
/// Anything in a file that this class does not fully understand makes it refuse, so nothing gets lost unnoticed.
/// </summary>
public sealed class VideoTrimmer
{
    private static readonly string[] Extensions = [".mp4", ".mov", ".m4v"];
    private static readonly string[] Containers = ["moov", "trak", "edts", "mdia", "minf", "stbl"];
    private static readonly string[] PlainSound = ["sowt", "twos", "raw ", "lpcm", "in24", "in32", "fl32", "fl64", "NONE"];

    private const int LargestIndex = 1 << 28;

    public static bool CanTry(string path) => Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    // ---- Reading ----

    private sealed class Box(string type, byte[] data)
    {
        public string Type { get; } = type;
        public byte[] Data { get; } = data;
        public List<Box>? Children { get; init; }
        public Box? Find(string path)
        {
            Box? at = this;
            foreach (string part in path.Split('/')) at = at?.Children?.FirstOrDefault(c => c.Type == part);
            return at;
        }
        public Box Need(string path) => Find(path) ?? throw new TrimException("This video is stored in an unusual way.");
    }

    private sealed class Track
    {
        public required Box Trak;
        public required string Handler;
        public required long Scale;
        public int Count;
        public int FixedSize;          // bytes for each sample, or 0 when Sizes is used
        public int ListedSize;         // the number the file itself gives, which old sound tracks write as 1
        public int[]? Sizes;
        public long FixedDuration;     // or 0 when Times is used
        public long[]? Times;          // one more than Count, so the end is known
        public int[]? Shifts;          // from decoding order to showing order
        public int[]? Sync;            // samples that need no earlier one, or null when none does
        public bool PlainSound;
        public required long[] ChunkAt;
        public required int[] ChunkFirst; // one more than the number of chunks
        public required int[] ChunkKind;
        public long Delay, MediaStart, Length; // the edit list: wait, then show the media from here, for this long (first and last in movie time)

        public long Time(int i) => Times != null ? Times[i] : i * FixedDuration;
        public long Shown(int i) => Time(i) + (Shifts?[i] ?? 0);
        public int SizeOf(int i) => Sizes != null ? Sizes[i] : FixedSize;
        public long Bytes(int from, int to)
        {
            if (Sizes == null) return (long)FixedSize * (to - from);
            long sum = 0;
            for (int i = from; i < to; i++) sum += Sizes[i];
            return sum;
        }
        /// <summary>The first sample that ends after this time.</summary>
        public int At(long time)
        {
            int low = 0, high = Count;
            while (low < high) { int mid = (int)(((long)low + high) / 2); if (Time(mid + 1) > time) high = mid; else low = mid + 1; }
            return low;
        }
    }

    private sealed record Part(Track Track, int First, int Count, int Kind, long At, long Length);
    /// <param name="From">The first sample that stays.</param>
    /// <param name="To">One past the last.</param>
    /// <param name="Skip">Samples right after the first one that do not stay, because they are shown before it and need pictures that are cut away.</param>
    private sealed record Cut(Track Track, int From, int To, int Skip, long Delay, long MediaStart, long Length)
    {
        public int Count => To == From ? 0 : To - From - Skip;
        /// <summary>The time that the skipped samples took.</summary>
        public long Gap => Skip == 0 ? 0 : Track.Time(From + 1 + Skip) - Track.Time(From + 1);
        /// <summary>The number that a sample of the trimmed video had in the original.</summary>
        public int Old(int i) => i == 0 ? From : From + Skip + i;
        public bool Keeps(long n) => n >= From && n < To && (n == From || n > From + Skip);
        /// <summary>The first picture is shown right away, and all others keep their distance to it.</summary>
        public int Shift(int i) => (int)((Track.Shifts?[Old(i)] ?? 0) - (i == 0 ? Gap : 0));
        /// <summary>When a sample is decoded, counted from the first one.</summary>
        public long Time(int i) => Track.Time(Old(i)) - Track.Time(From) - (i == 0 ? 0 : Gap);
    }

    private readonly Stream _source;
    private readonly List<(string Type, long At, long Length)> _top = [];
    private readonly Box _moov;
    private readonly long _scale;
    private readonly List<Track> _tracks = [];
    private readonly Track _main;

    /// <summary>The length of the video in seconds.</summary>
    public double Length { get; }
    /// <summary>Moments, in seconds, where a trimmed video can start.</summary>
    public IReadOnlyList<double> Starts { get; }
    /// <summary>Bytes in the media part that no track mentions, such as padding.</summary>
    internal long Unlisted { get; }

    public VideoTrimmer(Stream source)
    {
        _source = source;
        try
        {
            (_moov, long media) = ReadTop();
            var movie = _moov.Need("mvhd").Data;
            _scale = U32(movie, movie[0] == 1 ? 20 : 12);
            if (_scale == 0) throw new TrimException("This video is stored in an unusual way.");
            if (_moov.Children!.Any(b => b.Type is "mvex" or "cmov")) throw new TrimException("This video is stored in many small parts, so it can't be trimmed here.");
            foreach (var trak in _moov.Children!.Where(b => b.Type == "trak")) _tracks.Add(ReadTrack(trak));
            _main = _tracks.FirstOrDefault(t => t.Handler == "vide" && t.Count > 1) ?? throw new TrimException("No video was found in this file.");
            Length = (_main.Delay + _main.Length) / (double)_scale;
            var starts = (_main.Sync ?? Enumerable.Range(0, _main.Count)).Select(i => Seconds(_main, Math.Max(_main.MediaStart, _main.Shown(i)))).Where(s => s < Length);
            Starts = starts.Prepend(0).Distinct().Order().ToList();
            Unlisted = Math.Max(0, media - _tracks.Sum(t => t.Bytes(0, t.Count)));
            // iPhones leave old copies of the lists between the pictures. A large part that is not listed could be something else.
            if (Unlisted > 1 << 20 && Unlisted > media / 100) throw new TrimException("This video holds something besides pictures and sound, so it can't be trimmed safely.");
        }
        catch (Exception e) when (e is IndexOutOfRangeException or ArgumentException or OverflowException or EndOfStreamException)
        {
            throw new TrimException("This video is damaged or stored in an unusual way.");
        }
    }

    private static double SecondsOf(long value, long scale) => value / (double)scale;
    private double Seconds(Track t, long media) => SecondsOf(t.Delay, _scale) + SecondsOf(media - t.MediaStart, t.Scale);

    private static uint U32(byte[] d, int at) => BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(at, 4));
    private static int I32(byte[] d, int at) => BinaryPrimitives.ReadInt32BigEndian(d.AsSpan(at, 4));
    private static long I64(byte[] d, int at) => BinaryPrimitives.ReadInt64BigEndian(d.AsSpan(at, 8));

    private (Box Moov, long Media) ReadTop()
    {
        Box? moov = null;
        long media = 0;
        byte[] head = new byte[16];
        for (long at = 0; at < _source.Length;)
        {
            if (_source.Length - at < 8) throw new TrimException("There is something extra at the end of this video, so it can't be trimmed safely.");
            _source.Position = at;
            _source.ReadExactly(head, 0, 8);
            long size = U32(head, 0), start = 8;
            string type = Encoding.Latin1.GetString(head, 4, 4);
            if (size == 1) { _source.ReadExactly(head, 8, 8); size = I64(head, 8); start = 16; }
            else if (size == 0) size = _source.Length - at;
            if (size < start || size > _source.Length - at) throw new TrimException("There is something extra or missing in this video, so it can't be trimmed safely.");
            switch (type)
            {
                case "moov":
                    if (moov != null || size > LargestIndex) throw new TrimException("This video is stored in an unusual way.");
                    byte[] data = new byte[size - start];
                    _source.ReadExactly(data);
                    moov = new Box(type, []) { Children = Split(data) };
                    break;
                case "mdat": media += size - start; break;
                case "ftyp" or "uuid" or "udta" or "meta" or "pnot" or "PICT" or "free" or "skip" or "wide": break;
                default: throw new TrimException("This video has a part that this app does not know, so it can't be trimmed safely.");
            }
            if (type is "ftyp" or "uuid" or "udta" or "meta" or "pnot" or "PICT") _top.Add((type, at, size));
            at += size;
        }
        return (moov ?? throw new TrimException("This is not a complete MP4 or MOV video."), media);
    }

    private static List<Box> Split(byte[] d)
    {
        var list = new List<Box>();
        for (int at = 0; at < d.Length;)
        {
            if (d.Length - at < 8)
            {
                if (d.AsSpan(at).ContainsAnyExcept((byte)0)) throw new TrimException("This video is stored in an unusual way.");
                list.Add(new Box("", d[at..])); // QuickTime may end a list with zeros
                break;
            }
            long size = U32(d, at);
            if (size < 8 || size > d.Length - at)
            {
                if (size == 0 && !d.AsSpan(at).ContainsAnyExcept((byte)0)) { list.Add(new Box("", d[at..])); break; }
                throw new TrimException("This video is stored in an unusual way.");
            }
            string type = Encoding.Latin1.GetString(d, at + 4, 4);
            byte[] data = d[(at + 8)..(int)(at + size)];
            list.Add(Containers.Contains(type) ? new Box(type, []) { Children = Split(data) } : new Box(type, data));
            at += (int)size;
        }
        return list;
    }

    private Track ReadTrack(Box trak)
    {
        var table = trak.Need("mdia/minf/stbl");
        foreach (var b in table.Children!)
            if (b.Type is not ("stsd" or "stts" or "ctts" or "cslg" or "stss" or "stps" or "stsc" or "stsz" or "stco" or "co64" or "sdtp" or "sbgp" or "csgm" or "sgpd" or "free" or "")) throw new TrimException("This video has details that this app can't shorten safely.");
        byte[] sizes = table.Need("stsz").Data, times = table.Need("stts").Data, chunks = table.Need("stsc").Data, described = table.Need("stsd").Data, media = trak.Need("mdia/mdhd").Data;
        string handler = Encoding.Latin1.GetString(trak.Need("mdia/hdlr").Data, 8, 4);
        int count = checked((int)U32(sizes, 8)), listed = checked((int)U32(sizes, 4));

        long[] at;
        if (table.Find("co64") is { } wide) { at = new long[U32(wide.Data, 4)]; for (int i = 0; i < at.Length; i++) at[i] = I64(wide.Data, 8 + i * 8); }
        else { var near = table.Need("stco").Data; at = new long[U32(near, 4)]; for (int i = 0; i < at.Length; i++) at[i] = U32(near, 8 + i * 4); }
        var track = new Track { Trak = trak, Handler = handler, Scale = U32(media, media[0] == 1 ? 20 : 12), Count = count, ChunkAt = at, ChunkFirst = new int[at.Length + 1], ChunkKind = new int[at.Length], ListedSize = listed };
        if (track.Scale == 0) throw new TrimException("This video is stored in an unusual way.");

        // How large is each sample?
        if (listed == 0) { track.Sizes = new int[count]; for (int i = 0; i < count; i++) track.Sizes[i] = checked((int)U32(sizes, 12 + i * 4)); }
        else
        {
            track.FixedSize = listed;
            if (handler == "soun")
            {
                string code = Encoding.Latin1.GetString(described, 12, 4);
                track.PlainSound = PlainSound.Contains(code) && U32(described, 4) == 1;
                int version = BinaryPrimitives.ReadUInt16BigEndian(described.AsSpan(24, 2));
                int frame = version == 2 ? 0 : BinaryPrimitives.ReadUInt16BigEndian(described.AsSpan(32, 2)) * BinaryPrimitives.ReadUInt16BigEndian(described.AsSpan(34, 2)) / 8;
                if (listed == 1 && track.PlainSound && frame > 0) track.FixedSize = frame; // old files write 1 here
                else if (listed == 1) throw new TrimException("The sound in this video is stored in an old way that can't be shortened safely.");
            }
        }

        // When is each sample decoded, and how much later is it shown?
        int entries = checked((int)U32(times, 4));
        if (entries == 1) { if (U32(times, 8) != count) throw new TrimException("The lists in this video do not agree."); track.FixedDuration = U32(times, 12); }
        if (track.FixedDuration == 0)
        {
            track.Times = new long[count + 1];
            int n = 0;
            for (int e = 0; e < entries; e++) for (uint k = U32(times, 8 + e * 8), d = U32(times, 12 + e * 8); k > 0; k--, n++) track.Times[n + 1] = track.Times[n] + d;
            if (n != count) throw new TrimException("The lists in this video do not agree.");
        }
        if (table.Find("ctts") is { } later)
        {
            track.Shifts = new int[count];
            int n = 0;
            for (int e = 0; e < U32(later.Data, 4); e++) for (uint k = U32(later.Data, 8 + e * 8); k > 0; k--) track.Shifts[n++] = I32(later.Data, 12 + e * 8);
            if (n != count) throw new TrimException("The lists in this video do not agree.");
        }
        if (table.Find("stss") is { } sync)
        {
            track.Sync = new int[U32(sync.Data, 4)];
            for (int i = 0; i < track.Sync.Length; i++) track.Sync[i] = checked((int)U32(sync.Data, 8 + i * 4)) - 1;
            if (track.Sync.Length == 0 || track.Sync[0] != 0 || track.Sync[^1] >= count) throw new TrimException("This video does not start with a full picture, so it can't be trimmed safely.");
        }

        // Which samples are in which chunk, and where?
        int sample = 0, runs = checked((int)U32(chunks, 4));
        for (int r = 0; r < runs; r++)
        {
            int first = I32(chunks, 8 + r * 12) - 1, last = r + 1 < runs ? I32(chunks, 20 + r * 12) - 1 : at.Length;
            for (int c = first; c < last; c++) { track.ChunkFirst[c] = sample; track.ChunkKind[c] = I32(chunks, 16 + r * 12); sample = checked(sample + I32(chunks, 12 + r * 12)); }
        }
        track.ChunkFirst[at.Length] = sample;
        if (sample != count) throw new TrimException("The lists in this video do not agree.");
        for (int c = 0; c < at.Length; c++) if (at[c] < 0 || at[c] + track.Bytes(track.ChunkFirst[c], track.ChunkFirst[c + 1]) > _source.Length) throw new TrimException("A part of this video is missing or in another file.");

        // The edit list: an optional wait, then one part of the media at normal speed.
        track.Length = (long)Math.Round(track.Time(count) * (double)_scale / track.Scale);
        if (trak.Find("edts/elst") is { } edits)
        {
            byte[] d = edits.Data;
            bool longer = d[0] == 1;
            int n = checked((int)U32(d, 4)), step = longer ? 20 : 12, used = 0;
            long total = track.Length;
            for (int e = 0; e < n; e++)
            {
                int p = 8 + e * step;
                long length = longer ? I64(d, p) : U32(d, p), start = longer ? I64(d, p + 8) : I32(d, p + 4);
                if (start == -1 && used == 0) { track.Delay += length; continue; }
                if (start < 0 || used++ > 0 || U32(d, p + step - 4) != 0x10000) throw new TrimException("This video was already edited in a way that can't be shortened safely.");
                track.MediaStart = start;
                long rest = Math.Max(0, total - (long)Math.Round(start * (double)_scale / track.Scale));
                track.Length = length == 0 ? rest : length;
            }
        }
        return track;
    }

    // ---- Deciding what stays ----

    private (List<Cut> Cuts, double Start, double End) Choose(double start, double end)
    {
        if (!(start >= 0) || !(end > start) || double.IsInfinity(end)) throw new TrimException("Choose an end after the start.");
        var main = _main;
        end = Math.Min(end, Length);
        // The last full picture at or before the wanted start, so nothing that was wanted is lost.
        int first = 0;
        foreach (int i in (main.Sync ?? Enumerable.Range(0, main.Count)).TakeWhile(i => Seconds(main, main.Shown(i)) <= start + 0.0005).Reverse()) if (Before(main, i) >= 0) { first = i; break; }
        long media = Math.Max(main.MediaStart, main.Shown(first));
        double from = first == 0 ? 0 : Seconds(main, media);
        if (first == 0) media = main.MediaStart;
        if (end - from < 0.1) throw new TrimException("The part to keep is too short.");

        var cuts = new List<Cut>();
        foreach (var t in _tracks)
        {
            double wait = SecondsOf(t.Delay, _scale), stops = wait + SecondsOf(t.Length, _scale);
            long a = t == main ? media : t.MediaStart + (long)Math.Round(Math.Max(0, from - wait) * t.Scale);
            long b = t.MediaStart + (long)Math.Round((Math.Min(end, stops) - wait) * t.Scale);
            if (t.Count == 0 || b <= a)
            {
                if (t.Count > 0 && t.Handler is "soun" or "vide") throw new TrimException("The sound or picture stops before this part, so it can't be trimmed safely.");
                cuts.Add(new Cut(t, 0, 0, 0, 0, 0, 0));
                continue;
            }
            int lo;
            if (t == main) lo = first;
            else if (t.Sync != null) { lo = 0; foreach (int i in t.Sync.TakeWhile(i => t.Shown(i) <= a).Reverse()) if (Before(t, i) >= 0) { lo = i; break; } }
            else { lo = Math.Min(t.At(a), t.Count - 1); if (t.Handler == "soun" && !t.PlainSound && lo > 0) lo--; } // sound decoders need one more to warm up
            int hi = t.Count;
            if (end < Length - 0.0005) while (hi > lo + 1 && t.Shown(hi - 1) >= b) hi--;
            long delay = (long)Math.Round(Math.Max(0, wait - from) * _scale);
            var cut = new Cut(t, lo, hi, Math.Min(Before(t, lo), hi - lo - 1), delay, 0, Math.Max(1, (long)Math.Round(SecondsOf(b - a, t.Scale) * _scale)));
            cuts.Add(cut with { MediaStart = a - t.Time(lo) - cut.Gap });
        }
        return (cuts, from, end);
    }

    /// <summary>How many samples right after this full picture are shown before it, or -1 when a video can't start here.</summary>
    private static int Before(Track t, int first)
    {
        if (first == 0 || t.Shifts == null || t.Sync == null) return 0;
        long shown = t.Shown(first);
        int skip = 0;
        while (first + 1 + skip < t.Count && t.Shown(first + 1 + skip) < shown) skip++;
        for (int i = first + 1 + skip; i < t.Count; i++) if (t.Shown(i) < shown) return -1;
        return t.Shifts[first] < t.Time(first + 1 + skip) - t.Time(first + 1) ? -1 : skip;
    }

    private static List<Part> PartsOf(List<Cut> cuts)
    {
        var parts = new List<Part>();
        foreach (var c in cuts)
            for (int k = 0; k < c.Track.ChunkAt.Length; k++)
            {
                Add(c, k, c.From, c.Skip > 0 ? c.From + 1 : c.To);
                if (c.Skip > 0) Add(c, k, c.From + 1 + c.Skip, c.To);
            }
        return parts.OrderBy(p => p.At).ToList(); // the same mix of sound and pictures as before

        void Add(Cut c, int k, int from, int to)
        {
            int a = Math.Max(from, c.Track.ChunkFirst[k]), b = Math.Min(to, c.Track.ChunkFirst[k + 1]);
            if (a < b) parts.Add(new Part(c.Track, a, b - a, c.Track.ChunkKind[k], c.Track.ChunkAt[k] + c.Track.Bytes(c.Track.ChunkFirst[k], a), c.Track.Bytes(a, b)));
        }
    }

    /// <summary>What the trimmed video would be, without making it.</summary>
    public TrimResult Look(double start, double end)
    {
        var (cuts, from, to) = Choose(start, end);
        var parts = PartsOf(cuts);
        long media = parts.Sum(p => p.Length);
        return new TrimResult(from, to, _top.Sum(t => t.Length) + (media > uint.MaxValue - 64 ? 16 : 8) + media + Index(cuts, parts, 0).Length);
    }

    // ---- Writing ----

    /// <summary>Writes the trimmed video, then reads it back and compares everything in it with the original.</summary>
    public TrimResult Write(Stream target, double start, double end, Action<long>? written = null, CancellationToken stop = default)
    {
        var (cuts, from, to) = Choose(start, end);
        var parts = PartsOf(cuts);
        long media = parts.Sum(p => p.Length), done = 0;
        target.SetLength(0);
        byte[] buffer = new byte[1 << 22];
        foreach (var (_, at, length) in _top) Copy(at, length);
        byte[] head = new byte[media > uint.MaxValue - 64 ? 16 : 8];
        BinaryPrimitives.WriteUInt32BigEndian(head, head.Length == 16 ? 1 : (uint)(media + 8));
        Encoding.Latin1.GetBytes("mdat", head.AsSpan(4));
        if (head.Length == 16) BinaryPrimitives.WriteInt64BigEndian(head.AsSpan(8), media + 16);
        target.Write(head);
        long begin = target.Position;
        foreach (var p in parts) Copy(p.At, p.Length);
        target.Write(Index(cuts, parts, begin));
        target.Flush();
        Compare(target, cuts, parts, buffer, stop);
        return new TrimResult(from, to, target.Length);

        void Copy(long at, long length)
        {
            _source.Position = at;
            while (length > 0)
            {
                stop.ThrowIfCancellationRequested();
                int n = (int)Math.Min(buffer.Length, length);
                _source.ReadExactly(buffer, 0, n);
                target.Write(buffer, 0, n);
                length -= n;
                written?.Invoke(done += n);
            }
        }
    }

    /// <summary>Reads the new file as if it were any video, and checks each picture, sound and time against the original.</summary>
    private void Compare(Stream target, List<Cut> cuts, List<Part> parts, byte[] x, CancellationToken stop)
    {
        static TrimException Wrong() => new("The trimmed video was not exactly right, so it was not used.");
        var made = new VideoTrimmer(target);
        if (made._tracks.Count != cuts.Count || made.Unlisted != 0) throw Wrong();
        for (int t = 0; t < cuts.Count; t++)
        {
            Cut cut = cuts[t];
            Track now = made._tracks[t], old = cut.Track;
            if (now.Count != cut.Count || now.Delay != cuts[t].Delay || now.MediaStart != cuts[t].MediaStart || now.FixedSize != old.FixedSize) throw Wrong();
            for (int i = 0; i < now.Count; i++)
            {
                if (now.SizeOf(i) != old.SizeOf(cut.Old(i)) || now.Time(i) != cut.Time(i) || now.Time(i + 1) - now.Time(i) != old.Time(cut.Old(i) + 1) - old.Time(cut.Old(i))) throw Wrong();
                if (now.Shown(i) - now.Shown(0) != old.Shown(cut.Old(i)) - old.Shown(cut.From)) throw Wrong();
            }
            if (now.Count > 0 && !(now.Sync ?? []).Select(cut.Old).SequenceEqual((old.Sync ?? []).Where(s => cut.Keeps(s)))) throw Wrong();
        }
        var mine = PartsOf(made._tracks.Select(t => new Cut(t, 0, t.Count, 0, 0, 0, 0)).ToList());
        if (mine.Count != parts.Count) throw Wrong();
        byte[] y = new byte[x.Length];
        for (int i = 0; i < parts.Count; i++)
        {
            Part a = parts[i], b = mine[i];
            if (a.Length != b.Length || a.Count != b.Count || a.Kind != b.Kind || made._tracks.IndexOf(b.Track) != _tracks.IndexOf(a.Track)) throw Wrong();
            for (long at = 0; at < a.Length;)
            {
                stop.ThrowIfCancellationRequested();
                int n = (int)Math.Min(x.Length, a.Length - at);
                _source.Position = a.At + at; _source.ReadExactly(x, 0, n);
                target.Position = b.At + at; target.ReadExactly(y, 0, n);
                if (!x.AsSpan(0, n).SequenceEqual(y.AsSpan(0, n))) throw Wrong();
                at += n;
            }
        }
    }

    // ---- The new lists ----

    private sealed class Bytes
    {
        private readonly MemoryStream _to = new();
        public Bytes Raw(ReadOnlySpan<byte> d) { _to.Write(d); return this; }
        public Bytes U(long v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteUInt32BigEndian(b, checked((uint)v)); _to.Write(b); return this; }
        public Bytes I(int v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteInt32BigEndian(b, v); _to.Write(b); return this; }
        public Bytes L(long v) { Span<byte> b = stackalloc byte[8]; BinaryPrimitives.WriteInt64BigEndian(b, v); _to.Write(b); return this; }
        public byte[] Done() => _to.ToArray();
    }

    private static byte[] Boxed(string type, byte[] data) => new Bytes().U(data.Length + 8L).Raw(Encoding.Latin1.GetBytes(type)).Raw(data).Done();

    /// <summary>Puts a box together again. Boxes that are not in the list of changes are copied as they were.</summary>
    private static byte[] Build(Box box, Dictionary<Box, byte[]> changes)
    {
        if (changes.TryGetValue(box, out var ready)) return ready;
        if (box.Type == "") return box.Data;
        if (box.Children == null) return Boxed(box.Type, box.Data);
        var inside = new Bytes();
        foreach (var c in box.Children) inside.Raw(Build(c, changes));
        return Boxed(box.Type, inside.Done());
    }

    private byte[] Index(List<Cut> cuts, List<Part> parts, long begin)
    {
        var changes = new Dictionary<Box, byte[]>();
        long longest = 0, last = begin + parts.Sum(p => p.Length);
        var places = parts.Select((p, i) => (p, i)).ToList();
        long[] at = new long[parts.Count];
        for (int i = 0; i < at.Length; i++) at[i] = i == 0 ? begin : at[i - 1] + parts[i - 1].Length;
        var mine = parts.Select((Part, i) => (Part, At: at[i])).ToLookup(p => p.Part.Track);
        foreach (var c in cuts)
        {
            var t = c.Track;
            long length = c.To == c.From ? 0 : c.Delay + c.Length;
            longest = Math.Max(longest, length);
            var head = t.Trak.Need("tkhd");
            byte[] edits = Edits(c);
            byte[] newHead = Boxed("tkhd", WithLength(head.Data, length, head.Data[0] == 1 ? 28 : 20));
            if (t.Trak.Find("edts") is { } old) { changes[head] = newHead; changes[old] = edits; }
            else changes[head] = [.. newHead, .. edits];
            var media = t.Trak.Need("mdia/mdhd");
            changes[media] = Boxed("mdhd", WithLength(media.Data, t.Time(c.To) - t.Time(c.From) - c.Gap, media.Data[0] == 1 ? 24 : 16));
            Lists(c, mine[t].ToList(), last, changes);
        }
        var movie = _moov.Need("mvhd");
        changes[movie] = Boxed("mvhd", WithLength(movie.Data, longest, movie.Data[0] == 1 ? 24 : 16));
        return Build(_moov, changes);
    }

    private static byte[] WithLength(byte[] data, long length, int at)
    {
        byte[] copy = [.. data];
        if (data[0] == 1) BinaryPrimitives.WriteInt64BigEndian(copy.AsSpan(at), length); else BinaryPrimitives.WriteUInt32BigEndian(copy.AsSpan(at), checked((uint)length));
        return copy;
    }

    private static byte[] Edits(Cut c)
    {
        if (c.To == c.From) return Boxed("edts", Boxed("elst", new Bytes().U(0).U(0).Done()));
        bool wide = c.MediaStart > int.MaxValue || c.Length > uint.MaxValue || c.Delay > uint.MaxValue;
        var b = new Bytes().U(wide ? 1L << 24 : 0).U(c.Delay > 0 ? 2 : 1);
        void Add(long length, long start) { if (wide) b.L(length).L(start); else b.U(length).I((int)start); b.U(0x10000); }
        if (c.Delay > 0) Add(c.Delay, -1);
        Add(c.Length, c.MediaStart);
        return Boxed("edts", Boxed("elst", b.Done()));
    }

    /// <summary>Writes equal neighbours as one entry, the way these lists are stored.</summary>
    private static byte[] Runs(byte[] head, int count, Func<int, long> value, bool signed)
    {
        var runs = new List<(long N, long Value)>();
        for (int i = 0; i < count; i++)
        {
            long v = value(i);
            if (runs.Count > 0 && runs[^1].Value == v) runs[^1] = (runs[^1].N + 1, v); else runs.Add((1, v));
        }
        var b = new Bytes().Raw(head).U(runs.Count);
        foreach (var (n, v) in runs) { b.U(n); if (signed) b.I((int)v); else b.U(v); }
        return b.Done();
    }

    /// <summary>
    /// Apple's compact list of sample groups: a head of 16 bytes that ends with the number of bits for each group number,
    /// the number of patterns, a length and a sample count for each pattern, and then the group numbers of all patterns.
    /// It is unpacked, shortened, and written again with one pattern for each run of equal numbers.
    /// </summary>
    private static byte[] Compact(byte[] d, Cut cut, int total)
    {
        int bits = I32(d, 12), patterns = I32(d, 16);
        if (d[0] != 0 || bits is not (4 or 8 or 16 or 32)) throw new TrimException("This video has details that this app can't shorten safely.");
        long bit = (20 + patterns * 8L) * 8;
        var runs = new List<(long N, uint Group)>();
        long n = 0;
        for (int p = 0; p < patterns; p++)
        {
            uint[] groups = new uint[checked((int)U32(d, 20 + p * 8))];
            for (int i = 0; i < groups.Length; i++)
                for (int left = bits; left > 0; left -= 4, bit += 4) groups[i] = groups[i] << 4 | (uint)(d[bit >> 3] >> ((bit & 4) == 0 ? 4 : 0) & 15);
            uint count = U32(d, 24 + p * 8);
            if (groups.Length == 0 || n + count > total) throw new TrimException("The lists in this video do not agree.");
            for (uint i = 0; i < count; i++, n++)
            {
                if (!cut.Keeps(n)) continue;
                uint g = groups[i % groups.Length];
                if (runs.Count > 0 && runs[^1].Group == g) runs[^1] = (runs[^1].N + 1, g); else runs.Add((1, g));
            }
        }
        if ((bit + 7) / 8 != d.Length) throw new TrimException("The lists in this video do not agree.");
        var b = new Bytes().Raw(d.AsSpan(0, 16)).U(runs.Count);
        foreach (var r in runs) b.U(1).U(r.N);
        byte[] packed = new byte[(runs.Count * (long)bits + 7) / 8];
        long at = 0;
        foreach (var r in runs) for (int left = bits - 4; left >= 0; left -= 4, at += 4) packed[at >> 3] |= (byte)((r.Group >> left & 15) << ((at & 4) == 0 ? 4 : 0));
        return b.Raw(packed).Done();
    }
    private static void Lists(Cut c, List<(Part Part, long At)> parts, long last, Dictionary<Box, byte[]> changes)
    {
        var t = c.Track;
        int count = c.Count;
        foreach (var box in t.Trak.Need("mdia/minf/stbl").Children!)
        {
            byte[] d = box.Data, head = d.Length >= 4 ? d[..4] : [];
            byte[]? now = null;
            string type = box.Type;
            switch (box.Type)
            {
                case "stts":
                    now = t.Times == null ? count == 0 ? new Bytes().Raw(head).U(0).Done() : new Bytes().Raw(head).U(1).U(count).U(t.FixedDuration).Done() : Runs(head, count, i => t.Times[c.Old(i) + 1] - t.Times[c.Old(i)], false);
                    break;
                case "ctts": now = Runs(head, count, i => c.Shift(i), true); break;
                case "stss" or "stps":
                    var keep = new List<uint>();
                    for (int i = 0; i < U32(d, 4); i++) if (U32(d, 8 + i * 4) - 1 is var s && c.Keeps(s)) keep.Add(s == c.From ? 1 : s - (uint)(c.From + c.Skip) + 1);
                    var list = new Bytes().Raw(head).U(keep.Count);
                    foreach (uint s in keep) list.U(s);
                    now = list.Done();
                    break;
                case "stsz":
                    var sizes = new Bytes().Raw(head).U(t.ListedSize).U(count);
                    if (t.Sizes != null) for (int i = 0; i < count; i++) sizes.U(t.Sizes[c.Old(i)]);
                    now = sizes.Done();
                    break;
                case "stsc":
                    var runs = new List<(int Chunk, int Count, int Kind)>();
                    for (int i = 0; i < parts.Count; i++) if (runs.Count == 0 || runs[^1].Count != parts[i].Part.Count || runs[^1].Kind != parts[i].Part.Kind) runs.Add((i + 1, parts[i].Part.Count, parts[i].Part.Kind));
                    var chunks = new Bytes().Raw(head).U(runs.Count);
                    foreach (var r in runs) chunks.U(r.Chunk).U(r.Count).U(r.Kind);
                    now = chunks.Done();
                    break;
                case "stco" or "co64":
                    bool wide = last > uint.MaxValue;
                    type = wide ? "co64" : "stco";
                    var places = new Bytes().Raw(head).U(parts.Count);
                    foreach (var p in parts) if (wide) places.L(p.At); else places.U(p.At);
                    now = places.Done();
                    break;
                case "sdtp":
                    if (d.Length != 4 + t.Count) throw new TrimException("The lists in this video do not agree.");
                    now = [.. head, .. Enumerable.Range(0, count).Select(i => d[4 + c.Old(i)])];
                    break;
                case "csgm":
                    now = Compact(d, c, t.Count);
                    break;
                case "sbgp":
                    int start = d[0] == 1 ? 12 : 8, n = 0;
                    var groups = new List<(uint N, uint Group)>();
                    for (int e = 0; e < U32(d, start); e++)
                    {
                        int length = checked((int)U32(d, start + 4 + e * 8)), many = Enumerable.Range(n, length).Count(s => c.Keeps(s));
                        if (many > 0) groups.Add(((uint)many, U32(d, start + 8 + e * 8)));
                        n += length;
                    }
                    var grouped = new Bytes().Raw(d.AsSpan(0, start)).U(groups.Count);
                    foreach (var (many, group) in groups) grouped.U(many).U(group);
                    now = grouped.Done();
                    break;
            }
            if (now != null) changes[box] = Boxed(type, now);
        }
    }
}
