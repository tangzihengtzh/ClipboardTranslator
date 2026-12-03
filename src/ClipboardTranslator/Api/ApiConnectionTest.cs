using ClipboardTranslator.Diagnostics;
using ClipboardTranslator.Settings;

namespace ClipboardTranslator.Api;

internal static class ApiConnectionTest
{
    public static async Task<(bool Success, string Message)> RunAsync(
        AppSettings settings, DeepSeekClient client, DiagnosticLog log)
    {
        int timeoutSeconds = Math.Clamp(settings.TimeoutSeconds, 1, 120);
        var requestLog = new RequestLog(log, "connection_test",
            new LogDetails(TimeoutSeconds: timeoutSeconds, ThinkingLevel: settings.ThinkingLevel));
        requestLog.Write("started");

        (bool, string) Fail(DiagnosticFailure failure, string message, LogLevel level = LogLevel.Warning)
        {
            requestLog.Write("failed", level, failure);
            return (false, message);
        }

        if (DeepSeekClient.ValidateConfiguration(settings.BaseUrl, settings.ApiKey, settings.Model) is { } invalid)
            return Fail(new(invalid.Reason), invalid.Message);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
        try
        {
            var request = new ChatCompletionRequest
            {
                Model = settings.Model,
                ThinkingLevel = settings.ThinkingLevel,
                Messages = [new ChatMessage { Role = "user", Content = "请回复 OK" }],
            };

            requestLog.CountAttempt();
            var reply = await client.SendRequestAsync(settings.BaseUrl, settings.ApiKey!, request, timeout.Token)
                .ConfigureAwait(false);
            if (!reply.HasMessage)
                return Fail(new("invalid_api_response", reply.HttpStatus), $"HTTP {reply.HttpStatus} 未返回模型消息。");
            if (string.IsNullOrWhiteSpace(reply.Content))
            {
                string reason = reply.Truncated ? "truncated_output" : "empty_model_output";
                return Fail(new(reason, reply.HttpStatus), $"HTTP {reply.HttpStatus} 返回的模型回复为空。");
            }

            requestLog.Write("succeeded", httpStatus: reply.HttpStatus);
            return (true, "连接成功");
        }
        catch (OperationCanceledException ex)
        {
            return Fail(DiagnosticFailure.FromException(ex, "timeout"), $"请求超时（{timeoutSeconds} 秒）。");
        }
        catch (ApiException ex)
        {
            return Fail(DiagnosticFailure.FromException(ex), ex.Message);
        }
        catch (HttpRequestException ex)
        {
            return Fail(DiagnosticFailure.FromException(ex), DeepSeekClient.NetworkErrorMessage(ex.HttpRequestError));
        }
        catch (Exception ex)
        {
            return Fail(DiagnosticFailure.FromException(ex), "连接失败，请查看日志。", LogLevel.Error);
        }
    }
}
