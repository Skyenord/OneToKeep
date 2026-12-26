using System.Text.RegularExpressions;

namespace OneToKeep.Core;

public enum Role { Keep = 0, Extra = 1, LeaveAlone = 2 }

/// <summary>What the person has told the app about their folders. Only changes suggestions, never decisions.</summary>
public sealed record SuggestionRules
{
    /// <summary>Folders whose copies should be kept, the most important first.</summary>
    public IReadOnlyList<string> PreferredFolders { get; init; } = [];
    /// <summary>Words in a folder name that mark it as temporary, so its copies are suggested for removal first.</summary>
    public IReadOnlyList<string> TemporaryWords { get; init; } = DefaultTemporaryWords;
    /// <summary>Keep one copy on every drive, because copies on another drive are usually a backup.</summary>
    public bool OtherDrivesAreBackups { get; init; } = true;
    /// <summary>Use the suggestions that came with an imported list.</summary>
    public bool UseListSuggestions { get; init; } = true;

    public static readonly string[] DefaultTemporaryWords = ["temp", "tmp", "duplicate", "duplicates", "to sort", "unsorted", "new folder", "copy", "downloads"];
}

/// <summary>One copy, with everything that helps to choose between copies.</summary>
/// <param name="InCopiedFolder">The whole folder is a copy of files kept elsewhere, see <see cref="FolderSuggestions"/>.</param>
public sealed record Copy(int Id, string Folder, string Name, uint Volume, DateTime ModifiedUtc, int Links, DateTime? AddedUtc = null, bool InCopiedFolder = false)
{
    public DateTime Earliest => AddedUtc is { } a && a < ModifiedUtc ? a : ModifiedUtc;
}

public sealed partial class Suggester
{
    private readonly SuggestionRules _rules;
    private readonly List<string> _preferred;
    private readonly Regex? _temporary;
    private readonly Dictionary<string, (int Preferred, int Temporary, int Depth)> _folderScores = new(StringComparer.OrdinalIgnoreCase);

    public Suggester(SuggestionRules rules)
    {
        _rules = rules;
        _preferred = rules.PreferredFolders.Select(PathTools.Normalize).ToList();
        var words = rules.TemporaryWords.Select(w => w.Trim()).Where(w => w.Length > 0).Select(Regex.Escape).ToList();
        // Whole words only, so "copy" does not match "Copyright".
        if (words.Count > 0) _temporary = new Regex(@"(?<![\p{L}\p{N}])(" + string.Join('|', words) + @")(?![\p{L}\p{N}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    [GeneratedRegex(@"( \(\d+\)| - Copy( \(\d+\))?)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CopyName();

    [GeneratedRegex(@"(?<=[\\/])(19|20)\d\d(?=[\\/]|$)")]
    private static partial Regex YearFolder();

    /// <summary>The year folder a copy is in, such as D:\Photos\2024\Summer, or 0.</summary>
    public static int YearOf(string folder) => YearFolder().Match(folder) is { Success: true } m ? int.Parse(m.Value) : 0;

    public bool IsTemporary(string folder) => Score(folder).Temporary == 1;

    /// <summary>True when a copy in this folder is at least as good to keep as one in the other folder, by the rules the person can set.</summary>
    public bool IsAsGood(string folder, string other) => Score(folder).Preferred <= Score(other).Preferred && Score(folder).Temporary <= Score(other).Temporary;

    [GeneratedRegex(@"^(\d{3}[A-Z0-9_]{5}|DCIM|Camera|Camera Roll)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CameraName();

    /// <summary>True for a folder that a camera or phone named, such as DCIM or 101MSDCF, and that nobody filed under a year. A folder with a real name is a better place.</summary>
    public static bool IsCameraFolder(string folder) => CameraName().IsMatch(PathTools.NameOf(folder)) && YearOf(folder) == 0;

    /// <summary>True for a folder name such as "Photos (1)" or "Photos - Copy".</summary>
    public static bool LooksCopied(string folder) => CopyName().IsMatch(PathTools.NameOf(folder));

    public Dictionary<int, Role> Suggest(IReadOnlyCollection<(int Id, string Folder, string Name, uint Volume, DateTime ModifiedUtc, int Links)> copies) =>
        Suggest(copies.Select(c => new Copy(c.Id, c.Folder, c.Name, c.Volume, c.ModifiedUtc, c.Links)).ToList(), out _);

    /// <summary>Gives every copy in one group a role. Exactly one is Keep. The order of the input does not matter.</summary>
    /// <param name="reason">What decided it: preferred, place, linked, album, folder, name, year, first, older or tidiest.</param>
    public Dictionary<int, Role> Suggest(IReadOnlyCollection<Copy> copies, out string reason)
    {
        int taken = copies.Min(c => c.Earliest).ToLocalTime().Year;
        (string Reason, Func<Copy, long> Rank)[] steps =
        [
            ("preferred", c => Score(c.Folder).Preferred),
            ("place", c => Score(c.Folder).Temporary),
            ("linked", c => c.Links > 1 ? 0 : 1), // a file with several names can't be moved, so it is a good one to keep
            ("album", c => IsCameraFolder(c.Folder) ? 1 : 0),
            ("folder", c => c.InCopiedFolder ? 1 : 0),
            ("name", c => CopyName().IsMatch(Path.GetFileNameWithoutExtension(c.Name)) ? 1 : 0),
            ("year", c => YearOf(c.Folder) == taken ? 0 : 1),
            ("first", c => (c.AddedUtc ?? c.ModifiedUtc).ToLocalTime().Date.Ticks),
            ("older", c => c.ModifiedUtc.Ticks),
        ];
        var order = copies.OrderBy(_ => 0);
        foreach (var (_, rank) in steps) order = order.ThenBy(rank);
        var ranked = order.ThenBy(c => Score(c.Folder).Depth).ThenBy(c => c.Folder, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();
        reason = steps.FirstOrDefault(s => ranked.Any(c => s.Rank(c) != s.Rank(ranked[0]))).Reason ?? "tidiest";
        var roles = new Dictionary<int, Role>();
        var drives = new HashSet<uint>();
        foreach (var c in ranked)
        {
            bool firstOnDrive = drives.Add(c.Volume);
            roles[c.Id] = roles.Count == 0 ? Role.Keep
                : c.Links > 1 || (_rules.OtherDrivesAreBackups && firstOnDrive) ? Role.LeaveAlone
                : Role.Extra;
        }
        return roles;
    }

    private (int Preferred, int Temporary, int Depth) Score(string folder)
    {
        if (_folderScores.TryGetValue(folder, out var s)) return s;
        int preferred = _preferred.FindIndex(p => PathTools.IsSameOrInside(folder, p));
        return _folderScores[folder] = (preferred < 0 ? int.MaxValue : preferred, _temporary != null && _temporary.IsMatch(folder) ? 1 : 0, folder.Count(ch => ch == PathTools.Separator));
    }
}
