using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MobileBill.Application.Assistant;

namespace MobileBill.Infrastructure.Assistant;

// Settings come from configuration ("OpenRouter" section). The API key belongs in user secrets, the git-ignored
// appsettings.Development.json or the OpenRouter__ApiKey environment variable, never in a committed file.
public sealed class OpenRouterOptions
{
    public const string SectionName = "OpenRouter";
    public string BaseUrl { get; set; } = "https://openrouter.ai/api/v1/";
    public string? ApiKey { get; set; }
    // Free models come and go on OpenRouter; when one is withdrawn the assistant reports it, and these settings
    // (or OpenRouter__Model / OpenRouter__FallbackModel) are changed to models listed with tool support.
    public string Model { get; set; } = "nvidia/nemotron-3.5-super-vl:free";
    // Used by OpenRouter when the main model is busy, rate limited or unavailable; from another provider so both are
    // unlikely to fail together. Empty for none.
    public string? FallbackModel { get; set; } = "baidu/ernie-5.5-flash-preview:free";
    public int MaxTokens { get; set; } = 1500;
    public int TimeoutSeconds { get; set; } = 90;
}

// OpenRouter's OpenAI-compatible chat completions endpoint, with tool calling.
public sealed class OpenRouterChatModelClient(HttpClient http, IOptions<OpenRouterOptions> options, ILogger<OpenRouterChatModelClient> logger) : IChatModelClient
{
    private readonly OpenRouterOptions settings = options.Value;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(settings.ApiKey);

