using System.Net;
using System.Text.Json;
using ClipboardTranslator.Api;
using ClipboardTranslator.Settings;
using ClipboardTranslator.Translation;

namespace ClipboardTranslator.Tests;

public class TranslationServiceTests
{
    [Theory]
    [InlineData("【对你这款已经实测通过的 RK3588 板，可以这么理解。】\\",
        "【For this RK3588 board you have already tested successfully, you can think of it this way.】\\",
        "实测通过", "tested successfully")]
    [InlineData("【实际上还要有权限读出引导、系统分区和可写持久层，并确认目标板的板型、DDR 配置和启动存储兼容。】",
        "【You also need permission to read the boot data, system partitions, and writable persistent layer, and verify that the target board model, DDR configuration, and boot storage are compatible.】",
        "系统分区", "system partitions")]
    public async Task ReportedChineseSentencesAcceptCompactPairs(
        string source, string translation, string sourceTerm, string targetTerm)
    {
        string raw = JsonSerializer.Serialize(new { text = translation, terms = new[] { new[] { sourceTerm, targetTerm, "noun" } } });
        using var handler = new TranslationHandler((raw, "stop"));
        using var client = new HttpClient(handler);

        var result = await CreateService(client).TranslateTextAsync(source, CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal(TranslationDirection.ChineseToEnglish, result.Direction);
        Assert.Equal(translation, result.ResultText);
        Assert.Equal(new TranslationTerm(sourceTerm, targetTerm, TermPartOfSpeech.Noun), Assert.Single(result.Terms));
        using var request = JsonDocument.Parse(Assert.Single(handler.Requests));
        Assert.Equal(source, request.RootElement.GetProperty("messages")[1].GetProperty("content").GetString());
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "API Key 无效")]
    [InlineData(HttpStatusCode.TooManyRequests, "请求过于频繁")]
    public async Task KnownHttpFailuresReturnActionableMessage(HttpStatusCode statusCode, string expectedMessage)
    {
        using var handler = new TranslationHandler(("", "stop")) { StatusCode = statusCode };
        using var client = new HttpClient(handler);

        var result = await CreateService(client).TranslateTextAsync("设备已启动。", CancellationToken.None);

        Assert.False(result.Success);
        Assert.Contains(expectedMessage, result.ErrorMessage);
        Assert.Single(handler.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FastModeOnlyRequestsTranslationEvenAfterFormatRetry(bool retry)
    {
        const string response = """
            {"text":"System partition","terms":[["系统分区","System partition","noun"]]}
            """;
        using var handler = retry
            ? new TranslationHandler(("not JSON", "stop"), (response, "stop"))
            : new TranslationHandler((response, "stop"));
        using var client = new HttpClient(handler);
        var service = CreateService(client, termHighlightingEnabled: false);

        var result = await service.TranslateTextAsync("系统分区", CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal("System partition", result.ResultText);
        Assert.Empty(result.Terms);
        Assert.Equal(retry ? 2 : 1, handler.Requests.Count);
        foreach (string raw in handler.Requests)
        {
            using var request = JsonDocument.Parse(raw);
            var messages = request.RootElement.GetProperty("messages");
            string prompt = messages[0].GetProperty("content").GetString()!;
            Assert.Contains("Translate to English", prompt);
            Assert.DoesNotContain("\"terms\"", prompt);
            Assert.Equal("系统分区", messages[1].GetProperty("content").GetString());
        }
    }

    [Fact]
    public async Task FastModeTimeoutDoesNotSendAnotherPlainRequest()
    {
        using var handler = new TranslationHandler(("", "stop"))
        {
            FirstResponseDelay = Timeout.InfiniteTimeSpan,
        };
        using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        var service = CreateService(client, timeoutSeconds: 1, termHighlightingEnabled: false);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        var result = await service.TranslateTextAsync("设备已启动。", deadline.Token);

        Assert.False(result.Success);
        Assert.Contains("翻译请求超时（1 秒）", result.ErrorMessage);
        Assert.Single(handler.Requests);
    }

    [Theory]
    [InlineData(DeepSeekThinkingLevel.ServerDefault, null, null)]
    [InlineData(DeepSeekThinkingLevel.Disabled, "disabled", null)]
    [InlineData(DeepSeekThinkingLevel.Low, "enabled", "low")]
    [InlineData(DeepSeekThinkingLevel.High, "enabled", "high")]
    [InlineData(DeepSeekThinkingLevel.Max, "enabled", "max")]
    public async Task ThinkingLevelIsAppliedToInitialAndRetriedJsonRequests(
        DeepSeekThinkingLevel level, string? expectedThinking, string? expectedEffort)
    {
        const string response = """
            {"text":"System partition","terms":[["系统分区","System partition","noun"]]}
            """;
        using var handler = new TranslationHandler((" ", "stop"), (response, "stop"));
        using var client = new HttpClient(handler);
        var service = CreateService(client, thinkingLevel: level);

        var result = await service.TranslateTextAsync("系统分区", CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal("System partition", result.ResultText);
        Assert.Equal(new TranslationTerm("系统分区", "System partition", TermPartOfSpeech.Noun),
            Assert.Single(result.Terms));
        Assert.Equal(2, handler.Requests.Count);
        foreach (string raw in handler.Requests)
        {
            using var json = JsonDocument.Parse(raw);
            var request = json.RootElement;
            Assert.Equal("json_object", request.GetProperty("response_format").GetProperty("type").GetString());

            if (expectedThinking is null)
                Assert.False(request.TryGetProperty("thinking", out _));
            else
                Assert.Equal(expectedThinking, request.GetProperty("thinking").GetProperty("type").GetString());

            if (expectedEffort is null)
                Assert.False(request.TryGetProperty("reasoning_effort", out _));
            else
                Assert.Equal(expectedEffort, request.GetProperty("reasoning_effort").GetString());
        }
    }

    [Fact]
    public async Task SlowAnnotatedResponseFallsBackToPlainTranslation()
    {
        using var handler = new TranslationHandler(("", "stop"), ("{\"text\":\"The device started.\"}", "stop"))
        {
            FirstResponseDelay = Timeout.InfiniteTimeSpan,
        };
        using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        var service = CreateService(client, timeoutSeconds: 1);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        var result = await service.TranslateTextAsync("设备已启动。", deadline.Token);

        Assert.True(result.Success);
        Assert.Equal("The device started.", result.ResultText);
        Assert.Empty(result.Terms);
        Assert.Equal(2, handler.Requests.Count);
        using var retry = JsonDocument.Parse(handler.Requests[1]);
        string retryPrompt = retry.RootElement.GetProperty("messages")[0].GetProperty("content").GetString()!;
        Assert.Contains("Translate to English", retryPrompt);
        Assert.DoesNotContain("\"terms\"", retryPrompt);
    }

    [Fact]
    public async Task FormatRetryKeepsDirectionAndUnknownTermRules()
    {
        using var handler = new TranslationHandler(
            ("not valid JSON", "stop"),
            ("""
             {"text":"可能指：刷屏后忘了刚看过什么","terms":[null,
              {"source":"scroll","target":"刷屏","pos":"verb"},
              {"source":"scrollnesia","target":"不存在的译文","pos":"noun"},
              {"source":"scrollnesia","target":"刷屏后忘了刚看过什么","pos":"noun"},
              {"source":"scrollnesia","target":"刷屏后忘了刚看过什么","pos":"noun"}]}
             """, "stop"));
        using var client = new HttpClient(handler);
        var result = await CreateService(client).TranslateTextAsync("scrollnesia", CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal("可能指：刷屏后忘了刚看过什么", result.ResultText);
        Assert.Equal(new TranslationTerm("scrollnesia", "刷屏后忘了刚看过什么", TermPartOfSpeech.Noun),
            Assert.Single(result.Terms));
        Assert.Equal(2, handler.Requests.Count);
        using var first = JsonDocument.Parse(handler.Requests[0]);
        using var retry = JsonDocument.Parse(handler.Requests[1]);
        var firstMessages = first.RootElement.GetProperty("messages");
        var retryMessages = retry.RootElement.GetProperty("messages");
        string firstPrompt = firstMessages[0].GetProperty("content").GetString()!;
        string retryPrompt = retryMessages[0].GetProperty("content").GetString()!;

        Assert.Contains("Translate to Chinese", firstPrompt);
        Assert.Contains("unfamiliar", firstPrompt);
        Assert.Contains("含义不确定", firstPrompt);
        Assert.Contains("\"terms\"", firstPrompt);
        Assert.StartsWith(firstPrompt, retryPrompt);
        Assert.Contains("non-empty", retryPrompt);
        Assert.Equal("scrollnesia", retryMessages[1].GetProperty("content").GetString());
        Assert.Equal("json_object", retry.RootElement.GetProperty("response_format").GetProperty("type").GetString());
    }

    [Fact]
    public async Task AppliesAllValidPairsBeyondTheOldLimit()
    {
        var pairs = Enumerable.Range(1, 40)
            .Select(i => new { source = $"word{i}", target = $"词汇{i}", pos = "noun" })
            .ToArray();
        string sourceText = string.Join(" ", pairs.Select(pair => pair.source));
        string targetText = string.Join("、", pairs.Select(pair => pair.target));
        string raw = JsonSerializer.Serialize(new { text = targetText, terms = pairs });
        using var handler = new TranslationHandler((raw, "stop"));
        using var client = new HttpClient(handler);

        var result = await CreateService(client, highlightLevel: TermHighlightLevel.AllAligned)
            .TranslateTextAsync(sourceText, CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal(targetText, result.ResultText);
        Assert.Equal(40, result.Terms.Count);
        Assert.All(result.Terms, term => Assert.Equal(TermPartOfSpeech.Noun, term.Pos));
        Assert.Equal("word40", result.Terms[^1].Source);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SelectiveHighlightingCapsValidPairsOnBothDirectionsAfterRetry(bool chineseToEnglish)
    {
        const string english = "Firmware validates signatures and mounts partitions.";
        const string chinese = "固件会验证签名并挂载分区。";
        string[][] pairs =
        [
            ["absent", "不存在", "noun"],
            ["Firmware", "固件", "noun"],
            ["signatures", "签名", "noun"],
            ["mounts", "挂载", "verb"],
            ["partitions", "分区", "noun"],
        ];
        string source = chineseToEnglish ? chinese : english;
        string translation = chineseToEnglish ? english : chinese;
        var modelPairs = chineseToEnglish ? pairs.Select(pair => new[] { pair[1], pair[0], pair[2] }).ToArray() : pairs;
        string response = JsonSerializer.Serialize(new { text = translation, terms = modelPairs });
        using var handler = new TranslationHandler((" ", "stop"), (response, "stop"));
        using var client = new HttpClient(handler);
        var service = CreateService(client, thinkingLevel: DeepSeekThinkingLevel.Disabled,
            highlightLevel: TermHighlightLevel.Professional);

        var result = await service.TranslateTextAsync(source, CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal(translation, result.ResultText);
        Assert.Equal(modelPairs.Skip(1).Take(2).Select(pair => pair[0]), result.Terms.Select(term => term.Source));
        Assert.Equal(2, handler.Requests.Count);
        foreach (string requestBody in handler.Requests)
        {
            using var request = JsonDocument.Parse(requestBody);
            var root = request.RootElement;
            Assert.Contains("specific to the subject", root.GetProperty("messages")[0].GetProperty("content").GetString());
            Assert.Equal("disabled", root.GetProperty("thinking").GetProperty("type").GetString());
        }
    }

    [Fact]
    public async Task RepeatedWordCanHaveDifferentRolesAndTranslations()
    {
        const string raw = """
            {"text":"归档一条记录，然后录下声音。","terms":[
              {"source":"record","target":"归档","pos":"noun"},
              {"source":"Record","target":"归档","pos":"verb","sourceOccurrence":1},
              ["record","记录","noun",2],
              {"source":"record","target":"录下","pos":"verb","sourceOccurrence":3},
              {"source":"sound","target":"声音","pos":"noun","targetOccurrence":0},
              {"source":"sound","target":"声音","pos":"noun"}]}
            """;
        using var handler = new TranslationHandler((raw, "stop"));
        using var client = new HttpClient(handler);

        var result = await CreateService(client, highlightLevel: TermHighlightLevel.AllAligned)
            .TranslateTextAsync("Record a record, then record the sound.", CancellationToken.None);

        Assert.Equal(new[]
        {
            new TranslationTerm("Record", "归档", TermPartOfSpeech.Verb, 1),
            new TranslationTerm("record", "记录", TermPartOfSpeech.Noun, 2),
            new TranslationTerm("record", "录下", TermPartOfSpeech.Verb, 3),
            new TranslationTerm("sound", "声音", TermPartOfSpeech.Noun),
        }, result.Terms);
    }

    [Fact]
    public async Task LengthCutoffKeepsCompleteTranslationAndCompletePairs()
    {
        const string raw = """
            {"text":"小型模型","terms":[
              ["small","小型","adjective"],
              {"source":"model","target":"模
            """;
        using var handler = new TranslationHandler((raw, "length"));
        using var client = new HttpClient(handler);

        var result = await CreateService(client).TranslateTextAsync("small model", CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal("小型模型", result.ResultText);
        Assert.Equal(new TranslationTerm("small", "小型", TermPartOfSpeech.Adjective), Assert.Single(result.Terms));
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task LengthCutoffWithinTranslationRetriesWithoutPairs()
    {
        using var handler = new TranslationHandler(("{\"text\":\"设备", "length"), ("{\"text\":\"设备已启动\"}", "stop"));
        using var client = new HttpClient(handler);

        var result = await CreateService(client).TranslateTextAsync("The device started.", CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal("设备已启动", result.ResultText);
        Assert.Empty(result.Terms);
        using var json = JsonDocument.Parse(handler.Requests[1]);
        string prompt = json.RootElement.GetProperty("messages")[0].GetProperty("content").GetString()!;
        Assert.Contains("Translate to Chinese", prompt);
        Assert.DoesNotContain("\"terms\"", prompt);
    }

    private static TranslationService CreateService(
        HttpClient client, int timeoutSeconds = 15, bool termHighlightingEnabled = true,
        DeepSeekThinkingLevel thinkingLevel = DeepSeekThinkingLevel.ServerDefault,
        TermHighlightLevel highlightLevel = TermHighlightLevel.MiddleSchool) =>
        new(new AppSettings
        {
            BaseUrl = "https://example.invalid", ApiKey = "test-value", TimeoutSeconds = timeoutSeconds,
            TermHighlightingEnabled = termHighlightingEnabled,
            TermHighlightLevel = highlightLevel,
            ThinkingLevel = thinkingLevel,
        },
            new DeepSeekClient(client));

    private sealed class TranslationHandler(params (string Content, string FinishReason)[] replies) : HttpMessageHandler
    {
        public List<string> Requests { get; } = new();
        public HttpStatusCode StatusCode { get; init; } = HttpStatusCode.OK;
        public TimeSpan FirstResponseDelay { get; init; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
            if (Requests.Count == 1 && FirstResponseDelay != TimeSpan.Zero)
                await Task.Delay(FirstResponseDelay, cancellationToken);
            var (content, finishReason) = replies[Requests.Count - 1];
            return new HttpResponseMessage(StatusCode)
            {
                Content = new StringContent(JsonSerializer.Serialize(new
                {
                    choices = new[] { new { message = new { content }, finish_reason = finishReason } },
                })),
            };
        }
    }
}
