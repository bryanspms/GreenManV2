using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using GreenMan.Core.Models;
using GreenMan.Core.Interfaces;

namespace GreenMan.Core.AI;

/// <summary>
/// ILlmProvider for any OpenAI-compatible HTTP server (OpenAI, OpenRouter,
/// Gemini OpenAI-compat endpoint, or a local llama-server). Uses
/// POST /v1/chat/completions with optional tool-calling support.
/// </summary>
public sealed class OpenAICompatibleProvider : ILlmProvider
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly HttpClient _http;
    private readonly string? _apiKey;
    private readonly bool _ownsHttp;
    private readonly ProviderKind _kind;

    public ProviderKind Kind => _kind;

    /// <summary>Creates a provider for a cloud OpenAI-compatible API (no auth by default).</summary>
    public OpenAICompatibleProvider(
        Uri baseAddress,
        string? apiKey = null,
        ProviderKind kind = ProviderKind.Cloud)
        : this(baseAddress, apiKey, sharedHttpClient: false, kind)
    {
    }

    internal OpenAICompatibleProvider(Uri baseAddress, string? apiKey, bool sharedHttpClient, ProviderKind kind)
    {
        ArgumentNullException.ThrowIfNull(baseAddress);
        _kind = kind;
        _apiKey = string.IsNullOrWhiteSpace(apiKey) ? null : apiKey;
        _http = sharedHttpClient ? SharedHttp : new HttpClient { BaseAddress = baseAddress };
        _ownsHttp = !sharedHttpClient;
        if (_apiKey is not null)
        {
            _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);
        }
    }

    private static readonly HttpClient SharedHttp = new() { Timeout = Timeout.InfiniteTimeSpan };

    public async Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken cancellationToken = default)
    {
        using var response = await _http.GetAsync("v1/models", cancellationToken).ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);

        var payload = await response.Content.ReadFromJsonAsync<ModelListResponse>(JsonOptions, cancellationToken)
            .ConfigureAwait(false);

        return payload?.Data?.Select(m => m.Id).ToArray() ?? [];
    }

    public async Task<ChatResponseMetrics> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var stopwatch = Stopwatch.GetTimestamp();
        using var response = await SendChatAsync(request, tools: null, cancellationToken).ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);

        var payload = await response.Content.ReadFromJsonAsync<ChatCompletionResponse>(JsonOptions, cancellationToken)
            .ConfigureAwait(false);
        var elapsed = Stopwatch.GetElapsedTime(stopwatch);

        var choice = payload?.Choices?.FirstOrDefault();
        return new ChatResponseMetrics(
            elapsed,
            TimeSpan.Zero, // TimeToFirstToken is not implemented for OpenAI-compatible providers
            payload?.Usage?.PromptTokens ?? 0,
            payload?.Usage?.CompletionTokens ?? 0,
            Kind,
            payload?.Model ?? request.Model,
            choice?.Message?.Content ?? string.Empty
        );
    }

    /// <summary>
    /// Sends a chat completion with tool-calling support. Inspect the returned
    /// <see cref="ToolCallCompletion.ToolCalls"/> and invoke the named tools,
    /// then send the results back as <c>tool</c> role messages.
    /// </summary>
    public async Task<ToolCallCompletion> CompleteWithToolsAsync(
        LlmRequest request,
        IReadOnlyList<ToolSpec>? tools = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var stopwatch = Stopwatch.GetTimestamp();
        using var response = await SendChatAsync(request, tools, cancellationToken).ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);

        var payload = await response.Content.ReadFromJsonAsync<ChatCompletionResponse>(JsonOptions, cancellationToken)
            .ConfigureAwait(false);
        var elapsed = Stopwatch.GetElapsedTime(stopwatch);

        var choice = payload?.Choices?.FirstOrDefault();
        var toolCalls = choice?.Message?.ToolCalls?
            .Select(tc => new ToolCall(tc.Id ?? string.Empty, tc.Function?.Name ?? string.Empty, tc.Function?.Arguments ?? "{}"))
            .ToArray() ?? [];

        return new ToolCallCompletion(choice?.Message?.Content, toolCalls, payload?.Model ?? request.Model, elapsed);
    }

    private Task<HttpResponseMessage> SendChatAsync(LlmRequest request, IReadOnlyList<ToolSpec>? tools, CancellationToken cancellationToken)
    {
        var body = new ChatCompletionRequest
        {
            Model = request.Model,
            Messages = request.Messages.Select(m => new ChatCompletionMessage(m.Role, m.Content)).ToList(),
            Tools = tools is { Count: > 0 }
                ? tools.Select(t => new ChatCompletionTool(t)).ToList()
                : null,
        };

        return _http.PostAsJsonAsync("v1/chat/completions", body, JsonOptions, cancellationToken);
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        // Surface the provider's JSON error body ({"error": {...}} or {"error": "..."}) when available.
        string detail = string.Empty;
        try
        {
            detail = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException)
        {
            // Fall back to the status line below.
        }

        throw new HttpRequestException(
            detail.Length > 0 ? detail : response.ReasonPhrase,
            inner: null,
            statusCode: response.StatusCode);
    }

    // ---- Wire format (OpenAI chat completions) ----

    private sealed record ModelListResponse(
        [property: JsonPropertyName("data")] IReadOnlyList<ModelEntry>? Data);

    private sealed record ModelEntry(
        [property: JsonPropertyName("id")] string Id);

    private sealed class ChatCompletionRequest
    {
        [JsonPropertyName("model")] public required string Model { get; init; }
        [JsonPropertyName("messages")] public required List<ChatCompletionMessage> Messages { get; init; }
        [JsonPropertyName("tools")] public List<ChatCompletionTool>? Tools { get; init; }
    }

    private sealed record ChatCompletionMessage(
        [property: JsonPropertyName("role")] string Role,
        [property: JsonPropertyName("content")] string? Content);

    private sealed record ChatCompletionTool(
        [property: JsonPropertyName("type")] string Type,
        [property: JsonPropertyName("function")] ToolFunctionSpec Function)
    {
        public ChatCompletionTool(ToolSpec spec)
            : this("function", new ToolFunctionSpec(spec.Name, spec.Description, spec.ParametersJsonSchema))
        {
        }
    }

    private sealed record ToolFunctionSpec(
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("description")] string Description,
        [property: JsonPropertyName("parameters")] JsonElement Parameters)
    {
        public ToolFunctionSpec(string name, string description, string parametersJsonSchema)
            : this(name, description, ParseSchema(parametersJsonSchema))
        {
        }

        private static JsonElement ParseSchema(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return JsonDocument.Parse("{}").RootElement.Clone();
            }
            return JsonDocument.Parse(json).RootElement.Clone();
        }
    }

    private sealed record ChatCompletionResponse(
        [property: JsonPropertyName("model")] string? Model,
        [property: JsonPropertyName("choices")] IReadOnlyList<ChatCompletionChoice>? Choices,
        [property: JsonPropertyName("usage")] ChatUsage? Usage);

    private sealed record ChatUsage(
        [property: JsonPropertyName("prompt_tokens")] int? PromptTokens,
        [property: JsonPropertyName("completion_tokens")] int? CompletionTokens);

    private sealed record ChatCompletionChoice(
        [property: JsonPropertyName("message")] AssistantMessage? Message);

    private sealed record AssistantMessage(
        [property: JsonPropertyName("content")] string? Content,
        [property: JsonPropertyName("tool_calls")] IReadOnlyList<ToolCallWire>? ToolCalls);

    private sealed record ToolCallWire(
        [property: JsonPropertyName("id")] string? Id,
        [property: JsonPropertyName("function")] FunctionCallWire? Function);

    private sealed record FunctionCallWire(
        [property: JsonPropertyName("name")] string? Name,
        [property: JsonPropertyName("arguments")] string? Arguments);
}