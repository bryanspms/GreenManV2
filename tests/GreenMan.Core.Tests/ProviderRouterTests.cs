using GreenMan.Core.AI;
using GreenMan.Core.Interfaces;
using Xunit;

namespace GreenMan.Core.Tests;

public class ProviderRouterTests
{
    private sealed class FakeProvider(ProviderKind kind) : ILlmProvider
    {
        public ProviderKind Kind => kind;
        public List<LlmRequest> Requests { get; } = [];

        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>(kind == ProviderKind.Local ? ["qwen3-vl:4b-instruct"] : ["gpt-4o"]);

        public Task<ChatResponseMetrics> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default)
{
        Requests.Add(request);
        return Task.FromResult(new ChatResponseMetrics(
            TimeSpan.Zero, // Elapsed
            TimeSpan.Zero, // TimeToFirstToken
            0,             // PromptTokens
            0,             // CompletionTokens
            Kind,
            request.Model
        ));
}
    }

    private static (ProviderRouter Router, FakeProvider Local, FakeProvider Cloud) CreateRouter()
    {
        var local = new FakeProvider(ProviderKind.Local);
        var cloud = new FakeProvider(ProviderKind.Cloud);
        var router = new ProviderRouter();
        router.Register(ProviderKind.Local, local);
        router.Register(ProviderKind.Cloud, cloud);
        return (router, local, cloud);
    }

    [Theory]
    [InlineData("local:qwen3-vl:4b-instruct", ProviderKind.Local, "qwen3-vl:4b-instruct")]
    [InlineData("cloud:gpt-4o", ProviderKind.Cloud, "gpt-4o")]
    [InlineData("LOCAL:llama3.2", ProviderKind.Local, "llama3.2")] // prefix is case-insensitive
    public void TrySplit_Resolves_Tagged_Model_Id(string tagged, ProviderKind expectedKind, string expectedBare)
    {
        var (router, _, _) = CreateRouter();
        Assert.True(router.TrySplit(tagged, out var kind, out var bare));
        Assert.Equal(expectedKind, kind);
        Assert.Equal(expectedBare, bare);
    }

    [Theory]
    [InlineData("gpt-4o")]           // no tag
    [InlineData("")]
    [InlineData("remote:gpt-4o")]   // unknown tag
    public void TrySplit_Rejects_Untagged_Or_Unknown_Tags(string tagged)
    {
        var (router, _, _) = CreateRouter();
        Assert.False(router.TrySplit(tagged, out _, out _));
    }

    [Fact]
    public async Task CompleteAsync_Routes_To_Provider_Matching_Tag()
    {
        var (router, local, cloud) = CreateRouter();

        var localResp = await router.CompleteAsync(new LlmRequest(
            "local:qwen3-vl:4b-instruct", [new ChatMessage("user", "hi")], ProviderKind.Local));
        var cloudResp = await router.CompleteAsync(new LlmRequest(
            "cloud:gpt-4o", [new ChatMessage("user", "hi")], ProviderKind.Cloud));

        Assert.Equal("qwen3-vl:4b-instruct", localResp.ModelName);
        Assert.Equal("qwen3-vl:4b-instruct", local.Requests[0].Model);
        Assert.Equal(ProviderKind.Local, localResp.ProviderType);
        Assert.Equal("gpt-4o", cloudResp.ModelName);
        Assert.Equal("gpt-4o", cloud.Requests[0].Model);
        Assert.Equal(ProviderKind.Cloud, cloudResp.ProviderType);
    }

    [Fact]
    public async Task CompleteAsync_Throws_For_Untagged_Model()
    {
        var (router, _, _) = CreateRouter();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            router.CompleteAsync(new LlmRequest("gpt-4o", [new ChatMessage("user", "hi")])));
    }

    [Fact]
    public async Task ListAllModelsAsync_Tags_Models_By_Source()
    {
        var (router, _, _) = CreateRouter();
        var models = await router.ListAllModelsAsync();
        Assert.Equal(["local:qwen3-vl:4b-instruct", "cloud:gpt-4o"], models);
    }

    [Fact]
    public async Task TryResolveProvider_Fails_When_Kind_Not_Registered()
    {
        var router = new ProviderRouter(); // nothing registered
        Assert.False(router.TryResolveProvider("local:qwen3-vl", out _));
        Assert.False(router.TryResolveProvider("cloud:gpt-4o", out _));
        Assert.False(router.TryResolveProvider("gpt-4o", out _));
    }
}