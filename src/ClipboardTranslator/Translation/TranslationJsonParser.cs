using System.Text;
using System.Text.Json;

namespace ClipboardTranslator.Translation;

public static class TranslationJsonParser
{
    /// <summary>
    /// 从模型返回内容中解析 {"text":"..."}，容忍 Markdown 代码块包裹。
    /// </summary>
    public static bool TryParse(string raw, out string? text)
        => TryParse(raw, out text, out _, out _, includeTerms: false);

    internal static bool TryParse(string raw, out string? text, out IReadOnlyList<TranslationTerm> terms,
        out string? failureReason, bool truncated = false, bool includeTerms = true)
    {
        text = null;
        terms = Array.Empty<TranslationTerm>();
        if (string.IsNullOrWhiteSpace(raw))
        {
            failureReason = "empty_model_output";
            return false;
        }

        failureReason = "invalid_translation_schema";
        string candidate = raw.Trim();

        // 移除 ```json ... ``` 代码块标记
        candidate = StripMarkdownFence(candidate);

        try
        {
            using var doc = JsonDocument.Parse(candidate);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return false;
            if (!doc.RootElement.TryGetProperty("text", out var prop))
                return false;
            if (prop.ValueKind != JsonValueKind.String)
                return false;
            text = ReadString(prop);
            if (text is null)
                return false;
            if (includeTerms && doc.RootElement.TryGetProperty("terms", out var pairs) && pairs.ValueKind == JsonValueKind.Array)
            {
                var candidates = new List<TranslationTerm>();
                foreach (var pair in pairs.EnumerateArray())
                    ReadPair(pair, candidates);
                terms = candidates;
            }
            failureReason = null;
            return true;
        }
        catch (JsonException)
        {
            if (truncated && TryRecoverTruncated(candidate, out text, out terms, includeTerms))
            {
                failureReason = null;
                return true;
            }

            failureReason = "invalid_translation_json";
            return false;
        }
    }

    private static bool TryRecoverTruncated(
        string json, out string? text, out IReadOnlyList<TranslationTerm> terms, bool includeTerms)
    {
        text = null;
        var candidates = new List<TranslationTerm>();
        terms = candidates;
        // Only retain fields whose full JSON values arrived before the provider's length cutoff.
        var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(json), isFinalBlock: false, state: default);
        try
        {
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject ||
                !reader.Read() || reader.TokenType != JsonTokenType.PropertyName || !reader.ValueTextEquals("text"u8) ||
                !reader.Read() || reader.TokenType != JsonTokenType.String)
                return false;

            text = reader.GetString();
            if (includeTerms && reader.Read() && reader.TokenType == JsonTokenType.PropertyName && reader.ValueTextEquals("terms"u8) &&
                reader.Read() && reader.TokenType == JsonTokenType.StartArray)
            {
                while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
                {
                    if (!JsonDocument.TryParseValue(ref reader, out var pair))
                        break;
                    using (pair)
                        ReadPair(pair.RootElement, candidates);
                }
            }
        }
        catch (JsonException)
        {
            // An incomplete trailing pair is optional once text has been read.
        }
        catch (InvalidOperationException) when (text is null)
        {
            // The decoded text can be incomplete even when its closing quote arrived.
        }
        return text is not null;
    }

    private static void ReadPair(JsonElement pair, List<TranslationTerm> candidates)
    {
        JsonElement source;
        JsonElement target;
        JsonElement category;
        JsonElement sourceIndex;
        JsonElement targetIndex;
        if (pair.ValueKind == JsonValueKind.Array && pair.GetArrayLength() is >= 3 and <= 5)
        {
            source = pair[0];
            target = pair[1];
            category = pair[2];
            sourceIndex = pair.GetArrayLength() >= 4 ? pair[3] : default;
            targetIndex = pair.GetArrayLength() == 5 ? pair[4] : default;
        }
        else if (pair.ValueKind == JsonValueKind.Object)
        {
            pair.TryGetProperty("source", out source);
            pair.TryGetProperty("target", out target);
            pair.TryGetProperty("pos", out category);
            pair.TryGetProperty("sourceOccurrence", out sourceIndex);
            pair.TryGetProperty("targetOccurrence", out targetIndex);
        }
        else
        {
            return;
        }

        if (ReadString(source) is not { } sourceText || ReadString(target) is not { } targetText ||
            !TryReadOccurrence(sourceIndex, out int? sourceOccurrence) ||
            !TryReadOccurrence(targetIndex, out int? targetOccurrence))
            return;
        TermPartOfSpeech? pos = null;
        if (category.ValueKind != JsonValueKind.Undefined)
        {
            pos = ReadString(category)?.Trim().ToLowerInvariant() switch
            {
                "verb" => TermPartOfSpeech.Verb,
                "noun" => TermPartOfSpeech.Noun,
                "adjective" => TermPartOfSpeech.Adjective,
                _ => TermPartOfSpeech.Other,
            };
        }
        candidates.Add(new TranslationTerm(sourceText, targetText, pos, sourceOccurrence, targetOccurrence));
    }

    private static string? ReadString(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String)
            return null;
        try
        {
            return value.GetString();
        }
        catch (InvalidOperationException)
        {
            // Ignore undecodable model strings, e.g. an unpaired escaped surrogate.
            return null;
        }
    }

    private static bool TryReadOccurrence(JsonElement value, out int? occurrence)
    {
        occurrence = null;
        if (value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
            return true;
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out int index) || index < 1)
            return false;
        occurrence = index;
        return true;
    }

    private static string StripMarkdownFence(string input)
    {
        string trimmed = input.Trim();
        if (!trimmed.StartsWith("```"))
            return input;

        // 去掉开头的 ```[json] 行
        int firstLineEnd = trimmed.IndexOf('\n');
        if (firstLineEnd < 0)
            return input;

        string rest = trimmed[(firstLineEnd + 1)..];

        // 去掉结尾的 ```
        int lastFence = rest.LastIndexOf("```", StringComparison.Ordinal);
        if (lastFence >= 0)
            rest = rest[..lastFence];

        return rest.Trim();
    }
}
