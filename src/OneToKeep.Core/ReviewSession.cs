using System.Globalization;

namespace OneToKeep.Core;

/// <summary>What should happen to a folder once its extra copies are gone.</summary>
/// <param name="Outcome">"merge" to empty this folder into another one, "both" to keep it, or "".</param>
/// <param name="Left">For the files without an exact copy: "stay", "sort", "move:12" (a folder number), or "" for undecided.</param>
/// <param name="Home">Files that get a new home: file number to folder number, or -1 to stay.</param>
public sealed record FolderChoice(string? Outcome = null, string? Left = null, string? Note = null, Dictionary<int, int>? Home = null)
{
    public bool IsMerge => Outcome == "merge" && Target != null;
    public int? Target => Left != null && Left.StartsWith("move:", StringComparison.Ordinal) && int.TryParse(Left.AsSpan(5), NumberStyles.None, CultureInfo.InvariantCulture, out int f) ? f : null;
}

/// <summary>The part of a video to keep, in seconds. It counts for every copy that stays.</summary>
public sealed record TrimChoice(double Start, double End);

/// <param name="Trims">Videos to shorten: the group number and the part to keep.</param>
/// <param name="Suggested">Files that were decided by "Use all suggestions" and not by hand, so they can be cleared together.</param>
/// <param name="Places">Folders the person chose or looked into that were not in the scan list. Their numbers follow the scan's folders.</param>
public sealed record SavedDecisions(string ScanId, Dictionary<int, string> Files, Dictionary<int, FolderChoice>? Folders = null, List<string>? Places = null, Dictionary<int, TrimChoice>? Trims = null, List<int>? Suggested = null);

/// <param name="LastCopy">Files that were not marked for removal because no other copy would stay.</param>
/// <param name="Linked">Files that were not marked because they have several names on the disk.</param>
public sealed record DecideResult(List<int> LastCopy, List<int> Linked);

/// <summary>
/// The decisions for one scan. This class holds the most important rule of the app:
/// at least one present copy of every file is never marked for removal, whatever the page asks for.
/// </summary>
public sealed class ReviewSession
{
    public const string Keep = "k", Remove = "r";

    private readonly string? _savePath;
    private readonly List<int>[] _groups;
    private readonly HashSet<int> _gone = [];
    private readonly List<string> _places = [];
    private readonly Dictionary<string, int> _folderNumbers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, uint> _placeVolumes = [];
    private Dictionary<int, string> _decisions = [];
    private Dictionary<int, FolderChoice> _choices = [];
    private Dictionary<int, TrimChoice> _trims = [];
    private HashSet<int> _suggested = [];
    private List<string> _grown = [];
    private ScanFile[] _files;

    public ScanResult Scan { get; }
    public Role[] Roles { get; private set; } = [];
    /// <summary>For the suggested keeper of each group, a code that says why it was chosen.</summary>
    public string?[] Reasons { get; private set; } = [];
    /// <summary>Folders that can be cleared in one go: every file is a suggested extra with another copy outside, on the same drive.</summary>
    public List<int> QuickFolders { get; private set; } = [];
    /// <summary>Folders that look temporary but hold the copy to keep, so that copy needs a better place.</summary>
    public List<int> HomeFolders { get; private set; } = [];
    public object Lock { get; } = new();

    /// <param name="savePath">Where decisions are saved, or null to keep them in memory only.</param>
    /// <param name="gone">Files that were moved to the holding folder, so they no longer count as copies.</param>
    /// <param name="moved">Files that are at a new place since the scan.</param>
    /// <param name="grown">Folders that received files without a copy since the scan.</param>
    public ReviewSession(ScanResult scan, SuggestionRules rules, IEnumerable<int> gone, string? savePath = null, IReadOnlyDictionary<int, string>? moved = null, IEnumerable<string>? grown = null)
    {
        _grown = [.. grown ?? []];
        Scan = scan;
        _savePath = savePath;
        _files = [.. scan.Files];
        _groups = new List<int>[scan.Hashes.Count];
        for (int g = 0; g < _groups.Length; g++) _groups[g] = [];
        for (int i = 0; i < scan.Files.Count; i++) _groups[scan.Files[i].Group].Add(i);
        for (int i = 0; i < scan.Folders.Count; i++) _folderNumbers.TryAdd(scan.Folders[i].Path, i);
        var saved = savePath != null && JsonStore.Load<SavedDecisions>(savePath) is { } s && s.ScanId == scan.Id ? s : null;
        foreach (string place in saved?.Places ?? []) AddPlace(place);
        _gone.UnionWith(gone);
        PutInPlace(moved);
        SetRules(rules);
        if (saved == null) return;
        Apply(_decisions, saved.Files.Where(d => d.Key >= 0 && d.Key < scan.Files.Count).ToDictionary(d => d.Key, d => (string?)d.Value));
        foreach (var (folder, choice) in saved.Folders ?? []) if (Problem(_choices, folder, choice) == null) _choices[folder] = choice;
        foreach (var (g, trim) in saved.Trims ?? []) if (IsGood(g, trim) && Present(g).Any()) _trims[g] = trim;
        _suggested = (saved.Suggested ?? []).Where(_decisions.ContainsKey).ToHashSet();
    }

