using System.Diagnostics;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text;
using GreenMan.Core.Models;
using GreenMan.Core.Interfaces;

namespace GreenMan.Core.AI;

/// <summary>
/// ILlmProvider backed by a local Ollama server (default http://127.0.0.1:11434).
/// Uses GET /api/tags for model discovery and POST /api/chat for completion.
/// </summary>
public sealed class OllamaProvider : ILlmProvider
{
    public static readonly Uri DefaultBaseAddress = new("http://127.0.0.1:11434");

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _http;
    private readonly bool _ownsHttp;

    public ProviderKind Kind => ProviderKind.Local;

    /// <summary>Creates a provider against a local Ollama server using a shared HttpClient.</summary>
    public OllamaProvider()
        : this(DefaultBaseAddress, sharedHttpClient: true)
    {
    }

    /// <summary>Creates a provider against a custom Ollama endpoint (e.g. remote host or tests).</summary>
    public OllamaProvider(Uri baseAddress)
        : this(baseAddress, sharedHttpClient: false)
    {
    }

    internal OllamaProvider(Uri baseAddress, bool sharedHttpClient)
    {
        ArgumentNullException.ThrowIfNull(baseAddress);
        _http = sharedHttpClient ? SharedHttp : new HttpClient { BaseAddress = baseAddress };
        _ownsHttp = !sharedHttpClient;
    }

    private static readonly HttpClient SharedHttp = CreateDefaultClient();

    private static HttpClient CreateDefaultClient()
    {
        var client = new HttpClient { BaseAddress = DefaultBaseAddress };
        client.Timeout = Timeout.InfiniteTimeSpan; // completions can run arbitrarily long
        return client;
    }

