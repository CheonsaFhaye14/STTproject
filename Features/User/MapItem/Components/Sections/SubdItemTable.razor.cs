using Microsoft.AspNetCore.Components;
using STTproject.Features.User.MapItem.DTOs;
using STTproject.Services;
using STTproject.Features.User.MapItem.Services;

namespace STTproject.Features.User.MapItem.Components.Sections;

public partial class SubdItemTable
{
    private enum SubItemSortColumn
    {
        CreatedDate,
        SubItemCode,
        Description,
        UomName,
        SubdName
    }

    private enum SubItemSortOrder
    {
        CreatedDateDesc,
        CreatedDateAsc
    }

    [Parameter] public bool IsSubDistributorSelected { get; set; }
    [Parameter] public IReadOnlyList<MapCompanyItemViewRow> CompanyItems { get; set; } = Array.Empty<MapCompanyItemViewRow>();
    [Parameter] public IReadOnlyList<MapSubDistributorItemRow> SubdItems { get; set; } = Array.Empty<MapSubDistributorItemRow>();
    [Parameter] public int? SelectedCompanyItemIdForFilter { get; set; }
    [Parameter] public EventCallback<int?> SelectedCompanyItemIdForFilterChanged { get; set; }
    [Parameter] public EventCallback<MapSubDistributorItemRow> OnEditItem { get; set; }
    [Parameter] public EventCallback<MapSubDistributorItemRow> OnDeleteItem { get; set; }
    [Parameter] public EventCallback OnClearCompanyItemFilter { get; set; }
    [Parameter] public EventCallback<int> OnMapCompanyItemRequested { get; set; }
    [Parameter] public HashSet<int> CompanyItemsWithStockUom { get; set; } = new();
    // Reactivates a deactivated item (listed under "Inactive items").
    [Parameter] public EventCallback<MapSubDistributorItemRow> OnReactivateItem { get; set; }

    private bool CompanyRequiresStockUom(MapSubDistributorItemRow item) =>
        CompanyItemsWithStockUom.Contains(item.CompanyItemId) || !string.IsNullOrWhiteSpace(item.CompanyStockUomName);

    // Older saves can hold 0.9999996 for 1 (12 × 0.0833333).
    private static decimal? Snapped(decimal? conversion) =>
        conversion is decimal c && c > 0
            ? STTproject.Features.User.MapItem.Components.Modals.AddUom.SnapConversion(c)
            : conversion;

    // The unit is the company stock UOM.
    private static bool IsStockRow(MapSubDistributorItemRow item, MapSubDistributorUomRow u) =>
        u.IsStockUom
        || (!string.IsNullOrWhiteSpace(item.CompanyStockUomName)
            && StockUomSuggester.Canon(u.UomName) == StockUomSuggester.Canon(item.CompanyStockUomName)
            && Snapped(u.ConversionToBase) == 1m);

    // Priced units without a conversion can't be priced.
    private bool HasMissingConversion(MapSubDistributorItemRow item) =>
        CompanyRequiresStockUom(item) && item.Uoms.Any(u => u.ConversionToBase is not > 0);
    // The company item has a price but some unit can't show one (no company price to multiply).
    private bool HasMissingPrice(MapSubDistributorItemRow item) =>
        CompanyRequiresStockUom(item) && item.Uoms.Any(u => u.ConversionToBase is > 0 && u.Price is null);

    // The company item has no stock UOM, so its units are priced at 0.
    private bool IsFreeItem(MapSubDistributorItemRow item) => !CompanyRequiresStockUom(item);

    // Quick "check" filter: rows an admin may need to fix Inactive.
    private enum CheckFilter { All, NoConversion, NoPrice, Free, InactiveUom, Inactive }
    private CheckFilter ActiveCheck { get; set; } = CheckFilter.All;

    // Counts follow the search (and the page's subd / company item filter), not the check filter itself.
    private int noConversionCount, noPriceCount, freeCount, inactiveUomCount, inactiveCount;

    private bool MatchesCheck(MapSubDistributorItemRow item) => ActiveCheck switch
    {
        CheckFilter.Inactive => !item.IsActive,
        CheckFilter.NoConversion => item.IsActive && HasMissingConversion(item),
        CheckFilter.NoPrice => item.IsActive && HasMissingPrice(item),
        CheckFilter.Free => item.IsActive && IsFreeItem(item),
        CheckFilter.InactiveUom => item.IsActive && item.InactiveUomNames.Count > 0,
        _ => item.IsActive
    };

    private bool ShowCheckOption(CheckFilter check, int count) => count > 0 || ActiveCheck == check;

    private void SetCheck(CheckFilter check)
    {
        ActiveCheck = check;
        CurrentPage = 1;
        RefreshFilteredItems();
    }

    private void OnCheckChanged(ChangeEventArgs e) =>
        SetCheck(Enum.TryParse<CheckFilter>(e.Value?.ToString(), out var c) ? c : CheckFilter.All);

