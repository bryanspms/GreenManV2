using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using GreenMan.Core.Documents;
using GreenMan.Core.Interfaces;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;
using Xunit;

namespace GreenMan.Core.Tests;

public sealed class DocumentReaderTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "greenman-tests-" + Guid.NewGuid());
    private readonly DocumentReaderService _reader = new();

    public DocumentReaderTests() => Directory.CreateDirectory(_directory);

    [Fact]
    public async Task Reads_Text_And_Image()
    {
        var textPath = Path.Combine(_directory, "notes.MD");
        var imagePath = Path.Combine(_directory, "image.webp");
        await File.WriteAllTextAsync(textPath, "hello\nworld");
        await File.WriteAllBytesAsync(imagePath, [1, 2, 3]);
        var text = await _reader.ReadAsync(textPath);
        var image = await _reader.ReadAsync(imagePath);
        Assert.Equal("hello\nworld", text.Content);
        Assert.Equal("text/plain", text.MediaType);
        Assert.Equal("AQID", image.Content);
        Assert.Equal("image/webp", image.MediaType);
    }

    [Fact]
    public async Task Reads_Word_Paragraphs()
    {
        var path = Path.Combine(_directory, "test.docx");
        using (var doc = WordprocessingDocument.Create(path, DocumentFormat.OpenXml.WordprocessingDocumentType.Document))
        {
            var part = doc.AddMainDocumentPart();
            part.Document = new Document(new Body(
                new Paragraph(new Run(new Text("First"))),
                new Paragraph(new Run(new Text("Second")))));
            part.Document.Save();
        }
        Assert.Equal("First\nSecond", (await _reader.ReadAsync(path)).Content);
    }

    [Fact]
    public async Task Reads_Pdf_Pages()
    {
        var path = Path.Combine(_directory, "test.pdf");
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        builder.AddPage(300, 300).AddText("PDF content", 12, new PdfPoint(20, 200), font);
        await File.WriteAllBytesAsync(path, builder.Build());
        Assert.Contains("PDF content", (await _reader.ReadAsync(path)).Content);
    }

    [Fact]
    public void Builds_Message_Containing_Text_And_Image_Attachments()
    {
        var result = AttachmentMessageBuilder.Create("Summarize",
        [
            new DocumentReadResult("notes.txt", "document text", "text/plain"),
            new DocumentReadResult("photo.png", "YWJj", "image/png")
        ]);
        Assert.Contains("notes.txt", result.Content);
        Assert.Contains("document text", result.Content);
        Assert.DoesNotContain("YWJj", result.Content);
        var image = Assert.Single(result.Images!);
        Assert.Equal("image/png", image.MediaType);
        Assert.Equal("YWJj", image.Base64Data);
    }

    [Fact]
    public async Task Rejects_Unsupported_And_Oversized_Files()
    {
        var unsupported = Path.Combine(_directory, "test.exe");
        await File.WriteAllTextAsync(unsupported, "x");
        await Assert.ThrowsAsync<NotSupportedException>(() => _reader.ReadAsync(unsupported));
        var oversized = Path.Combine(_directory, "large.txt");
        using (var stream = File.Create(oversized)) stream.SetLength(DocumentReaderService.MaxFileBytes + 1);
        await Assert.ThrowsAsync<InvalidDataException>(() => _reader.ReadAsync(oversized));
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);
}
