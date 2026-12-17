using System.Text.Json;
using Microsoft.Data.Sqlite;
using VidyaTransfer.Core;
using Xunit;
using Xunit.Abstractions;

namespace VidyaTransfer.Tests;

public sealed class FixtureTests
{
    private readonly ITestOutputHelper _output;
    private readonly TransferService _service = new();

    public FixtureTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public void Export_MatchesPythonGolden()
    {
        if (!TestEnvironment.BigLibraryAvailable)
        {
            _output.WriteLine($"skipped: full library not found at {TestEnvironment.BigLibrary}");
            return;
        }

        using var temp = new TempDir();
        var output = temp.File("vk_export.vidya");

        var result = _service.Export(TestEnvironment.BigLibrary, "41425", output);

        Assert.Empty(result.Problems);
        Assert.Equal(104, result.Stats.Containers);
        Assert.Equal(415, result.Stats.Records);

        var bookId = VidyaTestDb.SingleBookId(output);
        VidyaTestDb.AssertRowsEqual(VidyaTestDb.LoadGolden(TestEnvironment.ExportGolden),
            VidyaTestDb.RowsForBook(output, bookId));
        VidyaTestDb.AssertManifest(LoadHashes().Export, output);

        using var db = VidyaTestDb.Open(output, readOnly: true);
        Assert.Equal("Vilāpa-kusumāñjali", VidyaTestDb.Scalar(db, "select value from db_meta where key='library_title'"));
        Assert.Equal("2", VidyaTestDb.Scalar(db, "select value from db_meta where key='vidya_format_version'"));
        Assert.Equal("vidya-transfer/1.0", VidyaTestDb.Scalar(db, "select value from db_meta where key='editor_version'"));
        Assert.Equal("en", VidyaTestDb.Scalar(db, "select value from db_meta where key='language_code'"));
        Assert.True(VidyaTestDb.Long(db, "select count(*) from db_meta where key='created_at'") == 1);
    }

    [Fact]
    public void ImportIntoPlaceholder_MatchesPythonGolden_AndLeavesOtherBooksAlone()
    {
        if (!TestEnvironment.BigLibraryAvailable)
        {
            _output.WriteLine($"skipped: full library not found at {TestEnvironment.BigLibrary}");
            return;
        }

        using var temp = new TempDir();
        var preVk = temp.File("prevk.vidya");
        File.Copy(TestEnvironment.BigLibrary, preVk);

        var removed = VidyaTestDb.StripBook(preVk, 41425);
        var meta = JsonSerializer.Deserialize<PreVkMeta>(File.ReadAllText(TestEnvironment.PreVkMeta))!;
        Assert.Equal(meta.RemovedEntries, removed);
        Assert.Equal(meta.ContentTreeSha256, VidyaTestDb.ContentTreeChecksum(preVk),
            StringComparer.OrdinalIgnoreCase);
        foreach (var (table, count) in meta.Counts)
            Assert.Equal(count, VidyaTestDb.Counts(preVk)[table]);

        // The synthesized library really does contain stub books without search rows; the
        // import must not report those, only nodes it creates itself.
        using (var db = VidyaTestDb.Open(preVk, readOnly: true))
        {
            var unindexedStubs = VidyaTestDb.Long(db,
                "select count(*) from books b where b.id not in (select item_id from search_index)");
            Assert.True(unindexedStubs >= 1);
            _output.WriteLine($"placeholder books without search rows: {unindexedStubs}");
        }

        long startId;
        var before = VidyaTestDb.Counts(preVk);
        using (var db = VidyaTestDb.Open(preVk, readOnly: true))
            startId = VidyaTestDb.Long(db, "select cast(value as integer) from db_meta where key='editor_next_item_id'");

        var merged = temp.File("merged.vidya");
        var result = _service.Import(TestEnvironment.VkOnly, preVk, merged, into: "manjari-seva/vk");

        Assert.Empty(result.Problems);
        Assert.Equal(103, result.Stats.Containers);
        Assert.Equal(415, result.Stats.Records);

        VidyaTestDb.AssertRowsEqual(VidyaTestDb.LoadGolden(TestEnvironment.MergeGolden),
            VidyaTestDb.RowsForBook(merged, 41425));
        VidyaTestDb.AssertManifest(LoadHashes().Merge, merged);

        // Old rows are untouched.
        Assert.Equal(meta.ContentTreeSha256, VidyaTestDb.ContentTreeChecksum(merged, startId),
            StringComparer.OrdinalIgnoreCase);

        var after = VidyaTestDb.Counts(merged);
        Assert.Equal(before["books"], after["books"]);
        Assert.Equal(before["verses"] + 103, after["verses"]);
        Assert.Equal(before["records"] + 415, after["records"]);
        Assert.Equal(before["content_tree"] + 518, after["content_tree"]);
        Assert.Equal(before["url_paths"] + 103, after["url_paths"]);
        // 518 new nodes plus the placeholder book's own search row.
        Assert.Equal(before["search_index"] + 519, after["search_index"]);

        // Result file is self-contained (no WAL left behind).
        Assert.False(File.Exists(merged + "-wal") && new FileInfo(merged + "-wal").Length > 0);
    }

