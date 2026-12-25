using System.Net;
using System.Net.Http.Json;
using System.Text;
using Dokument.Domain.Integrity;
using Dokument.Server.Admin;
using Npgsql;

namespace Dokument.IntegrationTests;

/// <summary>The file check (docs/design.md §7): missing, changed and extra files, and wrong reference counts.</summary>
public sealed class FileCheckTests(PostgresFixture postgres)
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
    public async Task A_clean_library_passes_both_checks()
    {
        await using var app = await DokumentApp.StartAsync(postgres);
        using var alice = await FileTests.SignInAsync(app, Alice);
        using var admin = await FileTests.SignInAsync(app, Admin);
        await FileTests.UploadAsync(alice, "a.txt", Encoding.UTF8.GetBytes("aaaa"), null);

        foreach (var kind in new[] { IntegrityCheckKind.Quick, IntegrityCheckKind.Full })
        {
            var check = await CheckAsync(admin, kind);
            Assert.Equal(IntegrityCheckStatus.Done, check.Status);
            Assert.Equal(IntegrityCheckTrigger.Admin, check.Trigger);
            Assert.Equal(Admin.Name, check.RequestedBy);
            Assert.Equal(1, check.FilesChecked);
            Assert.Equal(
                (0, 0, 0, 0),
                (check.Missing, check.Changed, check.ExtraFiles, check.CountsFixed)
            );
        }

        var page = await GetAsync(admin);
        Assert.Equal(1, page.StoredFiles);
        Assert.NotNull(page.LastFullAt);
        Assert.Empty(page.Latest!.Damaged);
        var alerts = await admin.GetFromJsonAsync<AdminAlertsDto>(
            "/api/v1/admin/alerts",
            Json.Options
        );
        Assert.Null(alerts!.FileCheck);
    }

    [Fact]
    public async Task Missing_changed_and_extra_files_are_found_and_extra_ones_can_be_removed()
    {
        await using var app = await DokumentApp.StartAsync(postgres);
        using var alice = await FileTests.SignInAsync(app, Alice);
        using var admin = await FileTests.SignInAsync(app, Admin);
        var folder = await FileTests.CreateFolderAsync(alice, null, "Kvitton");
        byte[] lost = Encoding.UTF8.GetBytes("aaaa");
        byte[] rotten = Encoding.UTF8.GetBytes("bbbb");
        byte[] fine = Encoding.UTF8.GetBytes("cccc");
        await FileTests.UploadAsync(alice, "lost.txt", lost, folder.Id);
        await FileTests.UploadAsync(alice, "rotten.txt", rotten, null);
        await FileTests.UploadAsync(alice, "fine.txt", fine, null);

        File.Delete(BlobPath(app, lost));
        // Same size, other bytes: only reading the content finds it.
        var rottenPath = BlobPath(app, rotten);
        File.SetAttributes(rottenPath, FileAttributes.Normal);
        await File.WriteAllBytesAsync(rottenPath, Encoding.UTF8.GetBytes("bxbb"));
        var owner = Path.GetFileName(
            Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(rottenPath)))!
        );
        var extra = Path.Combine(
            app.OriginalsPath,
            "blobs",
            owner,
            "00",
            "00",
            new string('0', 64)
        );
        Directory.CreateDirectory(Path.GetDirectoryName(extra)!);
        await File.WriteAllBytesAsync(extra, new byte[10]);
        File.SetLastWriteTimeUtc(extra, DateTime.UtcNow.AddDays(-2));
        // A file written a moment ago may be an upload finishing, so it is never extra.
        var fresh = Path.Combine(
            app.OriginalsPath,
            "blobs",
            owner,
            "00",
            "00",
            new string('1', 64)
        );
        await File.WriteAllBytesAsync(fresh, new byte[7]);
        await using (var connection = new NpgsqlConnection(app.ConnectionString))
        {
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(
                "UPDATE blobs SET ref_count = 0 WHERE hash = @hash",
                connection
            );
            command.Parameters.AddWithValue("hash", Convert.FromHexString(FileTests.Sha256(fine)));
            Assert.Equal(1, await command.ExecuteNonQueryAsync());
        }

        var quick = await CheckAsync(admin, IntegrityCheckKind.Quick);
        Assert.Equal(
            (1, 0, 1, 10L, 1),
            (quick.Missing, quick.Changed, quick.ExtraFiles, quick.ExtraBytes, quick.CountsFixed)
        );

        var full = await CheckAsync(admin, IntegrityCheckKind.Full);
        Assert.Equal((1, 1, 1, 0), (full.Missing, full.Changed, full.ExtraFiles, full.CountsFixed));

        var page = await GetAsync(admin);
        Assert.Equal(full.Id, page.Latest!.Check.Id);
        var missing = Assert.Single(
            page.Latest.Damaged,
            d => d.Kind == IntegrityProblemKind.Missing
        );
        Assert.Equal(Alice.Email, missing.OwnerEmail);
        var file = Assert.Single(missing.Files);
        Assert.Equal(
            ("lost.txt", 1, true, false),
            (file.Name, file.Version, file.Current, file.Trashed)
        );
        Assert.Equal(["Kvitton"], file.Folders);
        Assert.Equal(
            "rotten.txt",
            Assert
                .Single(
                    Assert
                        .Single(page.Latest.Damaged, d => d.Kind == IntegrityProblemKind.Changed)
                        .Files
                )
                .Name
        );
        Assert.Equal(
            $"blobs/{owner}/00/00/{new string('0', 64)}",
            Assert.Single(page.Latest.Extra).Path
        );

        var alerts = await admin.GetFromJsonAsync<AdminAlertsDto>(
            "/api/v1/admin/alerts",
            Json.Options
        );
        Assert.Equal(
            (full.Id, 1, 1),
            (alerts!.FileCheck!.Id, alerts.FileCheck.Missing, alerts.FileCheck.Changed)
        );

        var csv = await admin.GetStringAsync($"/api/v1/admin/file-check/{full.Id}/problems.csv");
        Assert.Contains("\"Kvitton/lost.txt\"", csv);
        Assert.Contains("changed", csv);

        Assert.Equal(
            HttpStatusCode.Conflict,
            (
                await admin.PostAsync($"/api/v1/admin/file-check/{quick.Id}/remove-extra", null)
            ).StatusCode
        );
        var removed = await (
            await admin.PostAsync($"/api/v1/admin/file-check/{full.Id}/remove-extra", null)
        ).Content.ReadFromJsonAsync<RemovedExtraDto>(Json.Options);
        Assert.Equal(new RemovedExtraDto(1, 10), removed);
        Assert.False(File.Exists(extra));
        Assert.True(File.Exists(fresh));
        Assert.Equal(
            HttpStatusCode.Conflict,
            (
                await admin.PostAsync($"/api/v1/admin/file-check/{full.Id}/remove-extra", null)
            ).StatusCode
        );
        Assert.Equal(Admin.Name, (await GetAsync(admin)).Latest!.Check.ExtraRemovedBy);

        (
            await admin.PostAsync($"/api/v1/admin/file-check/{full.Id}/dismiss", null)
        ).EnsureSuccessStatusCode();
        alerts = await admin.GetFromJsonAsync<AdminAlertsDto>("/api/v1/admin/alerts", Json.Options);
        Assert.Null(alerts!.FileCheck);
    }

    [Fact]
    public async Task Automatic_checks_follow_the_backup_time_and_can_be_turned_off()
    {
        await using var app = await DokumentApp.StartAsync(postgres);
        using var admin = await FileTests.SignInAsync(app, Admin);
        using var alice = await FileTests.SignInAsync(app, Alice);

        var page = await GetAsync(admin);
        Assert.Equal(new FileCheckSettingsDto(true, true), page.Settings);
        Assert.Equal(DayOfWeek.Sunday, page.NextAt!.Value.ToLocalTime().DayOfWeek);

        (
            await admin.PutAsJsonAsync(
                "/api/v1/admin/settings/file-check",
                new FileCheckSettingsDto(false, false),
                Json.Options
            )
        ).EnsureSuccessStatusCode();
        page = await GetAsync(admin);
        Assert.Equal(new FileCheckSettingsDto(false, false), page.Settings);
        Assert.Null(page.NextAt);

        Assert.Equal(
            HttpStatusCode.Forbidden,
            (
                await alice.PostAsJsonAsync(
                    "/api/v1/admin/file-check",
                    new CheckFilesRequest(IntegrityCheckKind.Quick),
                    Json.Options
                )
            ).StatusCode
        );
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await admin.PostAsync("/api/v1/admin/file-check/stop", null)).StatusCode
        );
    }

    private static string BlobPath(DokumentApp app, byte[] content)
    {
        var hash = FileTests.Sha256(content);
        return Directory
            .EnumerateFiles(
                Path.Combine(app.OriginalsPath, "blobs"),
                hash,
                SearchOption.AllDirectories
            )
            .Single();
    }

    private static async Task<FileCheckDto> GetAsync(HttpClient admin) =>
        (await admin.GetFromJsonAsync<FileCheckDto>("/api/v1/admin/file-check", Json.Options))!;

    /// <summary>Asks for a check and waits until it has finished.</summary>
    private static async Task<FileCheckRunDto> CheckAsync(HttpClient admin, IntegrityCheckKind kind)
    {
        var response = await admin.PostAsJsonAsync(
            "/api/v1/admin/file-check",
            new CheckFilesRequest(kind),
            Json.Options
        );
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var queued = (await response.Content.ReadFromJsonAsync<FileCheckRunDto>(Json.Options))!;
        var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(60);
        while (true)
        {
            var check = (await GetAsync(admin)).Checks.Single(c => c.Id == queued.Id);
            if (
                !check.Status.Equals(IntegrityCheckStatus.Queued)
                && check.Status != IntegrityCheckStatus.Running
            )
            {
                return check;
            }

            Assert.True(DateTimeOffset.UtcNow < deadline, "The check didn't finish in time.");
            await Task.Delay(250);
        }
    }
}
