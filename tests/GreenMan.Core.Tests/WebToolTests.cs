using System.Net;
using System.Text;
using GreenMan.Core.Models;
using GreenMan.Core.Orchestration;
using Xunit;

namespace GreenMan.Core.Tests;

public class WebToolTests
{
    [Fact]
    public async Task SearchReturnsPlainResultsAndUsesConfiguredKey()
    {
        string? key = null;
        using var client = Client(request =>
        {
            key = request.Headers.GetValues("X-Subscription-Token").Single();
            return Response("""{"web":{"results":[{"title":"<b>Title</b>","url":"https://example.com","description":"Example &amp; text"}]}}""", "application/json");
        });
        using var service = new WebSearchService("test-key", client);

        var result = Assert.Single(await service.SearchAsync("example", 5));

        Assert.Equal("test-key", key);
        Assert.Equal("Title", result.Title);
        Assert.Equal("Example & text", result.Snippet);
    }

    [Fact]
    public async Task FetchExtractsTextAndCapsResponse()
    {
        using var client = Client(_ => Response(
            "<html><head><title>hidden</title></head><body><p>Hello &amp; welcome</p><script>hidden</script>" +
            new string('x', 300000) + "</body></html>", "text/html"));
        using var service = new WebSearchService("", client);

        var result = await service.FetchAsync(new Uri("https://example.com/"));

        Assert.StartsWith("Hello & welcome", result);
        Assert.DoesNotContain("hidden", result);
        Assert.EndsWith("[Page truncated]", result);
        Assert.True(result.Length < 270000);
    }

    [Fact]
    public async Task TimeoutAppliesWhileReadingTheResponseBody()
    {
        using var client = Client(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new StalledStream())
        });
        using var service = new WebSearchService("", client, TimeSpan.FromMilliseconds(100));

        await Assert.ThrowsAsync<TimeoutException>(() => service.FetchAsync(new Uri("https://example.com/")));
    }

    [Fact]
    public async Task RejectsRedirectsAndLocalDestinations()
    {
        using var redirectClient = Client(_ => new HttpResponseMessage(HttpStatusCode.Redirect));
        using var redirected = new WebSearchService("", redirectClient);
        await Assert.ThrowsAsync<HttpRequestException>(() => redirected.FetchAsync(new Uri("https://example.com/")));

        using var service = new WebSearchService("");
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => service.FetchAsync(new Uri("http://127.0.0.1:1234/")));
        Assert.Contains("non-public", error.ToString());
    }

    [Fact]
    public async Task NetworkCallsRequireApprovalAndShowTheirTargets()
    {
        var requests = 0;
        using var client = Client(_ => { requests++; return Response("safe page", "text/plain"); });
        using var service = new WebSearchService("", client);
        var executor = new WebToolExecutor(service);
        var call = new ToolCall("1", "fetch_webpage", """{"url":"https://example.com/page"}""");

        var action = await executor.PrepareAsync(call, default);
        Assert.True(action.RequiresApproval);
        Assert.Contains("https://example.com/page", action.Preview.Target);
        Assert.Equal(0, requests);
        Assert.Equal("safe page", (await action.ExecuteAsync(default)).Text);
        Assert.Equal(1, requests);
    }

    private static HttpClient Client(Func<HttpRequestMessage, HttpResponseMessage> respond) =>
        new(new StubHandler(respond));

    private static HttpResponseMessage Response(string text, string type) =>
        new(HttpStatusCode.OK) { Content = new StringContent(text, Encoding.UTF8, type) };

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }

    private sealed class StalledStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