    public async Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken cancellationToken = default)
    {
        using var response = await _http.GetAsync("api/tags", cancellationToken).ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);

        var payload = await response.Content.ReadFromJsonAsync<OllamaTagResponse>(JsonOptions, cancellationToken)
            .ConfigureAwait(false);

        return payload?.Models?.Select(m => m.Name).ToArray() ?? [];
    }

    public async Task<ChatResponseMetrics> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var stopwatch = Stopwatch.GetTimestamp();
        var messages = CreateMessages(request);
        using var response = await _http.PostAsJsonAsync("api/chat", new OllamaChatRequest(request.Model, messages, Stream: false), JsonOptions, cancellationToken)
            .ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);

        var payload = await response.Content.ReadFromJsonAsync<OllamaChatResponse>(JsonOptions, cancellationToken)
            .ConfigureAwait(false);
        var elapsed = Stopwatch.GetElapsedTime(stopwatch);

        var content = payload?.Message?.Content ?? string.Empty;
        var model = payload?.Model ?? request.Model;
        return new ChatResponseMetrics(
            elapsed,
            TimeSpan.Zero, // TimeToFirstToken is not implemented for Ollama
            payload?.PromptEvalCount ?? 0,
            payload?.EvalCount ?? 0,
            Kind,
            model,
            content,
            GetTokenRate(payload?.EvalCount, payload?.EvalDuration)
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
            result.Metrics.ElapsedTime, result.Thinking, result.Metrics.TokensPerSecond);
    }

    private async Task<(ChatResponseMetrics Metrics, IReadOnlyList<ToolCall> Calls, string Thinking)> StreamCoreAsync(
        LlmRequest request, IReadOnlyList<ToolSpec>? tools, Func<ChatStreamUpdate, Task> onUpdate, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(onUpdate);
        var started = Stopwatch.GetTimestamp();
        var messages = CreateMessages(request);
        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, "api/chat")
        {
            Content = JsonContent.Create(new OllamaChatRequest(request.Model, messages, Stream: true, CreateTools(tools)), options: JsonOptions)
        };
        using var response = await _http.SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var reader = new StreamReader(stream);
        var content = new StringBuilder();
        var thinking = new StringBuilder();
        var calls = new List<ToolCall>();
        TimeSpan? firstToken = null;
        OllamaChatResponse? final = null;
        while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            using var json = JsonDocument.Parse(line);
            if (json.RootElement.TryGetProperty("error", out var error))
                throw new HttpRequestException($"Ollama stream error: {error.GetString()}");
            var chunk = json.RootElement.Deserialize<OllamaChatResponse>(JsonOptions)
                ?? throw new JsonException("Ollama returned an empty stream item.");
            if (!string.IsNullOrEmpty(chunk.Message?.Thinking))
            {
                firstToken ??= Stopwatch.GetElapsedTime(started);
                thinking.Append(chunk.Message.Thinking);
                await onUpdate(new ChatStreamUpdate(ChatStreamKind.Thinking, chunk.Message.Thinking)).ConfigureAwait(false);
            }
            if (!string.IsNullOrEmpty(chunk.Message?.Content))
            {
                firstToken ??= Stopwatch.GetElapsedTime(started);
                content.Append(chunk.Message.Content);
                await onUpdate(new ChatStreamUpdate(ChatStreamKind.Content, chunk.Message.Content)).ConfigureAwait(false);
            }
            if (tools is not null && chunk.Message?.ToolCalls is { } emitted)
            {
                foreach (var call in emitted)
                {
                    if (calls.Count >= 128) throw new InvalidDataException("Too many streamed tool calls.");
                    calls.Add(ParseToolCall(call, calls.Count));
                    if (firstToken is null)
                    {
                        firstToken = Stopwatch.GetElapsedTime(started);
                        await onUpdate(new ChatStreamUpdate(ChatStreamKind.ToolCall, string.Empty)).ConfigureAwait(false);
                    }
                }
            }
            if (chunk.Done)
            {
                final = chunk;
                break;
            }
        }
        if (final is null)
            throw new IOException("Ollama response stream ended before completion.");
        var metrics = new ChatResponseMetrics(Stopwatch.GetElapsedTime(started), firstToken ?? TimeSpan.Zero,
            final.PromptEvalCount ?? 0, final.EvalCount ?? 0, Kind, final.Model ?? request.Model,
            content.ToString(), GetTokenRate(final.EvalCount, final.EvalDuration));
        return (metrics, calls, thinking.ToString());
    }

    private static double? GetTokenRate(int? tokens, long? durationNanoseconds) =>
        tokens is > 0 && durationNanoseconds is > 0 ? tokens.Value * 1_000_000_000d / durationNanoseconds.Value : null;

    public async Task<ToolCallCompletion> CompleteWithToolsAsync(
        LlmRequest request, IReadOnlyList<ToolSpec>? tools = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var started = Stopwatch.GetTimestamp();
        var body = new OllamaChatRequest(request.Model, CreateMessages(request), false, CreateTools(tools));
        using var response = await _http.PostAsJsonAsync("api/chat", body, JsonOptions, cancellationToken).ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
        var payload = await response.Content.ReadFromJsonAsync<OllamaChatResponse>(JsonOptions, cancellationToken).ConfigureAwait(false)
            ?? throw new JsonException("Ollama returned an empty response.");
        var calls = payload.Message?.ToolCalls?.Select(ParseToolCall).ToArray() ?? [];
        return new ToolCallCompletion(payload.Message?.Content, calls, payload.Model ?? request.Model,
            Stopwatch.GetElapsedTime(started), payload.Message?.Thinking, GetTokenRate(payload.EvalCount, payload.EvalDuration));
    }

    private static ToolCall ParseToolCall(OllamaResponseToolCall call, int index)
    {
        if (string.IsNullOrWhiteSpace(call.Function?.Name) || call.Function.Arguments.ValueKind != JsonValueKind.Object)
            throw new JsonException("Ollama returned an invalid tool call.");
        var arguments = call.Function.Arguments.GetRawText();
        if (arguments.Length > 1024 * 1024) throw new InvalidDataException("Tool call arguments exceed the size limit.");
        return new ToolCall(string.IsNullOrWhiteSpace(call.Id) ? $"ollama_{index}" : call.Id, call.Function.Name, arguments);
    }

    private static OllamaTool[]? CreateTools(IReadOnlyList<ToolSpec>? tools) =>
        tools?.Select(tool => new OllamaTool("function",
            new OllamaToolSpec(tool.Name, tool.Description, ParseJsonObject(tool.ParametersJsonSchema)))).ToArray();

    private static OllamaRequestMessage[] CreateMessages(LlmRequest request) =>
        request.Messages.Select(m => new OllamaRequestMessage(
            m.Role, m.Content, m.Images?.Select(image => image.Base64Data).ToArray(),
            m.ToolCalls?.Select((call, index) => new OllamaRequestToolCall("function",
                new OllamaRequestFunction(index, call.Name, ParseJsonObject(call.ArgumentsJson)))).ToArray(),
            m.ToolName, string.IsNullOrEmpty(m.Thinking) ? null : m.Thinking)).ToArray();

    private static JsonElement ParseJsonObject(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            throw new JsonException("Tool arguments and schemas must be JSON objects.");
        return document.RootElement.Clone();
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        // Surface Ollama's JSON error body ("error": "...") in the exception message when available.
        string detail = string.Empty;
        try
        {
            var body = await response.Content.ReadFromJsonAsync<OllamaErrorResponse>(JsonOptions, cancellationToken)
                .ConfigureAwait(false);
            detail = body?.Error ?? string.Empty;
        }
        catch (Exception ex) when (ex is IOException or JsonException or HttpRequestException or OperationCanceledException)
        {
            // Keep the generic status-code message if the body isn't parseable.
        }

        throw new HttpRequestException(
            detail.Length > 0 ? detail : response.ReasonPhrase,
            inner: null,
            statusCode: response.StatusCode);
    }

    private sealed record OllamaTagResponse(
        [property: JsonPropertyName("models")] IReadOnlyList<OllamaModel>? Models);

    private sealed record OllamaModel(
        [property: JsonPropertyName("name")] string Name);

    private sealed record OllamaChatRequest(
        [property: JsonPropertyName("model")] string Model,
        [property: JsonPropertyName("messages")] IReadOnlyList<OllamaRequestMessage> Messages,
        [property: JsonPropertyName("stream")] bool Stream,
        [property: JsonPropertyName("tools"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<OllamaTool>? Tools = null);

    private sealed record OllamaRequestMessage(
        [property: JsonPropertyName("role")] string Role,
        [property: JsonPropertyName("content")] string Content,
        [property: JsonPropertyName("images"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Images,
        [property: JsonPropertyName("tool_calls"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<OllamaRequestToolCall>? ToolCalls,
        [property: JsonPropertyName("tool_name"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ToolName,
        [property: JsonPropertyName("thinking"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Thinking);

    private sealed record OllamaTool(
        [property: JsonPropertyName("type")] string Type,
        [property: JsonPropertyName("function")] OllamaToolSpec Function);
    private sealed record OllamaToolSpec(
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("description")] string Description,
        [property: JsonPropertyName("parameters")] JsonElement Parameters);
    private sealed record OllamaRequestToolCall(
        [property: JsonPropertyName("type")] string Type,
        [property: JsonPropertyName("function")] OllamaRequestFunction Function);
    private sealed record OllamaRequestFunction(
        [property: JsonPropertyName("index")] int Index,
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("arguments")] JsonElement Arguments);

    private sealed record OllamaChatResponse(
        [property: JsonPropertyName("model")] string? Model,
        [property: JsonPropertyName("message")] OllamaChatMessage? Message,
        [property: JsonPropertyName("prompt_eval_count")] int? PromptEvalCount,
        [property: JsonPropertyName("eval_count")] int? EvalCount,
        [property: JsonPropertyName("eval_duration")] long? EvalDuration,
        [property: JsonPropertyName("done")] bool Done);

    private sealed record OllamaChatMessage(
        [property: JsonPropertyName("role")] string? Role,
        [property: JsonPropertyName("content")] string? Content,
        [property: JsonPropertyName("thinking")] string? Thinking,
        [property: JsonPropertyName("tool_calls")] IReadOnlyList<OllamaResponseToolCall>? ToolCalls);

    private sealed record OllamaResponseToolCall(
        [property: JsonPropertyName("id")] string? Id,
        [property: JsonPropertyName("function")] OllamaResponseFunction? Function);
    private sealed record OllamaResponseFunction(
        [property: JsonPropertyName("name")] string? Name,
        [property: JsonPropertyName("arguments")] JsonElement Arguments);

    private sealed record OllamaErrorResponse(
        [property: JsonPropertyName("error")] string? Error);
}