    private string SearchText { get; set; } = string.Empty;
    private SubItemSortOrder SortOrder { get; set; } = SubItemSortOrder.CreatedDateDesc;
    private SubItemSortColumn SortColumn { get; set; } = SubItemSortColumn.SubItemCode;
    private bool SortAscending { get; set; } = true;

    // Matches "Label - Value" pairs directly against the raw string.
    private static readonly System.Text.RegularExpressions.Regex UomEntryPattern =
        new(@"([A-Za-z]+)\s*-\s*([\d,]+\.\d+)", System.Text.RegularExpressions.RegexOptions.Compiled);

    private static List<(string Label, string Value)> ParseUomEntries(string? uomText)
    {
        var entries = new List<(string Label, string Value)>();
        if (string.IsNullOrWhiteSpace(uomText))
        {
            return entries;
        }

        foreach (System.Text.RegularExpressions.Match match in UomEntryPattern.Matches(uomText))
        {
            entries.Add((match.Groups[1].Value.Trim(), match.Groups[2].Value.Trim()));
        }

        return entries;
    }

    private IReadOnlyList<MapSubDistributorItemRow>? _lastSubdItemsRef;

    protected override void OnParametersSet()
    {
        if (ReferenceEquals(_lastSubdItemsRef, SubdItems))
        {
            return;
        }

        _lastSubdItemsRef = SubdItems;
        CurrentPage = 1;
        RefreshFilteredItems();
    }

    private List<MapSubDistributorItemRow> _filteredSubdItems = new();
    private void RefreshFilteredItems()
    {
        var searched = SubdItems.Where(MatchesSearch).ToList();

        // The fix-up counts are over active items; inactive ones only count under "Inactive items".
        inactiveCount = searched.Count(i => !i.IsActive);
        noConversionCount = searched.Count(i => i.IsActive && HasMissingConversion(i));
        noPriceCount = searched.Count(i => i.IsActive && HasMissingPrice(i));
        freeCount = searched.Count(i => i.IsActive && IsFreeItem(i));
        inactiveUomCount = searched.Count(i => i.IsActive && i.InactiveUomNames.Count > 0);

        _filteredSubdItems = ApplySort(searched.Where(MatchesCheck)).ToList();
    }

    private void SetSortByColumn(SubItemSortColumn column)
    {
        if (SortColumn == column)
        {
            SortAscending = !SortAscending;
        }
        else
        {
            SortColumn = column;
            SortAscending = true;
        }
        CurrentPage = 1;
        RefreshFilteredItems();
    }

    private void HandleSearchChanged(ChangeEventArgs e)
    {
        SearchText = e.Value?.ToString() ?? string.Empty;

        CurrentPage = 1;

        RefreshFilteredItems();
    }

    private Task HandleSortOrderChanged()
    {
        SortColumn = SubItemSortColumn.CreatedDate;
        SortAscending = SortOrder == SubItemSortOrder.CreatedDateAsc;
        // The table shows a cached, sorted list: rebuild it, or Newest / Oldest changes nothing on screen.
        CurrentPage = 1;
        RefreshFilteredItems();
        return Task.CompletedTask;
    }

    private string GetSortIndicator(SubItemSortColumn column)
    {
        if (SortColumn != column)
        {
            return string.Empty;
        }

        return SortAscending ? " ▲" : " ▼";
    }
    private readonly Dictionary<string, List<(string Label, string Value)>> _uomCache = new();
    private List<(string Label, string Value)> GetUomEntries(string? uomText)
    {
        if (string.IsNullOrWhiteSpace(uomText))
            return new();

        if (_uomCache.TryGetValue(uomText, out var cached))
            return cached;

        var entries = ParseUomEntries(uomText);

        _uomCache[uomText] = entries;

        return entries;
    }

    private async Task HandleEditClicked(MapSubDistributorItemRow item)
    {
        if (OnEditItem.HasDelegate)
        {
            await OnEditItem.InvokeAsync(item);
        }
    }

    private async Task HandleDeleteClicked(MapSubDistributorItemRow item)
    {
        if (OnDeleteItem.HasDelegate)
        {
            await OnDeleteItem.InvokeAsync(item);
        }
    }

    private int CurrentPage { get; set; } = 1;
    private const int PageSize = 50;

    private int TotalPages =>
        Math.Max(1, (int)Math.Ceiling(
            _filteredSubdItems.Count / (double)PageSize));

    private IEnumerable<MapSubDistributorItemRow> PagedItems =>
        _filteredSubdItems
            .Skip((CurrentPage - 1) * PageSize)
            .Take(PageSize);

    private async Task MapSelectedCompanyItemAsync()
    {
        if (!SelectedCompanyItemIdForFilter.HasValue || !OnMapCompanyItemRequested.HasDelegate)
        {
            return;
        }

        await OnMapCompanyItemRequested.InvokeAsync(SelectedCompanyItemIdForFilter.Value);
    }

