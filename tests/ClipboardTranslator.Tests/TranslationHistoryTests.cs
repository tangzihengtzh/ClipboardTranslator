using System.Text.Json;
using ClipboardTranslator.History;
using ClipboardTranslator.Settings;
using ClipboardTranslator.Translation;

namespace ClipboardTranslator.Tests;

public class TranslationHistoryTests
{
    [Fact]
    public void ExistingSettingsDefaultToHistoryOff()
    {
        var settings = JsonSerializer.Deserialize<AppSettings>("{}")!;

        Assert.False(settings.HistoryEnabled);
        Assert.Equal(TranslationHistory.DefaultDirectory, TranslationHistory.ResolveDirectory(settings.HistoryDirectory));
    }

    [Fact]
    public void RelativeDirectoryIsRejected()
    {
        Assert.Throws<ArgumentException>(() => TranslationHistory.ResolveDirectory("relative-history"));
    }

    [Fact]
    public async Task ConcurrentSavesKeepSeparateCompleteJsonRecords()
    {
        string temporaryDirectory = Path.Combine(Path.GetTempPath(), $"ClipboardTranslator.Tests-{Guid.NewGuid():N}");
        string directory = Path.Combine(temporaryDirectory, "翻译历史");
        try
        {
            await Task.WhenAll(
                Task.Run(() => TranslationHistory.Save(directory, "scroll fatigue", TranslationDirection.EnglishToChinese, "滚动疲劳")),
                Task.Run(() => TranslationHistory.Save(directory, "你好", TranslationDirection.ChineseToEnglish, "Hello")));

            string[] files = Directory.GetFiles(directory);
            Assert.Equal(2, files.Length);
            var entries = new Dictionary<string, (string Direction, string Translation)>();
            foreach (string file in files)
            {
                Assert.EndsWith(".json", file);
                using var json = JsonDocument.Parse(File.ReadAllText(file));
                var entry = json.RootElement;
                Assert.Equal(4, entry.EnumerateObject().Count());
                Assert.True(entry.GetProperty("timestamp").TryGetDateTimeOffset(out _));
                entries.Add(entry.GetProperty("sourceText").GetString()!, (
                    entry.GetProperty("direction").GetString()!,
                    entry.GetProperty("translatedText").GetString()!));
            }

            Assert.Equal(("englishToChinese", "滚动疲劳"), entries["scroll fatigue"]);
            Assert.Equal(("chineseToEnglish", "Hello"), entries["你好"]);

            var legacyPair = new TranslationTerm("legacy phrase", "旧词组");
            TranslationHistory.Save(directory, "legacy phrase", TranslationDirection.EnglishToChinese, "旧词组",
                new[] { legacyPair });
            var classifiedPair = new TranslationTerm("build", "构建", TermPartOfSpeech.Verb, 1, 1);
            TranslationHistory.Save(directory, "build a build", TranslationDirection.EnglishToChinese, "构建一个版本",
                new[] { classifiedPair });
            File.WriteAllText(Path.Combine(directory, "translation-invalid.json"), "{invalid json");

            var snapshot = TranslationHistory.Load(directory);
            Assert.Equal(1, snapshot.SkippedFiles);
            Assert.Equal(4, snapshot.Entries.Count);
            Assert.Equal(classifiedPair, Assert.Single(snapshot.Entries.Single(entry => entry.SourceText == "build a build").Terms!));
            Assert.Equal(legacyPair, Assert.Single(snapshot.Entries.Single(entry => entry.SourceText == "legacy phrase").Terms!));
            Assert.All(snapshot.Entries.Where(entry => entry.SourceText is "scroll fatigue" or "你好"),
                entry => Assert.Null(entry.Terms));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                foreach (string file in Directory.EnumerateFiles(directory))
                    File.Delete(file);
                Directory.Delete(directory);
            }
            if (Directory.Exists(temporaryDirectory))
                Directory.Delete(temporaryDirectory);
        }
    }
}
