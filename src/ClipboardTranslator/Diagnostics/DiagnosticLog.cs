using System.Security;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ClipboardTranslator.Settings;

namespace ClipboardTranslator.Diagnostics;

internal enum LogLevel
{
    Information,
    Warning,
    Error,
}

internal sealed class DiagnosticLog
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public static DiagnosticLog Default { get; } =
        new(Path.Combine(Path.GetDirectoryName(SettingsService.ConfigFilePath)!, "logs"));

    private readonly object _gate = new();
    private readonly int _maxFileBytes;
    private readonly int _retainedFiles;

    public DiagnosticLog(string directoryPath, int maxFileBytes = 1024 * 1024, int retainedFiles = 10)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxFileBytes, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(retainedFiles, 2);
        DirectoryPath = directoryPath;
        _maxFileBytes = maxFileBytes;
        _retainedFiles = retainedFiles;
    }

    public string DirectoryPath { get; }

    public void Write(string eventName, LogLevel level = LogLevel.Information, LogDetails? details = null)
    {
        lock (_gate)
        {
            try
            {
                string line = JsonSerializer.Serialize(new Entry(DateTimeOffset.Now, level, eventName, details), JsonOptions) + "\n";
                Directory.CreateDirectory(DirectoryPath);
                string path = GetPath(0);
                var file = new FileInfo(path);
                if (file.Exists && file.Length + Encoding.UTF8.GetByteCount(line) > _maxFileBytes)
                    Rotate();

                File.AppendAllText(path, line);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
            {
                // The app can continue even when the profile directory cannot accept logs.
            }
        }
    }

    private void Rotate()
    {
        for (int index = _retainedFiles - 1; index > 0; index--)
        {
            string previous = GetPath(index - 1);
            if (File.Exists(previous))
                File.Move(previous, GetPath(index), overwrite: true);
        }
    }

    private string GetPath(int index) => Path.Combine(DirectoryPath,
        index == 0 ? "clipboard-translator.log" : $"clipboard-translator.{index}.log");

    private sealed record Entry(DateTimeOffset Timestamp, LogLevel Level, string Event, LogDetails? Details);
}
