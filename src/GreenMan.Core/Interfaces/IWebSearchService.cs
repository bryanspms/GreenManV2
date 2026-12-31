namespace GreenMan.Core.Interfaces;

public record WebSearchResult(string Title, string Url, string Snippet);

public interface IWebSearchService
{
    Task<IReadOnlyList<WebSearchResult>> SearchAsync(string query, int maxResults, CancellationToken cancellationToken = default);
    Task<string> FetchAsync(Uri uri, CancellationToken cancellationToken = default);
}