    public async Task<ChatModelResult> CompleteAsync(IReadOnlyList<ChatModelMessage> messages, IReadOnlyList<ChatToolDefinition> tools, CancellationToken cancellationToken)
    {
        if (!IsConfigured) throw new AssistantUnavailableException("The assistant is not set up yet. Ask an administrator to add the OpenRouter API key.");

        try
        {
            return await SendAsync(BuildBody(messages, tools, withFallback: true), cancellationToken);
        }
        catch (WithdrawnModelException withdrawn) when (withdrawn.ModelId is { } id && string.Equals(id, settings.FallbackModel?.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            // OpenRouter rejects the whole request when any listed model has been withdrawn. A withdrawn fallback should not
            // stop the assistant, so ask the main model alone.
            logger.LogWarning("The OpenRouter fallback model {Model} is no longer offered; asking the main model only. Change OpenRouter:FallbackModel.", id);
            return await SendAsync(BuildBody(messages, tools, withFallback: false), cancellationToken);
        }
        catch (WithdrawnModelException withdrawn)
        {
            logger.LogWarning("The OpenRouter model {Model} is no longer offered. Change OpenRouter:Model.", withdrawn.ModelId ?? "(unknown)");
            throw new AssistantUnavailableException(ModelWithdrawnMessage);
        }
    }

    private const string ModelWithdrawnMessage = "The AI model set for the assistant is no longer offered. Ask an administrator to choose another free model in the OpenRouter settings.";

    private async Task<ChatModelResult> SendAsync(Dictionary<string, object?> body, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(new Uri(settings.BaseUrl), "chat/completions"))
        {
            Content = JsonContent.Create(body),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiKey);
        request.Headers.Add("X-Title", "Mobile Bill Management");

        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, cancellationToken);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(exception, "OpenRouter could not be reached.");
            throw new AssistantUnavailableException("The assistant could not reach the AI service. Try again shortly.");
        }

        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(cancellationToken);
            JsonDocument? document;
            try { document = JsonDocument.Parse(text); }
            catch (JsonException) { document = null; }
            using var _ = document;
            var error = document?.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("error", out var found) ? found : (JsonElement?)null;
            if (error is { } withdrawnError && WithdrawnModelId(withdrawnError) is { } withdrawn) throw new WithdrawnModelException(withdrawn.Length == 0 ? null : withdrawn);
            if (!response.IsSuccessStatusCode) throw Failure(response.StatusCode, error);
            if (document is null) throw Failure(HttpStatusCode.BadGateway, null);
            // OpenRouter can report a provider error inside a 200 response.
            if (error is { } providerError) throw Failure(StatusOf(providerError), providerError);
            return Parse(document.RootElement);
        }
    }

    private Dictionary<string, object?> BuildBody(IReadOnlyList<ChatModelMessage> messages, IReadOnlyList<ChatToolDefinition> tools, bool withFallback)
    {
        var body = new Dictionary<string, object?>
        {
            ["messages"] = messages.Select(ToJson).ToList(),
            ["temperature"] = 0.2,
            ["max_tokens"] = settings.MaxTokens,
            // Reasoning models return their thinking as well; only the answer is wanted.
            ["reasoning"] = new { exclude = true },
        };
        // With a fallback, OpenRouter tries the models in order.
        if (!withFallback || string.IsNullOrWhiteSpace(settings.FallbackModel)) body["model"] = settings.Model.Trim();
        else body["models"] = new[] { settings.Model.Trim(), settings.FallbackModel.Trim() };
        if (tools.Count > 0)
            body["tools"] = tools.Select(tool => new { type = "function", function = new { name = tool.Name, description = tool.Description, parameters = tool.Parameters } }).ToList();
        return body;
    }

    private static Dictionary<string, object?> ToJson(ChatModelMessage message)
    {
        var json = new Dictionary<string, object?> { ["role"] = message.Role, ["content"] = message.Content ?? string.Empty };
        if (message.ToolCalls is { Count: > 0 } calls)
            json["tool_calls"] = calls.Select(call => new { id = call.Id, type = "function", function = new { name = call.Name, arguments = call.ArgumentsJson } }).ToList();
        if (message.ToolCallId is not null) json["tool_call_id"] = message.ToolCallId;
        return json;
    }

    private static ChatModelResult Parse(JsonElement root)
    {
        if (!root.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0)
            throw new AssistantUnavailableException("The AI service returned an empty answer. Try again.");
        var message = choices[0].GetProperty("message");
        var content = message.TryGetProperty("content", out var contentElement) && contentElement.ValueKind == JsonValueKind.String ? contentElement.GetString() : null;
        var calls = new List<ChatToolCall>();
        if (message.TryGetProperty("tool_calls", out var toolCalls) && toolCalls.ValueKind == JsonValueKind.Array)
        {
            foreach (var call in toolCalls.EnumerateArray())
            {
                var function = call.GetProperty("function");
                var arguments = function.TryGetProperty("arguments", out var argumentsElement)
                    ? argumentsElement.ValueKind == JsonValueKind.String ? argumentsElement.GetString() : argumentsElement.GetRawText()
                    : null;
                calls.Add(new ChatToolCall(
                    call.TryGetProperty("id", out var id) ? id.GetString() ?? Guid.NewGuid().ToString("N") : Guid.NewGuid().ToString("N"),
                    function.GetProperty("name").GetString() ?? string.Empty,
                    string.IsNullOrWhiteSpace(arguments) ? "{}" : arguments));
            }
        }
        return new ChatModelResult(content, calls);
    }

    // OpenRouter answers 400 "<model> is not a valid model ID" for a model it no longer offers. Returns the model ID
    // ("" when it cannot be read), or null for any other error.
    private static string? WithdrawnModelId(JsonElement error)
    {
        if (error.ValueKind != JsonValueKind.Object || !error.TryGetProperty("message", out var messageElement) || messageElement.ValueKind != JsonValueKind.String) return null;
        var message = messageElement.GetString() ?? string.Empty;
        const string Marker = " is not a valid model ID";
        var at = message.IndexOf(Marker, StringComparison.OrdinalIgnoreCase);
        if (at < 0) return null;
        var id = message[..at].Trim();
        return id.Contains(' ') ? string.Empty : id;
    }

    private sealed class WithdrawnModelException(string? modelId) : Exception
    {
        public string? ModelId { get; } = modelId;
    }

    private static HttpStatusCode StatusOf(JsonElement error) =>
        error.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.Number ? (HttpStatusCode)code.GetInt32() : HttpStatusCode.BadGateway;

    private AssistantUnavailableException Failure(HttpStatusCode status, JsonElement? error)
    {
        // The whole response body can echo the request, so only the status and OpenRouter's short error message are logged.
        var reason = error is { ValueKind: JsonValueKind.Object } found && found.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.String
            ? message.GetString() ?? string.Empty : string.Empty;
        if (reason.Length > 300) reason = reason[..300];
        logger.LogWarning("OpenRouter returned {Status}: {Reason}", (int)status, reason.Length == 0 ? "(no message)" : reason);
        return new AssistantUnavailableException(status switch
        {
            HttpStatusCode.TooManyRequests => "The free AI model is busy or today's free limit has been used. Try again in a minute.",
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "The assistant's OpenRouter API key was not accepted. Ask an administrator to check it.",
            HttpStatusCode.PaymentRequired => "The OpenRouter account has run out of credit for this model.",
            HttpStatusCode.NotFound => ModelWithdrawnMessage,
            _ => "The AI service could not answer just now. Try again shortly.",
        });
    }
}
