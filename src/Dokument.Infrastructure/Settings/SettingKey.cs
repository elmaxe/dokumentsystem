using System.Text.Json;
using System.Text.Json.Nodes;
using Dokument.Domain.Audit;
using Dokument.Domain.Backups;
using Dokument.Domain.Exports;
using Dokument.Domain.Identity;
using Dokument.Domain.Integrity;
using Dokument.Domain.Jobs;
using Dokument.Domain.Settings;

namespace Dokument.Infrastructure.Settings;

/// <summary>One row of the <c>settings</c> table: its key, its value when unset, and how it is stored as JSON.</summary>
public sealed record SettingKey<T>(
    string Name,
    T Default,
    Func<T, JsonObject> Write,
    Func<JsonElement, T> Read
);

/// <summary>The admin settings kept in the database (docs/design.md §4.3).</summary>
public static class SettingKeys
{
    public static readonly SettingKey<StorageSettings> Storage = new(
        "storage",
        StorageSettings.Default,
        s => new JsonObject { ["defaultQuotaBytes"] = s.DefaultQuota.Bytes },
        json => new StorageSettings(
            StorageLimit.From(
                json.TryGetProperty("defaultQuotaBytes", out var bytes)
                && bytes.ValueKind == JsonValueKind.Number
                    ? bytes.GetInt64()
                    : null
            )
        )
    );

    public static readonly SettingKey<VersionSettings> Versions = new(
        "versions",
        VersionSettings.Default,
        s => new JsonObject { ["keepDays"] = s.KeepDays, ["maxVersions"] = s.MaxVersions },
        json => new VersionSettings(
            json.GetProperty("keepDays").GetInt32(),
            json.GetProperty("maxVersions").GetInt32()
        )
    );

    public static readonly SettingKey<TrashSettings> Trash = new(
        "trash",
        TrashSettings.Default,
        s => new JsonObject { ["keepDays"] = s.KeepDays },
        json => new TrashSettings(json.GetProperty("keepDays").GetInt32())
    );

    public static readonly SettingKey<MlSettings> Ml = new(
        "ml",
        MlSettings.Default,
        s => new JsonObject
        {
            ["endpoints"] = new JsonArray(
                s.Endpoints.Select(e =>
                        (JsonNode)
                            new JsonObject { ["url"] = e.Url.Value, ["apiKey"] = e.ProtectedApiKey }
                    )
                    .ToArray()
            ),
        },
        json => new MlSettings(
            json.GetProperty("endpoints")
                .EnumerateArray()
                .Select(e => new MlEndpoint(
                    ServiceUrl.Parse(e.GetProperty("url").GetString()!),
                    e.TryGetProperty("apiKey", out var key) ? key.GetString() : null
                ))
                .ToList()
        )
    );

    public static readonly SettingKey<ScannerSettings> Scanner = new(
        "scanner",
        ScannerSettings.Default,
        s => new JsonObject { ["address"] = s.Address?.ToString() },
        json => new ScannerSettings(
            json.TryGetProperty("address", out var address)
            && address.ValueKind == JsonValueKind.String
                ? ClamdAddress.Parse(address.GetString()!)
                : null
        )
    );

    public static readonly SettingKey<TextRecognitionSettings> TextRecognition = new(
        "text_recognition",
        TextRecognitionSettings.Default,
        s => new JsonObject { ["enabled"] = s.Enabled },
        json => new TextRecognitionSettings(json.GetProperty("enabled").GetBoolean())
    );

    /// <summary>
    /// Read by the claim query itself (<c>value-&gt;'paused'</c>), so a pause reaches every worker at once. Keep the
    /// shape in step with <see cref="Infrastructure.Jobs.JobQueue.ClaimAsync"/>.
    /// </summary>
    public static readonly SettingKey<JobSettings> Jobs = new(
        "jobs",
        JobSettings.Default,
        s => new JsonObject
        {
            ["paused"] = new JsonArray(
                s.Paused.Select(t => t.Name).Order().Select(n => (JsonNode)n!).ToArray()
            ),
        },
        json => new JobSettings(
            json.GetProperty("paused")
                .EnumerateArray()
                .Select(t => JobType.From(t.GetString()!))
                .ToHashSet()
        )
    );