    [Fact]
    public void ImportAsNewBook_SlugGetsSuffixOnCollision()
    {
        using var temp = new TempDir();
        var first = temp.File("first.vidya");
        File.Copy(TestEnvironment.VkOnly, first);

        var out1 = temp.File("out1.vidya");
        var result1 = _service.Import(TestEnvironment.VkOnly, first, out1, parent: "vk");
        Assert.Empty(result1.Problems);
        AssertUrlExists(out1, "vk/vk");

        var out2 = temp.File("out2.vidya");
        var result2 = _service.Import(TestEnvironment.VkOnly, out1, out2, parent: "vk");
        Assert.Empty(result2.Problems);
        AssertUrlExists(out2, "vk/vk_1");

        using var db = VidyaTestDb.Open(out2, readOnly: true);
        Assert.Equal(3, VidyaTestDb.Long(db, "select count(*) from books"));
    }

    [Fact]
    public void ImportAfterBook_PlacesNewBookBesideSelectedBook_NotInsideIt()
    {
        using var temp = new TempDir();
        var first = temp.File("first.vidya");
        File.Copy(TestEnvironment.VkOnly, first);

        var out1 = temp.File("out1.vidya");
        var result1 = _service.Import(TestEnvironment.VkOnly, first, out1, after: "vk");
        Assert.Empty(result1.Problems);
        AssertUrlExists(out1, "vk_1");              // sibling of "vk", not "vk/vk"

        // A second import after the original goes directly below it, ahead of the first copy.
        var out2 = temp.File("out2.vidya");
        var result2 = _service.Import(TestEnvironment.VkOnly, out1, out2, after: "vk");
        Assert.Empty(result2.Problems);

        using var db = VidyaTestDb.Open(out2, readOnly: true);
        Assert.Equal(0, VidyaTestDb.Long(db,
            "select count(*) from content_tree where type='book' and parent_id is not null"));
        var order = new List<long>();
        using (var cmd = db.CreateCommand())
        {
            cmd.CommandText = "select item_id from content_tree where type='book' and parent_id is null order by sort_order";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                order.Add(reader.GetInt64(0));
        }
        Assert.Equal(3, order.Count);
        Assert.True(order[2] < order[1], "the newest copy must sit directly below the selected book");
    }

    [Fact]
    public void Import_RefusesNonEmptyPlaceholderAndTooLargeStub()
    {
        using var temp = new TempDir();
        var output = temp.File("merged.vidya");

        var error = Assert.Throws<VidyaTransferException>(() =>
            _service.Import(TestEnvironment.VkOnly, TestEnvironment.VkOnly, output, into: "vk"));
        Assert.Contains("already has 104 entries", error.Message);
        Assert.False(File.Exists(output));

        error = Assert.Throws<VidyaTransferException>(() =>
            _service.Import(TestEnvironment.VkOnly, TestEnvironment.VkOnly, output, into: "vk", replaceStub: true));
        Assert.Equal("target holds too much to be a stub", error.Message);
        Assert.False(File.Exists(output));
    }

