namespace GreenMan.Core.Interfaces;

public interface IWorkspaceService
{
    string? WorkspacePath { get; }
    Task<bool> SelectWorkspaceAsync(CancellationToken cancellationToken = default);
}
