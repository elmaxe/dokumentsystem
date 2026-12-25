using System.Net;
using System.Net.Http.Json;
using Dokument.Domain.Audit;
using Dokument.Infrastructure.Audit;
using Dokument.Infrastructure.Persistence;
using Dokument.Server.Admin;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Dokument.IntegrationTests;

/// <summary>The audit log (docs/design.md §18): split by month, kept for a set time, and shown to admins.</summary>
public sealed class AuditTests(PostgresFixture postgres)
{
    private static readonly FakeUser Admin = new(
        "admin-sub",
        "Anna Admin",
        "anna@example.com",
        "dokument-admins"
    );
    private static readonly FakeUser Alice = new(
        "alice-sub",
        "Alice Andersson",
        "alice@example.com"
    );

    [Fact]
    public async Task Admins_see_the_log_filtered_paged_and_as_csv()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var app = await DokumentApp.StartAsync(postgres);
        using var alice = await FileTests.SignInAsync(app, Alice);
        using var admin = await FileTests.SignInAsync(app, Admin);
        var kvitton = await FileTests.CreateFolderAsync(alice, null, "Kvitton");
        await FileTests.UploadAsync(alice, "ikea.pdf", "pdf"u8.ToArray(), kvitton.Id);
        await FileTests.UploadAsync(admin, "admin.txt", "admin"u8.ToArray(), null);
        Assert.Equal(
            HttpStatusCode.OK,
            (
                await admin.PutAsJsonAsync(
                    "/api/v1/admin/settings/audit",
                    new AuditSettingsDto(24),
                    ct
                )
            ).StatusCode
        );

        var all = await GetAsync(admin, "");
        Assert.Equal(24, all.KeepMonths);
        Assert.Equal([3, 6, 12, 24, 60, null], all.Choices);
        Assert.False(all.More);
        var upload = Assert.Single(
            all.Entries,
            e => e.Action == AuditActions.FileUpload && e.ActorName == Alice.Name
        );
        Assert.Equal("Kvitton/ikea.pdf", upload.Target);
        Assert.Equal(Alice.Email, upload.ActorEmail);
        Assert.Equal(
            all.Entries.OrderByDescending(e => e.At).Select(e => e.Id),
            all.Entries.Select(e => e.Id)
        );

        var people = await admin.GetFromJsonAsync<List<AdminUser>>(
            "/api/v1/admin/users",
            Json.Options,
            ct
        );
        var aliceId = people!.Single(p => p.Email == Alice.Email).Id;
        var hers = await GetAsync(admin, $"?person={aliceId}");
        Assert.NotEmpty(hers.Entries);
        Assert.All(hers.Entries, e => Assert.Equal(aliceId, e.ActorUserId));

        var settings = await GetAsync(admin, "?what=admin");
        Assert.Equal(AuditActions.SettingsChange, Assert.Single(settings.Entries).Action);
        Assert.Empty((await GetAsync(admin, "?what=sharing")).Entries);
        var named = await GetAsync(admin, "?q=ikea");
        Assert.Equal("Kvitton/ikea.pdf", Assert.Single(named.Entries).Target);
        Assert.Empty(
            (
                await GetAsync(
                    admin,
                    $"?from={Uri.EscapeDataString(DateTimeOffset.UtcNow.AddHours(1).ToString("O"))}"
                )
            ).Entries
        );

