using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using ClipboardTranslator.Api;
using ClipboardTranslator.Diagnostics;
using ClipboardTranslator.Settings;
using ClipboardTranslator.Translation;

namespace ClipboardTranslator.Tests;

public sealed class DiagnosticLoggingTests : IDisposable
{
    private const string FakeKey = "fixture-key-never-written-to-log";
    private const string PrivateText = "Private translation content for this test.";
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("ClipboardTranslator-logs-");

    [Fact]
    public void ConcurrentWritesProduceCompleteJsonLines()
    {
        var log = new DiagnosticLog(_directory.FullName);
        Parallel.For(0, 50, index => log.Write("test.event", details: new LogDetails(AttemptCount: index)));

        var entries = ReadEntries();
        Assert.Equal(Enumerable.Range(0, 50), entries.Select(entry => Details(entry).GetProperty("attemptCount").GetInt32()).Order());
    }

    [Fact]
    public void RotationKeepsTheNewestFilesWithinTheLimit()
    {
        const int maxBytes = 512;
        var log = new DiagnosticLog(_directory.FullName, maxBytes, retainedFiles: 3);
        for (int index = 0; index < 30; index++)
            log.Write("test.event", details: new LogDetails(AttemptCount: index));

        var files = _directory.GetFiles("*.log");
        Assert.Equal(3, files.Length);
        Assert.All(files, file => Assert.InRange(file.Length, 1, maxBytes));
        Assert.Equal(29, Details(ReadEntries()[^1]).GetProperty("attemptCount").GetInt32());
    }

    [Fact]
    public void UnavailableLogDirectoryDoesNotInterruptTheCaller()
    {
        string path = Path.Combine(_directory.FullName, "occupied");
        File.WriteAllText(path, "existing file");

        new DiagnosticLog(path).Write("test.event");

        Assert.Equal("existing file", File.ReadAllText(path));
    }

    [Theory]
    [InlineData("{\"choices\":[{\"message\":{\"content\":\"OK\"}}]}", null)]
    [InlineData("<html>Something other than a model response</html>", "invalid_api_response")]
    [InlineData("{}", "invalid_api_response")]
    [InlineData("{\"choices\":[{\"message\":{\"content\":\" \"}}]}", "empty_model_output")]
    public async Task ConnectionTestChecksTheResponseAndLogsTheActualResult(string body, string? reason)
    {
        using var client = CreateClient((HttpStatusCode.OK, body));
        var result = await ApiConnectionTest.RunAsync(CreateSettings(), new DeepSeekClient(client), new DiagnosticLog(_directory.FullName));

        var entries = ReadEntries();
        Assert.Equal(2, entries.Length);
        var details = Details(entries[1]);
        Assert.Equal(Details(entries[0]).GetProperty("requestId").GetGuid(), details.GetProperty("requestId").GetGuid());
        Assert.True(details.GetProperty("durationMs").GetInt64() >= 0);
        if (reason is null)
        {
            Assert.True(result.Success);
            Assert.Equal("connection_test.succeeded", entries[1].GetProperty("event").GetString());
            Assert.Equal(200, details.GetProperty("httpStatus").GetInt32());
        }
        else
        {
            Assert.False(result.Success);
            Assert.Equal("connection_test.failed", entries[1].GetProperty("event").GetString());
            Assert.Equal(reason, details.GetProperty("failure").GetProperty("reason").GetString());
            Assert.Equal(200, details.GetProperty("failure").GetProperty("httpStatus").GetInt32());
        }
    }

    [Theory]
    [InlineData("invalid_api_key", true)]
    [InlineData(FakeKey, false)]
    public async Task ConnectionTestLogsRecognizedCodesWithoutStoringProviderText(string code, bool recognized)
    {
        string body = JsonSerializer.Serialize(new { error = new { code, message = FakeKey } });
        using var client = CreateClient((HttpStatusCode.Unauthorized, body));

        var result = await ApiConnectionTest.RunAsync(CreateSettings(), new DeepSeekClient(client), new DiagnosticLog(_directory.FullName));

        Assert.False(result.Success);
        var failure = Details(ReadEntries()[^1]).GetProperty("failure");
        Assert.Equal("authentication_failed", failure.GetProperty("reason").GetString());
        Assert.Equal(401, failure.GetProperty("httpStatus").GetInt32());
        Assert.Equal(recognized, failure.TryGetProperty("providerCode", out var providerCode));
        if (recognized)
            Assert.Equal(code, providerCode.GetString());
        Assert.DoesNotContain(FakeKey, ReadLog());
        Assert.DoesNotContain("private-endpoint", ReadLog());
    }