    public static readonly SettingKey<VideoSettings> Videos = new(
        "videos",
        VideoSettings.Default,
        s => new JsonObject
        {
            ["copies"] = s.Copies.ToString().ToLowerInvariant(),
            ["maxHeight"] = s.MaxHeight,
        },
        json => new VideoSettings(
            Enum.TryParse<VideoCopies>(json.GetProperty("copies").GetString(), true, out var copies)
                ? copies
                : throw new FormatException("Unknown video copies setting."),
            json.GetProperty("maxHeight").GetInt32()
        )
    );

    public static readonly SettingKey<OfficeSettings> Office = new(
        "office",
        OfficeSettings.Default,
        s => new JsonObject { ["gotenbergUrl"] = s.GotenbergUrl?.Value },
        json => new OfficeSettings(
            json.TryGetProperty("gotenbergUrl", out var url)
            && url.ValueKind == JsonValueKind.String
                ? ServiceUrl.Parse(url.GetString()!)
                : null
        )
    );

    public static readonly SettingKey<TranscriptionSettings> Transcription = new(
        "transcription",
        TranscriptionSettings.Default,
        s => new JsonObject
        {
            ["enabled"] = s.Enabled,
            ["model"] = s.Model,
            ["videos"] = s.Videos,
        },
        json => new TranscriptionSettings(
            json.GetProperty("enabled").GetBoolean(),
            json.GetProperty("model").GetString() ?? TranscriptionSettings.AutoModel,
            json.GetProperty("videos").GetBoolean()
        )
    );

    public static readonly SettingKey<BackupSettings> Backups = new(
        "backups",
        BackupSettings.Default,
        s => new JsonObject
        {
            ["frequency"] = s.Frequency.ToString().ToLowerInvariant(),
            ["at"] = s.At.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture),
            ["weekday"] = (int)s.Weekday,
            ["timeZone"] = s.TimeZone,
            ["keep"] = s.Keep,
        },
        json => new BackupSettings(
            Enum.Parse<BackupFrequency>(json.GetProperty("frequency").GetString()!, true),
            TimeOnly.ParseExact(
                json.GetProperty("at").GetString()!,
                "HH:mm",
                System.Globalization.CultureInfo.InvariantCulture
            ),
            (DayOfWeek)json.GetProperty("weekday").GetInt32(),
            json.TryGetProperty("timeZone", out var zone) && zone.ValueKind == JsonValueKind.String
                ? zone.GetString()
                : null,
            json.GetProperty("keep").GetInt32()
        )
    );

    public static readonly SettingKey<FileCheckSettings> FileCheck = new(
        "fileCheck",
        FileCheckSettings.Default,
        s => new JsonObject { ["weekly"] = s.Weekly, ["monthly"] = s.Monthly },
        json => new FileCheckSettings(
            json.GetProperty("weekly").GetBoolean(),
            json.GetProperty("monthly").GetBoolean()
        )
    );

    public static readonly SettingKey<ExportSettings> Export = new(
        "export",
        ExportSettings.Default,
        s => new JsonObject { ["afterBackup"] = s.AfterBackup },
        json => new ExportSettings(json.GetProperty("afterBackup").GetBoolean())
    );

    public static readonly SettingKey<AuditSettings> Audit = new(
        "audit",
        AuditSettings.Default,
        s => new JsonObject { ["keepMonths"] = s.KeepMonths },
        json => new AuditSettings(
            json.GetProperty("keepMonths").ValueKind == JsonValueKind.Null
                ? null
                : json.GetProperty("keepMonths").GetInt32()
        )
    );
}
