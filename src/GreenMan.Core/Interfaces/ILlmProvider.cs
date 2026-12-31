using GreenMan.Core.Models;
using GreenMan.Core.AI;
namespace GreenMan.Core.Interfaces;

public enum ProviderKind { Local, Cloud }

public record ChatMessage(string Role, string Content);

public record LlmRequest(
    string Model,
    IReadOnlyList<ChatMessage> Messages,
    ProviderKind Kind = ProviderKind.Local);

public record LlmResponse(
    string Content,
    string Model,
    ProviderKind Kind,
    TimeSpan Elapsed);


public interface ILlmProvider
{
    ProviderKind Kind { get; }
    Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken cancellationToken = default);
    Task<ChatResponseMetrics> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default);
}
