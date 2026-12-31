using System.Text.RegularExpressions;

namespace GreenMan.Core.Security;

/// <summary>Removes common credential and personal-data patterns; this is not a guarantee of anonymization.</summary>
public static partial class PiiScrubber
{
    public static string Scrub(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        value = PrivateKeys().Replace(value, "[REDACTED PRIVATE KEY]");
        value = BearerTokens().Replace(value, "$1[REDACTED]");
        value = SecretAssignments().Replace(value, "$1[REDACTED]");
        value = EmailAddresses().Replace(value, "[REDACTED EMAIL]");
        return value;
    }

    [GeneratedRegex(@"-----BEGIN [^\r\n-]*PRIVATE KEY-----[\s\S]*?(?:-----END [^\r\n-]*PRIVATE KEY-----|\z)", RegexOptions.IgnoreCase, 1000)]
    private static partial Regex PrivateKeys();

    [GeneratedRegex(@"(\bBearer\s+)[^\s""']+", RegexOptions.IgnoreCase, 1000)]
    private static partial Regex BearerTokens();

    [GeneratedRegex(@"(\b[A-Z0-9_-]*(?:password|passwd|secret|token|api[_-]?key|access[_-]?key|authorization)[A-Z0-9_-]*\b[""']?[^\S\r\n]*[:=][^\S\r\n]*)(?:""[^""\r\n]*""|'[^'\r\n]*'|[^\r\n]*)", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking, 1000)]
    private static partial Regex SecretAssignments();

    [GeneratedRegex(@"\b[A-Z0-9._%+-]+@[A-Z0-9.-]+\.[A-Z]{2,}\b", RegexOptions.IgnoreCase, 1000)]
    private static partial Regex EmailAddresses();
}
