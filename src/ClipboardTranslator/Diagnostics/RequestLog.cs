using System.Diagnostics;
using System.Net.Sockets;
using ClipboardTranslator.Api;
using ClipboardTranslator.Translation;

namespace ClipboardTranslator.Diagnostics;

// Log fields contain diagnostic metadata. Request data, response text and exception messages stay out of the log.
internal sealed record LogDetails(
    Guid? RequestId = null,
    long? DurationMs = null,
    int? AttemptCount = null,
    int? TimeoutSeconds = null,
    int? HttpStatus = null,
    int? SourceCharacters = null,
    TranslationDirection? Direction = null,
    bool? IncludeTerms = null,
    DeepSeekThinkingLevel? ThinkingLevel = null,
    int? TermCount = null,
    string? AppVersion = null,
    DiagnosticFailure? Failure = null);

internal sealed record DiagnosticFailure(
    string Reason,
    int? HttpStatus = null,
    string? ProviderCode = null,
    HttpRequestError? NetworkError = null,
    SocketError? SocketError = null,
    string? ExceptionType = null,
    int? HResult = null)
{
    public static DiagnosticFailure FromException(Exception exception, string reason = "unexpected_error")
    {
        string type = exception.GetType().Name;
        if (exception is ApiException api)
        {
            return new(api.FailureType, api.StatusCode, api.ProviderCode,
                ExceptionType: type, HResult: exception.HResult);
        }

        if (exception is HttpRequestException http)
        {
            return new("network_error", http.StatusCode is { } status ? (int)status : null,
                NetworkError: http.HttpRequestError, SocketError: (http.InnerException as SocketException)?.SocketErrorCode,
                ExceptionType: type, HResult: exception.HResult);
        }

        return new(reason, ExceptionType: type, HResult: exception.HResult);
    }
}

internal sealed class RequestLog(DiagnosticLog? log, string name, LogDetails context)
{
    private readonly Guid _requestId = Guid.NewGuid();
    private readonly long _started = Stopwatch.GetTimestamp();
    private int _attemptCount;

    public TranslationDirection? Direction { get; set; }
    public bool? IncludeTerms { get; set; }

    public void CountAttempt() => _attemptCount++;

    public void Write(string eventName, LogLevel level = LogLevel.Information, DiagnosticFailure? failure = null,
        int? httpStatus = null, int? termCount = null)
    {
        log?.Write($"{name}.{eventName}", level, context with
        {
            RequestId = _requestId,
            DurationMs = (long)Stopwatch.GetElapsedTime(_started).TotalMilliseconds,
            AttemptCount = _attemptCount,
            HttpStatus = httpStatus,
            Direction = Direction,
            IncludeTerms = IncludeTerms ?? context.IncludeTerms,
            TermCount = termCount,
            Failure = failure,
        });
    }
}
