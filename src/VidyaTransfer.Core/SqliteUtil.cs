using Microsoft.Data.Sqlite;

namespace VidyaTransfer.Core;

public static class SqliteUtil
{
    /// <summary>
    /// Binds positional <c>?</c> arguments. Microsoft.Data.Sqlite matches parameters by name, so
    /// the placeholders are numbered (<c>?1</c>, <c>?2</c>, ...) before binding. Question marks
    /// inside quoted literals are left alone.
    /// </summary>
    public static void BindParameters(SqliteCommand cmd, params object?[] args)
    {
        if (args.Length == 0)
            return;

        cmd.CommandText = NumberPlaceholders(cmd.CommandText);
        for (var i = 0; i < args.Length; i++)
            cmd.Parameters.AddWithValue($"?{i + 1}", args[i] ?? DBNull.Value);
    }

    private static string NumberPlaceholders(string sql)
    {
        var builder = new System.Text.StringBuilder(sql.Length + 16);
        var quote = '\0';
        var number = 0;
        foreach (var ch in sql)
        {
            if (quote != '\0')
            {
                builder.Append(ch);
                if (ch == quote)
                    quote = '\0';
                continue;
            }

            switch (ch)
            {
                case '\'':
                case '"':
                case '`':
                    quote = ch;
                    builder.Append(ch);
                    break;
                case '[':
                    quote = ']';
                    builder.Append(ch);
                    break;
                case '?':
                    builder.Append('?').Append(++number);
                    break;
                default:
                    builder.Append(ch);
                    break;
            }
        }

        return builder.ToString();
    }

    public static SqliteConnection OpenReadOnly(string path)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
            DefaultTimeout = 60,
        }.ToString());
        connection.Open();
        return connection;
    }

    public static SqliteConnection OpenReadWrite(string path, bool create = false)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = create ? SqliteOpenMode.ReadWriteCreate : SqliteOpenMode.ReadWrite,
            Pooling = false,
            DefaultTimeout = 60,
        }.ToString());
        connection.Open();
        return connection;
    }

    /// <summary>
    /// Consistent copy of a database, including any WAL content. Used instead of File.Copy so a
    /// library that is currently open in the editor is copied faithfully.
    /// </summary>
    public static void Backup(string sourcePath, string destinationPath)
    {
        using var source = OpenReadOnly(sourcePath);
        using var destination = OpenReadWrite(destinationPath, create: true);
        source.BackupDatabase(destination);
        destination.Close();
        source.Close();
    }

    public static SqliteCommand Command(SqliteConnection db, SqliteTransaction? tx, string sql, params object?[] args)
    {
        var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        BindParameters(cmd, args);
        return cmd;
    }

    public static long? ScalarLong(SqliteConnection db, SqliteTransaction? tx, string sql, params object?[] args)
    {
        using var cmd = Command(db, tx, sql, args);
        var value = cmd.ExecuteScalar();
        return value is null or DBNull ? null : Convert.ToInt64(value);
    }

    public static string? ScalarString(SqliteConnection db, SqliteTransaction? tx, string sql, params object?[] args)
    {
        using var cmd = Command(db, tx, sql, args);
        var value = cmd.ExecuteScalar();
        return value is null or DBNull ? null : Convert.ToString(value);
    }

    public static byte[]? ScalarBytes(SqliteConnection db, SqliteTransaction? tx, string sql, params object?[] args)
    {
        using var cmd = Command(db, tx, sql, args);
        var value = cmd.ExecuteScalar();
        return value is null or DBNull ? null : (byte[])value;
    }

    public static bool Exists(SqliteConnection db, SqliteTransaction? tx, string sql, params object?[] args)
    {
        using var cmd = Command(db, tx, sql, args);
        return cmd.ExecuteScalar() is not null;
    }

    public static bool TableExists(SqliteConnection db, SqliteTransaction? tx, string table)
        => Exists(db, tx, "select 1 from sqlite_master where name=?", table);

    public static HashSet<string> Columns(SqliteConnection db, SqliteTransaction? tx, string table)
    {
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var cmd = Command(db, tx, $"pragma table_info({table})");
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            columns.Add(reader.GetString(1));
        return columns;
    }

    public static Dictionary<string, object?> ReadRow(SqliteConnection db, SqliteTransaction? tx, string table, long id)
    {
        using var cmd = Command(db, tx, $"select * from {table} where id=?", id);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read())
            return null!;
        var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < reader.FieldCount; i++)
            row[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i);
        return row;
    }

    public static List<long> SubtreeIds(SqliteConnection db, SqliteTransaction? tx, long root)
    {
        using var cmd = Command(db, tx, """
            with recursive t(i) as (
                select item_id from content_tree where parent_id=?
                union all
                select ct.item_id from content_tree ct join t on ct.parent_id=t.i)
            select i from t
            """, root);
        var ids = new List<long>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            ids.Add(reader.GetInt64(0));
        return ids;
    }

    public static long CountEntries(SqliteConnection db, SqliteTransaction? tx, long root)
        => ScalarLong(db, tx, """
            with recursive t(i) as (
                select item_id from content_tree where parent_id=?
                union all
                select ct.item_id from content_tree ct join t on ct.parent_id=t.i)
            select count(*) from t
            """, root) ?? 0;

    /// <summary>Chunked <c>IN (...)</c> delete, safe for the SQLite parameter limit.</summary>
    public static void DeleteByItemId(SqliteConnection db, SqliteTransaction tx, string table, string column,
        IReadOnlyList<long> ids, int chunkSize = 400)
    {
        for (var offset = 0; offset < ids.Count; offset += chunkSize)
        {
            var chunk = ids.Skip(offset).Take(chunkSize).ToArray();
            var placeholders = string.Join(",", chunk.Select(_ => "?"));
            using var cmd = Command(db, tx, $"delete from {table} where {column} in ({placeholders})", chunk.Cast<object?>().ToArray());
            cmd.ExecuteNonQuery();
        }
    }
}
