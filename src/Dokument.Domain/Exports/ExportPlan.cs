namespace Dokument.Domain.Exports;

/// <summary>One version of one file to export: where it is in its owner's My files and where its bytes are.</summary>
/// <param name="Folders">The folders from the top of the owner's My files.</param>
/// <param name="Blob">The stored file, relative to the originals folder (<c>blobs/{owner id}/ab/cd/…</c>).</param>
/// <param name="ModifiedAt">The file's own modified time, which the exported copy gets.</param>
public sealed record ExportItem(
    IReadOnlyList<string> Folders,
    string Name,
    int Version,
    bool Current,
    string Blob,
    long Size,
    DateTimeOffset ModifiedAt
);

/// <summary>Where an <see cref="ExportItem"/> goes, relative to its owner's export folder, with forward slashes.</summary>
public sealed record ExportEntry(string Path, ExportItem Item);

/// <summary>
/// Works out the names in an export (docs/design.md §7.1): the app's names, made safe for Windows and SMB shares, with
/// " (2)" for names that clash only in case, and old versions as <c>name (v3).ext</c> in a <c>.versions</c> folder
/// beside each file. The app's own names never change. The same files always get the same names, so running an export
/// again finds what it wrote last time.
/// </summary>
public static class ExportPlan
{
    public const string VersionsFolder = ".versions";

    /// <summary>The list of files an export wrote, at the top of each person's export folder.</summary>
    public const string StateFile = ".dokument-export.json";

    private static readonly HashSet<string> DeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON",
        "PRN",
        "AUX",
        "NUL",
        "COM1",
        "COM2",
        "COM3",
        "COM4",
        "COM5",
        "COM6",
        "COM7",
        "COM8",
        "COM9",
        "LPT1",
        "LPT2",
        "LPT3",
        "LPT4",
        "LPT5",
        "LPT6",
        "LPT7",
        "LPT8",
        "LPT9",
    };

    /// <summary>
    /// Plans one person's export: their current files, and with <paramref name="includeVersions"/> also the older
    /// versions. Files with no current version in <paramref name="items"/> are left out.
    /// </summary>
    public static List<ExportEntry> For(IEnumerable<ExportItem> items, bool includeVersions)
    {
        var root = new Folder();
        foreach (var item in items)
        {
            if (!item.Current && !includeVersions)
            {
                continue;
            }

            var folder = root;
            foreach (var name in item.Folders)
            {
                if (!folder.Folders.TryGetValue(name, out var child))
                {
                    child = new Folder();
                    folder.Folders[name] = child;
                }

                folder = child;
            }

            if (!folder.Files.TryGetValue(item.Name, out var file))
            {
                file = new File();
                folder.Files[item.Name] = file;
            }

            if (item.Current)
            {
                file.Current = item;
            }
            else
            {
                file.Old.Add(item);
            }
        }

        var entries = new List<ExportEntry>();
        Plan(root, "", top: true, entries);
        return entries;
    }

    private static void Plan(Folder folder, string path, bool top, List<ExportEntry> entries)
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { VersionsFolder };
        if (top)
        {
            taken.Add(StateFile);
        }

        var folders = folder
            .Folders.OrderBy(f => f.Key, StringComparer.Ordinal)
            .Select(f => (Name: Unique(Escape(f.Key), taken, isFile: false), Folder: f.Value))
            .ToList();
        foreach (var (name, file) in folder.Files.OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            if (file.Current is not { } current)
            {
                continue;
            }

            var exported = Unique(Escape(name), taken, isFile: true);
            entries.Add(new ExportEntry(path + exported, current));
            var (stem, extension) = Split(exported);
            foreach (var old in file.Old.OrderBy(v => v.Version))
            {
                entries.Add(
                    new ExportEntry(
                        $"{path}{VersionsFolder}/{stem} (v{old.Version}){extension}",
                        old
                    )
                );
            }
        }

        foreach (var (name, child) in folders)
        {
            Plan(child, $"{path}{name}/", top: false, entries);
        }
    }

    /// <summary>
    /// Makes a name safe on Windows and SMB shares: <c>\ : * ? " &lt; &gt; |</c> and control characters become
    /// <c>_</c>, as do trailing dots and spaces, and device names such as <c>CON</c> get a leading <c>_</c>.
    /// </summary>
    public static string Escape(string name)
    {
        var chars = name.Select(c => c < ' ' || "\\:*?\"<>|/".Contains(c) ? '_' : c).ToArray();
        for (var i = chars.Length - 1; i >= 0 && chars[i] is '.' or ' '; i--)
        {
            chars[i] = '_';
        }

        var escaped = new string(chars);
        if (escaped.Length == 0)
        {
            return "_";
        }

        var dot = escaped.IndexOf('.');
        return DeviceNames.Contains(dot < 0 ? escaped : escaped[..dot]) ? "_" + escaped : escaped;
    }

    private static string Unique(string name, HashSet<string> taken, bool isFile)
    {
        if (taken.Add(name))
        {
            return name;
        }

        var (stem, extension) = isFile ? Split(name) : (name, "");
        for (var n = 2; ; n++)
        {
            var candidate = $"{stem} ({n}){extension}";
            if (taken.Add(candidate))
            {
                return candidate;
            }
        }
    }

    private static (string Stem, string Extension) Split(string name)
    {
        var dot = name.LastIndexOf('.');
        return dot <= 0 ? (name, "") : (name[..dot], name[dot..]);
    }

    private sealed class Folder
    {
        public Dictionary<string, Folder> Folders { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, File> Files { get; } = new(StringComparer.Ordinal);
    }

    private sealed class File
    {
        public ExportItem? Current { get; set; }
        public List<ExportItem> Old { get; } = [];
    }
}
