using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace STTproject.Services;

// What makes an error "the same problem" apart from its type, field and where it came from.
public sealed record ErrorIdentity(string? Value, string? Context = null);

// Stable identity of an import error across batches.
public static class ImportErrorFingerprint
{
    public const string Version = "v1";
    public const int MaxPartLength = 200;

    // Unit Separator: not something a spreadsheet cell realistically holds.
    private const char Separator = '\u001F';

    private static readonly Regex WhitespaceRun = new(@"[\s\u001F]+", RegexOptions.Compiled);

    public static string Compute(
        string importType,
        int? subDistributorId,
        string errorType,
        string? fieldName,
        ErrorIdentity identity)
    {
        var text = string.Join(
            Separator,
            Version,
            Normalize(importType),
            subDistributorId?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
            Normalize(errorType),
            Normalize(fieldName),
            Normalize(identity.Value),
            Normalize(identity.Context));

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    // Trim, collapse inner whitespace, upper-case, cap at MaxPartLength.
    public static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        var normalized = WhitespaceRun.Replace(text.Trim(), " ").ToUpperInvariant();
        return normalized.Length <= MaxPartLength ? normalized : normalized[..MaxPartLength];
    }
}