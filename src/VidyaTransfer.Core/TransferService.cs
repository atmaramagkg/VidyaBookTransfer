using Microsoft.Data.Sqlite;

namespace VidyaTransfer.Core;

/// <summary>Port of <c>export_book</c> / <c>import_book</c> from the Python tool.</summary>
public sealed class TransferService
{
    private static readonly IReadOnlySet<string> BookKinds = new HashSet<string> { "book" };

    public IReadOnlyList<BookInfo> ListBooks(string path) => VidyaLibrary.ListBooks(path);

    // ------------------------------------------------------------------ export
    public TransferResult Export(string library, string bookSelector, string output,
        IProgress<TransferProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        progress?.Report(new TransferProgress(0, "Opening library"));
        if (File.Exists(output))
            throw new VidyaTransferException($"{output} exists");

        var directory = Path.GetDirectoryName(Path.GetFullPath(output));
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        var created = false;
        SqliteConnection? destination = null;
        try
        {
            using var source = SqliteUtil.OpenReadOnly(library);
            var bookId = VidyaLibrary.Find(source, null, bookSelector, BookKinds);
            var book = SqliteUtil.ReadRow(source, null, "books", bookId)
                       ?? throw new VidyaTransferException($"book row {bookId} missing");
            var title = book.TryGetValue("title", out var titleValue) ? titleValue as string ?? string.Empty : string.Empty;
            var slug = VidyaLibrary.GetSlug(source, null, bookId);

            destination = SqliteUtil.OpenReadWrite(output, create: true);
            created = true;
            using (var cmd = destination.CreateCommand())
            {
                cmd.CommandText = VidyaSchema.Sql;
                cmd.ExecuteNonQuery();
            }

            var total = SqliteUtil.CountEntries(source, null, bookId);
            var counter = new Counter();
            var lastPercent = -1;

            void ReportProgress()
            {
                if (total <= 0)
                    return;
                var percent = 5 + (int)(counter.Done * 80L / total);
                if (percent != lastPercent)
                {
                    lastPercent = percent;
                    progress?.Report(new TransferProgress(percent, "Copying book"));
                }
            }

            using var tx = destination.BeginTransaction();
            var builder = new VidyaBuilder(destination, tx, string.Empty, fresh: true);
            var extra = WithoutSkippedColumns(book);
            builder.AddContainer(null, "book", title, slug, extra);
            counter.Containers = 1;

            CopyChildren(source, builder, bookId, builder.NewNodes[0].Id, counter,
                () => ReportProgress(), cancellationToken);

            builder.Finish(new Dictionary<string, string>
            {
                ["vidya_format_version"] = "2",
                ["editor_version"] = "vidya-transfer/1.0",
                ["library_title"] = title,
                ["language_code"] = "en",
                ["created_at"] = VidyaBuilder.NowUtc(),
            });

            progress?.Report(new TransferProgress(90, "Validating"));
            var problems = VidyaValidator.Validate(destination, tx);
            tx.Commit();
            Checkpoint(destination);

            var message = $"exported '{title}': {counter.Containers} pages, {counter.Records} records -> {output}";
            progress?.Report(new TransferProgress(100, "Done"));
            return new TransferResult(message, Array.Empty<string>(), problems,
                new TransferStats(counter.Containers, counter.Records));
        }
        catch
        {
            destination?.Dispose();
            if (created && File.Exists(output))
            {
                try { File.Delete(output); } catch { /* best effort */ }
                TryDeleteSidecars(output);
            }
            throw;
        }
        finally
        {
            destination?.Dispose();
        }
    }

