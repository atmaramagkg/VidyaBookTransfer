using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace VidyaTransfer.Core;

/// <summary>Port of <c>validate</c> from the Python writer.</summary>
public static class VidyaValidator
{
    /// <param name="newItemIds">
    /// When not null, missing search-index rows are reported only for these ids (the nodes this
    /// operation created). Placeholder or legacy books in the target library are not reported.
    /// </param>
    public static List<string> Validate(SqliteConnection db, SqliteTransaction? tx,
        IReadOnlyCollection<long>? newItemIds = null)
    {
        var problems = new List<string>();

        using (var cmd = SqliteUtil.Command(db, tx, "pragma integrity_check"))
        {
            var result = cmd.ExecuteScalar() as string;
            if (!string.Equals(result, "ok", StringComparison.OrdinalIgnoreCase))
                problems.Add("sqlite integrity_check failed");
        }

        if (Exists(db, tx, "select 1 from content_tree where parent_id is not null and parent_id not in (select item_id from content_tree) limit 1"))
            problems.Add("orphan parent_id in content_tree");

        if (Exists(db, tx, "select 1 from content_tree where type in ('record','devanagari','bengali','wfw-pairs','table') and item_id not in (select id from records) limit 1"))
            problems.Add("content_tree record without records row");

        foreach (var (type, table) in VidyaEntities.Table)
        {
            if (Exists(db, tx, $"select 1 from content_tree where type='{type}' and item_id not in (select id from {table}) limit 1"))
                problems.Add($"{type} without entity row");
        }

        if (Exists(db, tx, "select 1 from content_tree where slug is not null group by parent_id, slug having count(*)>1 limit 1"))
            problems.Add("duplicate sibling slugs");

        if (Exists(db, tx, "select 1 from content_tree where slug='' limit 1"))
            problems.Add("empty-string slug (must be NULL)");

        if (Exists(db, tx, "select 1 from records where content_type like '%\\_%' escape '\\' limit 1"))
            problems.Add("underscore content_type");

        if (Exists(db, tx, "select 1 from content_tree where is_page=1 and type not in ('book','canto','chapter','verse','section','footnote-container','transcript','letter') limit 1"))
            problems.Add("is_page on non-container");

        using (var cmd = SqliteUtil.Command(db, tx, "select id, content from records where content_type='wfw-pairs'"))
        using (var reader = cmd.ExecuteReader())
        {
            while (reader.Read())
            {
                var id = reader.GetInt64(0);
                var content = reader.IsDBNull(1) ? string.Empty : reader.GetString(1);
                if (!IsValidWfwPairs(content))
                {
                    problems.Add($"bad wfw-pairs JSON in record {id}");
                    break;
                }
            }
        }

        var maxId = 0L;
        foreach (var table in VidyaEntities.IdTables)
        {
            if (SqliteUtil.TableExists(db, tx, table))
                maxId = Math.Max(maxId, SqliteUtil.ScalarLong(db, tx, $"select coalesce(max(id),0) from {table}") ?? 0);
        }

        var nextValue = SqliteUtil.ScalarString(db, tx, "select value from db_meta where key='editor_next_item_id'");
        if (nextValue != null && long.Parse(nextValue) <= maxId)
            problems.Add("editor_next_item_id too small");

        if (SqliteUtil.TableExists(db, tx, "search_index"))
        {
            try
            {
                using var cmd = SqliteUtil.Command(db, tx, "insert into search_index(search_index) values('integrity-check')");
                cmd.ExecuteNonQuery();
            }
            catch (SqliteException ex)
            {
                problems.Add($"FTS integrity: {ex.Message}");
            }

            if (newItemIds == null)
            {
                if (Exists(db, tx, "select 1 from content_tree ct where not exists (select 1 from search_index s where s.item_id=ct.item_id) limit 1"))
                    problems.Add("tree nodes missing from search_index");
            }
            else if (newItemIds.Count > 0)
            {
                foreach (var chunk in newItemIds.Chunk(400))
                {
                    var placeholders = string.Join(",", chunk.Select(_ => "?"));
                    var args = chunk.Cast<object?>().ToArray();
                    var nodes = QueryIds(db, tx, $"select item_id from content_tree where item_id in ({placeholders})", args);
                    var indexed = QueryIds(db, tx, $"select item_id from search_index where item_id in ({placeholders})", args);
                    if (nodes.Except(indexed).Any())
                    {
                        problems.Add("tree nodes missing from search_index");
                        break;
                    }
                }
            }
        }

        return problems;
    }

    private static bool Exists(SqliteConnection db, SqliteTransaction? tx, string sql, params object?[] args)
    {
        using var cmd = SqliteUtil.Command(db, tx, sql, args);
        return cmd.ExecuteScalar() is not null;
    }

    private static HashSet<long> QueryIds(SqliteConnection db, SqliteTransaction? tx, string sql, object?[] args)
    {
        var ids = new HashSet<long>();
        using var cmd = SqliteUtil.Command(db, tx, sql, args);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            ids.Add(reader.GetInt64(0));
        return ids;
    }

    private static bool IsValidWfwPairs(string content)
    {
        try
        {
            using var doc = JsonDocument.Parse(content);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                return false;
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                    return false;
                if (!item.TryGetProperty("word", out _) || !item.TryGetProperty("translation", out _))
                    return false;
            }
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
