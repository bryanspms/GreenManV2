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
        var messages = request.Messages.Select(m => new OllamaRequestMessage(
            m.Role, m.Content, m.Images?.Select(image => image.Base64Data).ToArray())).ToArray();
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
        LlmRequest request, Func<ChatStreamUpdate, Task> onUpdate, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(onUpdate);
        var started = Stopwatch.GetTimestamp();
        var messages = request.Messages.Select(m => new OllamaRequestMessage(
            m.Role, m.Content, m.Images?.Select(image => image.Base64Data).ToArray())).ToArray();
        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, "api/chat")
        {
            Content = JsonContent.Create(new OllamaChatRequest(request.Model, messages, Stream: true), options: JsonOptions)
        };
        using var response = await _http.SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var reader = new StreamReader(stream);
        var content = new StringBuilder();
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
                await onUpdate(new ChatStreamUpdate(ChatStreamKind.Thinking, chunk.Message.Thinking)).ConfigureAwait(false);
            }
            if (!string.IsNullOrEmpty(chunk.Message?.Content))
            {
                firstToken ??= Stopwatch.GetElapsedTime(started);
                content.Append(chunk.Message.Content);
                await onUpdate(new ChatStreamUpdate(ChatStreamKind.Content, chunk.Message.Content)).ConfigureAwait(false);
            }
            if (chunk.Done)
            {
                final = chunk;
                break;
            }
        }
        if (final is null)
            throw new IOException("Ollama response stream ended before completion.");
        return new ChatResponseMetrics(Stopwatch.GetElapsedTime(started), firstToken ?? TimeSpan.Zero,
            final.PromptEvalCount ?? 0, final.EvalCount ?? 0, Kind, final.Model ?? request.Model,
            content.ToString(), GetTokenRate(final.EvalCount, final.EvalDuration));
    }

    private static double? GetTokenRate(int? tokens, long? durationNanoseconds) =>
        tokens is > 0 && durationNanoseconds is > 0 ? tokens.Value * 1_000_000_000d / durationNanoseconds.Value : null;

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
        [property: JsonPropertyName("stream")] bool Stream);

    private sealed record OllamaRequestMessage(
        [property: JsonPropertyName("role")] string Role,
        [property: JsonPropertyName("content")] string Content,
        [property: JsonPropertyName("images"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Images);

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
        [property: JsonPropertyName("thinking")] string? Thinking);

    private sealed record OllamaErrorResponse(
        [property: JsonPropertyName("error")] string? Error);
}