    // ------------------------------------------------------------------ import
    public TransferResult Import(string sourceFile, string targetFile, string output,
        string? sourceBook = null, string? into = null, string? parent = null,
        bool replaceStub = false, bool inPlace = false,
        IProgress<TransferProgress>? progress = null, CancellationToken cancellationToken = default,
        string? after = null)
    {
        progress?.Report(new TransferProgress(0, "Opening files"));
        if ((into is null ? 0 : 1) + (parent is null ? 0 : 1) + (after is null ? 0 : 1) != 1)
            throw new VidyaTransferException("give exactly one of into / parent / after");

        var log = new List<string>();
        var counter = new Counter();
        var resultPath = inPlace ? targetFile : output;
        var createdResult = false;

        try
        {
            using var source = SqliteUtil.OpenReadOnly(sourceFile);

            long sourceId;
            if (sourceBook == null)
            {
                var books = VidyaLibrary.ListBooks(source, null);
                if (books.Count != 1)
                    throw new VidyaTransferException("source holds several books; say which one (src_book)");
                sourceId = books[0].Id;
            }
            else
            {
                sourceId = VidyaLibrary.Find(source, null, sourceBook, BookKinds);
            }

            var sourceRow = SqliteUtil.ReadRow(source, null, "books", sourceId)
                            ?? throw new VidyaTransferException($"book row {sourceId} missing");
            var sourceTitle = sourceRow.TryGetValue("title", out var titleValue)
                ? titleValue as string ?? string.Empty
                : string.Empty;
            var sourceShort = sourceRow.TryGetValue("short_title", out var shortValue) ? shortValue as string : null;
            var sourceMedium = sourceRow.TryGetValue("medium_title", out var mediumValue) ? mediumValue as string : null;
            var sourceCover = sourceRow.TryGetValue("cover", out var coverValue) ? coverValue as byte[] : null;

            if (inPlace)
            {
                var backup = $"{targetFile}.bak-{DateTime.Now:yyyyMMdd-HHmmss}";
                if (File.Exists(backup))
                    File.Delete(backup);
                SqliteUtil.Backup(targetFile, backup);
                log.Add($"backup: {backup}");
            }
            else
            {
                if (File.Exists(output))
                    throw new VidyaTransferException($"{output} exists");
                var directory = Path.GetDirectoryName(Path.GetFullPath(output));
                if (!string.IsNullOrEmpty(directory))
                    Directory.CreateDirectory(directory);
                SqliteUtil.Backup(targetFile, output);
                createdResult = true;
            }

            using var destination = SqliteUtil.OpenReadWrite(resultPath);
            var total = SqliteUtil.CountEntries(source, null, sourceId);
            var lastPercent = -1;

            void ReportProgress()
            {
                if (total <= 0)
                    return;
                var percent = 5 + (int)(counter.Done * 80L / total);
                if (percent != lastPercent)
                {
                    lastPercent = percent;
                    progress?.Report(new TransferProgress(percent, "Copying book"));
                }
            }

            string title;
            using (var tx = destination.BeginTransaction())
            {
                var builder = new VidyaBuilder(destination, tx, string.Empty, fresh: false);
                if (into != null)
                {
                    var targetId = VidyaLibrary.Find(destination, tx, into, BookKinds);
                    // Python checks direct children only (_count_children), not the whole subtree.
                    var entryCount = SqliteUtil.ScalarLong(destination, tx,
                        "select count(*) from content_tree where parent_id=?", targetId) ?? 0;
                    if (entryCount > 0 && !replaceStub)
                        throw new VidyaTransferException(
                            $"target book already has {entryCount} entries; refusing (use replace_stub only for a few stub entries)");

                    if (entryCount > 0)
                    {
                        if (entryCount > 40)
                            throw new VidyaTransferException("target holds too much to be a stub");

                        var stubIds = SqliteUtil.SubtreeIds(destination, tx, targetId);
                        progress?.Report(new TransferProgress(5, "Removing placeholder stubs"));
                        foreach (var table in VidyaEntities.DeletableTables)
                        {
                            if (SqliteUtil.TableExists(destination, tx, table))
                                SqliteUtil.DeleteByItemId(destination, tx, table, "id", stubIds);
                        }
                        SqliteUtil.DeleteByItemId(destination, tx, "content_tree", "item_id", stubIds);
                        SqliteUtil.DeleteByItemId(destination, tx, "url_paths", "item_id", stubIds);
                        if (SqliteUtil.TableExists(destination, tx, "search_index"))
                            SqliteUtil.DeleteByItemId(destination, tx, "search_index", "item_id", stubIds);

                        log.Add($"removed {stubIds.Count} stub entries from the placeholder");
                    }

                    var placeholder = SqliteUtil.ReadRow(destination, tx, "books", targetId)
                                      ?? throw new VidyaTransferException($"placeholder book row {targetId} missing");
                    var placeholderTitle = placeholder.TryGetValue("title", out var pt) ? pt as string ?? string.Empty : string.Empty;

                    CopyChildren(source, builder, sourceId, targetId, counter, () => ReportProgress(), cancellationToken);

                    using (var update = SqliteUtil.Command(destination, tx, """
                        update books set short_title=coalesce(short_title,?),
                                         medium_title=coalesce(medium_title,?)
                         where id=?
                        """, sourceShort,
                        string.IsNullOrEmpty(sourceMedium) ? placeholderTitle : sourceMedium,
                        targetId))
                    {
                        update.ExecuteNonQuery();
                    }

                    if (SqliteUtil.TableExists(destination, tx, "search_index") &&
                        !SqliteUtil.Exists(destination, tx, "select 1 from search_index where item_id=?", targetId))
                    {
                        var urlPath = SqliteUtil.ScalarString(destination, tx, "select url_path from url_paths where item_id=?", targetId);
                        using var insert = SqliteUtil.Command(destination, tx,
                            "insert into search_index(item_id,type,title,url_path,content) values(?,?,?,?,'')",
                            targetId, "book", placeholderTitle, urlPath ?? string.Empty);
                        insert.ExecuteNonQuery();
                    }

                    if (sourceCover is { Length: > 0 })
                    {
                        var currentCover = SqliteUtil.ScalarBytes(destination, tx, "select cover from books where id=?", targetId);
                        if (currentCover == null || currentCover.Length == 0)
                        {
                            using var updateCover = SqliteUtil.Command(destination, tx,
                                "update books set cover=? where id=?", sourceCover, targetId);
                            updateCover.ExecuteNonQuery();
                        }
                    }

                    title = placeholderTitle;
                }
                else
                {
                    long? parentId;
                    long? placeAfter = null;     // sort_order the new book must follow, when placed beside a book
                    if (after is not null)
                    {
                        // Sibling placement: same parent as the selected book, directly after it.
                        var anchorId = VidyaLibrary.Find(destination, tx, after, null);
                        using (var anchor = SqliteUtil.Command(destination, tx,
                                   "select parent_id, sort_order from content_tree where item_id=?", anchorId))
                        using (var reader = anchor.ExecuteReader())
                        {
                            if (!reader.Read())
                                throw new VidyaTransferException($"selected book {anchorId} is not in the content tree");
                            parentId = reader.IsDBNull(0) ? null : reader.GetInt64(0);
                            placeAfter = reader.IsDBNull(1) ? 0 : reader.GetInt64(1);
                        }
                    }
                    else
                    {
                        parentId = VidyaLibrary.Find(destination, tx, parent!, null);
                    }
                    var slug = VidyaLibrary.GetSlug(source, null, sourceId);
                    var extra = WithoutSkippedColumns(sourceRow);
                    var newId = builder.AddContainer(parentId, "book", sourceTitle, slug, extra);
                    if (placeAfter is long anchorSort)
                    {
                        // Make room right after the selected book, then put the new book there.
                        using (var shift = SqliteUtil.Command(destination, tx,
                                   "update content_tree set sort_order = sort_order + 1 where parent_id is ? and sort_order > ? and item_id <> ?",
                                   parentId, anchorSort, newId))
                            shift.ExecuteNonQuery();
                        using (var place = SqliteUtil.Command(destination, tx,
                                   "update content_tree set sort_order = ? where item_id = ?", anchorSort + 1, newId))
                            place.ExecuteNonQuery();
                    }
                    counter.Containers = 1;
                    CopyChildren(source, builder, sourceId, newId, counter, () => ReportProgress(), cancellationToken);
                    title = sourceTitle;
                }

                builder.Finish(new Dictionary<string, string>
                {
                    ["modified_at"] = VidyaBuilder.NowUtc(),
                });

                progress?.Report(new TransferProgress(90, "Validating"));
                var newIds = builder.NewNodes.Select(n => n.Id).ToList();
                var problems = VidyaValidator.Validate(destination, tx, newIds);
                tx.Commit();
                Checkpoint(destination);

                var message = $"imported '{title}': {counter.Containers} pages, {counter.Records} records -> {resultPath}";
                progress?.Report(new TransferProgress(100, "Done"));
                return new TransferResult(message, log, problems,
                    new TransferStats(counter.Containers, counter.Records));
            }
        }
        catch
        {
            if (createdResult && !inPlace && File.Exists(output))
            {
                try { File.Delete(output); } catch { /* best effort */ }
                TryDeleteSidecars(output);
            }
            throw;
        }
    }

