using System.IO.Compression;
using System.Text.Json;
using Dokument.Domain.Exports;

namespace Dokument.Infrastructure.Exports;

/// <summary>
/// Reads a backup's name manifest (docs/design.md §7.1) for <c>dokument export --manifest</c>, which puts files back
/// with their names and folders without the database. Trashed files are left out, as in any export.
/// </summary>
public static class ManifestReader
{
    /// <summary>Each person's files, by email, in the order of the manifest.</summary>
    public static async Task<Dictionary<string, List<ExportItem>>> ReadAsync(
        string path,
        CancellationToken ct
    )
    {
        var people = new Dictionary<string, List<ExportItem>>(StringComparer.Ordinal);
        await using var file = File.OpenRead(path);
        await using var gzip = new GZipStream(file, CompressionMode.Decompress);
        using var reader = new StreamReader(gzip);
        var number = 0;
        while (await reader.ReadLineAsync(ct) is { } line)
        {
            number++;
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            try
            {
                using var json = JsonDocument.Parse(line);
                var root = json.RootElement;
                if (root.GetProperty("trashed").GetBoolean())
                {
                    continue;
                }

                var email = root.GetProperty("owner").GetProperty("email").GetString()!;
                if (!people.TryGetValue(email, out var items))
                {
                    items = [];
                    people[email] = items;
                }

                items.Add(
                    new ExportItem(
                        [.. root.GetProperty("path").EnumerateArray().Select(f => f.GetString()!)],
                        root.GetProperty("name").GetString()!,
                        root.GetProperty("version").GetInt32(),
                        root.GetProperty("current").GetBoolean(),
                        root.GetProperty("blob").GetString()!,
                        root.GetProperty("size").GetInt64(),
                        root.GetProperty("modifiedAt").GetDateTimeOffset()
                    )
                );
            }
            catch (Exception e)
                when (e is JsonException or KeyNotFoundException or InvalidOperationException)
            {
                throw new ExportException(
                    $"Line {number} of the manifest isn't one: {e.Message}",
                    e
                );
            }
        }

        return people;
    }
}
