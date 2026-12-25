using System.IO.Compression;
using System.Text;
using Dokument.Domain.Exports;
using Dokument.Infrastructure.Exports;

namespace Dokument.UnitTests;

public class ExportTests
{
    private static readonly DateTimeOffset Then = new(2024, 3, 12, 10, 30, 0, TimeSpan.Zero);

    private static ExportItem Item(
        string path,
        int version = 1,
        bool current = true,
        string blob = "blob",
        long size = 1
    )
    {
        var parts = path.Split('/');
        return new ExportItem(parts[..^1], parts[^1], version, current, blob, size, Then);
    }

    [Theory]
    [InlineData("kvitto.pdf", "kvitto.pdf")]
    [InlineData("Notes: 2024?.txt", "Notes_ 2024_.txt")]
    [InlineData("a<b>c|d\"e*f\\g", "a_b_c_d_e_f_g")]
    [InlineData("trailing. ", "trailing__")]
    [InlineData("CON", "_CON")]
    [InlineData("nul.txt", "_nul.txt")]
    [InlineData("CONSOLE.txt", "CONSOLE.txt")]
    [InlineData("tab\there", "tab_here")]
    public void Names_windows_cant_hold_are_escaped(string name, string expected) =>
        Assert.Equal(expected, ExportPlan.Escape(name));

    [Fact]
    public void Names_that_clash_only_in_case_get_a_number_and_old_versions_go_beside_the_file()
    {
        var entries = ExportPlan.For(
            [
                Item("Kvitton/b.txt"),
                Item("Kvitton/B.txt"),
                Item("Kvitton/a:b.txt"),
                Item("Kvitton/a_b.txt"),
                Item("Kvitton/kvitto.pdf", version: 3),
                Item("Kvitton/kvitto.pdf", version: 1, current: false),
                Item("Kvitton/kvitto.pdf", version: 2, current: false),
                Item("kvitton/x.txt"),
                Item(".versions"),
                Item(ExportPlan.StateFile),
                Item("only-old.txt", current: false),
            ],
            includeVersions: true
        );

        Assert.Equal(
            [
                ".dokument-export (2).json",
                ".versions (2)",
                "Kvitton/B.txt",
                "Kvitton/a_b.txt",
                "Kvitton/a_b (2).txt",
                "Kvitton/b (2).txt",
                "Kvitton/kvitto.pdf",
                "Kvitton/.versions/kvitto (v1).pdf",
                "Kvitton/.versions/kvitto (v2).pdf",
                "kvitton (2)/x.txt",
            ],
            entries.Select(e => e.Path)
        );
        Assert.Equal(
            ["Kvitton/kvitto.pdf"],
            ExportPlan
                .For(
                    [
                        Item("Kvitton/kvitto.pdf", version: 2),
                        Item("Kvitton/kvitto.pdf", current: false),
                    ],
                    false
                )
                .Select(e => e.Path)
        );
    }

    [Fact]
    public async Task Running_again_copies_what_changed_and_removes_only_files_it_wrote()
    {
        using var temp = new TempFolder();
        var originals = Directory.CreateDirectory(Path.Combine(temp.Path, "originals")).FullName;
        var target = Path.Combine(temp.Path, "export", "alice@example.com");
        await File.WriteAllTextAsync(
            Path.Combine(originals, "one"),
            "one",
            TestContext.Current.CancellationToken
        );
        await File.WriteAllTextAsync(
            Path.Combine(originals, "two"),
            "two!",
            TestContext.Current.CancellationToken
        );

        var first = await WriteAsync(
            originals,
            target,
            [
                Item("Kvitton/one.txt", blob: "one", size: 3),
                Item("two.txt", blob: "two", size: 4),
                Item("lost.txt", blob: "lost"),
            ]
        );
        Assert.Equal((3, 2, 0), (first.Files, first.Copied, first.Removed));
        Assert.Equal(["alice@example.com/lost.txt"], first.Skipped);
        Assert.Equal(
            "one",
            await File.ReadAllTextAsync(
                Path.Combine(target, "Kvitton", "one.txt"),
                TestContext.Current.CancellationToken
            )
        );
        Assert.Equal(Then.UtcDateTime, File.GetLastWriteTimeUtc(Path.Combine(target, "two.txt")));

        // Someone else's file in the export is never removed.
        await File.WriteAllTextAsync(
            Path.Combine(target, "Kvitton", "mine.txt"),
            "mine",
            TestContext.Current.CancellationToken
        );
        var second = await WriteAsync(
            originals,
            target,
            [Item("Kvitton/one.txt", blob: "one", size: 3), Item("two.txt", blob: "two", size: 4)]
        );
        Assert.Equal((2, 0, 0), (second.Files, second.Copied, second.Removed));

        var third = await WriteAsync(originals, target, [Item("two.txt", blob: "two", size: 4)]);
        Assert.Equal((0, 1), (third.Copied, third.Removed));
        Assert.False(File.Exists(Path.Combine(target, "Kvitton", "one.txt")));
        Assert.True(File.Exists(Path.Combine(target, "Kvitton", "mine.txt")));

        File.Delete(Path.Combine(target, "Kvitton", "mine.txt"));
        await WriteAsync(originals, target, [Item("Kvitton/one.txt", blob: "one", size: 3)]);
        await WriteAsync(originals, target, [Item("two.txt", blob: "two", size: 4)]);
        // The folder it made is gone with its last file.
        Assert.False(Directory.Exists(Path.Combine(target, "Kvitton")));
    }