    public IReadOnlyDictionary<int, string> Decisions => _decisions;
    public IReadOnlyDictionary<int, FolderChoice> Choices => _choices;
    public IReadOnlyDictionary<int, TrimChoice> Trims => _trims;
    /// <summary>Files that "Use all suggestions" decided and nobody changed since.</summary>
    public IReadOnlyCollection<int> SuggestedMarks => _suggested;
    public IReadOnlyList<string> Places => _places;
    public IReadOnlyCollection<int> Gone => _gone;
    /// <summary>The files as they are now. After a move into another folder, a file has a new folder and maybe a new name.</summary>
    public IReadOnlyList<ScanFile> Files => _files;
    public IEnumerable<int> Present(int group) => _groups[group].Where(i => !_gone.Contains(i));
    public bool IsRemoved(int file) => _decisions.TryGetValue(file, out var v) && v == Remove;
    public string PathOf(int file) => PathTools.Join(FolderPath(_files[file].Folder), _files[file].Name);

    // ---- Folders by number ----

    public int FolderCount { get { lock (Lock) return Scan.Folders.Count + _places.Count; } }

    public string FolderPath(int folder)
    {
        lock (Lock)
        {
            if (folder < 0 || folder >= FolderCount) throw new ArgumentException("Unknown folder.");
            return folder < Scan.Folders.Count ? Scan.Folders[folder].Path : _places[folder - Scan.Folders.Count];
        }
    }

    /// <summary>The number of a folder. One that was not in the scan list gets a new number.</summary>
    public int FolderNumber(string path)
    {
        lock (Lock) return _folderNumbers.TryGetValue(path, out int n) ? n : AddPlace(path);
    }

    private int AddPlace(string path)
    {
        _places.Add(path);
        int n = Scan.Folders.Count + _places.Count - 1;
        _folderNumbers.TryAdd(path, n);
        return n;
    }

    public uint VolumeOfFolder(int folder)
    {
        if (folder < Scan.Folders.Count) return Scan.Roots[Scan.Folders[folder].Root].Volume;
        lock (Lock)
        {
            if (_placeVolumes.TryGetValue(folder, out uint known)) return known;
            string path = FolderPath(folder);
            try { return _placeVolumes[folder] = Native.VolumeInfo(Native.VolumeRoot(path)).Serial; }
            catch (Exception e) when (Scanner.IsReadError(e))
            {
                // The drive is unplugged. The list still opens, and the scan remembers which drive had this letter.
                string? letter = Path.GetPathRoot(path);
                return Scan.Roots.FirstOrDefault(r => string.Equals(Path.GetPathRoot(r.Path), letter, StringComparison.OrdinalIgnoreCase))?.Volume ?? (uint)StringComparer.OrdinalIgnoreCase.GetHashCode(letter ?? "");
            }
        }
    }

    private void PutInPlace(IReadOnlyDictionary<int, string>? moved)
    {
        _files = [.. Scan.Files];
        foreach (var (id, path) in moved ?? new Dictionary<int, string>())
            if (id >= 0 && id < _files.Length && !path.Equals(Scan.PathOf(id), StringComparison.OrdinalIgnoreCase))
                _files[id] = _files[id] with { Folder = FolderNumber(PathTools.ParentOf(path)), Name = PathTools.NameOf(path) };
    }

    // ---- Suggestions ----

