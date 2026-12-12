using System.Text.Json;
using System.Text.RegularExpressions;

namespace VidyaTransfer.Core;

/// <summary>Port of <c>plain</c> and <c>fts_text</c> from the Python writer.</summary>
public static class SearchText
{
    private static readonly Regex Tags = new(@"<[^>]+>", RegexOptions.Compiled);
    private static readonly Regex Whitespace = new(@"\s+", RegexOptions.Compiled);

    public static string Plain(string? html)
    {
        var text = Tags.Replace(html ?? string.Empty, " ");
        text = text.Replace("&nbsp;", " ").Replace("&lt;", "<").Replace("&gt;", ">").Replace("&amp;", "&");
        return Whitespace.Replace(text, " ").Trim();
    }

    public static string FtsText(string contentType, string content)
    {
        switch (contentType)
        {
            case "wfw-pairs":
                try
                {
                    using var doc = JsonDocument.Parse(content);
                    if (doc.RootElement.ValueKind != JsonValueKind.Array)
                        return string.Empty;
                    var parts = new List<string>();
                    foreach (var item in doc.RootElement.EnumerateArray())
                    {
                        if (item.ValueKind != JsonValueKind.Object ||
                            !item.TryGetProperty("word", out var word) ||
                            !item.TryGetProperty("translation", out var translation) ||
                            word.ValueKind != JsonValueKind.String ||
                            translation.ValueKind != JsonValueKind.String)
                            return string.Empty;
                        parts.Add($"{Plain(word.GetString())} – {Plain(translation.GetString())}");
                    }
                    return string.Join("; ", parts);
                }
                catch (JsonException)
                {
                    return string.Empty;
                }

            case "table":
                try
                {
                    using var doc = JsonDocument.Parse(content);
                    if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                        !doc.RootElement.TryGetProperty("rows", out var rows) ||
                        rows.ValueKind != JsonValueKind.Array)
                        return string.Empty;
                    var parts = new List<string>();
                    foreach (var row in rows.EnumerateArray())
                    {
                        if (row.ValueKind != JsonValueKind.Object ||
                            !row.TryGetProperty("cells", out var cells) ||
                            cells.ValueKind != JsonValueKind.Object)
                            return string.Empty;
                        foreach (var cell in cells.EnumerateObject())
                        {
                            if (cell.Value.ValueKind != JsonValueKind.Object)
                                return string.Empty;
                            if (cell.Value.TryGetProperty("content", out var text) &&
                                text.ValueKind is not (JsonValueKind.String or JsonValueKind.Null or JsonValueKind.Undefined))
                                return string.Empty;
                            parts.Add(text.ValueKind == JsonValueKind.String ? Plain(text.GetString()) : string.Empty);
                        }
                    }
                    return string.Join(" ", parts);
                }
                catch (JsonException)
                {
                    return string.Empty;
                }

            case "audio":
            case "video":
            case "file-link":
                try
                {
                    using var doc = JsonDocument.Parse(content);
                    if (doc.RootElement.ValueKind != JsonValueKind.Object)
                        return string.Empty;
                    var parts = new List<string>();
                    foreach (var key in new[] { "title", "url", "caption" })
                    {
                        if (!doc.RootElement.TryGetProperty(key, out var value))
                            continue;
                        if (value.ValueKind != JsonValueKind.String)
                            return string.Empty;
                        var text = value.GetString();
                        if (!string.IsNullOrEmpty(text))
                            parts.Add(text);
                    }
                    return string.Join(" ", parts);
                }
                catch (JsonException)
                {
                    return string.Empty;
                }

            default:
                return Plain(content);
        }
    }
}
