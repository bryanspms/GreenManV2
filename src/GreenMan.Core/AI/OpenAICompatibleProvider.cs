using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text;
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
            choice?.Message?.Content ?? string.Empty,
            EstimateTokenRate(payload?.Usage?.CompletionTokens, elapsed),
            IsTokenRateEstimated: true
        );
    }

    public async Task<ChatResponseMetrics> CompleteStreamingAsync(
        LlmRequest request, Func<ChatStreamUpdate, Task> onUpdate, CancellationToken cancellationToken = default) =>
        (await StreamCoreAsync(request, null, onUpdate, cancellationToken).ConfigureAwait(false)).Metrics;

    public async Task<ToolCallCompletion> CompleteWithToolsStreamingAsync(
        LlmRequest request, IReadOnlyList<ToolSpec> tools, Func<ChatStreamUpdate, Task> onUpdate,
        CancellationToken cancellationToken = default)
    {
        var result = await StreamCoreAsync(request, tools, onUpdate, cancellationToken).ConfigureAwait(false);
        return new ToolCallCompletion(result.Metrics.Content, result.Calls, result.Metrics.ModelName,
            result.Metrics.ElapsedTime, result.Thinking, result.Metrics.TokensPerSecond, result.Metrics.IsTokenRateEstimated);
    }

    private async Task<(ChatResponseMetrics Metrics, IReadOnlyList<ToolCall> Calls, string Thinking)> StreamCoreAsync(
        LlmRequest request, IReadOnlyList<ToolSpec>? tools, Func<ChatStreamUpdate, Task> onUpdate, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(onUpdate);
        var started = Stopwatch.GetTimestamp();
        var body = CreateChatRequest(request, tools);
        body.Stream = true;
        body.StreamOptions = new StreamOptions(true);
        async Task<HttpResponseMessage> SendAsync()
        {
            using var httpRequest = new HttpRequestMessage(HttpMethod.Post, "v1/chat/completions")
            {
                Content = JsonContent.Create(body, options: JsonOptions)
            };
            return await _http.SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        }

        using var initialResponse = await SendAsync().ConfigureAwait(false);
        HttpResponseMessage? retryResponse = null;
        if (initialResponse.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity)
        {
            var detail = await initialResponse.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (detail.Contains("stream_options", StringComparison.OrdinalIgnoreCase))
            {
                body.StreamOptions = null;
                retryResponse = await SendAsync().ConfigureAwait(false);
            }
        }
        using var disposableRetry = retryResponse;
        var response = retryResponse ?? initialResponse;
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var reader = new StreamReader(stream);
        var content = new StringBuilder();
        var thinking = new StringBuilder();
        var toolCalls = new SortedDictionary<int, ToolStreamBuilder>();
        var data = new StringBuilder();
        TimeSpan? firstToken = null;
        int? promptTokens = null, completionTokens = null;
        string? model = null;
        var completed = false;

        async Task ProcessEventAsync()
        {
            if (data.Length == 0) return;
            var value = data.ToString();
            data.Clear();
            if (value == "[DONE]")
            {
                completed = true;
                return;
            }
            using var json = JsonDocument.Parse(value);
            var root = json.RootElement;
            if (root.TryGetProperty("error", out var error))
                throw new HttpRequestException($"Provider stream error: {error}");
            if (root.TryGetProperty("model", out var modelProperty) && modelProperty.ValueKind == JsonValueKind.String)
                model = modelProperty.GetString();
            if (root.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
            {
                if (usage.TryGetProperty("prompt_tokens", out var prompt) && prompt.ValueKind == JsonValueKind.Number && prompt.TryGetInt32(out var p)) promptTokens = p;
                if (usage.TryGetProperty("completion_tokens", out var completion) && completion.ValueKind == JsonValueKind.Number && completion.TryGetInt32(out var c)) completionTokens = c;
            }
            if (!root.TryGetProperty("choices", out var choices) || choices.ValueKind != JsonValueKind.Array) return;
            foreach (var choice in tools is null ? choices.EnumerateArray() : choices.EnumerateArray().Take(1))
            {
                if (!choice.TryGetProperty("delta", out var delta) || delta.ValueKind != JsonValueKind.Object) continue;
                foreach (var (name, kind) in new[] { ("reasoning_content", ChatStreamKind.Thinking), ("reasoning", ChatStreamKind.Thinking), ("content", ChatStreamKind.Content) })
                {
                    if (name == "reasoning" && delta.TryGetProperty("reasoning_content", out var primary) && primary.ValueKind == JsonValueKind.String) continue;
                    if (!delta.TryGetProperty(name, out var item) || item.ValueKind != JsonValueKind.String) continue;
                    var text = item.GetString();
                    if (string.IsNullOrEmpty(text)) continue;
                    firstToken ??= Stopwatch.GetElapsedTime(started);
                    if (kind == ChatStreamKind.Content) content.Append(text);
                    else thinking.Append(text);
                    await onUpdate(new ChatStreamUpdate(kind, text)).ConfigureAwait(false);
                }
                if (tools is not null && delta.TryGetProperty("tool_calls", out var calls) && calls.ValueKind == JsonValueKind.Array)
                {
                    foreach (var call in calls.EnumerateArray())
                    {
                        if (!call.TryGetProperty("index", out var indexValue) || !indexValue.TryGetInt32(out var index) || index < 0 || index >= 128)
                            throw new JsonException("Provider returned an invalid tool call index.");
                        if (firstToken is null)
                        {
                            firstToken = Stopwatch.GetElapsedTime(started);
                            await onUpdate(new ChatStreamUpdate(ChatStreamKind.ToolCall, string.Empty)).ConfigureAwait(false);
                        }
                        if (!toolCalls.TryGetValue(index, out var item))
                            toolCalls[index] = item = new ToolStreamBuilder();
                        if (call.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String)
                            item.Id.Append(id.GetString());
                        if (call.TryGetProperty("function", out var function) && function.ValueKind == JsonValueKind.Object)
                        {
                            if (function.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String)
                                item.Name.Append(name.GetString());
                            if (function.TryGetProperty("arguments", out var arguments) && arguments.ValueKind == JsonValueKind.String)
                                item.Arguments.Append(arguments.GetString());
                        }
                        if (item.Id.Length > 1024 || item.Name.Length > 1024 || item.Arguments.Length > 1024 * 1024)
                            throw new InvalidDataException("Streamed tool call exceeds its size limit.");
                    }
                }
            }
        }

        while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            if (line.Length == 0)
            {
                await ProcessEventAsync().ConfigureAwait(false);
                if (completed) break;
            }
            else if (line.StartsWith("data:", StringComparison.Ordinal))
            {
                if (data.Length > 0) data.Append('\n');
                data.Append(line.AsSpan(5).TrimStart());
            }
        }
        if (!completed)
        {
            await ProcessEventAsync().ConfigureAwait(false);
            if (!completed) throw new IOException("Provider response stream ended before completion.");
        }
        var elapsed = Stopwatch.GetElapsedTime(started);
        var metrics = new ChatResponseMetrics(elapsed, firstToken ?? TimeSpan.Zero, promptTokens ?? 0,
            completionTokens ?? 0, Kind, model ?? request.Model, content.ToString(),
            EstimateTokenRate(completionTokens, elapsed), IsTokenRateEstimated: true);
        var parsedCalls = toolCalls.Values.Select(call =>
        {
            if (call.Id.Length == 0 || call.Name.Length == 0 || call.Arguments.Length == 0)
                throw new JsonException("Provider returned an incomplete tool call.");
            return new ToolCall(call.Id.ToString(), call.Name.ToString(), call.Arguments.ToString());
        }).ToArray();
        return (metrics, parsedCalls, thinking.ToString());
    }

    private sealed class ToolStreamBuilder
    {
        public StringBuilder Id { get; } = new();
        public StringBuilder Name { get; } = new();
        public StringBuilder Arguments { get; } = new();
    }

    private static double? EstimateTokenRate(int? tokens, TimeSpan elapsed) =>
        tokens is > 0 && elapsed > TimeSpan.Zero ? tokens.Value / elapsed.TotalSeconds : null;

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
            .Select(tc => new ToolCall(
                !string.IsNullOrWhiteSpace(tc.Id) ? tc.Id : throw new JsonException("Tool call is missing an id."),
                !string.IsNullOrWhiteSpace(tc.Function?.Name) ? tc.Function.Name : throw new JsonException("Tool call is missing a name."),
                tc.Function.Arguments ?? throw new JsonException("Tool call is missing arguments.")))
            .ToArray() ?? [];

        return new ToolCallCompletion(choice?.Message?.Content, toolCalls, payload?.Model ?? request.Model, elapsed);
    }

    private Task<HttpResponseMessage> SendChatAsync(LlmRequest request, IReadOnlyList<ToolSpec>? tools, CancellationToken cancellationToken)
    {
        var body = CreateChatRequest(request, tools);
        return _http.PostAsJsonAsync("v1/chat/completions", body, JsonOptions, cancellationToken);
    }

    private static ChatCompletionRequest CreateChatRequest(LlmRequest request, IReadOnlyList<ToolSpec>? tools)
    {
        return new ChatCompletionRequest
        {
            Model = request.Model,
            Messages = request.Messages.Select(m => new ChatCompletionMessage(
                m.Role,
                m.Images is { Count: > 0 }
                    ? (object)new[] { new ChatContentPart("text", m.Content, null) }
                        .Concat(m.Images.Select(image => new ChatContentPart(
                            "image_url", null, new ImageUrl($"data:{image.MediaType};base64,{image.Base64Data}")))).ToArray()
                    : m.Content,
                m.ToolCalls?.Select(call => new ChatRequestToolCall(call.Id, "function",
                    new ChatRequestFunctionCall(call.Name, call.ArgumentsJson))).ToArray(),
                m.ToolCallId)).ToList(),
            Tools = tools is { Count: > 0 }
                ? tools.Select(t => new ChatCompletionTool(t)).ToList()
                : null,
        };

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
        [JsonPropertyName("stream")] public bool? Stream { get; set; }
        [JsonPropertyName("stream_options")] public StreamOptions? StreamOptions { get; set; }
    }

    private sealed record StreamOptions([property: JsonPropertyName("include_usage")] bool IncludeUsage);

    private sealed record ChatCompletionMessage(
        [property: JsonPropertyName("role")] string Role,
        [property: JsonPropertyName("content")] object Content,
        [property: JsonPropertyName("tool_calls")] IReadOnlyList<ChatRequestToolCall>? ToolCalls,
        [property: JsonPropertyName("tool_call_id")] string? ToolCallId);

    private sealed record ChatRequestToolCall(
        [property: JsonPropertyName("id")] string Id,
        [property: JsonPropertyName("type")] string Type,
        [property: JsonPropertyName("function")] ChatRequestFunctionCall Function);

    private sealed record ChatRequestFunctionCall(
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("arguments")] string Arguments);

    private sealed record ChatContentPart(
        [property: JsonPropertyName("type")] string Type,
        [property: JsonPropertyName("text")] string? Text,
        [property: JsonPropertyName("image_url")] ImageUrl? ImageUrl);

    private sealed record ImageUrl([property: JsonPropertyName("url")] string Url);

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