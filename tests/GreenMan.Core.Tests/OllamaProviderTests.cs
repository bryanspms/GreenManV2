using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using GreenMan.Core.AI;
using GreenMan.Core.Interfaces;
using GreenMan.Core.Models;
using Xunit;

namespace GreenMan.Core.Tests;

public sealed class OllamaProviderTests : IAsyncLifetime
{
    private readonly HttpListener _listener = new();
    private readonly CancellationTokenSource _cts = new();
    private Func<HttpListenerRequest, (int Status, string Body)> _handler =
        _ => (200, "{}");
    private Func<HttpListenerContext, Task>? _streamHandler;
    private readonly Task _serverLoop;

    public OllamaProviderTests()
    {
        var port = GetFreePort();
        _listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        _listener.Start();
        _serverLoop = Task.Run(ServerLoopAsync);
        BaseAddress = new Uri($"http://127.0.0.1:{port}");
    }

    private Uri BaseAddress { get; }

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

            if (_streamHandler is not null)
            {
                await _streamHandler(context);
                continue;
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

    public Task DisposeAsync()
    {
        _cts.Cancel();
        _listener.Close();
        return Task.CompletedTask;
    }

    public Task InitializeAsync() => Task.CompletedTask;

    [Fact]
    public async Task CompleteWithToolsStreaming_ReportsFirstToolCallAsOutput()
    {
        _handler = _ => (200, """
            {"message":{"tool_calls":[{"function":{"name":"read_file","arguments":{"path":"a.txt"}}}]},"done":false}
            {"message":{"content":"Next"},"done":false}
            {"model":"test","done":true}

            """);
        var updates = new List<ChatStreamUpdate>();
        var result = await new OllamaProvider(BaseAddress).CompleteWithToolsStreamingAsync(
            new LlmRequest("test", [new ChatMessage("user", "read")]),
            [new ToolSpec("read_file", "Read", """{"type":"object"}""")],
            update => { updates.Add(update); return Task.CompletedTask; });

        Assert.Equal([ChatStreamKind.ToolCall, ChatStreamKind.Content], updates.Select(u => u.Kind));
        Assert.Equal("read_file", Assert.Single(result.ToolCalls).Name);
    }

    [Fact]
    public async Task CompleteWithToolsStreaming_CollectsThinkingAndToolCalls()
    {
        string? sent = null;
        _handler = req =>
        {
            using var reader = new StreamReader(req.InputStream);
            sent = reader.ReadToEnd();
            return (200, """
                {"message":{"thinking":"Checking."},"done":false}
                {"message":{"tool_calls":[{"function":{"index":0,"name":"read_file","arguments":{"path":"a.txt"}}}]},"done":false}
                {"model":"test","done":true,"eval_count":10,"eval_duration":2000000000}

                """);
        };
        var updates = new List<ChatStreamUpdate>();
        var provider = new OllamaProvider(BaseAddress);
        var previous = new ToolCall("earlier", "read_file", """{"path":"old.txt"}""");
        var result = await provider.CompleteWithToolsStreamingAsync(
            new LlmRequest("test", [
                new ChatMessage("assistant", "", ToolCalls: [previous], Thinking: "Earlier reasoning."),
                new ChatMessage("tool", "content", ToolCallId: previous.Id, ToolName: previous.Name)
            ]),
            [new ToolSpec("read_file", "Read", """{"type":"object"}""")],
            update => { updates.Add(update); return Task.CompletedTask; });

        Assert.Equal("Checking.", result.Thinking);
        Assert.Equal(5d, result.TokensPerSecond);
        Assert.Equal(ChatStreamKind.Thinking, Assert.Single(updates).Kind);
        Assert.Equal("read_file", Assert.Single(result.ToolCalls).Name);
        using var json = JsonDocument.Parse(sent!);
        Assert.True(json.RootElement.GetProperty("stream").GetBoolean());
        var messages = json.RootElement.GetProperty("messages");
        Assert.Equal("Earlier reasoning.", messages[0].GetProperty("thinking").GetString());
        Assert.Equal(0, messages[0].GetProperty("tool_calls")[0].GetProperty("function").GetProperty("index").GetInt32());
        Assert.Equal("read_file", messages[1].GetProperty("tool_name").GetString());
    }

    [Fact]
    public async Task CompleteWithTools_RoundTripsToolCallAndResult()
    {
        string? body = null;
        _handler = req =>
        {
            using var reader = new StreamReader(req.InputStream);
            body = reader.ReadToEnd();
            return (200, """{"model":"test","message":{"role":"assistant","content":"","tool_calls":[{"function":{"name":"read_file","arguments":{"path":"a.txt"}}}]}}""");
        };
        var call = new ToolCall("previous", "read_file", """{"path":"a.txt"}""");
        var provider = new OllamaProvider(BaseAddress);
        var result = await provider.CompleteWithToolsAsync(new LlmRequest("test", [
            new ChatMessage("assistant", "", ToolCalls: [call]),
            new ChatMessage("tool", "file content", ToolCallId: call.Id, ToolName: call.Name)
        ]), [new ToolSpec("read_file", "Read a file", """{"type":"object"}""")]);

        var returned = Assert.Single(result.ToolCalls);
        Assert.Equal("read_file", returned.Name);
        using var args = JsonDocument.Parse(returned.ArgumentsJson);
        Assert.Equal("a.txt", args.RootElement.GetProperty("path").GetString());
        using var sent = JsonDocument.Parse(body!);
        var messages = sent.RootElement.GetProperty("messages");
        Assert.Equal("a.txt", messages[0].GetProperty("tool_calls")[0].GetProperty("function").GetProperty("arguments").GetProperty("path").GetString());
        Assert.Equal("read_file", messages[1].GetProperty("tool_name").GetString());
        Assert.Equal(JsonValueKind.Object, sent.RootElement.GetProperty("tools")[0].GetProperty("function").GetProperty("parameters").ValueKind);
    }

    [Fact]
    public async Task SendsCapturedImageAfterToolResult()
    {
        string? body = null;
        _handler = req =>
        {
            using var reader = new StreamReader(req.InputStream);
            body = reader.ReadToEnd();
            return (200, """{"model":"test","message":{"content":"done"}}""");
        };
        var call = new ToolCall("1", "capture_screen", "{}");
        await new OllamaProvider(BaseAddress).CompleteWithToolsAsync(new LlmRequest("test", [
            new ChatMessage("assistant", "", ToolCalls: [call]),
            new ChatMessage("tool", "captured", ToolCallId: call.Id, ToolName: call.Name),
            new ChatMessage("user", "image", Images: [new ChatImage("image/png", "AQID")])
        ]), []);
        using var json = JsonDocument.Parse(body!);
        var messages = json.RootElement.GetProperty("messages");
        Assert.Equal("tool", messages[1].GetProperty("role").GetString());
        Assert.Equal("user", messages[2].GetProperty("role").GetString());
        Assert.Equal("AQID", messages[2].GetProperty("images")[0].GetString());
    }

    [Fact]
    public async Task ListModelsAsync_Parses_Model_Names_From_Tags()
    {
        _handler = req =>
        {
            Assert.Equal("/api/tags", req.Url?.AbsolutePath);
            Assert.Equal("GET", req.HttpMethod);
            return (200, """{"models":[{"name":"qwen3-vl:4b-instruct"},{"name":"llama3.2:1b"}]}""");
        };

        var provider = new OllamaProvider(BaseAddress);
        var models = await provider.ListModelsAsync();

        Assert.Equal(["qwen3-vl:4b-instruct", "llama3.2:1b"], models);
        Assert.Equal(ProviderKind.Local, provider.Kind);
    }

    [Fact]
    public async Task CompleteAsync_Posts_Chat_Request_And_Returns_Response()
    {
        string? sentBody = null;
        _handler = req =>
        {
            Assert.Equal("/api/chat", req.Url?.AbsolutePath);
            Assert.Equal("POST", req.HttpMethod);
            using var reader = new StreamReader(req.GetBodyStream());
            sentBody = reader.ReadToEnd();
            return (200, """{"model":"qwen3-vl:4b-instruct","message":{"role":"assistant","content":"pong"},"prompt_eval_count":12,"eval_count":7}""");
        };

        var provider = new OllamaProvider(BaseAddress);
        var request = new LlmRequest(
            "qwen3-vl:4b-instruct",
            new[] { new ChatMessage("user", "ping") });

        var response = await provider.CompleteAsync(request);

        Assert.Equal("qwen3-vl:4b-instruct", response.ModelName);
        Assert.Equal(ProviderKind.Local, response.ProviderType);
        Assert.True(response.ElapsedTime >= TimeSpan.Zero);
        Assert.Equal(12, response.PromptTokens);
        Assert.Equal(7, response.CompletionTokens);
        Assert.Equal("pong", response.Content);
        Assert.Equal(ProviderKind.Local, response.ProviderType);
        Assert.Contains("qwen3-vl:4b-instruct", sentBody, StringComparison.Ordinal);
        Assert.Contains("\"role\":\"user\"", sentBody!.Replace(" ", string.Empty), StringComparison.Ordinal);
        Assert.Contains("\"stream\":false", sentBody.Replace(" ", string.Empty), StringComparison.Ordinal);
    }

    [Fact]
    public async Task CompleteAsync_Sends_Image_As_Ollama_Base64()
    {
        string? body = null;
        _handler = req =>
        {
            using var reader = new StreamReader(req.InputStream);
            body = reader.ReadToEnd();
            return (200, """{"model":"vision","message":{"content":"ok"}}""");
        };
        var provider = new OllamaProvider(BaseAddress);
        await provider.CompleteAsync(new LlmRequest("vision",
            [new ChatMessage("user", "describe", [new ChatImage("image/png", "YWJj")])]));

        using var json = JsonDocument.Parse(body!);
        var message = json.RootElement.GetProperty("messages")[0];
        Assert.Equal("describe", message.GetProperty("content").GetString());
        Assert.Equal("YWJj", message.GetProperty("images")[0].GetString());
    }

    [Fact]
    public async Task CompleteStreamingAsync_Reports_Thinking_Content_And_Measured_Rate()
    {
        string? sent = null;
        _handler = req =>
        {
            using var reader = new StreamReader(req.InputStream);
            sent = reader.ReadToEnd();
            return (200, """
                {"model":"vision","message":{"thinking":"Checking."},"done":false}
                {"model":"vision","message":{"content":"Hello "},"done":false}
                {"model":"vision","message":{"content":"world"},"done":false}
                {"model":"vision","done":true,"prompt_eval_count":12,"eval_count":10,"eval_duration":2000000000}

                """);
        };
        var updates = new List<ChatStreamUpdate>();
        var provider = new OllamaProvider(BaseAddress);
        var response = await provider.CompleteStreamingAsync(
            new LlmRequest("vision", [new ChatMessage("user", "hi")]),
            update => { updates.Add(update); return Task.CompletedTask; });

        using var requestJson = JsonDocument.Parse(sent!);
        Assert.True(requestJson.RootElement.GetProperty("stream").GetBoolean());
        Assert.Equal([ChatStreamKind.Thinking, ChatStreamKind.Content, ChatStreamKind.Content], updates.Select(u => u.Kind));
        Assert.Equal("Hello world", response.Content);
        Assert.Equal(5d, response.TokensPerSecond);
        Assert.False(response.IsTokenRateEstimated);
        Assert.Equal(12, response.PromptTokens);
        Assert.True(response.TimeToFirstToken > TimeSpan.Zero);
    }

    [Fact]
    public async Task CompleteStreamingAsync_Reports_Content_Before_Response_Completes()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var received = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _streamHandler = async context =>
        {
            context.Response.SendChunked = true;
            await using var writer = new StreamWriter(context.Response.OutputStream);
            await writer.WriteLineAsync("""{"message":{"content":"first"},"done":false}""");
            await writer.FlushAsync();
            await release.Task;
            await writer.WriteLineAsync("""{"message":{"content":"second"},"done":true,"eval_count":2,"eval_duration":1000000000}""");
        };
        var provider = new OllamaProvider(BaseAddress);
        var task = provider.CompleteStreamingAsync(new LlmRequest("test", [new ChatMessage("user", "hi")]),
            update => { received.TrySetResult(); return Task.CompletedTask; });
        try
        {
            await received.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(task.IsCompleted);
        }
        finally
        {
            release.TrySetResult();
        }
        Assert.Equal("firstsecond", (await task).Content);
    }

    [Fact]
    public async Task CompleteStreamingAsync_Rejects_Incomplete_Stream()
    {
        _handler = _ => (200, "{\"message\":{\"content\":\"partial\"},\"done\":false}\n");
        var provider = new OllamaProvider(BaseAddress);
        await Assert.ThrowsAsync<IOException>(() => provider.CompleteStreamingAsync(
            new LlmRequest("vision", [new ChatMessage("user", "hi")]),
            _ => Task.CompletedTask));
    }

    [Fact]
    public async Task CompleteAsync_Surfaces_Ollama_Error_Body()
    {
        _handler = _ => (404, """{"error":"model 'nope' not found"}""");

        var provider = new OllamaProvider(BaseAddress);
        var ex = await Assert.ThrowsAsync<HttpRequestException>(() =>
            provider.CompleteAsync(new LlmRequest("nope", [new ChatMessage("user", "hi")])));

        Assert.Contains("model 'nope' not found", ex.Message, StringComparison.Ordinal);
        Assert.Equal(System.Net.HttpStatusCode.NotFound, ex.StatusCode);
    }
}

internal static class OllamaProviderTestExtensions
{
    public static Stream GetBodyStream(this HttpListenerRequest request) => request.InputStream;
}