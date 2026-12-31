using System.Text.Json;
using GreenMan.Core.Interfaces;
using GreenMan.Core.Models;
using GreenMan.Core.Security;

namespace GreenMan.Core.Orchestration;

public sealed class WebToolExecutor(IWebSearchService web) : IAssistantToolExecutor
{
    public IReadOnlyList<ToolSpec> Tools { get; } =
    [
        new ToolSpec("web_search", "Search the web using Brave after user approval.",
            """{"type":"object","properties":{"query":{"type":"string"},"max_results":{"type":"integer","minimum":1,"maximum":20}},"required":["query"],"additionalProperties":false}"""),
        new ToolSpec("fetch_webpage", "Fetch a public web page after user approval.",
            """{"type":"object","properties":{"url":{"type":"string"}},"required":["url"],"additionalProperties":false}""")
    ];

    public Task<PreparedToolAction> PrepareAsync(ToolCall call, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (call.ArgumentsJson.Length > 8192) throw new InvalidDataException("Web tool arguments exceed the size limit.");
        using var document = JsonDocument.Parse(call.ArgumentsJson);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Tool arguments must be a JSON object.");
        return call.Name switch
        {
            "web_search" => Task.FromResult(PrepareSearch(root)),
            "fetch_webpage" => Task.FromResult(PrepareFetch(root)),
            _ => throw new InvalidOperationException($"Unknown tool '{call.Name}'.")
        };
    }

    private PreparedToolAction PrepareSearch(JsonElement root)
    {
        EnsureFields(root, "query", "max_results");
        var query = GetRequiredString(root, "query");
        var count = 5;
        if (root.TryGetProperty("max_results", out var value) &&
            (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out count) || count is < 1 or > 20))
            throw new InvalidDataException("max_results must be an integer between 1 and 20.");
        var preview = $"Search service: https://api.search.brave.com\nQuery: {JsonSerializer.Serialize(query)}\nMaximum results: {count}\nThe query will be sent to Brave.";
        return new PreparedToolAction(new ToolApproval("web_search", preview, null), true,
            async token =>
            {
                var results = await web.SearchAsync(query, count, token).ConfigureAwait(false);
                return JsonSerializer.Serialize(results.Select(result => new WebSearchResult(
                    PiiScrubber.Scrub(result.Title), PiiScrubber.Scrub(result.Url), PiiScrubber.Scrub(result.Snippet))));
            });
    }

    private PreparedToolAction PrepareFetch(JsonElement root)
    {
        EnsureFields(root, "url");
        var value = GetRequiredString(root, "url");
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri))
            throw new InvalidDataException("The page URL must be absolute.");
        WebSearchService.ValidateUri(uri);
        return new PreparedToolAction(new ToolApproval("fetch_webpage", $"URL: {JsonSerializer.Serialize(uri.AbsoluteUri)}\nThis URL will be requested over the network.", null), true,
            async token => PiiScrubber.Scrub(await web.FetchAsync(uri, token).ConfigureAwait(false)));
    }

    private static void EnsureFields(JsonElement root, params string[] permitted)
    {
        foreach (var property in root.EnumerateObject())
            if (!permitted.Contains(property.Name, StringComparer.Ordinal))
                throw new InvalidDataException($"Unknown web argument '{property.Name}'.");
    }

    private static string GetRequiredString(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(value.GetString()))
            throw new InvalidDataException($"A nonempty {name} is required.");
        return value.GetString()!;
    }
}
