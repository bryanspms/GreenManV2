using System.Text;

namespace GreenMan.Core.Orchestration;

public static class UnifiedDiff
{
    public static string Create(string? before, string after)
    {
        if (before is null && after.Length == 0)
            return "diff --git a/file b/file\nnew file mode 100600\n";
        var oldLines = Lines(before ?? string.Empty);
        var newLines = Lines(after);
        var result = new StringBuilder();
        result.Append(before is null ? "--- /dev/null\n" : "--- a/file\n");
        result.Append("+++ b/file\n");
        result.Append($"@@ -{(oldLines.Count == 0 ? 0 : 1)},{oldLines.Count} +{(newLines.Count == 0 ? 0 : 1)},{newLines.Count} @@\n");
        AddLines(result, oldLines, '-', before);
        AddLines(result, newLines, '+', after);
        return result.ToString();
    }

    private static List<string> Lines(string text)
    {
        if (text.Length == 0) return [];
        var lines = text.Split('\n').ToList();
        if (text.EndsWith('\n')) lines.RemoveAt(lines.Count - 1);
        return lines;
    }

    private static void AddLines(StringBuilder result, List<string> lines, char prefix, string? content)
    {
        for (var index = 0; index < lines.Count; index++)
        {
            result.Append(prefix).Append(lines[index]).Append('\n');
            if (index == lines.Count - 1 && content is not null && !content.EndsWith('\n'))
                result.Append("\\ No newline at end of file\n");
        }
    }
}
