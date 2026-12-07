namespace STTproject.Features.User.MapItem.DTOs;

public sealed class MapSubDistributorItemRow
{
    public int SubdItemId { get; set; }
    public int SubDistributorId { get; set; }
    public string SubItemCode { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public decimal Price { get; set; }
    public string Principal { get; set; } = string.Empty;
    public int CompanyItemId { get; set; }
    public string CompanyItemName { get; set; } = string.Empty;
    public string SubdName { get; set; } = string.Empty;
    public string UomName { get; set; } = string.Empty;
    public DateTime? CreatedDate { get; set; }

    // False for a deactivated item (hidden from entry and import, kept because invoices use it).
    public bool IsActive { get; set; } = true;

    // The company item's stock UOM (conversion 1).
    public string? CompanyStockUomName { get; set; }

    public List<MapSubDistributorUomRow> Uoms { get; set; } = new();

    // Deactivated units of the item (kept because invoices use them).
    public List<string> InactiveUomNames { get; set; } = new();
}

public sealed class MapSubDistributorUomRow
{
    public string UomName { get; set; } = string.Empty;
    public decimal? Price { get; set; }
    // Relative to the company stock UOM (stock UOM = 1).
    public decimal? ConversionToBase { get; set; }

    // This unit is the company stock UOM (matched by name and UOM synonyms, not stored).
    public bool IsStockUom { get; set; }
}