namespace STTproject.Features.Admin.CompanyItem.Components.Modals;

// "How to fix" text per error type, keyed by the labels from NormalizeMessageType in ImportCompanyItemsResult.
public static class CompanyItemImportErrorHelp
{
    private const string Again = "then import the file again.";

    private static readonly Dictionary<string, string> ByType = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Conflicting Prices In File"] = $"The file has two different prices for the same item, price list and date. Keep one price for that date, {Again}",
        ["Conflicts With Price History"] = $"The price history already has a different price on that date. If the file is wrong, correct the price. If the saved price is wrong, fix it on Price Changes. Then import the file again.",
        ["Pending Scheduled Change"] = $"This item has a scheduled price that hasn't taken effect yet. Remove it on Price Changes or wait until it applies, {Again}",
        ["Cannot Create Item (Missing Details)"] = $"This item code is new, so its rows need an item name, a Stock UOM and a principal (or pick the principal before importing). Fill them in, {Again}",
        ["New Item Has Inconsistent Rows"] = $"All rows of a new item must use the same Stock UOM and principal. Make them match, {Again}",
        ["New Item Needs A Current Price"] = $"A new item needs at least one row dated today or earlier (or with no date), so it has a current price. Add one, {Again}",
        ["Effectivity Date"] = $"Use a real date such as 03/15/2026 or 2026-03-15, or leave it blank for today, {Again}",
        ["Principal Mismatch"] = $"The item already belongs to another principal, and an import never changes it. Correct the principal in the file (or pick the right one before importing), {Again}",
        ["Price Required"] = $"Fill in a price on every row listed, {Again}",
        ["KCPI Price Configuration"] = $"For KCPI, put the Regional price in Sheet 1 Price and the National price in List Price, and leave Price empty. A new KCPI item needs both. Fix the rows, {Again}",
        ["Price And List Price Both Given"] = $"For principals other than KCPI, fill in either Price or List Price on a row, not both, {Again}",
        ["CompanyItem Code Required"] = $"Fill in the item code on the rows listed, {Again}",
        ["Invalid Price"] = $"Use a plain number for the price (for example 1250.50), with no letters, {Again}",
        ["Save Failed"] = "Something went wrong while saving. Try committing again. If it keeps failing, send the error to the Entriel team.",
        ["Stock UOM Could Not Be Set"] = "The prices were saved but the Stock UOM was not. Set it on Company Items."
    };

    public static string? For(string? type) =>
        type is not null && ByType.TryGetValue(type, out var help) ? help : null;
}