    // ------------------------------------------------------------------ internals
    private sealed class Counter
    {
        public int Containers;
        public int Records;
        public int Done;
    }

    private static Dictionary<string, object?> WithoutSkippedColumns(IReadOnlyDictionary<string, object?> row)
        => row.Where(p => !VidyaEntities.SkipColumns.Contains(p.Key))
              .ToDictionary(p => p.Key, p => p.Value, StringComparer.OrdinalIgnoreCase);

    private static void CopyChildren(SqliteConnection source, VidyaBuilder builder,
        long sourceParent, long destinationParent, Counter counter, Action onNode,
        CancellationToken cancellationToken)
    {
        var children = new List<(string Type, long ItemId, string? Slug)>();
        using (var cmd = SqliteUtil.Command(source, null,
                   "select type, item_id, slug from content_tree where parent_id=? order by sort_order,id", sourceParent))
        using (var reader = cmd.ExecuteReader())
        {
            while (reader.Read())
            {
                children.Add((
                    reader.GetString(0),
                    reader.GetInt64(1),
                    reader.IsDBNull(2) ? null : reader.GetString(2)));
            }
        }

        foreach (var child in children)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (VidyaEntities.Table.TryGetValue(child.Type, out var table))
            {
                var row = SqliteUtil.ReadRow(source, null, table, child.ItemId)
                          ?? throw new VidyaTransferException($"{table} row {child.ItemId} missing");
                var title = row.TryGetValue("title", out var value) ? value as string : null;
                var extra = WithoutSkippedColumns(row);
                var newId = builder.AddContainer(destinationParent, child.Type, title, child.Slug, extra);
                counter.Containers++;
                counter.Done++;
                onNode();
                CopyChildren(source, builder, child.ItemId, newId, counter, onNode, cancellationToken);
            }
            else
            {
                string? contentType = null;
                string? content = null;
                using (var cmd = SqliteUtil.Command(source, null,
                           "select content_type, content from records where id=?", child.ItemId))
                using (var reader = cmd.ExecuteReader())
                {
                    if (reader.Read())
                    {
                        contentType = reader.IsDBNull(0) ? null : reader.GetString(0);
                        content = reader.IsDBNull(1) ? null : reader.GetString(1);
                    }
                }

                if (contentType == null)
                    continue;

                builder.AddRecord(destinationParent, contentType, content ?? string.Empty);
                counter.Records++;
                counter.Done++;
                onNode();
            }
        }
    }

    private static void Checkpoint(SqliteConnection db)
    {
        try
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = "pragma wal_checkpoint(truncate)";
            cmd.ExecuteNonQuery();
        }
        catch (SqliteException)
        {
            // not in WAL mode
        }
    }

    private static void TryDeleteSidecars(string path)
    {
        foreach (var suffix in new[] { "-wal", "-shm" })
        {
            try
            {
                if (File.Exists(path + suffix))
                    File.Delete(path + suffix);
            }
            catch
            {
                // best effort
            }
        }
    }
}