    [Fact]
    public async Task A_stopped_export_keeps_what_it_wrote_and_still_removes_old_files_next_time()
    {
        using var temp = new TempFolder();
        var originals = Directory.CreateDirectory(Path.Combine(temp.Path, "originals")).FullName;
        var target = Path.Combine(temp.Path, "export");
        await File.WriteAllTextAsync(
            Path.Combine(originals, "x"),
            "x",
            TestContext.Current.CancellationToken
        );
        await WriteAsync(originals, target, [Item("old.txt", blob: "x")]);

        var progress = new ExportProgress();
        var stopping = new ExportWriter(
            originals,
            progress,
            () => Task.FromResult(true),
            new JumpingTime()
        );
        Assert.False(
            await stopping.WriteAsync(
                target,
                "alice",
                ExportPlan.For([Item("a.txt", blob: "x"), Item("b.txt", blob: "x")], false),
                TestContext.Current.CancellationToken
            )
        );
        Assert.Equal(1, progress.Copied);

        var next = await WriteAsync(
            originals,
            target,
            [Item("a.txt", blob: "x"), Item("b.txt", blob: "x")]
        );
        Assert.Equal((1, 1), (next.Copied, next.Removed));
        Assert.False(File.Exists(Path.Combine(target, "old.txt")));
    }

    [Fact]
    public async Task The_manifest_gives_each_persons_files_without_the_trash()
    {
        using var temp = new TempFolder();
        var path = Path.Combine(temp.Path, "manifest.jsonl.gz");
        var lines = new[]
        {
            """{"owner":{"id":"0b5f3f2e-0000-0000-0000-000000000001","email":"alice@example.com","name":"Alice"},"path":["Kvitton","2024"],"name":"kvitto.pdf","version":2,"current":true,"trashed":false,"keepForever":false,"hash":"ab","size":12,"mimeType":"application/pdf","modifiedAt":"2024-03-12T10:30:00+00:00","blob":"blobs/1/ab/cd/abcd"}""",
            """{"owner":{"id":"0b5f3f2e-0000-0000-0000-000000000001","email":"alice@example.com","name":"Alice"},"path":[],"name":"gone.txt","version":1,"current":true,"trashed":true,"keepForever":false,"hash":"cd","size":3,"mimeType":"text/plain","modifiedAt":"2024-03-12T10:30:00+00:00","blob":"blobs/1/cd/ef/cdef"}""",
            """{"owner":{"id":"0b5f3f2e-0000-0000-0000-000000000002","email":"bob@example.com","name":"Bob"},"path":[],"name":"b.txt","version":1,"current":true,"trashed":false,"keepForever":false,"hash":"ef","size":3,"mimeType":"text/plain","modifiedAt":"2024-03-12T10:30:00+00:00","blob":"blobs/2/ef/01/ef01"}""",
        };
        await using (var file = File.Create(path))
        await using (var gzip = new GZipStream(file, CompressionLevel.Optimal))
        {
            await gzip.WriteAsync(
                Encoding.UTF8.GetBytes(string.Join('\n', lines) + "\n"),
                TestContext.Current.CancellationToken
            );
        }

        var people = await ManifestReader.ReadAsync(path, TestContext.Current.CancellationToken);
        Assert.Equal(["alice@example.com", "bob@example.com"], people.Keys.Order());
        var kvitto = Assert.Single(people["alice@example.com"]);
        Assert.Equal(
            new ExportItem(kvitto.Folders, "kvitto.pdf", 2, true, "blobs/1/ab/cd/abcd", 12, Then),
            kvitto
        );
        Assert.Equal(["Kvitton", "2024"], kvitto.Folders);
    }

    private static async Task<ExportProgress> WriteAsync(
        string originals,
        string target,
        List<ExportItem> items
    )
    {
        var progress = new ExportProgress();
        var writer = new ExportWriter(
            originals,
            progress,
            () => Task.FromResult(false),
            TimeProvider.System
        );
        Assert.True(
            await writer.WriteAsync(
                target,
                "alice@example.com",
                ExportPlan.For(items, false),
                TestContext.Current.CancellationToken
            )
        );
        return progress;
    }

    /// <summary>Two seconds pass at every look, so the writer reports after every file.</summary>
    private sealed class JumpingTime : TimeProvider
    {
        private DateTimeOffset now = DateTimeOffset.UnixEpoch;

        public override DateTimeOffset GetUtcNow() => now = now.AddSeconds(2);
    }

    private sealed class TempFolder : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("dokument-export-").FullName;

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
