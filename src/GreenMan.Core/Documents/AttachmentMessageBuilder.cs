using GreenMan.Core.Interfaces;

namespace GreenMan.Core.Documents;

public static class AttachmentMessageBuilder
{
    public static ChatMessage Create(string prompt, IReadOnlyList<DocumentReadResult> attachments)
    {
        var documents = attachments.Where(a => !a.MediaType.StartsWith("image/", StringComparison.Ordinal))
            .Select(a => $"\n\n--- Attachment: {a.FileName} ---\n{a.Content}\n--- End attachment ---");
        var images = attachments.Where(a => a.MediaType.StartsWith("image/", StringComparison.Ordinal))
            .Select(a => new ChatImage(a.MediaType, a.Content)).ToArray();
        return new ChatMessage("user", prompt + string.Concat(documents), images.Length == 0 ? null : images);
    }
}
