using System.Globalization;
using Microsoft.Data.Sqlite;

namespace VidyaTransfer.Core;

public sealed record NewNode(long Id, long? Parent, string Type, string? Slug, string? Title);

/// <summary>Port of <c>Builder</c> from the Python writer.</summary>
public sealed class VidyaBuilder
{
    private readonly SqliteConnection _db;
    private readonly SqliteTransaction _tx;
    private readonly string _prefix;
    private readonly bool _fresh;
    private readonly Dictionary<string, HashSet<string>> _columns = new();
    private readonly Dictionary<long, long> _nextSort = new();
    private readonly Dictionary<long, (string ContentType, string Content)> _recordData = new();

    public VidyaBuilder(SqliteConnection db, SqliteTransaction tx, string urlPrefix = "", bool fresh = true)
    {
        _db = db;
        _tx = tx;
        _prefix = string.IsNullOrEmpty(urlPrefix) ? string.Empty : urlPrefix.TrimEnd('/') + "/";
        _fresh = fresh;

        var value = SqliteUtil.ScalarString(db, tx, "select value from db_meta where key='editor_next_item_id'");
        if (!string.IsNullOrEmpty(value))
        {
            NextId = long.Parse(value, CultureInfo.InvariantCulture);
        }
        else
        {
            var max = 0L;
            foreach (var table in VidyaEntities.IdTables)
            {
                if (!SqliteUtil.TableExists(db, tx, table))
                    continue;
                max = Math.Max(max, SqliteUtil.ScalarLong(db, tx, $"select coalesce(max(id),0) from {table}") ?? 0);
            }
            NextId = max + 1;
        }
    }

    public long NextId { get; private set; }

    public List<NewNode> NewNodes { get; } = new();

    public long Alloc()
    {
        var id = NextId;
        NextId++;
        return id;
    }

    private HashSet<string> Columns(string table)
    {
        if (!_columns.TryGetValue(table, out var columns))
        {
            columns = SqliteUtil.Columns(_db, _tx, table);
            _columns[table] = columns;
        }
        return columns;
    }

    private void Insert(string table, Dictionary<string, object?> values)
    {
        var valid = Columns(table);
        var pairs = values.Where(p => valid.Contains(p.Key)).ToList();
        var sql = $"insert into {table}({string.Join(",", pairs.Select(p => p.Key))}) " +
                  $"values({string.Join(",", pairs.Select(_ => "?"))})";
        using var cmd = SqliteUtil.Command(_db, _tx, sql, pairs.Select(p => p.Value).ToArray());
        cmd.ExecuteNonQuery();
    }

    private long NextSort(long? parent)
    {
        var key = parent ?? long.MinValue;
        if (!_nextSort.TryGetValue(key, out var next))
        {
            var max = SqliteUtil.ScalarLong(_db, _tx,
                "select coalesce(max(sort_order),-1) from content_tree where parent_id is ?", parent);
            next = (max ?? -1) + 1;
        }
        _nextSort[key] = next + 1;
        return next;
    }

    public long AddContainer(long? parent, string contentType, string? title, string? slug,
        IReadOnlyDictionary<string, object?>? extra = null)
    {
        if (!VidyaEntities.Table.TryGetValue(contentType, out var table))
            throw new VidyaTransferException($"unknown content type: {contentType}");

        var id = Alloc();
        var values = new Dictionary<string, object?>
        {
            ["id"] = id,
            ["title"] = title,
            ["parent_id"] = parent,
        };
        if (extra != null)
        {
            foreach (var pair in extra)
            {
                if (pair.Key is "id" or "parent_id" or "title" or "type")
                    continue;
                values[pair.Key] = pair.Value;
            }
        }
        if (table == "books")
        {
            values["type"] = contentType;
            if (!values.ContainsKey("has_advanced_view"))
                values["has_advanced_view"] = 0;
        }

        Insert(table, values);

        var normalized = Slug.Normalize(slug);
        if (normalized != null)
        {
            while (SqliteUtil.Exists(_db, _tx,
                       "select 1 from content_tree where parent_id is ? and slug=?", parent, normalized))
            {
                var suffix = 1;
                while (SqliteUtil.Exists(_db, _tx,
                           "select 1 from content_tree where parent_id is ? and slug=?", parent, $"{normalized}_{suffix}"))
                    suffix++;
                normalized = $"{normalized}_{suffix}";
            }
        }

        Insert("content_tree", new Dictionary<string, object?>
        {
            ["parent_id"] = parent,
            ["type"] = contentType,
            ["item_id"] = id,
            ["slug"] = normalized,
            ["is_page"] = 1,
            ["sort_order"] = NextSort(parent),
        });

        NewNodes.Add(new NewNode(id, parent, contentType, normalized, title));
        return id;
    }

