namespace ClipboardTranslator.Api;

public sealed class ApiException : Exception
{
    public int StatusCode { get; }
    public bool Retryable { get; }
    internal string FailureType { get; }
    internal string? ProviderCode { get; }

    public ApiException(string message, int statusCode, bool retryable = false)
        : this(message, statusCode, "http_error", retryable: retryable)
    {
    }

    internal ApiException(string message, int statusCode, string failureType, string? providerCode = null, bool retryable = false)
        : base(message)
    {
        StatusCode = statusCode;
        Retryable = retryable;
        FailureType = failureType;
        ProviderCode = providerCode;
    }
}