    public void SetRules(SuggestionRules rules)
    {
        lock (Lock)
        {
            var roles = new Role[_files.Length];
            var reasons = new string?[_files.Length];
            var suggester = new Suggester(rules);
            var ready = rules.UseListSuggestions && Scan.Suggested is { } s && s.Roles.Count == _files.Length && s.Reasons.Count == _files.Length ? s : null;
            for (int g = 0; g < _groups.Length; g++)
            {
                var ids = Present(g).ToList();
                if (ids.Count == 0) continue;
                if (ready != null && ids.Count == _groups[g].Count && ids.Count(i => ready.Roles[i] == (int)Role.Keep) == 1)
                {
                    foreach (int i in ids) (roles[i], reasons[i]) = ((Role)Math.Clamp(ready.Roles[i], 0, 2), ready.Reasons[i]);
                    continue;
                }
                Choose(suggester, ids, [], roles, reasons);
            }
            var above = WholeFoldersAbove();
            FoldersFirst(suggester, above, ready, roles, reasons);
            Roles = roles;
            Reasons = reasons;
            QuickFolders = FindQuickFolders(above);
            HomeFolders = FindHomeFolders(suggester, ready);
        }
    }

    private void Choose(Suggester suggester, List<int> ids, HashSet<int> inCopiedFolder, Role[] roles, string?[] reasons)
    {
        var copies = ids.Select(i => new Copy(i, FolderPath(_files[i].Folder), _files[i].Name, VolumeOfFolder(_files[i].Folder), _files[i].ModifiedUtc, _files[i].Links, _files[i].AddedUtc, inCopiedFolder.Contains(i))).ToList();
        foreach (var (id, role) in suggester.Suggest(copies, out string reason)) (roles[id], reasons[id]) = (role, role == Role.Keep && ids.Count > 1 ? reason : null);
    }

    /// <summary>Changes the suggestions so that a folder that is only a copy goes as a whole, instead of half of it and half of its twin.</summary>
    private void FoldersFirst(Suggester suggester, Func<int, List<int>> above, ListSuggestions? ready, Role[] roles, string?[] reasons)
    {
        if (Scan.WholeFolders.Count == 0) return;
        var present = _groups.Select((_, g) => Present(g).ToList()).ToArray();
        bool FromList(int i) => ready != null && present[_files[i].Group].Count == _groups[_files[i].Group].Count;
        var temporary = ready?.Homes.ToHashSet() ?? [];
        var going = new FolderSuggestions(_files, g => present[g], roles, above, FolderPath, VolumeOfFolder, i => FromList(i) && roles[i] == Role.LeaveAlone,
            f => temporary.Contains(f) || Suggester.IsCameraFolder(FolderPath(f)), suggester).Find();
        foreach (int g in going.Where(i => roles[i] != Role.Extra).Select(i => _files[i].Group).Distinct().ToList())
        {
            var ids = present[g];
            if (!FromList(ids[0])) { Choose(suggester, ids, going, roles, reasons); continue; }
            // A list that came with suggestions keeps them. Only the kept copy changes places, on its own drive.
            int before = ids.First(i => roles[i] == Role.Keep);
            var stay = ids.Where(i => !going.Contains(i) && VolumeOfFolder(_files[i].Folder) == VolumeOfFolder(_files[before].Folder)).ToList();
            int best = suggester.Suggest(stay.Select(i => (i, FolderPath(_files[i].Folder), _files[i].Name, 0u, _files[i].ModifiedUtc, _files[i].Links)).ToList()).First(r => r.Value == Role.Keep).Key;
            (roles[before], reasons[before]) = (Role.Extra, null);
            (roles[best], reasons[best]) = (Role.Keep, "folder");
        }
    }

    /// <summary>For a folder, all folders around it, itself included, in which every file has a copy.</summary>
    private Func<int, List<int>> WholeFoldersAbove()
    {
        var whole = Scan.WholeFolders.Where(f => f >= 0 && f < Scan.Folders.Count && !_grown.Any(g => PathTools.IsSameOrInside(g, FolderPath(f)))).ToHashSet();
        var above = new Dictionary<int, List<int>>();
        return folder =>
        {
            if (above.TryGetValue(folder, out var list)) return list;
            list = [];
            if (whole.Count == 0) return above[folder] = list;
            for (string p = FolderPath(folder), up; ; p = up)
            {
                if (_folderNumbers.TryGetValue(p, out int n) && whole.Contains(n)) list.Add(n);
                up = PathTools.ParentOf(p);
                if (up == p || up.Length >= p.Length) break;
            }
            return above[folder] = list;
        };
    }

