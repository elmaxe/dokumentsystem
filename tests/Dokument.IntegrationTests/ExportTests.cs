using System.Net;
using System.Net.Http.Json;
using Dokument.Domain.Audit;
using Dokument.Domain.Exports;
using Dokument.Infrastructure.Persistence;
using Dokument.Server.Admin;
using Dokument.Server.Files;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Dokument.IntegrationTests;

/// <summary>The export (docs/design.md §7.1): people's files as ordinary folders, run again incrementally.</summary>
public sealed class ExportTests(PostgresFixture postgres)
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
    public async Task Everyones_files_are_exported_as_folders_and_again_only_what_changed()
    {
        var exports = Directory.CreateTempSubdirectory("dokument-exports-").FullName;
        await using var app = await DokumentApp.StartAsync(
            postgres,
            new Dictionary<string, string?> { ["Storage:ExportsPath"] = exports }
        );
        using var alice = await FileTests.SignInAsync(app, Alice);
        using var admin = await FileTests.SignInAsync(app, Admin);
        var kvitton = await FileTests.CreateFolderAsync(alice, null, "Kvitton");
        var receipt = await FileTests.UploadAsync(
            alice,
            "kvitto.txt",
            "v1"u8.ToArray(),
            kvitton.Id
        );
        await FileTests.UploadAsync(
            alice,
            "kvitto.txt",
            "v2!"u8.ToArray(),
            kvitton.Id,
            nodeId: receipt
        );
        await FileTests.UploadAsync(alice, "Notes: 2024.txt", "notes"u8.ToArray(), null);
        var gone = await FileTests.UploadAsync(alice, "gone.txt", "gone"u8.ToArray(), null);
        await FileTests.UploadAsync(admin, "admin.txt", "admin"u8.ToArray(), null);
        await alice.PostAsJsonAsync("/api/v1/nodes/trash", new NodeIdsRequest([gone]));

        var page = await GetAsync(admin);
        Assert.Equal(exports, page.Folder);
        Assert.True(page.FolderExists);
        Assert.Equal(2, page.People);

        var first = await ExportAsync(admin, new ExportRequest(null, false));
        Assert.Equal(ExportStatus.Done, first.Status);
        Assert.Equal((3, 3, 0, 0), (first.FilesDone, first.Copied, first.Removed, first.Skipped));
        Assert.Equal(Admin.Name, first.RequestedBy);
        var aliceFolder = Path.Combine(exports, "alice@example.com");
        Assert.Equal(
            "v2!",
            await File.ReadAllTextAsync(Path.Combine(aliceFolder, "Kvitton", "kvitto.txt"))
        );
        Assert.Equal(
            "notes",
            await File.ReadAllTextAsync(Path.Combine(aliceFolder, "Notes_ 2024.txt"))
        );
        Assert.False(File.Exists(Path.Combine(aliceFolder, "gone.txt")));
        Assert.True(File.Exists(Path.Combine(exports, "anna@example.com", "admin.txt")));

        // Someone else's file in the export stays; a file trashed in the app goes.
        await File.WriteAllTextAsync(Path.Combine(aliceFolder, "mine.txt"), "mine");
        await alice.PostAsJsonAsync(
            "/api/v1/nodes/trash",
            new NodeIdsRequest([
                (await FileTests.ListAsync(alice, null))
                    .Items.Single(i => i.Name == "Notes: 2024.txt")
                    .Id,
            ])
        );
        var second = await ExportAsync(admin, new ExportRequest(null, false));
        Assert.Equal((2, 0, 1), (second.FilesDone, second.Copied, second.Removed));
        Assert.False(File.Exists(Path.Combine(aliceFolder, "Notes_ 2024.txt")));
        Assert.True(File.Exists(Path.Combine(aliceFolder, "mine.txt")));

        // One person, with old versions; a stored copy gone missing is skipped and named.
        var aliceId = (
            await admin.GetFromJsonAsync<List<AdminUser>>("/api/v1/admin/users", Json.Options)
        )!
            .Single(u => u.Email == Alice.Email)
            .Id;
        File.Delete(
            Directory
                .EnumerateFiles(
                    Path.Combine(app.OriginalsPath, "blobs"),
                    FileTests.Sha256("v1"u8.ToArray()),
                    SearchOption.AllDirectories
                )
                .Single()
        );
        var third = await ExportAsync(admin, new ExportRequest(aliceId, true));
        Assert.Equal(ExportStatus.Done, third.Status);
        Assert.Equal(Alice.Name, third.UserName);
        Assert.Equal((2, 0, 1), (third.FilesDone, third.Copied, third.Skipped));
        Assert.Equal(["alice@example.com/Kvitton/.versions/kvitto (v1).txt"], third.SkippedFiles);

        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DokumentDbContext>();
        var actions = await db
            .AuditEvents.Where(e => e.Action.StartsWith("export."))
            .Select(e => e.Action)
            .ToListAsync();
        Assert.Equal(3, actions.Count(a => a == AuditActions.ExportStart));
        Assert.Equal(3, actions.Count(a => a == AuditActions.ExportFinish));
    }

    [Fact]
    public async Task After_each_backup_exports_everyone_once_when_turned_on()
    {
        var exports = Directory.CreateTempSubdirectory("dokument-exports-").FullName;
        await using var app = await DokumentApp.StartAsync(
            postgres,
            new Dictionary<string, string?> { ["Storage:ExportsPath"] = exports }
        );
        using var admin = await FileTests.SignInAsync(app, Admin);
        await FileTests.UploadAsync(admin, "a.txt", "a"u8.ToArray(), null);
        await InsertBackupAsync(app);
        await Task.Delay(TimeSpan.FromSeconds(6));
        Assert.Empty((await GetAsync(admin)).Exports);

        var put = await admin.PutAsJsonAsync(
            "/api/v1/admin/settings/export",
            new ExportSettingsDto(true),
            Json.Options
        );
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        Assert.True((await GetAsync(admin)).Settings.AfterBackup);
        // A backup from before it was turned on doesn't count; the next one does.
        await InsertBackupAsync(app);
        var export = await WaitAsync(admin, await WaitForFirstAsync(admin));
        Assert.Equal(
            (ExportTrigger.AfterBackup, ExportStatus.Done, 1),
            (export.Trigger, export.Status, export.FilesDone)
        );
        Assert.Null(export.UserId);
        Assert.False(export.IncludeVersions);
        await Task.Delay(TimeSpan.FromSeconds(6));
        Assert.Single((await GetAsync(admin)).Exports);
    }

    [Fact]
    public async Task Without_an_export_folder_nothing_can_be_exported_and_only_admins_may()
    {
        await using var app = await DokumentApp.StartAsync(postgres);
        using var alice = await FileTests.SignInAsync(app, Alice);
        using var admin = await FileTests.SignInAsync(app, Admin);
        var page = await GetAsync(admin);
        Assert.Null(page.Folder);
        Assert.False(page.FolderExists);
        Assert.Equal(
            HttpStatusCode.Conflict,
            (
                await admin.PostAsJsonAsync(
                    "/api/v1/admin/export",
                    new ExportRequest(null, false),
                    Json.Options
                )
            ).StatusCode
        );
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await admin.PostAsync("/api/v1/admin/export/stop", null)).StatusCode
        );
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await alice.GetAsync("/api/v1/admin/export")).StatusCode
        );
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (
                await alice.PostAsJsonAsync(
                    "/api/v1/admin/export",
                    new ExportRequest(null, false),
                    Json.Options
                )
            ).StatusCode
        );
    }

    private static async Task InsertBackupAsync(DokumentApp app)
    {
        await using var connection = new NpgsqlConnection(app.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO backups (id, trigger, status, queued_at, started_at, finished_at, dismissed)
            VALUES (gen_random_uuid(), 'command', 'done', now(), now(), clock_timestamp(), false)
            """,
            connection
        );
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<ExportDto> GetAsync(HttpClient admin) =>
        (await admin.GetFromJsonAsync<ExportDto>("/api/v1/admin/export", Json.Options))!;

    private static async Task<Guid> WaitForFirstAsync(HttpClient admin)
    {
        var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(30);
        while (true)
        {
            if ((await GetAsync(admin)).Exports is [{ } export])
            {
                return export.Id;
            }

            Assert.True(DateTimeOffset.UtcNow < deadline, "No export was queued.");
            await Task.Delay(250);
        }
    }

    /// <summary>Asks for an export and waits until it has finished.</summary>
    private static async Task<ExportRunDto> ExportAsync(HttpClient admin, ExportRequest request)
    {
        var response = await admin.PostAsJsonAsync("/api/v1/admin/export", request, Json.Options);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var queued = (await response.Content.ReadFromJsonAsync<ExportRunDto>(Json.Options))!;
        return await WaitAsync(admin, queued.Id);
    }

    private static async Task<ExportRunDto> WaitAsync(HttpClient admin, Guid id)
    {
        var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(60);
        while (true)
        {
            var export = (await GetAsync(admin)).Exports.Single(e => e.Id == id);
            if (export.Status is not (ExportStatus.Queued or ExportStatus.Running))
            {
                return export;
            }

            Assert.True(DateTimeOffset.UtcNow < deadline, "The export didn't finish in time.");
            await Task.Delay(250);
        }
    }
}
