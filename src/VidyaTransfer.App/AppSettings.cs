using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace VidyaTransfer.App;

internal sealed class AppSettings
{
    [JsonPropertyName("export_library")]
    public string? ExportLibrary { get; set; }

    [JsonPropertyName("export_output")]
    public string? ExportOutput { get; set; }

    [JsonPropertyName("import_source")]
    public string? ImportSource { get; set; }

    [JsonPropertyName("import_target")]
    public string? ImportTarget { get; set; }

    [JsonPropertyName("import_result")]
    public string? ImportResult { get; set; }

    private static string SettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "VidyaBookTransfer", "settings.json");

    public static AppSettings Load()
    {
        try
        {
            var path = SettingsPath;
            if (!File.Exists(path))
                return new AppSettings();
            return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path)) ?? new AppSettings();
        }
        catch
        {
            // A damaged settings file must never stop the tool.
            return new AppSettings();
        }
    }

    public void Save()
    {
        try
        {
            var path = SettingsPath;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(this, new JsonSerializerOptions
            {
                WriteIndented = true,
            }));
        }
        catch
        {
            // Remembering folders is a convenience, not a requirement.
        }
    }
}

internal sealed class BookRow
{
    public long Id { get; init; }

    public string Title { get; init; } = string.Empty;

    public string UrlPath { get; init; } = string.Empty;

    public long Entries { get; init; }

    public string DisplayPath => string.IsNullOrEmpty(UrlPath) ? "(no path)" : UrlPath;
}