    private List<int> FindQuickFolders(Func<int, List<int>> above)
    {
        if (Scan.WholeFolders.Count == 0) return [];
        var good = new Dictionary<int, bool>();
        for (int g = 0; g < _groups.Length; g++)
        {
            var ids = Present(g).ToList();
            foreach (int i in ids)
                foreach (int root in above(_files[i].Folder))
                {
                    if (good.TryGetValue(root, out bool ok) && !ok) continue;
                    good[root] = ids.Count > 1 && Roles[i] == Role.Extra && ids.Any(j => j != i && Roles[j] != Role.Extra
                        && VolumeOfFolder(_files[j].Folder) == VolumeOfFolder(_files[i].Folder) && !above(_files[j].Folder).Contains(root));
                }
        }
        // Only the topmost of folders inside each other.
        return good.Where(f => f.Value && !above(f.Key).Any(a => a != f.Key && good.GetValueOrDefault(a))).Select(f => f.Key).Order().ToList();
    }

    private List<int> FindHomeFolders(Suggester suggester, ListSuggestions? ready)
    {
        var chosen = ready?.Homes.ToHashSet();
        return Enumerable.Range(0, _files.Length).Where(i => !_gone.Contains(i) && Roles[i] == Role.Keep).Select(i => _files[i].Folder).Distinct()
            .Where(f => chosen != null ? chosen.Contains(f) : suggester.IsTemporary(FolderPath(f))).Order().ToList();
    }

    // ---- Decisions ----

    /// <summary>Changes decisions: "k" keep, "r" remove, null or "" for undecided. All other values are refused.</summary>
    /// <param name="suggested">Which of these changes come from "Use all suggestions". All others count as made by hand.</param>
    public DecideResult Decide(IReadOnlyDictionary<int, string?> changes, IReadOnlyDictionary<int, FolderChoice?>? folders = null, IReadOnlyDictionary<int, TrimChoice?>? trims = null, IReadOnlySet<int>? suggested = null)
    {
        lock (Lock)
        {
            var cuts = new Dictionary<int, TrimChoice>(_trims);
            foreach (var (g, trim) in trims ?? new Dictionary<int, TrimChoice?>())
            {
                if (trim == null) { cuts.Remove(g); continue; }
                if (!IsGood(g, trim)) throw new ArgumentException("Choose an end after the start.");
                cuts[g] = trim;
            }
            foreach (var (id, value) in changes)
                if (id < 0 || id >= _files.Length || value is not (null or "" or Keep or Remove)) throw new ArgumentException("Unknown file or decision.");
            var choices = new Dictionary<int, FolderChoice>(_choices);
            foreach (var (folder, choice) in folders ?? new Dictionary<int, FolderChoice?>())
            {
                choices.Remove(folder);
                if (choice == null) continue;
                if (Problem(choices, folder, choice) is { } why) throw new ArgumentException(why);
                choices[folder] = choice;
            }
            var next = new Dictionary<int, string>(_decisions);
            var result = Apply(next, changes);
            var marks = new HashSet<int>(_suggested);
            foreach (int id in changes.Keys) if (suggested != null && suggested.Contains(id) && next.ContainsKey(id)) marks.Add(id); else marks.Remove(id);
            Save(next, choices, cuts, marks); // if saving fails, nothing changes
            (_decisions, _choices, _trims, _suggested) = (next, choices, cuts, marks);
            return result;
        }
    }

    private bool IsGood(int g, TrimChoice t) => g >= 0 && g < _groups.Length && t.Start >= 0 && t.End > t.Start && double.IsFinite(t.End);

    private void Save(Dictionary<int, string> files, Dictionary<int, FolderChoice> choices, Dictionary<int, TrimChoice> trims, HashSet<int> suggested)
    {
        if (_savePath != null) JsonStore.Save(_savePath, new SavedDecisions(Scan.Id, files, choices, _places, trims, [.. suggested.Order()]));
    }

