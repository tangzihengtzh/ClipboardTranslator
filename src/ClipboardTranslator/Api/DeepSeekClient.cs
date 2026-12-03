using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace ClipboardTranslator.Api;

internal readonly record struct ChatCompletionReply(string Content, bool Truncated, int HttpStatus, bool HasMessage);

public sealed class DeepSeekClient
{
    private readonly HttpClient _httpClient;

    public DeepSeekClient(HttpClient httpClient)
    {
        _httpClient = httpClient;
    }

    /// <summary>
    /// 调用 OpenAI Chat Completions 兼容接口，返回模型消息内容及其长度截断状态。
    /// </summary>
    public async Task<(string Content, bool Truncated)> SendChatAsync(
        string baseUrl,
        string apiKey,
        ChatCompletionRequest request,
        CancellationToken cancellationToken)
    {
        var reply = await SendRequestAsync(baseUrl, apiKey, request, cancellationToken).ConfigureAwait(false);
        return (reply.Content, reply.Truncated);
    }

    internal async Task<ChatCompletionReply> SendRequestAsync(
        string baseUrl, string apiKey, ChatCompletionRequest request, CancellationToken cancellationToken)
    {
        var endpoint = baseUrl.TrimEnd('/') + "/chat/completions";
        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, endpoint);
        httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        httpRequest.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        var json = JsonSerializer.Serialize(request);
        httpRequest.Content = new StringContent(json, Encoding.UTF8, "application/json");

        using var response = await _httpClient.SendAsync(httpRequest, HttpCompletionOption.ResponseContentRead, cancellationToken)
            .ConfigureAwait(false);

        string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

        int status = (int)response.StatusCode;
        if (!response.IsSuccessStatusCode)
            throw CreateHttpException(status, body);

        ChatCompletionResponse? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize<ChatCompletionResponse>(body);
        }
        catch (JsonException)
        {
            throw new ApiException("翻译服务的响应格式异常。", status, "invalid_api_response");
        }

        var choice = parsed?.Choices?.FirstOrDefault();
        return new(choice?.Message?.Content ?? string.Empty, choice?.FinishReason == "length",
            status, HasMessage: choice?.Message is not null);
    }

    internal static (string Reason, string Message)? ValidateConfiguration(string baseUrl, string? apiKey, string model)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            return ("missing_api_key", "请先配置 DeepSeek API Key。");
        if (string.IsNullOrWhiteSpace(model))
            return ("missing_model", "请先配置模型名称。");
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var endpoint) ||
            (endpoint.Scheme != Uri.UriSchemeHttp && endpoint.Scheme != Uri.UriSchemeHttps))
            return ("invalid_base_url", "LLM 服务地址无效，请检查 Base URL。");
        return null;
    }

    internal static string NetworkErrorMessage(HttpRequestError error) => error switch
    {
        HttpRequestError.NameResolutionError => "无法解析翻译服务域名，请检查网络和 Base URL。",
        HttpRequestError.SecureConnectionError => "无法建立安全连接，请检查翻译服务地址和网络。",
        HttpRequestError.ProxyTunnelError => "代理连接失败，请检查系统代理。",
        HttpRequestError.ResponseEnded => "翻译服务提前断开连接，请重试。",
        _ => "无法连接翻译服务，请检查网络和 Base URL。",
    };

    private static ApiException CreateHttpException(int status, string body)
    {
        var (reason, message) = status switch
        {
            400 or 422 => ("invalid_request", "请求参数错误，请检查模型和服务地址。"),
            401 => ("authentication_failed", "API Key 无效，请检查设置。"),
            402 => ("insufficient_balance", "API 账户余额不足。"),
            403 => ("forbidden", "API 请求被拒绝（403）。"),
            404 => ("not_found", "API 地址或模型不存在。"),
            429 => ("rate_limited", "请求过于频繁，请稍后重试。"),
            >= 500 => ("server_error", "翻译服务暂时不可用（5xx）。"),
            _ => ("http_error", $"翻译服务返回错误（HTTP {status}）。"),
        };
        return new ApiException(message, status, reason, ReadProviderCode(body), retryable: status >= 500);
    }

    private static string? ReadProviderCode(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object)
                return ReadKnownCode(error, "code") ?? ReadKnownCode(error, "type");
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            // An HTML or malformed error body still has a useful HTTP status.
        }
        return null;
    }

    private static string? ReadKnownCode(JsonElement error, string property)
    {
        if (!error.TryGetProperty(property, out var field) || field.ValueKind != JsonValueKind.String)
            return null;

        // Log only recognized provider codes, since response text can echo user input or credentials.
        string? code = field.GetString();
        return code is "invalid_api_key" or "authentication_error" or "invalid_request_error" or "model_not_found" or
            "insufficient_quota" or "insufficient_balance" or "permission_denied" or "rate_limit_exceeded" or
            "rate_limit_error" or "server_error" ? code : null;
    }
}
