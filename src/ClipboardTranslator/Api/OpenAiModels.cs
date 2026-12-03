using System.Text.Json.Serialization;

namespace ClipboardTranslator.Api;

public enum DeepSeekThinkingLevel
{
    ServerDefault = 0,
    Disabled = 1,
    Low = 2,
    High = 3,
    Max = 4,
}

public sealed class ChatMessage
{
    [JsonPropertyName("role")]
    public string Role { get; set; } = string.Empty;

    [JsonPropertyName("content")]
    public string Content { get; set; } = string.Empty;
}

public sealed class ChatCompletionRequest
{
    [JsonPropertyName("model")]
    public string Model { get; set; } = string.Empty;

    [JsonPropertyName("messages")]
    public List<ChatMessage> Messages { get; set; } = new();

    [JsonPropertyName("temperature")]
    public double Temperature { get; set; } = 0;

    [JsonPropertyName("response_format")]
    public ResponseFormat? ResponseFormat { get; set; }

    [JsonIgnore]
    public DeepSeekThinkingLevel ThinkingLevel { get; init; }

    [JsonPropertyName("thinking")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ThinkingOptions? Thinking
    {
        get
        {
            if (ThinkingLevel == DeepSeekThinkingLevel.Disabled)
                return new("disabled");

            return ReasoningEffort is null ? null : new("enabled");
        }
    }

    [JsonPropertyName("reasoning_effort")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ReasoningEffort => ThinkingLevel switch
    {
        DeepSeekThinkingLevel.Low => "low",
        DeepSeekThinkingLevel.High => "high",
        DeepSeekThinkingLevel.Max => "max",
        _ => null,
    };
}

public sealed record ThinkingOptions([property: JsonPropertyName("type")] string Type);

public sealed class ResponseFormat
{
    [JsonPropertyName("type")]
    public string Type { get; set; } = "json_object";
}

public sealed class ChatCompletionResponse
{
    [JsonPropertyName("choices")]
    public List<Choice>? Choices { get; set; }
}

public sealed class Choice
{
    [JsonPropertyName("message")]
    public ChatMessage? Message { get; set; }

    [JsonPropertyName("finish_reason")]
    public string? FinishReason { get; set; }
}
