using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using GreenMan.Core.Interfaces;
using UglyToad.PdfPig;

namespace GreenMan.Core.Documents;

public sealed class DocumentReaderService : IDocumentReaderService
{
    public const long MaxFileBytes = 20 * 1024 * 1024;
    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".json", ".csv", ".cs", ".py", ".js", ".ts",
        ".html", ".xml", ".yaml", ".yml", ".log"
    };

    public async Task<DocumentReadResult> ReadAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var extension = Path.GetExtension(path).ToLowerInvariant();
        var file = new FileInfo(path);
        if (file.Length > MaxFileBytes)
            throw new InvalidDataException($"File exceeds the {MaxFileBytes / 1024 / 1024} MB attachment limit.");

        string content;
        string mediaType;
        if (TextExtensions.Contains(extension))
        {
            content = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
            mediaType = "text/plain";
        }
        else if (extension is ".png" or ".jpg" or ".jpeg" or ".webp")
        {
            content = Convert.ToBase64String(await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false));
            mediaType = extension switch
            {
                ".png" => "image/png",
                ".webp" => "image/webp",
                _ => "image/jpeg"
            };
        }
        else if (extension == ".pdf")
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var pdf = PdfDocument.Open(path);
            content = string.Join("\n\n", pdf.GetPages().Select(page => page.Text));
            mediaType = "text/plain";
        }
        else if (extension == ".docx")
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var document = WordprocessingDocument.Open(path, false);
            var body = document.MainDocumentPart?.Document?.Body
                ?? throw new InvalidDataException("The Word document has no body.");
            content = string.Join("\n", body.Descendants<Paragraph>().Select(paragraph => paragraph.InnerText));
            mediaType = "text/plain";
        }
        else
        {
            throw new NotSupportedException($"Unsupported file type: {extension}");
        }

        return new DocumentReadResult(Path.GetFileName(path), content, mediaType);
    }
}