    [Fact]
    public void Import_RefusesExistingResultFile()
    {
        using var temp = new TempDir();
        var output = temp.File("merged.vidya");
        File.WriteAllText(output, "keep me");

        var target = temp.File("target.vidya");
        File.Copy(TestEnvironment.VkOnly, target);

        var error = Assert.Throws<VidyaTransferException>(() =>
            _service.Import(TestEnvironment.VkOnly, target, output, parent: "vk"));
        Assert.Equal($"{output} exists", error.Message);
        Assert.Equal("keep me", File.ReadAllText(output));
    }

    [Fact]
    public void RoundTrip_ExportImportExportIsIdentical()
    {
        if (!TestEnvironment.BigLibraryAvailable)
        {
            _output.WriteLine($"skipped: full library not found at {TestEnvironment.BigLibrary}");
            return;
        }

        using var temp = new TempDir();
        var first = temp.File("book.vidya");
        _service.Export(TestEnvironment.BigLibrary, "41425", first);
        var expected = VidyaTestDb.LoadGolden(TestEnvironment.ExportGolden);
        VidyaTestDb.AssertRowsEqual(expected, VidyaTestDb.RowsForBook(first, VidyaTestDb.SingleBookId(first)));

        // Empty library from SCHEMA + placeholder, like the editor creates for a new book.
        var empty = temp.File("empty.vidya");
        VidyaTestDb.CreateEmptyLibrary(empty);
        VidyaTestDb.CreatePlaceholderBook(empty, 1, "Vilāpa-kusumāñjali", "VK", "vk");

        var merged = temp.File("merged.vidya");
        var import = _service.Import(first, empty, merged, into: "vk");
        Assert.Empty(import.Problems);

        var second = temp.File("book2.vidya");
        var export = _service.Export(merged, "vk", second);
        Assert.Empty(export.Problems);

        VidyaTestDb.AssertRowsEqual(expected, VidyaTestDb.RowsForBook(second, VidyaTestDb.SingleBookId(second)));
    }

    [Fact]
    public void CommandLine_ListExportImportAndUsage()
    {
        using var temp = new TempDir();
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        Assert.Equal(0, CommandLine.Run(new[] { "list", TestEnvironment.VkOnly }, stdout, stderr));
        Assert.Contains("Vilāpa-kusumāñjali", stdout.ToString());
        Assert.Contains("[518]", stdout.ToString());

        var exported = temp.File("cli_export.vidya");
        stdout.GetStringBuilder().Clear();
        Assert.Equal(0, CommandLine.Run(new[] { "export", TestEnvironment.VkOnly, "vk", exported }, stdout, stderr));
        Assert.Contains("pages, 415 records", stdout.ToString());
        Assert.Contains("validation: OK", stdout.ToString());

        var empty = temp.File("empty.vidya");
        VidyaTestDb.CreateEmptyLibrary(empty);
        VidyaTestDb.CreatePlaceholderBook(empty, 1, "Vilāpa-kusumāñjali", "VK", "vk");
        var merged = temp.File("merged.vidya");
        stdout.GetStringBuilder().Clear();
        Assert.Equal(0, CommandLine.Run(new[] { "import", exported, empty, "--into", "vk", "-o", merged }, stdout, stderr));
        Assert.Contains("imported 'Vilāpa-kusumāñjali'", stdout.ToString());

        stdout.GetStringBuilder().Clear();
        stderr.GetStringBuilder().Clear();
        Assert.Equal(2, CommandLine.Run(new[] { "import", exported }, stdout, stderr));
        Assert.Contains("usage:", stderr.ToString());
    }

