using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace VidyaTransfer.Core;

/// <summary>Port of <c>normalize_slug</c> from the Python writer.</summary>
public static class Slug
{
    private static readonly Regex Invalid = new(@"[^a-z0-9_-]+", RegexOptions.Compiled);
    private static readonly Regex Dashes = new("-+", RegexOptions.Compiled);

    public static string? Normalize(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return null;

        var decomposed = value.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark)
                continue;
            builder.Append(char.ToLower(ch, CultureInfo.InvariantCulture));
        }

        var slug = Invalid.Replace(builder.ToString(), "-");
        slug = Dashes.Replace(slug, "-").Trim('-');
        return slug.Length == 0 ? null : slug;
    }
}
