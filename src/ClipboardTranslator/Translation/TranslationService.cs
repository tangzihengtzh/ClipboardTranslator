using System.Text.RegularExpressions;
using ClipboardTranslator.Api;
using ClipboardTranslator.Diagnostics;
using ClipboardTranslator.Settings;

namespace ClipboardTranslator.Translation;

public sealed class TranslationOutcome
{
    public bool Success { get; init; }
    public TranslationDirection? Direction { get; init; }
    public string? ResultText { get; init; }
    public IReadOnlyList<TranslationTerm> Terms { get; init; } = Array.Empty<TranslationTerm>();
    public string? ErrorMessage { get; init; }
    public bool Cancelled { get; init; }

    public static TranslationOutcome Ok(TranslationDirection direction, string text, IReadOnlyList<TranslationTerm> terms) => new()
    {
        Success = true,
        Direction = direction,
        ResultText = text,
        Terms = terms,
    };

    public static TranslationOutcome Fail(string errorMessage) => new()
    {
        ErrorMessage = errorMessage,
    };

    public static TranslationOutcome Cancel() => new()
    {
        Cancelled = true,
    };
}

/// <summary>
/// 串联翻译流程：校验 -> 判断语言 -> 生成提示词 -> 调用 API -> 解析结果。
/// 注意：剪贴板读取必须在 UI 线程（STA）完成，本服务只接收已读取的文本。
/// </summary>
public sealed class TranslationService
{
    private const int EnglishWordsPerTermPair = 4;

    private readonly AppSettings _settings;
    private readonly DeepSeekClient _client;
    private readonly DiagnosticLog? _log;

    public TranslationService(AppSettings settings, DeepSeekClient client)
        : this(settings, client, null)
    {
    }

    internal TranslationService(AppSettings settings, DeepSeekClient client, DiagnosticLog? log)
    {
        _settings = settings;
        _client = client;
        _log = log;
    }

