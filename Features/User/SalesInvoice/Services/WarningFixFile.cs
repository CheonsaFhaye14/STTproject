using System.Globalization;
using System.Text.RegularExpressions;
using STTproject.Features.User.SalesInvoice.DTOs;

namespace STTproject.Features.User.SalesInvoice.Services;

// The warning report doubles as a fix file.
public static partial class WarningFixFile
{
    // Every appended column starts with this prefix.
    public const string Prefix = "Fix - ";
    public const string WarningHeader = "Fix - Warning";
    public const string PickCustomerHeader = "Fix - Pick Customer";
    public const string PickItemHeader = "Fix - Pick Item";
    public const string StatusHeader = "Fix - Status";
    public const string SourceRowHeader = "Fix - Source Row";

    // Hidden sheet holding the dropdown lists.
    public const string PicksSheetName = "_Picks";

    // Excel compares data-validation list entries up to 255 characters.
    private const int MaxLabelLength = 255;

    public static bool IsFixHeader(string? header) =>
        header is not null && header.TrimStart().StartsWith(Prefix, StringComparison.OrdinalIgnoreCase);

    public static string CustomerLabel(CustomerCandidateOption c)
    {
        var text = string.IsNullOrWhiteSpace(c.Address)
            ? $"{c.CustomerCode} - {c.CustomerName}"
            : $"{c.CustomerCode} - {c.CustomerName} · {c.Address}";
        return WithToken(text, $"[C:{c.CustomerId.ToString(CultureInfo.InvariantCulture)}]");
    }

    public static string ItemLabel(ItemCandidateOption c) =>
        WithToken($"{c.SubdItemCode} - {c.ItemName} · {c.UomName} @ ₱{c.UnitPrice.ToString("N2", CultureInfo.InvariantCulture)}",
            $"[I:{c.SubdItemId.ToString(CultureInfo.InvariantCulture)}/U:{c.ItemsUomId.ToString(CultureInfo.InvariantCulture)}]");

    private static string WithToken(string text, string token)
    {
        text = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
        var room = MaxLabelLength - token.Length - 1;
        if (text.Length > room) text = text[..Math.Max(0, room - 1)].TrimEnd() + "…";
        return $"{text} {token}";
    }

    public enum PickState { Blank, Valid, Unreadable }

    public static PickState ParseCustomer(string? value, out int customerId)
    {
        customerId = 0;
        if (string.IsNullOrWhiteSpace(value)) return PickState.Blank;
        var m = CustomerTokenRegex().Match(value);
        return m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out customerId)
            ? PickState.Valid : PickState.Unreadable;
    }

    public static PickState ParseItem(string? value, out int subdItemId, out int itemsUomId)
    {
        subdItemId = 0;
        itemsUomId = 0;
        if (string.IsNullOrWhiteSpace(value)) return PickState.Blank;
        var m = ItemTokenRegex().Match(value);
        return m.Success
               && int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out subdItemId)
               && int.TryParse(m.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out itemsUomId)
            ? PickState.Valid : PickState.Unreadable;
    }

    // The 0-based column of a fix header in a sheet's raw headers, or -1.
    public static int FindColumn(IReadOnlyList<string> rawHeaders, string header)
    {
        for (var i = rawHeaders.Count - 1; i >= 0; i--)
            if (string.Equals(rawHeaders[i]?.Trim(), header, StringComparison.OrdinalIgnoreCase))
                return i;
        return -1;
    }

    // The readable part of a pick, without its ID token: "C1 - ONE [C:1]" → "C1 - ONE".
    public static string StripToken(string value) => AnyTokenRegex().Replace(value, string.Empty).Trim();

    [GeneratedRegex(@"\s*\[(?:C:\d+|I:\d+/U:\d+)\]\s*$")]
    private static partial Regex AnyTokenRegex();

    [GeneratedRegex(@"\[C:(\d+)\]\s*$")]
    private static partial Regex CustomerTokenRegex();

    [GeneratedRegex(@"\[I:(\d+)/U:(\d+)\]\s*$")]
    private static partial Regex ItemTokenRegex();
}