    /// <summary>Why a folder choice can't be accepted, or null when it is fine.</summary>
    private string? Problem(Dictionary<int, FolderChoice> choices, int folder, FolderChoice choice)
    {
        if (folder < 0 || folder >= FolderCount) return "Unknown folder.";
        if (choice.Outcome is not (null or "" or "merge" or "both") || (choice.Outcome == "merge" && choice.Target == null)) return "Unknown choice.";
        if (choice.Left is not (null or "" or "stay" or "sort") && choice.Target == null) return "Unknown choice.";
        try
        {
            if (choice.Target is { } to)
            {
                if (to >= FolderCount || to == folder) return "Choose another folder.";
                if (VolumeOfFolder(to) != VolumeOfFolder(folder)) return "Choose a folder on the same drive.";
                if (choice.IsMerge && End(choices, to, folder) == folder) return "That folder is already set to merge into this one. Clear one of the two first.";
            }
            foreach (var (file, home) in choice.Home ?? [])
            {
                if (file < 0 || file >= _files.Length || home < -1 || home >= FolderCount) return "Unknown file or folder.";
                if (home >= 0 && VolumeOfFolder(home) != VolumeOfFolder(folder)) return "Choose a folder on the same drive.";
            }
        }
        catch (Exception e) when (Scanner.IsReadError(e)) { return "That folder could not be found. Check that the drive is plugged in."; }
        return null;
    }

    /// <summary>Follows folders that merge into folders that merge, to where the files really end up.</summary>
    private static int End(Dictionary<int, FolderChoice> choices, int folder, int stopAt = -1)
    {
        var seen = new HashSet<int>();
        while (folder != stopAt && seen.Add(folder) && choices.TryGetValue(folder, out var c) && c.IsMerge) folder = c.Target!.Value;
        return folder;
    }

    public int EndOf(int folder) => End(_choices, folder);

    /// <summary>True for a copy that the person chose to leave where it is, although its folder is merged. A copy that would be the last one still moves along.</summary>
    public bool StaysInMerge(int file) => _decisions.GetValueOrDefault(file) == Keep && Present(_files[file].Group).Any(j => j != file && !IsRemoved(j) && _files[j].Folder != _files[file].Folder
        && VolumeOfFolder(_files[j].Folder) == VolumeOfFolder(_files[file].Folder) && !(_choices.TryGetValue(_files[j].Folder, out var other) && other.IsMerge));

    /// <summary>Cancels the merge, or the place for the files that are left, of these folders.</summary>
    public void EndPlaces(IReadOnlyCollection<int> folders)
    {
        if (folders.Count == 0) return;
        lock (Lock)
        {
            var next = new Dictionary<int, FolderChoice>(_choices);
            foreach (int n in folders) if (next.TryGetValue(n, out var choice)) Put(next, n, WithoutPlace(choice));
            Save(_decisions, next, _trims, _suggested);
            _choices = next;
        }
    }

    private static FolderChoice WithoutPlace(FolderChoice c) => c.Target == null ? c : c with { Outcome = c.IsMerge ? null : c.Outcome, Left = null };

    private static void Put(Dictionary<int, FolderChoice> choices, int folder, FolderChoice c)
    {
        if (c.Home == null && string.IsNullOrEmpty(c.Outcome) && string.IsNullOrEmpty(c.Left) && string.IsNullOrEmpty(c.Note)) choices.Remove(folder); else choices[folder] = c;
    }

    /// <summary>Call before files are put back. They would move again at the next clean-up, so the merge or the new place that was chosen for them is cancelled.</summary>
    public void ForgetPlaces(IEnumerable<string> putBack, IReadOnlySet<int>? files = null)
    {
        lock (Lock)
        {
            var next = new Dictionary<int, FolderChoice>(_choices);
            foreach (var folder in putBack.GroupBy(PathTools.ParentOf, StringComparer.OrdinalIgnoreCase))
            {
                if (!_folderNumbers.TryGetValue(folder.Key, out int n) || !next.TryGetValue(n, out var choice)) continue;
                var names = folder.Select(PathTools.NameOf).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var home = (choice.Home ?? []).Where(h => files?.Contains(h.Key) != true && (_files[h.Key].Folder != n || !names.Contains(_files[h.Key].Name))).ToDictionary();
                Put(next, n, WithoutPlace(choice with { Home = home.Count > 0 ? home : null }));
            }
            Save(_decisions, next, _trims, _suggested);
            _choices = next;
        }
    }

