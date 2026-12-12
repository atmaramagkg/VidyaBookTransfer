using Microsoft.Data.Sqlite;

namespace VidyaTransfer.Core;

/// <summary>Read-only helpers: book list and selector lookup.</summary>
public static class VidyaLibrary
{
    public static IReadOnlyList<BookInfo> ListBooks(string path)
    {
        using var db = SqliteUtil.OpenReadOnly(path);
        return ListBooks(db, null);
    }

    public static IReadOnlyList<BookInfo> ListBooks(SqliteConnection db, SqliteTransaction? tx)
    {
        var books = new List<BookInfo>();
        using (var cmd = SqliteUtil.Command(db, tx, """
            select b.id, b.title, coalesce(u.url_path,'')
              from books b left join url_paths u on u.item_id = b.id
             where b.type='book'
             order by u.url_path
            """))
        using (var reader = cmd.ExecuteReader())
        {
            while (reader.Read())
            {
                var id = reader.GetInt64(0);
                var title = reader.IsDBNull(1) ? string.Empty : reader.GetString(1);
                var urlPath = reader.GetString(2);
                books.Add(new BookInfo(id, title, urlPath, 0));
            }
        }

        return books.Select(b => b with { Entries = SqliteUtil.CountEntries(db, tx, b.Id) }).ToList();
    }

    /// <summary>Port of <c>_find</c>: item id (digits) or url_path.</summary>
    public static long Find(SqliteConnection db, SqliteTransaction? tx, string selector, IReadOnlySet<string>? kinds = null)
    {
        var query = (selector ?? string.Empty).Trim();
        (long ItemId, string Type)? row = null;

        if (query.Length > 0 && query.All(char.IsAsciiDigit))
        {
            using var cmd = SqliteUtil.Command(db, tx, "select item_id, type from content_tree where item_id=?", long.Parse(query));
            using var reader = cmd.ExecuteReader();
            if (reader.Read())
                row = (reader.GetInt64(0), reader.GetString(1));
        }
        else
        {
            using var cmd = SqliteUtil.Command(db, tx, "select item_id, type from url_paths where url_path=?", query.Trim('/'));
            using var reader = cmd.ExecuteReader();
            if (reader.Read())
                row = (reader.GetInt64(0), reader.GetString(1));
        }

        if (row == null || (kinds != null && !kinds.Contains(row.Value.Type)))
        {
            var expected = kinds == null
                ? string.Empty
                : $" (expected one of {string.Join(", ", kinds.Select(k => $"'{k}'"))})";
            throw new VidyaTransferException($"not found: '{query}'{expected}");
        }

        return row.Value.ItemId;
    }

    public static string? GetSlug(SqliteConnection db, SqliteTransaction? tx, long itemId)
        => SqliteUtil.ScalarString(db, tx, "select slug from content_tree where item_id=?", itemId);
}
