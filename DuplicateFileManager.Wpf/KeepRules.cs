using System.IO;
using System.Text.Json.Serialization;

namespace DuplicateFileManager.Wpf;

[JsonConverter(typeof(JsonStringEnumConverter<KeepPreference>))]
public enum KeepPreference
{
    Newest,
    Oldest,
    ShortestPath,
}

/// <summary>Decides which copy in each duplicate group is kept; every other copy is ticked for review.</summary>
public sealed record KeepRules(KeepPreference Keep, bool PreferManaged, IReadOnlyList<string> AlwaysKeepFolders, IReadOnlyList<string> PreferRemoveFolders)
{
    public static KeepRules Default { get; } = new(KeepPreference.Newest, true, [], []);

    /// <summary>Fills in lists a hand-edited or older settings file left out.</summary>
    public KeepRules Normalize() => this with
    {
        AlwaysKeepFolders = AlwaysKeepFolders ?? [],
        PreferRemoveFolders = PreferRemoveFolders ?? [],
    };

    public bool IsInKeepFolder(string path) => AlwaysKeepFolders.Any(folder => IsInFolder(path, folder));

    public bool IsInRemoveFolder(string path) => PreferRemoveFolders.Any(folder => IsInFolder(path, folder));

    /// <summary>True when the path is inside the folder or one of its subfolders.</summary>
    public static bool IsInFolder(string path, string folder)
    {
        // A drive root such as C:\ keeps its separator after trimming, so only add one when it's missing.
        var trimmed = Path.TrimEndingDirectorySeparator(folder);
        var prefix = Path.EndsInDirectorySeparator(trimmed) ? trimmed : trimmed + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    public string Describe() => Keep switch
    {
        KeepPreference.Oldest => "the oldest copy",
        KeepPreference.ShortestPath => "the copy with the shortest path",
        _ => "the newest copy",
    };
}