    public async Task<TranslationOutcome> TranslateTextAsync(string sourceText, CancellationToken cancellationToken)
    {
        string source = sourceText.Trim();
        var requestLog = new RequestLog(_log, "translation",
            new LogDetails(TimeoutSeconds: RequestTimeoutSeconds, SourceCharacters: source.Length,
                IncludeTerms: _settings.TermHighlightingEnabled, ThinkingLevel: _settings.ThinkingLevel));

        TranslationOutcome Fail(DiagnosticFailure failure, string message, LogLevel level = LogLevel.Warning)
        {
            requestLog.Write("failed", level, failure);
            return TranslationOutcome.Fail(message);
        }

        if (source.Length == 0)
            return Fail(new("empty_source"), "剪贴板中没有可翻译的文本。");

        if (source.Length > _settings.MaxCharacters)
            return Fail(new("source_too_long"), $"剪贴板文本过长，当前限制为 {_settings.MaxCharacters} 个字符。");

        var direction = LanguageDetector.Detect(source, _settings.ChineseDetectionThreshold);
        if (direction is null)
            return Fail(new("unsupported_source"), "未检测到需要翻译的自然语言文本。");

        requestLog.Direction = direction;
        if (DeepSeekClient.ValidateConfiguration(_settings.BaseUrl, _settings.ApiKey, _settings.Model) is { } invalid)
            return Fail(new(invalid.Reason), invalid.Message);

        try
        {
            requestLog.Write("started");
            return await TranslateWithFallbackAsync(source, direction.Value, requestLog, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            requestLog.Write("cancelled");
            return TranslationOutcome.Cancel();
        }
        catch (OperationCanceledException ex)
        {
            return Fail(DiagnosticFailure.FromException(ex, "timeout"),
                $"翻译请求超时（{RequestTimeoutSeconds} 秒），请稍后重试或在设置中延长请求超时。");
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
            return Fail(DiagnosticFailure.FromException(ex), "发生未知错误，请查看日志。", LogLevel.Error);
        }
    }

    private int RequestTimeoutSeconds => Math.Clamp(_settings.TimeoutSeconds, 1, 120);

    private async Task<TranslationOutcome> TranslateWithFallbackAsync(
        string source, TranslationDirection direction, RequestLog requestLog, CancellationToken cancellationToken)
    {
        bool includeTerms = _settings.TermHighlightingEnabled;
        var highlightLevel = _settings.TermHighlightLevel;
        var request = new ChatCompletionRequest
        {
            Model = _settings.Model,
            ThinkingLevel = _settings.ThinkingLevel,
            Messages = TranslationPromptBuilder.BuildMessages(direction, source,
                includeTerms: includeTerms, highlightLevel: highlightLevel),
            Temperature = 0,
            ResponseFormat = new ResponseFormat { Type = "json_object" },
        };

        ChatCompletionReply? firstReply = null;
        DiagnosticFailure? failure = null;
        try
        {
            firstReply = await CallWithRetryAsync(request, requestLog, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (includeTerms && !cancellationToken.IsCancellationRequested)
        {
            // Richer responses can run out of time while generating the optional pairs.
            failure = DiagnosticFailure.FromException(ex, "timeout");
        }

        if (firstReply is { } first &&
            ParseReply(first, source, direction, includeTerms, highlightLevel, requestLog, out failure) is { } outcome)
            return outcome;

        bool retryWithTerms = includeTerms && firstReply is { Truncated: false };
        requestLog.IncludeTerms = retryWithTerms;
        requestLog.Write("retry", LogLevel.Warning, failure);
        request.Messages = TranslationPromptBuilder.BuildMessages(direction, source,
            strictJson: firstReply.HasValue, includeTerms: retryWithTerms, highlightLevel: highlightLevel);
        var retry = await CallWithRetryAsync(request, requestLog, cancellationToken).ConfigureAwait(false);
        if (ParseReply(retry, source, direction, retryWithTerms, highlightLevel, requestLog, out failure) is { } recovered)
            return recovered;

        requestLog.Write("failed", LogLevel.Warning, failure);
        return TranslationOutcome.Fail(retry.Truncated
            ? "翻译服务截断了译文。请缩短原文后重试。"
            : "翻译结果格式异常。");
    }

    private static TranslationOutcome? ParseReply(
        ChatCompletionReply reply, string source, TranslationDirection direction, bool includeTerms,
        TermHighlightLevel highlightLevel, RequestLog requestLog, out DiagnosticFailure? failure)
    {
        failure = null;
        if (!reply.HasMessage)
        {
            failure = new("invalid_api_response", reply.HttpStatus);
            return null;
        }
        if (!TranslationJsonParser.TryParse(reply.Content, out string? translated, out var terms, out string? parseFailure,
            reply.Truncated, includeTerms) ||
            string.IsNullOrWhiteSpace(translated))
        {
            failure = new(reply.Truncated ? "truncated_output" : parseFailure ?? "empty_translation", reply.HttpStatus);
            return null;
        }
        string result = translated.Trim();
        if (terms.Count > 0)
            terms = TranslationTerm.Validate(terms, source, result);

        if (highlightLevel != TermHighlightLevel.AllAligned && terms.Count > 1)
        {
            string englishText = direction == TranslationDirection.ChineseToEnglish ? result : source;
            int wordCount = Regex.Count(englishText, @"[\p{L}\p{Nd}]+(?:['’-][\p{L}\p{Nd}]+)*");
            int maxPairs = Math.Max(1, (wordCount + EnglishWordsPerTermPair - 1) / EnglishWordsPerTermPair);
            if (terms.Count > maxPairs)
                terms = terms.Take(maxPairs).ToArray();
        }

        if (reply.Truncated)
            requestLog.Write("recovered_truncated_output", LogLevel.Warning, httpStatus: reply.HttpStatus);
        requestLog.Write("succeeded", httpStatus: reply.HttpStatus, termCount: terms.Count);
        return TranslationOutcome.Ok(direction, result, terms);
    }

    private async Task<ChatCompletionReply> CallWithRetryAsync(
        ChatCompletionRequest request, RequestLog requestLog, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(RequestTimeoutSeconds));
        try
        {
            requestLog.CountAttempt();
            return await _client.SendRequestAsync(_settings.BaseUrl, _settings.ApiKey!, request, timeout.Token)
                .ConfigureAwait(false);
        }
        catch (ApiException ex) when (ex.Retryable && !timeout.IsCancellationRequested)
        {
            // HTTP 5xx 自动重试一次
            requestLog.Write("retry", LogLevel.Warning, DiagnosticFailure.FromException(ex));
            requestLog.CountAttempt();
            return await _client.SendRequestAsync(_settings.BaseUrl, _settings.ApiKey!, request, timeout.Token)
                .ConfigureAwait(false);
        }
    }
}
