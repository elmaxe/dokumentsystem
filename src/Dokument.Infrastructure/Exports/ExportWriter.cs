using System.Text.Json;
using Dokument.Domain.Exports;

namespace Dokument.Infrastructure.Exports;

/// <summary>An export can't go on, e.g. the export folder is full. The message names the file.</summary>
public sealed class ExportException(string message, Exception? inner = null)
    : Exception(message, inner);

/// <summary>What an export has done so far, across everyone it exports.</summary>
public sealed class ExportProgress
{
    public int FilesTotal { get; set; }
    public long BytesTotal { get; set; }
    public int Files { get; set; }
    public long Bytes { get; set; }
    public int Copied { get; set; }
    public int Removed { get; set; }

    /// <summary>Files whose stored copy is missing, as the person's folder and the file's path in it.</summary>
    public List<string> Skipped { get; } = [];
}

/// <summary>
/// Writes one person's files into their export folder (docs/design.md §7.1). A file already there at the same size
/// and modified time is skipped, so running it again only copies what changed. Files an earlier export wrote that
/// aren't in this one are removed, using the list it keeps in <see cref="ExportPlan.StateFile"/>; nothing else in the
/// folder is ever removed.
/// </summary>
/// <param name="originals">The originals folder the entries' blobs are relative to.</param>
/// <param name="report">Called every couple of seconds; returns true to stop.</param>
public sealed class ExportWriter(
    string originals,
    ExportProgress progress,
    Func<Task<bool>> report,
    TimeProvider time
)
{
    private static readonly TimeSpan ReportInterval = TimeSpan.FromSeconds(2);

    /// <summary>File systems such as FAT and some SMB shares keep modified times to 2 seconds.</summary>
    private static readonly TimeSpan SameTime = TimeSpan.FromSeconds(2);

    private DateTimeOffset lastReport = time.GetUtcNow();

    /// <summary>
    /// Writes <paramref name="entries"/> into <paramref name="folder"/>. Returns false when <paramref name="report"/>
    /// asked to stop; what was written stays, and is in the list so the next export can carry on.
    /// </summary>
    /// <param name="label">Names the folder in messages, e.g. the person's email.</param>
    public async Task<bool> WriteAsync(
        string folder,
        string label,
        IReadOnlyList<ExportEntry> entries,
        CancellationToken ct
    )
    {
        folder = Path.GetFullPath(folder);
        try
        {
            Directory.CreateDirectory(folder);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new ExportException($"Couldn't make the folder {label}: {e.Message}", e);
        }

        var statePath = Path.Combine(folder, ExportPlan.StateFile);
        var previous = await ReadStateAsync(statePath, ct);
        var written = new HashSet<string>(StringComparer.Ordinal);
        var complete = false;
        try
        {
            foreach (var entry in entries)
            {
                ct.ThrowIfCancellationRequested();
                await WriteAsync(folder, label, entry, previous, written, ct);
                progress.Files++;
                progress.Bytes += entry.Item.Size;
                if (time.GetUtcNow() - lastReport >= ReportInterval)
                {
                    lastReport = time.GetUtcNow();
                    if (await report())
                    {
                        return false;
                    }
                }
            }

            foreach (var gone in previous.Where(p => !written.Contains(p)))
            {
                Remove(folder, label, gone);
            }

            complete = true;
            return true;
        }
        finally
        {
            // A stopped or failed export keeps the earlier list too, so the next one can still remove those files.
            await WriteStateAsync(
                statePath,
                complete ? written : [.. previous.Union(written)],
                label
            );
        }
    }

    private async Task WriteAsync(
        string folder,
        string label,
        ExportEntry entry,
        HashSet<string> previous,
        HashSet<string> written,
        CancellationToken ct
    )
    {
        var item = entry.Item;
        var target = new FileInfo(PathIn(folder, entry.Path));
        var modified = item.ModifiedAt.UtcDateTime;
        if (
            target.Exists
            && target.Length == item.Size
            && (target.LastWriteTimeUtc - modified).Duration() < SameTime
        )
        {
            written.Add(entry.Path);
            return;
        }

        FileStream source;
        try
        {
            source = new FileStream(
                Path.Combine(originals, item.Blob),
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                1 << 20,
                useAsync: true
            );
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            progress.Skipped.Add($"{label}/{entry.Path}");
            if (target.Exists && previous.Contains(entry.Path))
            {
                // Keep the copy an earlier export made; it's the only one left.
                written.Add(entry.Path);
            }

            return;
        }

        var temp = target.FullName + ".dokument-tmp";
        try
        {
            await using (source)
            {
                Directory.CreateDirectory(target.DirectoryName!);
                await using var copy = new FileStream(
                    temp,
                    FileMode.Create,
                    FileAccess.Write,
                    FileShare.None,
                    1 << 20,
                    useAsync: true
                );
                await source.CopyToAsync(copy, ct);
            }

            File.Move(temp, target.FullName, overwrite: true);
            File.SetLastWriteTimeUtc(target.FullName, modified);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            TryDelete(temp);
            throw new ExportException($"Couldn't write {label}/{entry.Path}: {e.Message}", e);
        }
        catch
        {
            TryDelete(temp);
            throw;
        }

        written.Add(entry.Path);
        progress.Copied++;
    }

    private void Remove(string folder, string label, string path)
    {
        var full = PathIn(folder, path);
        if (!full.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            return;
        }

        try
        {
            if (!File.Exists(full))
            {
                return;
            }

            File.Delete(full);
            progress.Removed++;
            for (
                var dir = Path.GetDirectoryName(full);
                dir is not null
                    && dir.Length > folder.Length
                    && !Directory.EnumerateFileSystemEntries(dir).Any();
                dir = Path.GetDirectoryName(dir)
            )
            {
                Directory.Delete(dir);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new ExportException($"Couldn't remove {label}/{path}: {e.Message}", e);
        }
    }

    private static string PathIn(string folder, string path) =>
        Path.GetFullPath(Path.Combine(folder, path.Replace('/', Path.DirectorySeparatorChar)));

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static async Task<HashSet<string>> ReadStateAsync(string path, CancellationToken ct)
    {
        if (!File.Exists(path))
        {
            return [];
        }

        try
        {
            await using var stream = File.OpenRead(path);
            var state = await JsonSerializer.DeserializeAsync<State>(stream, cancellationToken: ct);
            return [.. state?.Files ?? []];
        }
        catch (JsonException)
        {
            // Not ours to make sense of; without a list nothing is removed.
            return [];
        }
    }

    private static async Task WriteStateAsync(string path, IEnumerable<string> files, string label)
    {
        var temp = path + ".dokument-tmp";
        try
        {
            await using (var stream = File.Create(temp))
            {
                await JsonSerializer.SerializeAsync(
                    stream,
                    new State(files.Order(StringComparer.Ordinal).ToList())
                );
            }

            File.Move(temp, path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            TryDelete(temp);
            throw new ExportException(
                $"Couldn't write {label}/{ExportPlan.StateFile}: {e.Message}",
                e
            );
        }
    }

    private sealed record State(List<string> Files);
}
