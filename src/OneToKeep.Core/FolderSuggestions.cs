namespace OneToKeep.Core;

/// <summary>
/// Finds folders that are, as a whole, a copy of files kept elsewhere on the same drive.
/// Choosing file by file can suggest half of each of two twin folders. This looks at the folder first, so one of them goes and the other stays complete.
/// </summary>
/// <param name="files">All files of the list.</param>
/// <param name="copies">The copies in a group that are still in place.</param>
/// <param name="roles">The suggestions made file by file.</param>
/// <param name="wholeFoldersOf">For a folder, all folders around it (itself included) in which every file has a copy.</param>
/// <param name="isFixed">Files that must not change, because the list they came with says so.</param>
/// <param name="isPoorPlace">Folders that are no place to keep a file for good, when it is also in a better one.</param>
internal sealed class FolderSuggestions(IReadOnlyList<ScanFile> files, Func<int, IReadOnlyList<int>> copies, Role[] roles, Func<int, List<int>> wholeFoldersOf, Func<int, string> pathOf, Func<int, uint> driveOf, Func<int, bool> isFixed, Func<int, bool> isPoorPlace, Suggester suggester)
{
    private readonly HashSet<int> _going = [];

    /// <summary>The files in all folders that can go as a whole. Outside them, every one of these files still has a copy on the same drive.</summary>
    public HashSet<int> Find()
    {
        var inside = new Dictionary<int, List<int>>();
        for (int i = 0; i < files.Count; i++)
        {
            if (!copies(files[i].Group).Contains(i)) continue;
            foreach (int folder in wholeFoldersOf(files[i].Folder))
            {
                if (!inside.TryGetValue(folder, out var list)) inside[folder] = list = [];
                list.Add(i);
            }
        }
        // The folder that looks most like the copy is decided first. After that its twin has to stay.
        var order = inside
            .Select(f => (Folder: f.Key, Ids: f.Value, Share: ShareOfExtras(f.Value)))
            .OrderByDescending(f => f.Share).ThenBy(f => Suggester.LooksCopied(pathOf(f.Folder)) ? 0 : 1).ThenByDescending(f => f.Ids.Count)
            .ThenByDescending(f => pathOf(f.Folder), StringComparer.OrdinalIgnoreCase);
        foreach (var (folder, all, _) in order)
        {
            // Subfolders that go already say nothing about the rest of the folder.
            var ids = all.Where(i => !_going.Contains(i)).ToList();
            double share = ShareOfExtras(ids);
            if (ids.Count == 0 || share < 0.5) continue;
            if (ids.All(i => files[i].Links <= 1 && !isFixed(i) && Others(i, folder).Any()) && (share == 1 || AreTogether(ids, folder))) _going.UnionWith(all);
        }
        return _going;
    }

    private double ShareOfExtras(List<int> ids) => ids.Count == 0 ? 0 : ids.Count(i => roles[i] == Role.Extra) / (double)ids.Count;

    /// <summary>Copies outside this folder that would stay, on the same drive and in a place that is at least as good.</summary>
    private IEnumerable<int> Others(int file, int folder)
    {
        int from = files[file].Folder;
        return copies(files[file].Group).Where(j => j != file && !_going.Contains(j)
            && driveOf(files[j].Folder) == driveOf(from)
            && !wholeFoldersOf(files[j].Folder).Contains(folder)
            && suggester.IsAsGood(pathOf(files[j].Folder), pathOf(from))
            && (!isPoorPlace(files[j].Folder) || isPoorPlace(from)));
    }

    /// <summary>True when the other copies are together in a few folders. An album whose pictures come from many places is not a copy of any of them.</summary>
    private bool AreTogether(List<int> ids, int folder)
    {
        var places = ids.Select(i => Others(i, folder).Select(j => files[j].Folder).Distinct().ToList()).ToList();
        var votes = places.SelectMany(p => p).GroupBy(p => p).ToDictionary(p => p.Key, p => p.Count());
        return places.Select(p => p.MaxBy(f => votes[f])).Distinct().Count() <= Math.Max(3, 2 * ids.Select(i => files[i].Folder).Distinct().Count());
    }
}