    [Fact]
    public void StubPlaceholder_IsCleanedAndBookFilled()
    {
        using var temp = new TempDir();
        var empty = temp.File("empty.vidya");
        VidyaTestDb.CreateEmptyLibrary(empty);
        VidyaTestDb.CreatePlaceholderBook(empty, 1, "Placeholder title", null, "placeholder-vk");

        using (var db = VidyaTestDb.Open(empty))
        {
            for (var i = 0; i < 2; i++)
            {
                var id = 2 + i;
                VidyaTestDb.Exec(db, "insert into records(id,content_type,content) values(?,?,?)",
                    id, "paragraph", $"<p>stub {id}</p>");
                VidyaTestDb.Exec(db, "insert into content_tree(parent_id,type,item_id,slug,is_page,sort_order) values(1,'record',?,NULL,0,?)",
                    id, i);
                VidyaTestDb.Exec(db, "insert into search_index(item_id,type,title,url_path,content) values(?,'record','','placeholder-vk',?)",
                    id, $"stub {id}");
            }
            VidyaTestDb.Exec(db, "insert into db_meta(key,value) values('editor_next_item_id','100')");
        }

        var merged = temp.File("merged.vidya");
        var result = _service.Import(TestEnvironment.VkOnly, empty, merged, into: "placeholder-vk", replaceStub: true);

        Assert.Empty(result.Problems);
        Assert.Contains("removed 2 stub entries from the placeholder", result.Log);

        using var db2 = VidyaTestDb.Open(merged, readOnly: true);
        Assert.Equal(0, VidyaTestDb.Long(db2, "select count(*) from records where id in (2,3)"));
        Assert.Equal(0, VidyaTestDb.Long(db2, "select count(*) from content_tree where item_id in (2,3)"));
        Assert.Equal(0, VidyaTestDb.Long(db2, "select count(*) from search_index where item_id in (2,3)"));

        Assert.Equal(1, VidyaTestDb.Long(db2, "select count(*) from books"));
        Assert.Equal("Placeholder title",
            VidyaTestDb.Scalar(db2, "select title from books where id=1"));
        Assert.Equal("VK",
            VidyaTestDb.Scalar(db2, "select short_title from books where id=1"));
        Assert.Equal("Vilāpa-kusumāñjali",
            VidyaTestDb.Scalar(db2, "select medium_title from books where id=1"));
        Assert.Equal("placeholder-vk",
            VidyaTestDb.Scalar(db2, "select slug from content_tree where item_id=1"));
        Assert.Equal("placeholder-vk",
            VidyaTestDb.Scalar(db2, "select url_path from url_paths where item_id=1"));
        Assert.Equal(1, VidyaTestDb.Long(db2, "select count(*) from search_index where item_id=1"));

        var counts = VidyaTestDb.Counts(merged);
        Assert.Equal(415, counts["records"]);
        Assert.Equal(519, counts["content_tree"]);
        Assert.Equal(519, counts["search_index"]);
        Assert.Equal(104, counts["url_paths"]);
        Assert.Equal(103, VidyaTestDb.Long(db2,
            "select count(*) from url_paths where url_path like 'placeholder-vk/%'"));
    }