    private int GetEmptyStateColumnSpan()
        => IsSubDistributorSelected ? 4 : 5;

    private IEnumerable<MapSubDistributorItemRow> ApplySort(IEnumerable<MapSubDistributorItemRow> items)
    {
        if (SortColumn == SubItemSortColumn.CreatedDate)
        {
            return SortAscending
                ? items.OrderBy(item => item.CreatedDate ?? DateTime.MinValue).ThenBy(item => item.SubItemCode)
                : items.OrderByDescending(item => item.CreatedDate ?? DateTime.MinValue).ThenBy(item => item.SubItemCode);
        }

        return SortColumn switch
        {
            SubItemSortColumn.SubItemCode => SortAscending
                ? items.OrderBy(item => item.SubItemCode).ThenBy(item => item.Description)
                : items.OrderByDescending(item => item.SubItemCode).ThenBy(item => item.Description),
            SubItemSortColumn.Description => SortAscending
                ? items.OrderBy(item => item.Description).ThenBy(item => item.SubItemCode)
                : items.OrderByDescending(item => item.Description).ThenBy(item => item.SubItemCode),
            SubItemSortColumn.UomName => SortAscending
                ? items.OrderBy(item => item.UomName).ThenBy(item => item.SubItemCode)
                : items.OrderByDescending(item => item.UomName).ThenBy(item => item.SubItemCode),
            SubItemSortColumn.SubdName => SortAscending
                ? items.OrderBy(item => item.SubdName).ThenBy(item => item.SubItemCode)
                : items.OrderByDescending(item => item.SubdName).ThenBy(item => item.SubItemCode),
            _ => items
        };
    }

    private bool MatchesSearch(MapSubDistributorItemRow item)
    {
        if (string.IsNullOrWhiteSpace(SearchText))
        {
            return true;
        }

        var search = SearchText.Trim();
        return ContainsIgnoreCase(item.SubItemCode, search)
            || ContainsIgnoreCase(item.Description, search)
            || ContainsIgnoreCase(item.UomName, search)
            || (!IsSubDistributorSelected && ContainsIgnoreCase(item.SubdName, search));
    }

    private static bool ContainsIgnoreCase(string? value, string search)
    {
        return !string.IsNullOrEmpty(value) && value.Contains(search, StringComparison.OrdinalIgnoreCase);
    }

    // One line of the UOM cell: name, size in stock units, price.
    private sealed record UomLine(string Name, string Conversion, string Price, string Kind, string Tooltip);

    // The item's units as small lines.
    private static List<UomLine> UomLines(MapSubDistributorItemRow item)
    {
        var stock = item.CompanyStockUomName?.Trim();
        var free = string.IsNullOrWhiteSpace(stock);
        var lines = new List<UomLine>();

        // Company stock price, worked back from any priced unit (unit price = stock price × conversion).
        var stockPrice = item.Uoms
            .Where(u => u.Price is not null && u.ConversionToBase is > 0)
            .Select(u => u.Price!.Value / u.ConversionToBase!.Value)
            .Cast<decimal?>()
            .FirstOrDefault();

        static string Short(decimal v) => v.ToString(v >= 100 ? "#,0.##" : "0.####", System.Globalization.CultureInfo.InvariantCulture);
        string PriceText(decimal? p) => free ? "Free" : p is decimal v ? $"₱{v:N2}" : "-";

        if (!free && !item.Uoms.Any(u => IsStockRow(item, u)))
        {
            lines.Add(new UomLine(stock!, "1", PriceText(stockPrice), "implicit",
                $"Company stock UOM ({stock}) · always 1 · not saved as a unit"));
        }

        foreach (var u in item.Uoms
                     .OrderByDescending(u => IsStockRow(item, u))
                     .ThenByDescending(u => u.ConversionToBase ?? decimal.MinValue))
        {
            if (!free && IsStockRow(item, u))
            {
                lines.Add(new UomLine(u.UomName, "1", PriceText(u.Price), "stock", $"Company stock UOM ({stock}) · conversion 1"));
            }
            else if (Snapped(u.ConversionToBase) is not decimal c || c <= 0)
            {
                lines.Add(new UomLine(u.UomName, "no conversion", "no conversion", "missing", "No conversion: this unit can't be priced"));
            }
            else
            {
                var bundle = !free && StockUomSuggester.Canon(u.UomName) == StockUomSuggester.Canon(stock) && c != 1m;
                lines.Add(new UomLine(u.UomName, free ? Short(c) : $"{Short(c)} {stock}", PriceText(u.Price),
                    bundle ? "bundle" : "unit",
                    bundle
                        ? $"Bundle: 1 {u.UomName} = {Short(c)} {stock} (e.g. buy 1 take 1)"
                        : free ? $"Free item · 1 {u.UomName} = {Short(c)}" : $"1 {u.UomName} = {Short(c)} {stock}"));
            }
        }

        return lines;
    }
}