using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Dokument.Domain.Audit;
using Dokument.Infrastructure.Persistence;
using Dokument.Infrastructure.Settings;
using Dokument.Server.Files;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace Dokument.Server.Admin;

/// <summary>
/// The admin audit log (docs/design.md §18): everything people, public links and the system did, newest first, with
/// filters, a CSV of what they show, and how long the log is kept.
/// </summary>
public static class AuditEndpoints
{
    public const int PageSize = 50;

    /// <summary>The most rows one CSV holds; narrow the filters for more.</summary>
    public const int MaxCsvRows = 100_000;

    /// <summary>The kinds of action the "What" filter offers, by the start of their action names.</summary>
    private static readonly Dictionary<AuditCategory, string[]> Prefixes = new()
    {
        [AuditCategory.Files] = ["file.", "folder.", "version.", "node.", "trash.", "filing_rule."],
        [AuditCategory.Sharing] = ["share.", "link."],
        [AuditCategory.Admin] =
        [
            "settings.",
            "user.",
            "admin.",
            "backup.",
            "file_check.",
            "export.",
        ],
    };

    public static RouteGroupBuilder MapAuditEndpoints(this RouteGroupBuilder admin)
    {
        admin
            .MapGet("/audit", List)
            .WithName("AdminListAudit")
            .WithDescription(
                "The audit log, newest first, 50 at a time. Pass the last entry's at and id as before and beforeId for older ones."
            );
        admin
            .MapGet("/audit.csv", Csv)
            .WithName("AdminAuditCsv")
            .WithDescription("What the same filters show, as CSV, at most 100,000 rows.");
        admin
            .MapPut("/settings/audit", PutSettings)
            .WithName("AdminPutAuditSettings")
            .WithDescription(
                "How many months the audit log is kept: 3, 6, 12, 24, 60, or null for forever."
            );
        return admin;
    }

    private static async Task<Results<Ok<AuditPageDto>, BadRequest<string>>> List(
        [AsParameters] AuditFilter filter,
        DateTimeOffset? before,
        Guid? beforeId,
        DokumentDbContext db,
        SettingsStore settings,
        CancellationToken ct
    )
    {
        if (Query(db, filter) is not { } query)
        {
            return TypedResults.BadRequest("Unknown person or kind of action.");
        }

        if (before is { } at && beforeId is { } id)
        {
            query = query.Where(e => e.At < at || (e.At == at && e.Id.CompareTo(id) < 0));
        }

        var rows = await query
            .OrderByDescending(e => e.At)
            .ThenByDescending(e => e.Id)
            .Take(PageSize + 1)
            .ToListAsync(ct);
        var entries = await EntriesAsync(db, rows.Take(PageSize).ToList(), ct);
        return TypedResults.Ok(
            new AuditPageDto(
                (await settings.GetAsync(SettingKeys.Audit, ct)).KeepMonths,
                AuditSettings.Choices.ToList(),
                await db.AuditEvents.MinAsync(e => (DateTimeOffset?)e.At, ct),
                entries,
                rows.Count > PageSize
            )
        );
    }