    private DecideResult Apply(Dictionary<int, string> decisions, IReadOnlyDictionary<int, string?> changes)
    {
        var result = new DecideResult([], []);
        foreach (var (id, value) in changes)
        {
            if (_gone.Contains(id) || value == Remove) continue;
            if (value == Keep) decisions[id] = Keep; else decisions.Remove(id);
        }
        foreach (int id in changes.Where(c => c.Value == Remove && !_gone.Contains(c.Key)).Select(c => c.Key).Order())
        {
            if (_files[id].Links > 1) { result.Linked.Add(id); continue; }
            bool anotherStays = Present(_files[id].Group).Any(m => m != id && !(decisions.TryGetValue(m, out var v) && v == Remove));
            if (anotherStays) decisions[id] = Remove; else result.LastCopy.Add(id);
        }
        return result;
    }

    /// <summary>Call after files were moved or restored. Decisions about files that are gone are finished with, so they are cleared.</summary>
    public void SetGone(IEnumerable<int> gone, SuggestionRules rules, IReadOnlyDictionary<int, string>? moved = null, IEnumerable<string>? grown = null)
    {
        lock (Lock)
        {
            _grown = [.. grown ?? []];
            var now = gone.ToHashSet();
            var next = _decisions.Where(d => !now.Contains(d.Key) && !_gone.Contains(d.Key)).ToDictionary();
            _gone.Clear();
            _gone.UnionWith(now);
            PutInPlace(moved);
            // When the copy that stayed was trimmed or is gone, one of the others has to stay again.
            foreach (int g in next.Where(d => d.Value == Remove).Select(d => _files[d.Key].Group).Distinct().ToList())
                if (Present(g).All(i => next.GetValueOrDefault(i) == Remove)) foreach (int i in Present(g)) next.Remove(i);
            var cuts = _trims.Where(t => Present(t.Key).Any()).ToDictionary();
            var marks = _suggested.Where(next.ContainsKey).ToHashSet();
            Save(next, _choices, cuts, marks);
            (_decisions, _trims, _suggested) = (next, cuts, marks);
            SetRules(rules);
        }
    }

    /// <summary>Keeps earlier decisions for files and folders that are still in the same place with the same contents.</summary>
    public void CarryOverFrom(ReviewSession earlier)
    {
        var old = new Dictionary<(string, string), int>();
        for (int i = 0; i < earlier._files.Length; i++) old[(earlier.PathOf(i).ToUpperInvariant(), earlier.Scan.Hashes[earlier._files[i].Group])] = i;
        var changes = new Dictionary<int, string?>();
        var sameFile = new Dictionary<int, int>();
        for (int i = 0; i < _files.Length; i++)
        {
            if (!old.TryGetValue((PathOf(i).ToUpperInvariant(), Scan.Hashes[_files[i].Group]), out int before)) continue;
            sameFile[before] = i;
            if (earlier.Decisions.TryGetValue(before, out var value)) changes[i] = value;
        }
        var choices = new Dictionary<int, FolderChoice?>();
        foreach (var (folder, c) in earlier.Choices)
        {
            string path = earlier.FolderPath(folder);
            if (!Directory.Exists(PathTools.Long(path))) continue;
            var home = (c.Home ?? []).Where(h => sameFile.ContainsKey(h.Key)).ToDictionary(h => sameFile[h.Key], h => h.Value < 0 ? -1 : FolderNumber(earlier.FolderPath(h.Value)));
            var choice = c with { Left = c.Target is { } to ? "move:" + FolderNumber(earlier.FolderPath(to)) : c.Left, Home = home.Count > 0 ? home : null };
            int here = FolderNumber(path);
            if (Problem(_choices, here, choice) == null) choices[here] = choice;
        }
        var groups = new Dictionary<string, int>();
        for (int g = 0; g < Scan.Hashes.Count; g++) groups[Scan.Hashes[g]] = g;
        var cuts = earlier.Trims.Where(t => groups.ContainsKey(earlier.Scan.Hashes[t.Key])).ToDictionary(t => groups[earlier.Scan.Hashes[t.Key]], t => (TrimChoice?)t.Value);
        if (changes.Count > 0 || choices.Count > 0 || cuts.Count > 0) Decide(changes, choices, cuts, earlier.SuggestedMarks.Where(sameFile.ContainsKey).Select(i => sameFile[i]).ToHashSet());
    }
}
