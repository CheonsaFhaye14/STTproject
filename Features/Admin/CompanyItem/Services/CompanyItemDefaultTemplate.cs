using STTproject.Features.Admin.ImportTemplate.DTOs;
using STTproject.Features.Admin.ImportTemplate.Services;

namespace STTproject.Features.Admin.CompanyItem.Services;

// The headers the importer accepted before templates, seeded as the global Company Item template
// so existing files keep working. Keep these lists complete: removing an alias breaks old files.
public static class CompanyItemDefaultTemplate
{
    public const string TemplateName = "Company Item - Global";

    public static readonly IReadOnlyList<(string FieldKey, string[] Aliases)> Fields = new[]
    {
        ("CompanyItemCode", new[]
        {
            "SKU", "Sku Code", "CompanyItemCode", "CompanyItem Code",
            "code", "Item Code", "ItemCode", "item code"
        }),
        ("CompanyItemName", new[]
        {
            "SKU Description", "Item Description", "CompanyItemName", "CompanyItem Name",
            "name", "Item Name", "ItemName", "item name"
        }),
        ("StockUom", new[]
        {
            "UOM", "StockUomName", "Stock UOM", "Standard UOM", "Company Stock UOM", "Stock Unit",
            "stock uom", "stock uom name"
        }),
        ("PPG", new[] { "PPG" }),
        ("Category", new[] { "Category", "Categories" }),
        ("Principal", new[] { "Principal", "Principals" }),
        ("Price", new[] { "Price", "Stock Price", "SPrice" }),
        ("RegionalPrice", new[] { "Regional Price", "Regional Stock Price", "Stock Price Regional", "Sheet 1 Price" }),
        ("NationalPrice", new[] { "National Price", "National Stock Price", "Stock Price National", "List Price" }),
        ("EffectivityDate", new[] { "Effectivity Date", "Effective Date", "Effectivity" }),
    };

    public static ImportTemplateEditDto Build()
    {
        var sheet = new ImportTemplateSheetEditDto
        {
            SheetLabel = "Items",
            // The importer used to read only the first worksheet.
            SheetMatchMode = SheetMatchModes.Position,
            SheetMatchValue = "1",
            HeaderRowMode = HeaderRowModes.Automatic,
            HeaderRowCount = 1,
            IsRequired = true,
        };

        foreach (var (fieldKey, aliases) in Fields)
        {
            // Matching ignores case and separators, so spellings that normalize alike are kept once.
            var distinct = aliases
                .GroupBy(TemplateSheetResolver.Norm)
                .Select(g => g.First())
                .ToList();

            sheet.Columns.Add(new ImportTemplateColumnEditDto
            {
                HeaderText = distinct[0],
                FieldKey = fieldKey,
                RuleType = ColumnRuleTypes.Direct,
                IsRequired = fieldKey == "CompanyItemCode",
                Aliases = distinct.Skip(1)
                    .Select((a, i) => new ImportTemplateAliasEditDto { AliasText = a, SortOrder = i + 1 })
                    .ToList(),
            });
        }

        return new ImportTemplateEditDto
        {
            ImportType = "CompanyItem",
            TemplateName = TemplateName,
            IsActive = true,
            Sheets = { sheet },
        };
    }
}