    [Fact]
    public void Cover_IsCopiedOnlyWhenPlaceholderHasNone()
    {
        using var temp = new TempDir();
        var source = temp.File("source.vidya");
        _service.Export(TestEnvironment.VkOnly, "vk", source);

        var cover = new byte[] { 1, 2, 3, 250, 0, 42 };
        var sourceId = VidyaTestDb.SingleBookId(source);
        using (var db = VidyaTestDb.Open(source))
            VidyaTestDb.Exec(db, "update books set cover=? where id=?", cover, sourceId);

        var bare = temp.File("bare.vidya");
        VidyaTestDb.CreateEmptyLibrary(bare);
        VidyaTestDb.CreatePlaceholderBook(bare, 1, "Bare placeholder", null, "bare");
        var bareOut = temp.File("bare_out.vidya");
        Assert.Empty(_service.Import(source, bare, bareOut, into: "bare").Problems);
        using (var db = VidyaTestDb.Open(bareOut, readOnly: true))
        {
            var stored = (byte[])VidyaTestDb.Scalar(db, "select cover from books where id=1")!;
            Assert.True(cover.SequenceEqual(stored));
        }

        var covered = temp.File("covered.vidya");
        VidyaTestDb.CreateEmptyLibrary(covered);
        VidyaTestDb.CreatePlaceholderBook(covered, 1, "Covered placeholder", null, "covered");
        var existing = new byte[] { 9, 9, 9 };
        using (var db = VidyaTestDb.Open(covered))
            VidyaTestDb.Exec(db, "update books set cover=? where id=1", existing);
        var coveredOut = temp.File("covered_out.vidya");
        Assert.Empty(_service.Import(source, covered, coveredOut, into: "covered").Problems);
        using (var db = VidyaTestDb.Open(coveredOut, readOnly: true))
        {
            var stored = (byte[])VidyaTestDb.Scalar(db, "select cover from books where id=1")!;
            Assert.True(existing.SequenceEqual(stored));
        }
    }

    [Fact]
    public void ImportInPlace_WritesBackupAndUpdatesTarget()
    {
        using var temp = new TempDir();
        var target = temp.File("target.vidya");
        VidyaTestDb.CreateEmptyLibrary(target);
        VidyaTestDb.CreatePlaceholderBook(target, 1, "Placeholder", null, "vk");

        var result = _service.Import(TestEnvironment.VkOnly, target, string.Empty,
            into: "vk", inPlace: true);

        Assert.Empty(result.Problems);
        Assert.EndsWith("target.vidya", result.Message);

        var backups = Directory.GetFiles(temp.Path, "target.vidya.bak-*");
        Assert.Single(backups);
        var backupCounts = VidyaTestDb.Counts(backups[0]);
        Assert.Equal(1, backupCounts["books"]);
        Assert.Equal(1, backupCounts["content_tree"]);
        Assert.Equal(0, backupCounts["records"]);

        var counts = VidyaTestDb.Counts(target);
        Assert.Equal(415, counts["records"]);
        Assert.Equal(519, counts["content_tree"]);

        var roundTrip = temp.File("roundtrip.vidya");
        Assert.Empty(_service.Export(target, "vk", roundTrip).Problems);
        VidyaTestDb.AssertRowsEqual(VidyaTestDb.LoadGolden(TestEnvironment.ExportGolden),
            VidyaTestDb.RowsForBook(roundTrip, VidyaTestDb.SingleBookId(roundTrip)));
    }

    private static void AssertUrlExists(string path, string urlPath)
    {
        using var db = VidyaTestDb.Open(path, readOnly: true);
        Assert.Equal(1, VidyaTestDb.Long(db, "select count(*) from url_paths where url_path=?", urlPath));
    }

    private static PythonHashes LoadHashes()
        => JsonSerializer.Deserialize<PythonHashes>(File.ReadAllText(TestEnvironment.PythonHashes))!;

    private sealed class PythonHashes
    {
        [System.Text.Json.Serialization.JsonPropertyName("export")]
        public VidyaTestDb.DbManifest Export { get; set; } = new();

        [System.Text.Json.Serialization.JsonPropertyName("merge")]
        public VidyaTestDb.DbManifest Merge { get; set; } = new();
    }

    private sealed class PreVkMeta
    {
        [System.Text.Json.Serialization.JsonPropertyName("removed_entries")]
        public int RemovedEntries { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("counts")]
        public Dictionary<string, long> Counts { get; set; } = new();

        [System.Text.Json.Serialization.JsonPropertyName("content_tree_sha256")]
        public string ContentTreeSha256 { get; set; } = string.Empty;
    }
}