        // Older pages follow on from the last entry, without repeats.
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DokumentDbContext>();
            var at = DateTimeOffset.UtcNow.AddDays(-1);
            db.AuditEvents.AddRange(
                Enumerable
                    .Range(0, AuditEndpoints.PageSize + 5)
                    .Select(i => new AuditEvent
                    {
                        At = at.AddSeconds(-i),
                        ActorKind = AuditActorKind.System,
                        Action = AuditActions.VersionPurge,
                    })
            );
            await db.SaveChangesAsync(ct);
        }

        var first = await GetAsync(admin, "?person=system");
        Assert.True(first.More);
        Assert.Equal(AuditEndpoints.PageSize, first.Entries.Count);
        var last = first.Entries[^1];
        var second = await GetAsync(
            admin,
            $"?person=system&before={Uri.EscapeDataString(last.At.ToString("O"))}&beforeId={last.Id}"
        );
        Assert.False(second.More);
        Assert.Equal(5, second.Entries.Count);
        Assert.Empty(first.Entries.Select(e => e.Id).Intersect(second.Entries.Select(e => e.Id)));

        var csv = await admin.GetAsync("/api/v1/admin/audit.csv?q=ikea", ct);
        Assert.Equal(HttpStatusCode.OK, csv.StatusCode);
        Assert.Equal("text/csv", csv.Content.Headers.ContentType?.MediaType);
        var lines = (await csv.Content.ReadAsStringAsync(ct)).Trim().Split('\n');
        Assert.Equal(2, lines.Length);
        Assert.Contains("Kvitton/ikea.pdf", lines[1]);

        Assert.Equal(
            HttpStatusCode.BadRequest,
            (
                await admin.PutAsJsonAsync(
                    "/api/v1/admin/settings/audit",
                    new AuditSettingsDto(7),
                    ct
                )
            ).StatusCode
        );
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await alice.GetAsync("/api/v1/admin/audit", ct)).StatusCode
        );
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await alice.GetAsync("/api/v1/admin/system", ct)).StatusCode
        );

        var system = await admin.GetFromJsonAsync<SystemDto>(
            "/api/v1/admin/system",
            Json.Options,
            ct
        );
        Assert.StartsWith("17", system!.PostgresVersion);
        Assert.Contains(system.Extensions, e => e.Name == "pg_search");
        Assert.True(system.StoredBytes > 0);
        Assert.Null(system.LastBackup);
    }

    [Fact]
    public async Task Months_are_made_ahead_and_old_months_are_dropped_whole()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var app = await DokumentApp.StartAsync(postgres);
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DokumentDbContext>();
        var now = DateTimeOffset.UtcNow;
        var month = new DateOnly(now.Year, now.Month, 1);

        var made = await AuditPartitions.ListAsync(db, ct);
        Assert.Contains(AuditPartitions.NameOf(month), made);
        Assert.Contains(AuditPartitions.NameOf(month.AddMonths(AuditPartitions.Ahead)), made);

        // An event from long ago lands in the default partition; making its month moves it there.
        var old = now.AddMonths(-30);
        db.AuditEvents.Add(
            new AuditEvent
            {
                At = old,
                ActorKind = AuditActorKind.System,
                Action = "test.old",
            }
        );
        db.AuditEvents.Add(
            new AuditEvent
            {
                At = now.AddMonths(-11),
                ActorKind = AuditActorKind.System,
                Action = "test.kept",
            }
        );
        await db.SaveChangesAsync(ct);
        await AuditPartitions.EnsureAsync(db, old, ct);
        var oldMonth = AuditPartitions.NameOf(new DateOnly(old.Year, old.Month, 1));
        Assert.Contains(oldMonth, await AuditPartitions.ListAsync(db, ct));
        Assert.Equal(
            oldMonth,
            await db
                .Database.SqlQuery<string>(
                    $"SELECT tableoid::regclass::text AS \"Value\" FROM audit_events WHERE action = 'test.old'"
                )
                .SingleAsync(ct)
        );

        var dropped = await AuditPartitions.PruneAsync(db, now, 12, ct);
        Assert.Contains(oldMonth, dropped);
        Assert.DoesNotContain(AuditPartitions.NameOf(month), dropped);
        var actions = await db.AuditEvents.Select(e => e.Action).ToListAsync(ct);
        Assert.DoesNotContain("test.old", actions);
        Assert.Contains("test.kept", actions);
    }

    private static async Task<AuditPageDto> GetAsync(HttpClient admin, string query) =>
        (await admin.GetFromJsonAsync<AuditPageDto>($"/api/v1/admin/audit{query}", Json.Options))!;
}
