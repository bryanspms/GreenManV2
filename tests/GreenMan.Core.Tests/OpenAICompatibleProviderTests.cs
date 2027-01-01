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
    public async Task CompleteWithToolsStreaming_ReportsFirstToolCallAsOutput()
    {
        _handler = _ => (200, """
            data: {"choices":[{"delta":{"tool_calls":[{"index":0,"id":"call_1","function":{"name":"read_file","arguments":"{}"}}]}}]}

            data: {"choices":[{"delta":{"content":"Next"}}]}

            data: [DONE]


            """);
        var updates = new List<ChatStreamUpdate>();
        var result = await new OpenAICompatibleProvider(BaseAddress).CompleteWithToolsStreamingAsync(
            new LlmRequest("test", [new ChatMessage("user", "read")]),
            [new ToolSpec("read_file", "Read", """{"type":"object"}""")],
            update => { updates.Add(update); return Task.CompletedTask; });

        Assert.Equal([ChatStreamKind.ToolCall, ChatStreamKind.Content], updates.Select(u => u.Kind));
        Assert.Equal("read_file", Assert.Single(result.ToolCalls).Name);
    }

    [Fact]
    public async Task CompleteWithToolsStreaming_ReassemblesFragmentedCalls()
    {
        string? sent = null;
        _handler = req =>
        {
            using var reader = new StreamReader(req.InputStream);
            sent = reader.ReadToEnd();
            return (200, """
                data: {"choices":[{"delta":{"reasoning_content":"Checking."}}]}

                data: {"choices":[{"delta":{"tool_calls":[{"index":0,"id":"call_1","function":{"name":"read_","arguments":"{\"pa"}}]}}]}

                data: {"choices":[{"delta":{"tool_calls":[{"index":0,"function":{"name":"file","arguments":"th\":\"a.txt\"}"}}]}}]}

                data: {"choices":[],"usage":{"completion_tokens":8}}

                data: [DONE]


                """);
        };
        var updates = new List<ChatStreamUpdate>();
        var provider = new OpenAICompatibleProvider(BaseAddress);
        var result = await provider.CompleteWithToolsStreamingAsync(
            new LlmRequest("test", [new ChatMessage("user", "read")]),
            [new ToolSpec("read_file", "Read", """{"type":"object"}""")],
            update => { updates.Add(update); return Task.CompletedTask; });

        var call = Assert.Single(result.ToolCalls);
        Assert.Equal("call_1", call.Id);
        Assert.Equal("read_file", call.Name);
        Assert.Equal("""{"path":"a.txt"}""", call.ArgumentsJson);
        Assert.Equal("Checking.", result.Thinking);
        Assert.True(result.TokensPerSecond > 0);
        Assert.True(result.IsTokenRateEstimated);
        Assert.Equal(ChatStreamKind.Thinking, Assert.Single(updates).Kind);
        using var json = JsonDocument.Parse(sent!);
        Assert.True(json.RootElement.GetProperty("stream").GetBoolean());
        Assert.Single(json.RootElement.GetProperty("tools").EnumerateArray());
    }

    [Fact]
    public async Task CompleteWithTools_RoundTripsToolCallAndResult()
    {
        string? body = null;
        _handler = req =>
        {
            using var reader = new StreamReader(req.InputStream);
            body = reader.ReadToEnd();
            return (200, """{"choices":[{"message":{"content":"done"}}]}""");
        };
        var call = new ToolCall("call_1", "read_file", """{"path":"a.txt"}""");
        var provider = new OpenAICompatibleProvider(BaseAddress);
        await provider.CompleteWithToolsAsync(new LlmRequest("test", [
            new ChatMessage("assistant", "", ToolCalls: [call]),
            new ChatMessage("tool", "file content", ToolCallId: call.Id, ToolName: call.Name)
        ]), []);

        using var sent = JsonDocument.Parse(body!);
        var messages = sent.RootElement.GetProperty("messages");
        Assert.Equal("call_1", messages[0].GetProperty("tool_calls")[0].GetProperty("id").GetString());
        Assert.Equal(call.ArgumentsJson, messages[0].GetProperty("tool_calls")[0].GetProperty("function").GetProperty("arguments").GetString());
        Assert.Equal("call_1", messages[1].GetProperty("tool_call_id").GetString());
        Assert.Equal("file content", messages[1].GetProperty("content").GetString());
    }

    [Fact]
    public async Task SendsCapturedImageAfterToolResult()
    {
        string? body = null;
        _handler = req =>
        {
            using var reader = new StreamReader(req.InputStream);
            body = reader.ReadToEnd();
            return (200, """{"choices":[{"message":{"content":"done"}}]}""");
        };
        var call = new ToolCall("1", "capture_screen", "{}");
        await new OpenAICompatibleProvider(BaseAddress).CompleteWithToolsAsync(new LlmRequest("test", [
            new ChatMessage("assistant", "", ToolCalls: [call]),
            new ChatMessage("tool", "captured", ToolCallId: call.Id, ToolName: call.Name),
            new ChatMessage("user", "image", Images: [new ChatImage("image/png", "AQID")])
        ]), []);
        using var json = JsonDocument.Parse(body!);
        var messages = json.RootElement.GetProperty("messages");
        Assert.Equal("tool", messages[1].GetProperty("role").GetString());
        Assert.Equal("1", messages[1].GetProperty("tool_call_id").GetString());
        Assert.Equal("user", messages[2].GetProperty("role").GetString());
        Assert.Equal("data:image/png;base64,AQID", messages[2].GetProperty("content")[1].GetProperty("image_url").GetProperty("url").GetString());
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
    public async Task CompleteAsync_Sends_Image_As_Data_Url()
    {
        string? body = null;
        _handler = req =>
        {
            using var reader = new StreamReader(req.InputStream);
            body = reader.ReadToEnd();
            return (200, """{"model":"vision","choices":[{"message":{"content":"ok"}}]}""");
        };
        var provider = new OpenAICompatibleProvider(BaseAddress);
        await provider.CompleteAsync(new LlmRequest("vision",
            [new ChatMessage("user", "describe", [new ChatImage("image/png", "YWJj")])]));

        using var json = JsonDocument.Parse(body!);
        var content = json.RootElement.GetProperty("messages")[0].GetProperty("content");
        Assert.Equal("describe", content[0].GetProperty("text").GetString());
        Assert.Equal("data:image/png;base64,YWJj", content[1].GetProperty("image_url").GetProperty("url").GetString());
    }

    [Fact]
    public async Task CompleteStreamingAsync_Reports_Updates_And_Estimated_Rate()
    {
        string? sent = null;
        _handler = req =>
        {
            using var reader = new StreamReader(req.InputStream);
            sent = reader.ReadToEnd();
            return (200, """
                data: {"model":"test","choices":[{"delta":{"reasoning_content":"Checking.","content":"Hello "}}]}

                data: {"choices":[{"delta":{"content":"world"}}]}

                data: {"choices":[],"usage":{"prompt_tokens":12,"completion_tokens":8}}

                data: [DONE]


                """);
        };
        var updates = new List<ChatStreamUpdate>();
        var provider = new OpenAICompatibleProvider(BaseAddress);
        var response = await provider.CompleteStreamingAsync(
            new LlmRequest("test", [new ChatMessage("user", "hi")]),
            update => { updates.Add(update); return Task.CompletedTask; });

        using var requestJson = JsonDocument.Parse(sent!);
        Assert.True(requestJson.RootElement.GetProperty("stream").GetBoolean());
        Assert.True(requestJson.RootElement.GetProperty("stream_options").GetProperty("include_usage").GetBoolean());
        Assert.Equal([ChatStreamKind.Thinking, ChatStreamKind.Content, ChatStreamKind.Content], updates.Select(u => u.Kind));
        Assert.Equal("Hello world", response.Content);
        Assert.Equal(8, response.CompletionTokens);
        Assert.True(response.TokensPerSecond > 0);
        Assert.True(response.IsTokenRateEstimated);
    }

    [Fact]
    public async Task CompleteStreamingAsync_Leaves_Rate_Unavailable_Without_Usage()
    {
        _handler = _ => (200, "data: {\"choices\":[{\"delta\":{\"content\":\"ok\"}}]}\n\ndata: [DONE]\n\n");
        var provider = new OpenAICompatibleProvider(BaseAddress);
        var result = await provider.CompleteStreamingAsync(
            new LlmRequest("test", [new ChatMessage("user", "hi")]), _ => Task.CompletedTask);
        Assert.Equal("ok", result.Content);
        Assert.Null(result.TokensPerSecond);
    }

    [Fact]
    public async Task CompleteStreamingAsync_Rejects_Incomplete_Stream()
    {
        _handler = _ => (200, "data: {\"choices\":[{\"delta\":{\"content\":\"partial\"}}]}\n\n");
        var provider = new OpenAICompatibleProvider(BaseAddress);
        await Assert.ThrowsAsync<IOException>(() => provider.CompleteStreamingAsync(
            new LlmRequest("test", [new ChatMessage("user", "hi")]), _ => Task.CompletedTask));
    }

    [Fact]
    public async Task CompleteStreamingAsync_Retries_Without_Unsupported_Usage_Option()
    {
        var bodies = new List<string>();
        _handler = req =>
        {
            using var reader = new StreamReader(req.InputStream);
            bodies.Add(reader.ReadToEnd());
            return bodies.Count == 1
                ? (400, """{"error":{"message":"stream_options is not supported"}}""")
                : (200, "data: {\"choices\":[{\"delta\":{\"content\":\"ok\"}}]}\n\ndata: [DONE]\n\n");
        };
        var provider = new OpenAICompatibleProvider(BaseAddress);
        var response = await provider.CompleteStreamingAsync(
            new LlmRequest("test", [new ChatMessage("user", "hi")]), _ => Task.CompletedTask);
        Assert.Equal("ok", response.Content);
        Assert.Null(response.TokensPerSecond);
        Assert.Equal(2, bodies.Count);
        Assert.Contains("stream_options", bodies[0]);
        Assert.DoesNotContain("stream_options", bodies[1]);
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