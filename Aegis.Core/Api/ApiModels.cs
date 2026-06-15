using System.Text.Json;
using System.Text.Json.Serialization;

namespace Aegis.Core.Api;

public sealed class ApiResponse
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("model")] public string Model { get; set; } = "";
    [JsonPropertyName("stop_reason")] public string? StopReason { get; set; }

    // Content blocks are kept as raw JsonElements so they can be echoed back
    // verbatim in the assistant turn — required for tool_use round-trips.
    [JsonPropertyName("content")] public List<JsonElement> Content { get; set; } = [];

    [JsonPropertyName("usage")] public ApiUsage Usage { get; set; } = new();
}

public sealed class ApiUsage
{
    [JsonPropertyName("input_tokens")] public long InputTokens { get; set; }
    [JsonPropertyName("output_tokens")] public long OutputTokens { get; set; }
    [JsonPropertyName("cache_creation_input_tokens")] public long CacheCreationInputTokens { get; set; }
    [JsonPropertyName("cache_read_input_tokens")] public long CacheReadInputTokens { get; set; }
}

public sealed class AnthropicApiException(int statusCode, string message)
    : Exception($"API {statusCode}: {message}")
{
    public int StatusCode { get; } = statusCode;
}
