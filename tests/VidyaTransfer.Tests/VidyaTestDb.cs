using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;

namespace VidyaTransfer.Tests;

internal static class TestEnvironment
{
    public static string TestData => Path.Combine(AppContext.BaseDirectory, "TestData");

    public static string VkOnly => Path.Combine(TestData, "VK_only.vidya");

    public static string ExportGolden => Path.Combine(TestData, "vk_export_expected.jsonl.gz");

    public static string MergeGolden => Path.Combine(TestData, "vk_merge_expected.jsonl.gz");

    public static string PreVkMeta => Path.Combine(TestData, "prevk_meta.json");

    public static string PythonHashes => Path.Combine(TestData, "python_hashes.json");

    /// <summary>Full library that contains Vilapa-kusumanjali (book 41425).</summary>
    public static string BigLibrary =>
        Environment.GetEnvironmentVariable("VIDYA_TEST_LIB") ?? @"C:\Books\_db_good\Lila_Smarana.vidya";

    public static bool BigLibraryAvailable => File.Exists(BigLibrary);
}

internal sealed class TempDir : IDisposable
{
    public TempDir()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "vidya-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string File(string name) => System.IO.Path.Combine(Path, name);

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch
        {
            // best effort
        }
    }
}

internal static class VidyaTestDb
{
    public static SqliteConnection Open(string path, bool readOnly = false)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWrite,
            Pooling = false,
            DefaultTimeout = 60,
        }.ToString());
        connection.Open();
        return connection;
    }

    public static void Exec(SqliteConnection db, string sql, params object?[] args)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        VidyaTransfer.Core.SqliteUtil.BindParameters(cmd, args);
        cmd.ExecuteNonQuery();
    }

    public static object? Scalar(SqliteConnection db, string sql, params object?[] args)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        VidyaTransfer.Core.SqliteUtil.BindParameters(cmd, args);
        return cmd.ExecuteScalar();
    }

    public static long Long(SqliteConnection db, string sql, params object?[] args)
        => Convert.ToInt64(Scalar(db, sql, args));

    public static List<long> SubtreeIds(SqliteConnection db, long root)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            with recursive t(i) as (
                select item_id from content_tree where parent_id=?
                union all select ct.item_id from content_tree ct join t on ct.parent_id=t.i)
            select i from t
            """;
        VidyaTransfer.Core.SqliteUtil.BindParameters(cmd, root);
        var ids = new List<long>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            ids.Add(reader.GetInt64(0));
        return ids;
    }

    /// <summary>Empty a book in place, leaving the books row / root content_tree / url_path.</summary>
    public static int StripBook(string path, long bookId)
    {
        using var db = Open(path);
        var ids = SubtreeIds(db, bookId);
        using var tx = db.BeginTransaction();
        foreach (var table in new[] { "records", "books", "chapters", "verses", "sections" })
        {
            if (!TableExists(db, table))
                continue;
            DeleteIds(db, table, "id", ids);
        }
        foreach (var (table, column) in new[] { ("content_tree", "item_id"), ("url_paths", "item_id"), ("search_index", "item_id") })
        {
            if (TableExists(db, table))
                DeleteIds(db, table, column, ids);
        }
        if (TableExists(db, "search_index"))
            Exec(db, "delete from search_index where item_id=?", bookId);
        tx.Commit();
        Exec(db, "pragma wal_checkpoint(truncate)");
        return ids.Count;
    }

    private static void DeleteIds(SqliteConnection db, string table, string column, IReadOnlyList<long> ids)
    {
        foreach (var chunk in ids.Chunk(400))
        {
            var placeholders = string.Join(",", chunk.Select(_ => "?"));
            Exec(db, $"delete from {table} where {column} in ({placeholders})", chunk.Cast<object?>().ToArray());
        }
    }

    public static bool TableExists(SqliteConnection db, string table)
        => Scalar(db, "select 1 from sqlite_master where name=?", table) != null;

    public static Dictionary<string, long> Counts(string path)
    {
        using var db = Open(path, readOnly: true);
        var result = new Dictionary<string, long>();
        foreach (var table in new[] { "books", "chapters", "verses", "sections", "records", "content_tree", "url_paths", "search_index" })
        {
            if (TableExists(db, table))
                result[table] = Long(db, $"select count(*) from {table}");
        }
        return result;
    }

    /// <summary>SHA-256 of the canonical content_tree dump (same algorithm as make_fixtures.py).</summary>
    public static string ContentTreeChecksum(string path, long? itemIdBelow = null)
    {
        using var db = Open(path, readOnly: true);
        using var cmd = db.CreateCommand();
        cmd.CommandText = itemIdBelow == null
            ? "select id,parent_id,type,item_id,slug,is_page,sort_order from content_tree order by id"
            : "select id,parent_id,type,item_id,slug,is_page,sort_order from content_tree where item_id < ? order by id";
        if (itemIdBelow != null)
            VidyaTransfer.Core.SqliteUtil.BindParameters(cmd, itemIdBelow.Value);

        using var hash = SHA256.Create();
        using var stream = new CryptoStream(Stream.Null, hash, CryptoStreamMode.Write);
        using var writer = new StreamWriter(stream, new UTF8Encoding(false));
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var values = Enumerable.Range(0, 7)
                .Select(i => reader.IsDBNull(i) ? string.Empty : Convert.ToString(reader.GetValue(i), System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty);
            writer.Write(string.Join("|", values));
            writer.Write('\n');
        }
        writer.Flush();
        stream.FlushFinalBlock();
        return Convert.ToHexString(hash.Hash!).ToLowerInvariant();
    }

    /// <summary>Canonical content view of one book (containers + records), same as make_fixtures.py.</summary>
    public static List<string[]> RowsForBook(string path, long bookId)
    {
        using var db = Open(path, readOnly: true);
        var rows = new List<string[]>();

        void Walk(long parent)
        {
            var children = new List<(long Id, string Type, long ItemId, string? Slug)>();
            using (var cmd = db.CreateCommand())
            {
                cmd.CommandText = "select id,type,item_id,slug from content_tree where parent_id=? order by sort_order,id";
                VidyaTransfer.Core.SqliteUtil.BindParameters(cmd, parent);
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    children.Add((reader.GetInt64(0), reader.GetString(1), reader.GetInt64(2),
                        reader.IsDBNull(3) ? null : reader.GetString(3)));
                }
            }

            foreach (var child in children)
            {
                var url = Scalar(db, "select url_path from url_paths where item_id=?", child.ItemId) as string ?? string.Empty;
                if (EntityTable(child.Type) is { } table)
                {
                    var title = Scalar(db, $"select title from {table} where id=?", child.ItemId) as string ?? string.Empty;
                    rows.Add(new[] { "container", url, child.Type, child.Slug ?? string.Empty, title });
                }
                else
                {
                    string contentType = string.Empty;
                    string content = string.Empty;
                    using (var cmd = db.CreateCommand())
                    {
                        cmd.CommandText = "select content_type, content from records where id=?";
                        VidyaTransfer.Core.SqliteUtil.BindParameters(cmd, child.ItemId);
                        using var reader = cmd.ExecuteReader();
                        if (reader.Read())
                        {
                            contentType = reader.IsDBNull(0) ? string.Empty : reader.GetString(0);
                            content = reader.IsDBNull(1) ? string.Empty : reader.GetString(1);
                        }
                    }
                    var parentUrl = Scalar(db, "select url_path from url_paths where item_id=?", parent) as string ?? string.Empty;
                    rows.Add(new[] { "record", parentUrl, contentType, content, child.Type });
                }

                Walk(child.ItemId);
            }
        }

        Walk(bookId);
        return rows;
    }

    private static string? EntityTable(string type) => type switch
    {
        "book" or "canto" => "books",
        "chapter" => "chapters",
        "verse" => "verses",
        "section" => "sections",
        "footnote-container" => "footnote_containers",
        "transcript" => "transcripts",
        "letter" => "letters",
        _ => null,
    };

    public static List<string[]> LoadGolden(string path)
    {
        var rows = new List<string[]>();
        using var file = File.OpenRead(path);
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        using var reader = new StreamReader(gzip, Encoding.UTF8);
        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0)
                continue;
            rows.Add(JsonSerializer.Deserialize<string[]>(line)!);
        }
        return rows;
    }

    public static void AssertRowsEqual(IReadOnlyList<string[]> expected, IReadOnlyList<string[]> actual)
    {
        if (expected.Count != actual.Count)
            AssertFails($"row count {actual.Count} != expected {expected.Count}");

        for (var i = 0; i < expected.Count; i++)
        {
            if (expected[i].SequenceEqual(actual[i]))
                continue;

            var details = new StringBuilder();
            details.AppendLine($"row {i} differs:");
            details.AppendLine($"  expected: {Preview(expected[i])}");
            details.AppendLine($"  actual:   {Preview(actual[i])}");
            throw new Xunit.Sdk.XunitException(details.ToString());
        }
    }

    private static string Preview(string[] row)
        => string.Join(" | ", row.Select(v => v.Length > 120 ? v[..120] + "…" : v));

    private static void AssertFails(string message) => throw new Xunit.Sdk.XunitException(message);

    public static void CreateEmptyLibrary(string path)
    {
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
        }.ToString());
        db.Open();
        Exec(db, VidyaTransfer.Core.VidyaSchema.Sql);
        Exec(db, "insert into db_meta(key,value) values('vidya_format_version','2')");
        db.Close();
    }

    public static void CreatePlaceholderBook(string path, long id, string title, string? shortTitle, string slug)
    {
        using var db = Open(path);
        Exec(db, "insert into books(id,title,short_title,medium_title,type,has_advanced_view,cover,parent_id) values(?,?,?,?,?,0,NULL,NULL)",
            id, title, shortTitle, null, "book");
        Exec(db, "insert into content_tree(parent_id,type,item_id,slug,is_page,sort_order) values(NULL,'book',?,?,1,0)",
            id, slug);
        Exec(db, "insert into url_paths(url_path,type,item_id) values(?,?,?)", slug, "book", id);
        if (TableExists(db, "search_index"))
            Exec(db, "insert into search_index(item_id,type,title,url_path,content) values(?,?,?,?,'')", id, "book", title, slug);
    }

    public static long SingleBookId(string path)
        => Convert.ToInt64(Scalar(Open(path, readOnly: true), "select item_id from content_tree where parent_id is null and type='book'"));

    // ------------------------------------------------------------------ full-database manifest

    public sealed class TableManifest
    {
        [JsonPropertyName("count")]
        public long Count { get; set; }

        [JsonPropertyName("sha256")]
        public string Sha256 { get; set; } = string.Empty;
    }

    public sealed class DbManifest
    {
        [JsonPropertyName("tables")]
        public Dictionary<string, TableManifest> Tables { get; set; } = new();

        [JsonPropertyName("schema_sha256")]
        public string SchemaSha256 { get; set; } = string.Empty;
    }

    public static T LoadJson<T>(string path)
        => JsonSerializer.Deserialize<T>(File.ReadAllText(path))!;

    /// <summary>
    /// Hashes every row of every user table (including BLOBs and the FTS content), using
    /// SQLite's <c>quote()</c> so Python and C# see identical bytes. Timestamps in db_meta are
    /// excluded because they legitimately differ between runs.
    /// </summary>
    public static DbManifest ComputeManifest(string path)
    {
        using var db = Open(path, readOnly: true);
        var result = new DbManifest { Tables = new Dictionary<string, TableManifest>() };

        foreach (var table in UserTables(db))
        {
            var columns = TableColumns(db, table);
            var key = table == "db_meta" ? "key" : columns.Contains("id") ? "id" : "item_id";
            var where = table == "db_meta" ? " where key not in ('created_at','modified_at')" : string.Empty;
            var quoted = string.Join(",", columns.Select(c => $"quote(\"{c.Replace("\"", "\"\"")}\")"));

            using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long count = 0;
            using (var cmd = db.CreateCommand())
            {
                cmd.CommandText = $"select {quoted} from \"{table}\"{where} order by \"{key}\"";
                using var reader = cmd.ExecuteReader();
                var values = new string[columns.Count];
                while (reader.Read())
                {
                    for (var i = 0; i < values.Length; i++)
                        values[i] = reader.IsDBNull(i) ? string.Empty : reader.GetString(i);
                    hasher.AppendData(Encoding.UTF8.GetBytes(string.Join("\u001f", values) + "\u001e"));
                    count++;
                }
            }

            result.Tables[table] = new TableManifest
            {
                Count = count,
                Sha256 = Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant(),
            };
        }

        using (var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = """
                select type,name,tbl_name,coalesce(sql,'') from sqlite_master
                 where name not like 'sqlite_%' and name not like 'search_index_%'
                 order by type,name
                """;
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var values = Enumerable.Range(0, 4)
                    .Select(i => reader.IsDBNull(i) ? string.Empty : reader.GetString(i));
                hasher.AppendData(Encoding.UTF8.GetBytes(string.Join("\u001f", values) + "\u001e"));
            }
            result.SchemaSha256 = Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
        }

        return result;
    }

    public static void AssertManifest(DbManifest expected, string actualPath)
    {
        var actual = ComputeManifest(actualPath);

        var expectedTables = expected.Tables.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();
        var actualTables = actual.Tables.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();
        if (!expectedTables.SequenceEqual(actualTables, StringComparer.Ordinal))
            AssertFails($"table set differs: actual [{string.Join(", ", actualTables)}] != expected [{string.Join(", ", expectedTables)}]");

        if (!string.Equals(expected.SchemaSha256, actual.SchemaSha256, StringComparison.OrdinalIgnoreCase))
            AssertFails($"schema hash differs: actual {actual.SchemaSha256} != expected {expected.SchemaSha256}");

        foreach (var table in expectedTables)
        {
            var want = expected.Tables[table];
            var got = actual.Tables[table];
            if (want.Count != got.Count || !string.Equals(want.Sha256, got.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                AssertFails($"{table} differs: actual {got.Count} rows {got.Sha256} != expected {want.Count} rows {want.Sha256}");
            }
        }
    }

    private static List<string> UserTables(SqliteConnection db)
    {
        var tables = new List<string>();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            select name from sqlite_master
             where type='table' and name not like 'sqlite_%' and name not like 'search_index_%'
             order by name
            """;
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            tables.Add(reader.GetString(0));
        return tables;
    }

    private static List<string> TableColumns(SqliteConnection db, string table)
    {
        var columns = new List<string>();
        using var cmd = db.CreateCommand();
        cmd.CommandText = $"pragma table_info(\"{table}\")";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            columns.Add(reader.GetString(1));
        return columns;
    }
}