    [Fact]
    public async Task ConnectionTestRecordsNetworkAndSocketCategoriesWithoutExceptionText()
    {
        using var client = new HttpClient(new TestHandler(() => Task.FromException<HttpResponseMessage>(
            new HttpRequestException(HttpRequestError.NameResolutionError, FakeKey, new SocketException((int)SocketError.HostNotFound)))));

        var result = await ApiConnectionTest.RunAsync(CreateSettings(), new DeepSeekClient(client), new DiagnosticLog(_directory.FullName));

        Assert.False(result.Success);
        var failure = Details(ReadEntries()[^1]).GetProperty("failure");
        Assert.Equal("network_error", failure.GetProperty("reason").GetString());
        Assert.Equal("nameResolutionError", failure.GetProperty("networkError").GetString());
        Assert.Equal("hostNotFound", failure.GetProperty("socketError").GetString());
        Assert.DoesNotContain(FakeKey, ReadLog());
    }

    [Fact]
    public async Task TranslationLogsRetryAndFinalFailureUnderOneRequestIdWithoutPrivateText()
    {
        using var client = CreateClient(
            (HttpStatusCode.OK, Reply(PrivateText)),
            (HttpStatusCode.OK, Reply(JsonSerializer.Serialize(new { wrongField = PrivateText }))));
        var service = new TranslationService(CreateSettings(), new DeepSeekClient(client), new DiagnosticLog(_directory.FullName));

        var result = await service.TranslateTextAsync(PrivateText, CancellationToken.None);

        Assert.False(result.Success);
        var entries = ReadEntries();
        Assert.Equal(new[] { "translation.started", "translation.retry", "translation.failed" },
            entries.Select(entry => entry.GetProperty("event").GetString()));
        Assert.Single(entries.Select(entry => Details(entry).GetProperty("requestId").GetGuid()).Distinct());
        Assert.Equal("invalid_translation_json", Details(entries[1]).GetProperty("failure").GetProperty("reason").GetString());
        Assert.Equal("invalid_translation_schema", Details(entries[2]).GetProperty("failure").GetProperty("reason").GetString());
        Assert.Equal(2, Details(entries[2]).GetProperty("attemptCount").GetInt32());
        Assert.DoesNotContain(PrivateText, ReadLog());
        Assert.DoesNotContain(FakeKey, ReadLog());
    }

    [Fact]
    public async Task TranslationLogsTheServerRetryAndSuccessfulResult()
    {
        using var client = CreateClient(
            (HttpStatusCode.ServiceUnavailable, "{}"),
            (HttpStatusCode.OK, Reply("{\"text\":\"Translated fixture\"}")));
        var service = new TranslationService(CreateSettings(), new DeepSeekClient(client), new DiagnosticLog(_directory.FullName));

        var result = await service.TranslateTextAsync("测试。", CancellationToken.None);

        Assert.True(result.Success);
        var entries = ReadEntries();
        Assert.Equal(new[] { "translation.started", "translation.retry", "translation.succeeded" },
            entries.Select(entry => entry.GetProperty("event").GetString()));
        Assert.Equal(503, Details(entries[1]).GetProperty("failure").GetProperty("httpStatus").GetInt32());
        Assert.Equal(2, Details(entries[2]).GetProperty("attemptCount").GetInt32());
        Assert.DoesNotContain("Translated fixture", ReadLog());
    }

    private static AppSettings CreateSettings() => new()
    {
        ApiKey = FakeKey,
        BaseUrl = "https://example.invalid/private-endpoint",
    };

    private static HttpClient CreateClient(params (HttpStatusCode Status, string Body)[] replies)
    {
        var pending = new Queue<(HttpStatusCode Status, string Body)>(replies);
        return new HttpClient(new TestHandler(() =>
        {
            var (status, body) = pending.Dequeue();
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
        }));
    }

    private static string Reply(string content) =>
        JsonSerializer.Serialize(new { choices = new[] { new { message = new { content }, finish_reason = "stop" } } });

    private string ReadLog() => File.ReadAllText(Path.Combine(_directory.FullName, "clipboard-translator.log"));

    private JsonElement[] ReadEntries() => File.ReadLines(Path.Combine(_directory.FullName, "clipboard-translator.log"))
        .Select(line => JsonSerializer.Deserialize<JsonElement>(line)).ToArray();

    private static JsonElement Details(JsonElement entry) => entry.GetProperty("details");

    public void Dispose() => _directory.Delete(recursive: true);

    private sealed class TestHandler(Func<Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send();
    }
}
