namespace VidyaTransfer.Core;

/// <summary>Maps content_tree container types to their entity tables.</summary>
public static class VidyaEntities
{
    public static readonly IReadOnlyDictionary<string, string> Table = new Dictionary<string, string>
    {
        ["book"] = "books",
        ["canto"] = "books",
        ["chapter"] = "chapters",
        ["verse"] = "verses",
        ["section"] = "sections",
        ["footnote-container"] = "footnote_containers",
        ["transcript"] = "transcripts",
        ["letter"] = "letters",
    };

    /// <summary>content_tree.type equals content_type for these record kinds.</summary>
    public static readonly IReadOnlySet<string> Structured = new HashSet<string>
    {
        "devanagari", "bengali", "wfw-pairs", "table",
    };

    /// <summary>Entity columns that are never copied as "extra" data.</summary>
    public static readonly IReadOnlySet<string> SkipColumns = new HashSet<string>
    {
        "id", "parent_id", "title", "type",
    };

    public static readonly IReadOnlyList<string> IdTables = new[]
    {
        "books", "chapters", "verses", "sections", "footnote_containers", "transcripts", "letters",
        "records", "image_assets", "images",
    };

    public static readonly IReadOnlyList<string> DeletableTables = new[]
    {
        "records", "books", "chapters", "verses", "sections",
    };

    public static bool IsEntity(string type) => Table.ContainsKey(type);
}
