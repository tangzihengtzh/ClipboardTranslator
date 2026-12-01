using System.Net;
using System.Text.Json;
using ClipboardTranslator.Api;
using ClipboardTranslator.Settings;
using ClipboardTranslator.Translation;

namespace ClipboardTranslator.Tests;

public class TranslationServiceTests
{
    [Fact]
    public async Task FormatRetryKeepsDirectionAndUnknownTermRules()
    {
        using var handler = new TranslationHandler();
        using var client = new HttpClient(handler);
        var settings = new AppSettings { BaseUrl = "https://example.invalid", ApiKey = "test-value" };
        var service = new TranslationService(settings, new DeepSeekClient(client));

        var result = await service.TranslateTextAsync("scrollnesia", CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal("可能指：刷屏后忘了刚看过什么", result.ResultText);
        Assert.Equal(new TranslationTerm("scrollnesia", "刷屏后忘了刚看过什么"), Assert.Single(result.Terms));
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

    private sealed class TranslationHandler : HttpMessageHandler
    {
        public List<string> Requests { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
            string content = Requests.Count == 1
                ? "not valid JSON"
                : """
                  {"text":"可能指：刷屏后忘了刚看过什么","terms":[null,
                   {"source":"scroll","target":"刷屏"},
                   {"source":"scrollnesia","target":"不存在的译文"},
                   {"source":"scrollnesia","target":"刷屏后忘了刚看过什么"},
                   {"source":"scrollnesia","target":"刷屏后忘了刚看过什么"}]}
                  """;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new
                {
                    choices = new[] { new { message = new { content } } },
                })),
            };
        }
    }
}
