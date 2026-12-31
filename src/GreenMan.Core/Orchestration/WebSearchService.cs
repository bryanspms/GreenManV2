using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using GreenMan.Core.Interfaces;
using HtmlAgilityPack;

namespace GreenMan.Core.Orchestration;

/// <summary>Brave search and bounded public-web fetching.</summary>
public sealed class WebSearchService : IWebSearchService, IDisposable
{
    private const int MaxResponseBytes = 262144;
    private static readonly Uri BraveEndpoint = new("https://api.search.brave.com/res/v1/web/search");
    private readonly string _apiKey;
    private readonly HttpClient _client;
    private readonly bool _ownsClient;
    private readonly TimeSpan _timeout;

    public WebSearchService(string apiKey, HttpClient? client = null, TimeSpan? timeout = null)
    {
        _apiKey = apiKey;
        _timeout = timeout ?? TimeSpan.FromSeconds(15);
        if (_timeout <= TimeSpan.Zero || _timeout > TimeSpan.FromMinutes(2))
            throw new ArgumentOutOfRangeException(nameof(timeout));
        _ownsClient = client is null;
        _client = client ?? CreatePublicClient();
    }

    public async Task<IReadOnlyList<WebSearchResult>> SearchAsync(
        string query, int maxResults, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(query);
        if (maxResults is < 1 or > 20) throw new ArgumentOutOfRangeException(nameof(maxResults));
        if (string.IsNullOrWhiteSpace(_apiKey)) throw new InvalidOperationException("Configure a Brave search API key in Settings.");
        using var timeout = new CancellationTokenSource(_timeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get,
                $"{BraveEndpoint}?q={Uri.EscapeDataString(query)}&count={maxResults}");
            request.Headers.Add("X-Subscription-Token", _apiKey);
            request.Headers.Accept.ParseAdd("application/json");
            using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linked.Token).ConfigureAwait(false);
            EnsureSuccess(response);
            var (body, truncated) = await ReadBoundedAsync(response, linked.Token).ConfigureAwait(false);
            if (truncated) throw new InvalidDataException("Search response exceeded the size limit.");
            using var document = JsonDocument.Parse(body);
            if (!document.RootElement.TryGetProperty("web", out var web) ||
                !web.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
                return [];
            return results.EnumerateArray().Take(maxResults).Select(item => new WebSearchResult(
                ExtractText(GetString(item, "title")), GetString(item, "url"), ExtractText(GetString(item, "description")))).ToArray();
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"Web search exceeded its {_timeout.TotalSeconds:g} second timeout.");
        }
    }

    public async Task<string> FetchAsync(Uri uri, CancellationToken cancellationToken = default)
    {
        ValidateUri(uri);
        using var timeout = new CancellationTokenSource(_timeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        try
        {
            using var response = await _client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, linked.Token).ConfigureAwait(false);
            EnsureSuccess(response);
            var mediaType = response.Content.Headers.ContentType?.MediaType;
            if (mediaType is not null && !mediaType.Equals("text/html", StringComparison.OrdinalIgnoreCase) &&
                !mediaType.Equals("text/plain", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Unsupported page content type: {mediaType}.");
            var (body, truncated) = await ReadBoundedAsync(response, linked.Token).ConfigureAwait(false);
            var text = mediaType?.Equals("text/plain", StringComparison.OrdinalIgnoreCase) == true
                ? body : ExtractText(body);
            return text + (truncated ? "\n[Page truncated]" : "");
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"Web fetch exceeded its {_timeout.TotalSeconds:g} second timeout.");
        }
    }

    public static void ValidateUri(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        if (!uri.IsAbsoluteUri || uri.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(uri.UserInfo))
            throw new InvalidDataException("Only absolute HTTP(S) URLs without credentials are supported.");
    }

    private static string GetString(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty : string.Empty;

    private static void EnsureSuccess(HttpResponseMessage response)
    {
        if ((int)response.StatusCode is >= 300 and < 400)
            throw new HttpRequestException("Redirects are not followed; approve the destination URL separately.");
        response.EnsureSuccessStatusCode();
    }

    private static async Task<(string Text, bool Truncated)> ReadBoundedAsync(
        HttpResponseMessage response, CancellationToken cancellationToken)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        while (buffer.Length <= MaxResponseBytes)
        {
            var read = await stream.ReadAsync(chunk.AsMemory(0, Math.Min(chunk.Length, MaxResponseBytes + 1 - (int)buffer.Length)), cancellationToken).ConfigureAwait(false);
            if (read == 0) break;
            buffer.Write(chunk, 0, read);
        }
        var truncated = buffer.Length > MaxResponseBytes;
        var bytes = buffer.GetBuffer().AsSpan(0, Math.Min((int)buffer.Length, MaxResponseBytes));
        var charset = response.Content.Headers.ContentType?.CharSet?.Trim('"');
        var encoding = string.IsNullOrWhiteSpace(charset) ? Encoding.UTF8 : Encoding.GetEncoding(charset);
        return (encoding.GetString(bytes), truncated);
    }

    private static string ExtractText(string html)
    {
        var document = new HtmlDocument { OptionMaxNestedChildNodes = 256 };
        document.LoadHtml(html);
        var builder = new StringBuilder();
        var stack = new Stack<HtmlNode>();
        stack.Push(document.DocumentNode);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            if (node.Name is "script" or "style" or "head" or "noscript" or "svg") continue;
            if (node.NodeType == HtmlNodeType.Text)
            {
                var text = HtmlEntity.DeEntitize(node.InnerText).Trim();
                if (text.Length > 0)
                {
                    if (builder.Length > 0) builder.Append(' ');
                    builder.Append(text);
                }
            }
            else
            {
                if (node.Name is "p" or "div" or "br" or "li" or "h1" or "h2" or "h3")
                    builder.Append('\n');
                for (var index = node.ChildNodes.Count - 1; index >= 0; index--)
                    stack.Push(node.ChildNodes[index]);
            }
        }
        return builder.ToString().Trim();
    }

    private static HttpClient CreatePublicClient()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
            ConnectCallback = async (context, token) =>
            {
                var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, token).ConfigureAwait(false);
                if (addresses.Length == 0 || addresses.Any(address => !IsPublic(address)))
                    throw new HttpRequestException("The destination resolves to a non-public address.");
                SocketException? lastError = null;
                foreach (var address in addresses)
                {
                    var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
                    try
                    {
                        await socket.ConnectAsync(address, context.DnsEndPoint.Port, token).ConfigureAwait(false);
                        return new NetworkStream(socket, ownsSocket: true);
                    }
                    catch (SocketException ex)
                    {
                        lastError = ex;
                        socket.Dispose();
                    }
                    catch
                    {
                        socket.Dispose();
                        throw;
                    }
                }
                throw new HttpRequestException("Unable to connect to the public destination.", lastError);
            }
        };
        return new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
    }

    private static bool IsPublic(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        var bytes = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
            return (bytes[0] & 0xe0) == 0x20 && !address.IsIPv6Teredo &&
                   !(bytes[0] == 0x20 && bytes[1] == 0x02);
        if (address.AddressFamily != AddressFamily.InterNetwork) return false;
        return bytes[0] is > 0 and < 224 and not 10 and not 127 &&
               !(bytes[0] == 169 && bytes[1] == 254) &&
               !(bytes[0] == 172 && bytes[1] is >= 16 and <= 31) &&
               !(bytes[0] == 192 && bytes[1] == 168) &&
               !(bytes[0] == 192 && bytes[1] == 0) &&
               !(bytes[0] == 198 && bytes[1] is 18 or 19) &&
               !(bytes[0] == 198 && bytes[1] == 51 && bytes[2] == 100) &&
               !(bytes[0] == 203 && bytes[1] == 0 && bytes[2] == 113) &&
               !(bytes[0] == 100 && bytes[1] is >= 64 and <= 127);
    }

    public void Dispose()
    {
        if (_ownsClient) _client.Dispose();
    }
}