    public long AddRecord(long parent, string contentType, string content)
    {
        var id = Alloc();
        Insert("records", new Dictionary<string, object?>
        {
            ["id"] = id,
            ["content_type"] = contentType,
            ["content"] = content,
        });
        _recordData[id] = (contentType, content);

        var type = VidyaEntities.Structured.Contains(contentType) ? contentType : "record";
        Insert("content_tree", new Dictionary<string, object?>
        {
            ["parent_id"] = parent,
            ["type"] = type,
            ["item_id"] = id,
            ["slug"] = null,
            ["is_page"] = 0,
            ["sort_order"] = NextSort(parent),
        });

        NewNodes.Add(new NewNode(id, parent, type, null, contentType));
        return id;
    }

    /// <summary>Writes url_paths, search_index and db_meta. Does not commit.</summary>
    public void Finish(IReadOnlyDictionary<string, string> meta)
    {
        var values = new Dictionary<string, string>(meta);
        if (!_fresh)
            values = values.Where(p => p.Key == "modified_at").ToDictionary(p => p.Key, p => p.Value);

        var paths = new Dictionary<long, string>();
        foreach (var node in NewNodes)
        {
            if (!VidyaEntities.IsEntity(node.Type) || node.Slug == null)
                continue;

            string? path;
            if (node.Parent == null)
            {
                path = _prefix + node.Slug;
            }
            else
            {
                if (!paths.TryGetValue(node.Parent.Value, out var parentPath))
                    parentPath = SqliteUtil.ScalarString(_db, _tx, "select url_path from url_paths where item_id=?", node.Parent.Value);
                path = parentPath == null ? null : $"{parentPath}/{node.Slug}";
            }

            if (path == null)
                continue;

            paths[node.Id] = path;
            Insert("url_paths", new Dictionary<string, object?>
            {
                ["url_path"] = path,
                ["type"] = node.Type,
                ["item_id"] = node.Id,
            });
        }

        if (SqliteUtil.TableExists(_db, _tx, "search_index"))
        {
            foreach (var node in NewNodes)
            {
                paths.TryGetValue(node.Id, out var url);
                url ??= string.Empty;

                long itemId;
                string type;
                string title;
                string urlPath;
                string content;

                if (VidyaEntities.IsEntity(node.Type))
                {
                    itemId = node.Id;
                    type = node.Type;
                    title = node.Title ?? string.Empty;
                    urlPath = url;
                    content = string.Empty;
                }
                else
                {
                    var record = _recordData[node.Id];
                    paths.TryGetValue(node.Parent!.Value, out var parentUrl);
                    itemId = node.Id;
                    type = node.Type;
                    title = string.Empty;
                    urlPath = parentUrl ?? string.Empty;
                    content = SearchText.FtsText(record.ContentType, record.Content);
                }

                Insert("search_index", new Dictionary<string, object?>
                {
                    ["item_id"] = itemId,
                    ["type"] = type,
                    ["title"] = title,
                    ["url_path"] = urlPath,
                    ["content"] = content,
                });
            }
        }

        values["editor_next_item_id"] = NextId.ToString(CultureInfo.InvariantCulture);
        if (!values.ContainsKey("modified_at"))
            values["modified_at"] = NowUtc();

        foreach (var pair in values)
        {
            using var cmd = SqliteUtil.Command(_db, _tx, "update db_meta set value=? where key=?", pair.Value, pair.Key);
            if (cmd.ExecuteNonQuery() == 0)
            {
                using var insert = SqliteUtil.Command(_db, _tx, "insert into db_meta(key,value) values(?,?)", pair.Key, pair.Value);
                insert.ExecuteNonQuery();
            }
        }

        if (SqliteUtil.TableExists(_db, _tx, "search_index"))
        {
            foreach (var key in new[] { "fts_enabled", "fts_built" })
            {
                using var cmd = SqliteUtil.Command(_db, _tx, "update db_meta set value=? where key=?", "1", key);
                if (cmd.ExecuteNonQuery() == 0)
                {
                    using var insert = SqliteUtil.Command(_db, _tx, "insert into db_meta(key,value) values(?,?)", key, "1");
                    insert.ExecuteNonQuery();
                }
            }
        }
    }

    public static string NowUtc() => DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
}
