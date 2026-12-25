namespace Dokument.Infrastructure.Storage;

/// <summary>Mount points inside the container (docs/design.md §7).</summary>
public sealed class StorageOptions
{
    public const string SectionName = "Storage";

    /// <summary>Precious: content-addressed originals and in-flight uploads.</summary>
    public string OriginalsPath { get; set; } = "/data/originals";

    /// <summary>Regenerable: thumbnails and preview renditions.</summary>
    public string DerivedPath { get; set; } = "/data/derived";

    /// <summary>Database dumps.</summary>
    public string BackupsPath { get; set; } = "/data/backups";

    /// <summary>
    /// Where exports go (docs/design.md §7.1). Optional: empty means no export folder was given, and exports can't run
    /// until one is, so they never fill a disk nobody chose for them.
    /// </summary>
    public string ExportsPath { get; set; } = "";

    public IEnumerable<string> All => [OriginalsPath, DerivedPath, BackupsPath];
}