    private static async Task<Results<FileContentHttpResult, BadRequest<string>>> Csv(
        [AsParameters] AuditFilter filter,
        DokumentDbContext db,
        CancellationToken ct
    )
    {
        if (Query(db, filter) is not { } query)
        {
            return TypedResults.BadRequest("Unknown person or kind of action.");
        }

        var csv = new StringBuilder(
            "at,actor_kind,actor,actor_email,action,file,details,ip,user_agent\n"
        );
        var rows = await query
            .OrderByDescending(e => e.At)
            .ThenByDescending(e => e.Id)
            .Take(MaxCsvRows)
            .ToListAsync(ct);
        foreach (var chunk in rows.Chunk(1000))
        {
            foreach (var e in await EntriesAsync(db, [.. chunk], ct))
            {
                csv.AppendJoin(
                        ',',
                        e.At.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
                        e.ActorKind.ToString().ToLowerInvariant(),
                        FileCheckEndpoints.Cell(e.ActorName),
                        FileCheckEndpoints.Cell(e.ActorEmail),
                        e.Action,
                        FileCheckEndpoints.Cell(e.Target),
                        FileCheckEndpoints.Cell(e.Details?.ToJsonString()),
                        FileCheckEndpoints.Cell(e.Ip),
                        FileCheckEndpoints.Cell(e.UserAgent)
                    )
                    .Append('\n');
            }
        }

        return TypedResults.File(
            Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(csv.ToString())).ToArray(),
            "text/csv; charset=utf-8",
            "audit-log.csv"
        );
    }

    private static async Task<Results<Ok<AuditSettingsDto>, BadRequest<string>>> PutSettings(
        AuditSettingsDto request,
        HttpContext context,
        SettingsStore settings,
        CancellationToken ct
    )
    {
        if (!AuditSettings.Choices.Contains(request.KeepMonths))
        {
            return TypedResults.BadRequest("Keep it for 3, 6, 12, 24 or 60 months, or forever.");
        }

        await settings.SetAsync(
            SettingKeys.Audit,
            new AuditSettings(request.KeepMonths),
            context.Actor(),
            ct
        );
        return TypedResults.Ok(request);
    }

    /// <summary>The filtered events, or null when the person filter names nobody.</summary>
    private static IQueryable<AuditEvent>? Query(DokumentDbContext db, AuditFilter filter)
    {
        var query = db.AuditEvents.AsNoTracking();
        switch (filter.Person)
        {
            case null or "":
                break;
            case "system":
                query = query.Where(e => e.ActorKind == AuditActorKind.System);
                break;
            case "links":
                query = query.Where(e => e.ActorKind == AuditActorKind.Link);
                break;
            default:
                if (!Guid.TryParse(filter.Person, out var person))
                {
                    return null;
                }

                query = query.Where(e => e.ActorUserId == person);
                break;
        }

        if (filter.What is { Length: > 0 } what)
        {
            var categories = new List<AuditCategory>();
            foreach (var name in what)
            {
                if (!Enum.TryParse<AuditCategory>(name, ignoreCase: true, out var category))
                {
                    return null;
                }

                categories.Add(category);
            }

            var prefixes = categories.SelectMany(c => Prefixes[c]).Select(p => p + "%").ToArray();
            query = query.Where(e => prefixes.Any(p => EF.Functions.Like(e.Action, p)));
        }

        if (filter.From is { } from)
        {
            query = query.Where(e => e.At >= from);
        }

        if (filter.To is { } to)
        {
            query = query.Where(e => e.At < to);
        }

        if (filter.Q?.Trim() is { Length: > 0 } q)
        {
            var pattern =
                "%" + q.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
            var matching = db
                .Nodes.FromSql($"SELECT * FROM nodes WHERE name ILIKE {pattern}")
                .Select(n => (Guid?)n.Id);
            query = query.Where(e => matching.Contains(e.TargetNodeId));
        }

        return query;
    }

    /// <summary>Adds who did it and where the file is, for a page of events.</summary>
    private static async Task<List<AuditEntryDto>> EntriesAsync(
        DokumentDbContext db,
        List<AuditEvent> events,
        CancellationToken ct
    )
    {
        var userIds = events.Select(e => e.ActorUserId).OfType<Guid>().Distinct().ToList();
        var users = await db
            .Users.AsNoTracking()
            .Where(u => userIds.Contains(u.Id))
            .Select(u => new
            {
                u.Id,
                u.DisplayName,
                u.Email,
            })
            .ToDictionaryAsync(u => u.Id, ct);
        var nodeIds = events.Select(e => e.TargetNodeId).OfType<Guid>().Distinct().ToArray();
        var paths =
            nodeIds.Length == 0
                ? []
                : await db
                    .Database.SqlQuery<NodePath>(
                        $"""
                        WITH RECURSIVE up AS (
                            SELECT id AS start, parent_id, name, 0 AS depth FROM nodes WHERE id = ANY({nodeIds})
                            UNION ALL
                            SELECT up.start, n.parent_id, n.name, up.depth + 1
                            FROM nodes n JOIN up ON n.id = up.parent_id
                        )
                        SELECT start AS "Id", string_agg(name, '/' ORDER BY depth DESC) AS "Path"
                        FROM up GROUP BY start
                        """
                    )
                    .ToDictionaryAsync(p => p.Id, p => p.Path, ct);
        return
        [
            .. events.Select(e =>
            {
                var user = e.ActorUserId is { } id ? users.GetValueOrDefault(id) : null;
                return new AuditEntryDto(
                    e.Id,
                    e.At,
                    e.ActorKind,
                    e.ActorUserId,
                    user?.DisplayName,
                    user?.Email,
                    e.Action,
                    e.TargetNodeId,
                    e.TargetNodeId is { } node ? paths.GetValueOrDefault(node) : null,
                    e.Details,
                    e.Ip,
                    e.UserAgent
                );
            }),
        ];
    }

    private sealed record NodePath(Guid Id, string Path);
}

/// <summary>The "What" filter on the audit log.</summary>
public enum AuditCategory
{
    Files,
    Sharing,
    Admin,
}

/// <param name="Person">A person's id, <c>system</c> or <c>links</c>; empty for everyone.</param>
/// <param name="What">Kinds of action, from <see cref="AuditCategory"/>: files, sharing or admin; empty for all.</param>
/// <param name="From">The earliest time, inclusive.</param>
/// <param name="To">The latest time, exclusive.</param>
/// <param name="Q">Part of a file or folder name.</param>
public sealed record AuditFilter(
    [property: FromQuery(Name = "person")] string? Person,
    [property: FromQuery(Name = "what")] string[]? What,
    [property: FromQuery(Name = "from")] DateTimeOffset? From,
    [property: FromQuery(Name = "to")] DateTimeOffset? To,
    [property: FromQuery(Name = "q")] string? Q
);

public sealed record AuditSettingsDto(int? KeepMonths);

/// <param name="KeepMonths">How many months are kept; null is forever.</param>
/// <param name="Choices">What KeepMonths can be set to.</param>
/// <param name="OldestAt">When the oldest event still kept happened.</param>
/// <param name="More">There are older entries; ask with before and beforeId.</param>
public sealed record AuditPageDto(
    int? KeepMonths,
    List<int?> Choices,
    DateTimeOffset? OldestAt,
    List<AuditEntryDto> Entries,
    bool More
);

/// <param name="ActorName">The person who did it, for actor kind user.</param>
/// <param name="Target">The file or folder's path from the top of its owner's files, while it still exists.</param>
/// <param name="Details">What the event records besides, e.g. names, roles or counts.</param>
public sealed record AuditEntryDto(
    Guid Id,
    DateTimeOffset At,
    AuditActorKind ActorKind,
    Guid? ActorUserId,
    string? ActorName,
    string? ActorEmail,
    string Action,
    Guid? TargetNodeId,
    string? Target,
    JsonObject? Details,
    string? Ip,
    string? UserAgent
);
