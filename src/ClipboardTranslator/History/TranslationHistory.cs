using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;
using ClipboardTranslator.Settings;
using ClipboardTranslator.Translation;

namespace ClipboardTranslator.History;

public static class TranslationHistory
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public static string DefaultDirectory { get; } =
        Path.Combine(Path.GetDirectoryName(SettingsService.ConfigFilePath)!, "history");

    public static string ResolveDirectory(string? configuredDirectory)
    {
        if (string.IsNullOrWhiteSpace(configuredDirectory))
            return DefaultDirectory;

        string expanded = Environment.ExpandEnvironmentVariables(configuredDirectory.Trim());
        if (!Path.IsPathFullyQualified(expanded))
            throw new ArgumentException("历史记录目录必须是绝对路径。");

        return Path.GetFullPath(expanded);
    }

    public static void Save(string? configuredDirectory, string sourceText, TranslationDirection direction,
        string translatedText, IReadOnlyList<TranslationTerm>? terms = null)
    {
        string directory = ResolveDirectory(configuredDirectory);
        Directory.CreateDirectory(directory);

        var entry = new HistoryEntry(DateTimeOffset.Now, direction, sourceText, translatedText,
            terms is { Count: > 0 } ? terms : null);
        string time = entry.Timestamp.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
        string fileName = $"translation-{time}-{Guid.NewGuid():N}";
        string temporaryPath = Path.Combine(directory, $".{fileName}.tmp");
        string finalPath = Path.Combine(directory, fileName + ".json");

        // 先写完整的 JSON，再在同目录发布文件，避免留下半条记录。
        var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (stream)
                JsonSerializer.Serialize(stream, entry, JsonOptions);

            File.Move(temporaryPath, finalPath);
        }
        catch
        {
            try
            {
                File.Delete(temporaryPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 保留原始写入异常。临时文件不会被识别为历史记录。
            }
            throw;
        }
    }

    public static HistorySnapshot Load(string? configuredDirectory, CancellationToken token = default)
    {
        string directory = ResolveDirectory(configuredDirectory);
        var records = new List<HistoryEntry>();
        int skipped = 0;
        try
        {
            foreach (string file in Directory.EnumerateFiles(directory, "translation-*.json"))
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                    var entry = JsonSerializer.Deserialize<HistoryEntry>(stream, JsonOptions);
                    if (entry is not null && entry.Timestamp != default && Enum.IsDefined(entry.Direction) &&
                        !string.IsNullOrWhiteSpace(entry.SourceText) && !string.IsNullOrWhiteSpace(entry.TranslatedText))
                        records.Add(entry);
                    else
                        skipped++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
                {
                    skipped++;
                }
            }
        }
        catch (DirectoryNotFoundException)
        {
            // 尚未生成历史目录时显示空白学习册。
        }

        return new HistorySnapshot(records.OrderByDescending(entry => entry.Timestamp).ToArray(), skipped);
    }
}

public sealed record HistoryEntry(DateTimeOffset Timestamp, TranslationDirection Direction, string SourceText,
    string TranslatedText, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<TranslationTerm>? Terms = null);

public sealed record HistorySnapshot(IReadOnlyList<HistoryEntry> Entries, int SkippedFiles);
