namespace GreenMan.Core.Interfaces;

public record DocumentReadResult(string FileName, string Content, string MediaType);

public interface IDocumentReaderService
{
    Task<DocumentReadResult> ReadAsync(string path, CancellationToken cancellationToken = default);
}
