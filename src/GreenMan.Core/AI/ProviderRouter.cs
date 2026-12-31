using System.Diagnostics.CodeAnalysis;
using GreenMan.Core.Models;
using GreenMan.Core.Interfaces;

namespace GreenMan.Core.AI;

/// <summary>
/// Routes requests to the correct ILlmProvider based on the source tag prefix
/// of the model id (e.g. "local:qwen3-vl:4b-instruct" or "cloud:gpt-4o").
/// </summary>
public sealed class ProviderRouter
{
    public const string LocalPrefix = "local:";
    public const string CloudPrefix = "cloud:";

    private readonly Dictionary<ProviderKind, ILlmProvider> _providers = [];

    /// <summary>Registers the provider that handles a given kind.</summary>
    public void Register(ProviderKind kind, ILlmProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        _providers[kind] = provider;
    }

    /// <summary>Resolves a tagged model id to its provider.</summary>
    public bool TryResolveProvider(string taggedModelId, [NotNullWhen(true)] out ILlmProvider? provider)
    {
        provider = null;
        if (!TrySplit(taggedModelId, out var kind, out _))
        {
            return false;
        }
        return _providers.TryGetValue(kind, out provider);
    }

    /// <summary>Splits a tagged model id into its source kind and bare model name.</summary>
    public bool TrySplit(string taggedModelId, out ProviderKind kind, out string bareModelId)
    {
        bareModelId = string.Empty;
        if (taggedModelId.StartsWith(LocalPrefix, StringComparison.OrdinalIgnoreCase))
        {
            kind = ProviderKind.Local;
            bareModelId = taggedModelId[LocalPrefix.Length..];
            return true;
        }
        if (taggedModelId.StartsWith(CloudPrefix, StringComparison.OrdinalIgnoreCase))
        {
            kind = ProviderKind.Cloud;
            bareModelId = taggedModelId[CloudPrefix.Length..];
            return true;
        }

        kind = default;
        return false;
    }

    /// <summary>
    /// Lists models from all registered providers, each tagged with its source
    /// (suitable for the UI model dropdown: "local:qwen3-vl:4b-instruct").
    /// </summary>
    public async Task<IReadOnlyList<string>> ListAllModelsAsync(CancellationToken cancellationToken = default)
    {
        var tasks = _providers
            .OrderBy(p => p.Key)
            .Select(p => TagModelsAsync(p.Key, p.Value, cancellationToken))
            .ToArray();
        var results = await Task.WhenAll(tasks).ConfigureAwait(false);
        return results.SelectMany(r => r).ToArray();
    }

    private static async Task<IReadOnlyList<string>> TagModelsAsync(
        ProviderKind kind, ILlmProvider provider, CancellationToken cancellationToken)
    {
        var models = await provider.ListModelsAsync(cancellationToken).ConfigureAwait(false);
        var prefix = kind == ProviderKind.Local ? LocalPrefix : CloudPrefix;
        return models.Select(m => prefix + m).ToArray();
    }

    /// <summary>
    /// Completes a chat request against the provider implied by the model id tag.
    /// </summary>
    public Task<ChatResponseMetrics> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default)
        => RouteAsync(request, null, cancellationToken);

    public Task<ChatResponseMetrics> CompleteStreamingAsync(
        LlmRequest request, Func<ChatStreamUpdate, Task> onUpdate, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(onUpdate);
        return RouteAsync(request, onUpdate, cancellationToken);
    }

    public Task<ToolCallCompletion> CompleteWithToolsAsync(
        LlmRequest request, IReadOnlyList<ToolSpec> tools, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(tools);
        if (!TrySplit(request.Model, out var kind, out var bareModelId))
            throw new InvalidOperationException($"Model id '{request.Model}' must have a provider prefix.");
        if (!_providers.TryGetValue(kind, out var provider))
            throw new InvalidOperationException($"No provider registered for model kind '{kind}'.");

        return provider.CompleteWithToolsAsync(request with { Model = bareModelId, Kind = kind }, tools, cancellationToken);
    }

    private Task<ChatResponseMetrics> RouteAsync(
        LlmRequest request, Func<ChatStreamUpdate, Task>? onUpdate, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!TrySplit(request.Model, out var kind, out var bareModelId))
        {
            throw new InvalidOperationException(
                $"No provider registered for model id '{request.Model}'. " +
                $"Model ids must be prefixed with '{LocalPrefix}' or '{CloudPrefix}'.");
        }
        if (!_providers.TryGetValue(kind, out var provider))
        {
            throw new InvalidOperationException($"No provider registered for model kind '{kind}'.");
        }

        var bareRequest = request with
        {
            Model = bareModelId,
            Kind = kind,
        };
        return onUpdate is null
            ? provider.CompleteAsync(bareRequest, cancellationToken)
            : provider.CompleteStreamingAsync(bareRequest, onUpdate, cancellationToken);
    }
}