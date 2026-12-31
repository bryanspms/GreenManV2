using System.Net;
using System.Text;
using System.Text.Json;
using GreenMan.Core.AI;
using GreenMan.Core.Interfaces;
using GreenMan.Core.Models;
using Xunit;

namespace GreenMan.Core.Tests;

public sealed class OpenAICompatibleProviderTests : IAsyncLifetime
{
    private readonly HttpListener _listener = new();
    private readonly CancellationTokenSource _cts = new();
    private Func<HttpListenerRequest, (int Status, string Body)> _handler =
        _ => (200, "{}");
    private readonly Task _serverLoop;

    public Uri BaseAddress { get; }

    public OpenAICompatibleProviderTests()
    {
        var port = GetFreePort();
        _listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        _listener.Start();
        _serverLoop = Task.Run(ServerLoopAsync);
        BaseAddress = new Uri($"http://127.0.0.1:{port}");
    }

    private static int GetFreePort()
    {
        var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private async Task ServerLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            HttpListenerContext context;
            try
            {
                context = await _listener.GetContextAsync().WaitAsync(_cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception)
            {
                return;
            }

            var (status, body) = _handler(context.Request);
            var bytes = Encoding.UTF8.GetBytes(body);
            context.Response.StatusCode = status;
            context.Response.ContentType = "application/json";
            context.Response.ContentLength64 = bytes.Length;
            await context.Response.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
            context.Response.Close();
        }
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public Task DisposeAsync()
    {
        _cts.Cancel();
        _listener.Close();
        return Task.CompletedTask;
    }

    [Fact]
    public async Task ListModelsAsync_Parses_Data_Ids()
    {
        _handler = req =>
        {
            Assert.Equal("/v1/models", req.Url?.AbsolutePath);
            return (200, """{"data":[{"id":"gpt-4o"},{"id":"qwen3-vl"}]}""");
        };

        var provider = new OpenAICompatibleProvider(BaseAddress, apiKey: null);
        var models = await provider.ListModelsAsync();

        Assert.Equal(["gpt-4o", "qwen3-vl"], models);
        Assert.Equal(ProviderKind.Cloud, provider.Kind);
    }

    [Fact]
    public async Task CompleteAsync_Posts_Chat_Completions_Request()
    {
        string? sentBody = null;
        string? authHeader = null;
        _handler = req =>
        {
            Assert.Equal("/v1/chat/completions", req.Url?.AbsolutePath);
            Assert.Equal("POST", req.HttpMethod);
            authHeader = req.Headers["Authorization"];
            using var reader = new StreamReader(req.InputStream);
            sentBody = reader.ReadToEnd();
            return (200, """{"model":"gpt-4o","choices":[{"message":{"role":"assistant","content":"hello"}}],"usage":{"prompt_tokens":18,"completion_tokens":5}}""");
        };

        var provider = new OpenAICompatibleProvider(BaseAddress, apiKey: "sk-test");
        var response = await provider.CompleteAsync(new LlmRequest(
            "gpt-4o",
            [new ChatMessage("user", "hi")]));

        //Assert.Equal("hello", response.Content);
        Assert.Equal("gpt-4o", response.ModelName);
        Assert.Equal(ProviderKind.Cloud, response.ProviderType);
        Assert.Equal(18, response.PromptTokens);
        Assert.Equal(5, response.CompletionTokens);
        Assert.Equal("hello", response.Content);
        Assert.Equal("Bearer sk-test", authHeader);
        Assert.Contains("\"gpt-4o\"", sentBody!, StringComparison.Ordinal);
        Assert.DoesNotContain("tools", sentBody!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CompleteWithToolsAsync_Sends_Tools_And_Parses_Tool_Calls()
    {
        string? sentBody = null;
        _handler = req =>
        {
            using var reader = new StreamReader(req.InputStream);
            sentBody = reader.ReadToEnd();
            return (200, """
            {"model":"gpt-4o","choices":[{"message":{"role":"assistant","content":null,"tool_calls":[
              {"id":"call_1","type":"function","function":{"name":"shell_exec","arguments":"{\"cmd\":\"ls\"}"}}]}}]}
            """);
        };

        var provider = new OpenAICompatibleProvider(BaseAddress);
        var tools = new[]
        {
            new ToolSpec("shell_exec", "Run a shell command", """{"type":"object","properties":{"cmd":{"type":"string"}}}"""),
        };

        var result = await provider.CompleteWithToolsAsync(
            new LlmRequest("gpt-4o", [new ChatMessage("user", "list files")]),
            tools);

        Assert.Null(result.Content);
        var call = Assert.Single(result.ToolCalls);
        Assert.Equal("call_1", call.Id);
        Assert.Equal("shell_exec", call.Name);
        Assert.Equal("""{"cmd":"ls"}""", call.ArgumentsJson);

        // The request body carried the tool spec with a real JSON-schema object.
        using var doc = JsonDocument.Parse(sentBody!);
        var sentTools = doc.RootElement.GetProperty("tools");
        Assert.Equal(JsonValueKind.Array, sentTools.ValueKind);
        var fn = sentTools[0].GetProperty("function");
        Assert.Equal("shell_exec", fn.GetProperty("name").GetString());
        Assert.Equal(JsonValueKind.Object, fn.GetProperty("parameters").ValueKind);
    }

    [Fact]
    public async Task CompleteAsync_Surfaces_Provider_Error_Body()
    {
        _handler = _ => (401, """{"error":{"message":"Incorrect API key provided","type":"invalid_request_error"}}""");

        var provider = new OpenAICompatibleProvider(BaseAddress, apiKey: "bad");
        var ex = await Assert.ThrowsAsync<HttpRequestException>(() =>
            provider.CompleteAsync(new LlmRequest("gpt-4o", [new ChatMessage("user", "hi")])));

        Assert.Contains("Incorrect API key provided", ex.Message, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Unauthorized, ex.StatusCode);
    }
}