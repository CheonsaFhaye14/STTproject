using ClosedXML.Excel;
using STTproject.Features.Admin.CompanyItem.Services;
using STTproject.Features.Admin.ImportTemplate.DTOs;
using STTproject.Features.Admin.ImportTemplate.Services;
using STTproject.Features.Admin.ImportTemplate.Validators;
using Xunit;

namespace STTproject.Tests.ImportTemplate;

public class CompanyItemTemplateTests
{
    // The importer's header lists before templates. Kept here on purpose, separate from the seed,
    // so dropping an alias from CompanyItemDefaultTemplate fails this test.
    private static readonly (string Field, string[] Aliases)[] LegacyHeaders =
    {
        ("CompanyItemCode", new[] { "SKU", "Sku Code", "CompanyItemCode", "CompanyItem Code", "code", "Item Code", "ItemCode", "item code" }),
        ("CompanyItemName", new[] { "SKU Description", "Item Description", "CompanyItemName", "CompanyItem Name", "name", "Item Name", "ItemName", "item name" }),
        ("StockUom", new[] { "UOM", "StockUomName", "Stock UOM", "Standard UOM", "Company Stock UOM", "Stock Unit", "stock uom", "stock uom name" }),
        ("PPG", new[] { "PPG" }),
        ("Category", new[] { "Category", "Categories" }),
        ("Principal", new[] { "Principal", "Principals" }),
        ("Price", new[] { "Price", "Stock Price", "SPrice" }),
        ("RegionalPrice", new[] { "Regional Price", "Regional Stock Price", "Stock Price Regional", "Sheet 1 Price" }),
        ("NationalPrice", new[] { "National Price", "National Stock Price", "Stock Price National", "List Price" }),
        ("EffectivityDate", new[] { "Effectivity Date", "Effective Date", "Effectivity" }),
    };

    public static IEnumerable<object[]> EveryLegacyAlias() =>
        LegacyHeaders.SelectMany(h => h.Aliases.Select(a => new object[] { h.Field, a }));

    [Theory]
    [MemberData(nameof(EveryLegacyAlias))]
    public void Seeded_template_still_matches_every_old_header(string field, string alias)
    {
        var columns = CompanyItemDefaultTemplate.Build().Sheets.Single().Columns;
        var owner = columns.Single(c => c.HeaderTexts.Any(h => TemplateSheetResolver.Norm(h) == TemplateSheetResolver.Norm(alias)));
        Assert.Equal(field, owner.FieldKey);
    }

    [Fact]
    public void Seeded_template_passes_template_validation()
    {
        var dto = CompanyItemDefaultTemplate.Build();
        Assert.Empty(ImportTemplateValidator.Validate(dto));
        Assert.Empty(ImportTemplateValidator.ValidateScope(dto.ImportType, dto.SubDistributorId, dto.Principal));
        Assert.True(dto.IsGlobalDefault);
    }

    // Template-save price rules

    private static ImportTemplateEditDto TemplateWith(string? principal, params string[] priceFields) => new()
    {
        ImportType = "CompanyItem",
        Principal = principal,
        Sheets =
        {
            new ImportTemplateSheetEditDto
            {
                SheetLabel = "Items",
                SheetMatchMode = SheetMatchModes.Any,
                // Name, Stock UOM and Principal are always mapped here so only prices vary.
                Columns = new[] { "CompanyItemCode", "CompanyItemName", "StockUom", "Principal" }.Concat(priceFields)
                    .Select(f => new ImportTemplateColumnEditDto { FieldKey = f, HeaderText = f })
                    .ToList()
            }
        }
    };

    [Theory]
    [InlineData(null, new[] { "Price", "RegionalPrice", "NationalPrice" }, true)]
    [InlineData(null, new[] { "RegionalPrice", "NationalPrice" }, false)]
    [InlineData(null, new[] { "Price" }, false)]
    [InlineData("KCPI", new[] { "RegionalPrice", "NationalPrice" }, true)]
    [InlineData("kcpi", new[] { "RegionalPrice", "NationalPrice" }, true)]
    [InlineData("KCPI", new[] { "NationalPrice" }, false)]
    [InlineData("KCPI", new[] { "Price" }, false)]
    [InlineData("Other Co", new[] { "Price" }, true)]
    [InlineData("Other Co", new[] { "NationalPrice" }, false)]
    public void Template_price_mapping_depends_on_scope(string? principal, string[] prices, bool valid)
    {
        var errors = ImportTemplateValidator.Validate(TemplateWith(principal, prices));
        Assert.Equal(valid, errors.Count == 0);
    }

    [Theory]
    [InlineData(null, "Stock Price is required for the global template.", 3)]
    [InlineData("KCPI", "Regional Price is required for the KCPI template.", 2)]
    [InlineData("Other Co", "Stock Price is required for the Other Co template.", 1)]
    public void Missing_prices_are_listed_once_for_the_template_scope(string? principal, string expected, int priceErrors)
    {
        var errors = ImportTemplateValidator.Validate(TemplateWith(principal));

        Assert.DoesNotContain(errors, e => e.StartsWith("One of"));
        Assert.Contains(expected, errors);
        Assert.Equal(priceErrors, errors.Count);
    }

    [Theory]
    [InlineData(null, new[] { "Company Item Name", "Stock UOM", "Principal" })]
    [InlineData("KCPI", new[] { "Company Item Name", "Stock UOM" })]
    [InlineData("Other Co", new[] { "Company Item Name", "Stock UOM" })]
    public void Item_details_are_required_by_scope(string? principal, string[] expected)
    {
        var dto = new ImportTemplateEditDto
        {
            ImportType = "CompanyItem",
            Principal = principal,
            Sheets = { new ImportTemplateSheetEditDto { SheetMatchMode = SheetMatchModes.Any } }
        };

        var missing = ImportTemplateValidator.CompanyItemFieldErrors(dto.Sheets[0], dto)
            .Select(m => m.Replace(" is required.", ""))
            .Where(m => !m.Contains("Price"))
            .ToArray();

        Assert.Equal(expected, missing);
    }

    [Fact]
    public void Company_item_rules_only_apply_to_company_item_templates()
    {
        var dto = TemplateWith(null, "Price");
        Assert.Empty(ImportTemplateValidator.CompanyItemFieldErrors(dto.Sheets[0], new ImportTemplateEditDto { ImportType = "Customer" }));
    }

    // A file only needs one price, even under the global template that maps all three.

    private static XLWorkbook Book(params string[][] rows)
    {
        var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("Items");
        for (var r = 0; r < rows.Length; r++)
            for (var c = 0; c < rows[r].Length; c++)
                ws.Cell(r + 1, c + 1).Value = rows[r][c];
        return wb;
    }

    [Fact]
    public void A_file_with_only_list_price_reads_under_the_global_template()
    {
        using var wb = Book(
            new[] { "Sku Code", "Item Description", "UOM", "List Price" },
            new[] { "A1", "Item A", "PC", "10.50" },
            new[] { "A2", "Item B", "PC", "11.00" });

        var plan = WorkbookReader.Plan(WorkbookResolver.Resolve(CompanyItemDefaultTemplate.Build(), wb), "CompanyItem", int.MaxValue);

        Assert.Empty(plan.Errors);
        var rows = plan.Rows!.Rows().ToList();
        Assert.Equal(2, rows.Count);
        Assert.Equal("A1", rows[0].Cell("CompanyItemCode")!.GetString());
        Assert.True(rows[0].Has("NationalPrice"));
        Assert.False(rows[0].Has("Price"));
    }

    [Fact]
    public void A_file_with_no_price_column_is_rejected()
    {
        using var wb = Book(
            new[] { "Sku Code", "Item Description", "UOM" },
            new[] { "A1", "Item A", "PC" });

        var plan = WorkbookReader.Plan(WorkbookResolver.Resolve(CompanyItemDefaultTemplate.Build(), wb), "CompanyItem", int.MaxValue);

        Assert.Null(plan.Rows);
        Assert.NotEmpty(plan.Errors);
    }

    // Which template an import uses

    private static ImportTemplateEditDto Candidate(string name, string? principal = null) =>
        new() { ImportType = "CompanyItem", TemplateName = name, Principal = principal };

    [Fact]
    public void Principal_template_wins_over_global()
    {
        var picked = ImportTemplateService.PickForImport("CompanyItem",
            new[] { Candidate("Global"), Candidate("KCPI only", "KCPI") });
        Assert.Equal("KCPI only", picked!.TemplateName);
    }

    [Fact]
    public void Global_is_used_when_no_principal_template_applies()
    {
        var picked = ImportTemplateService.PickForImport("CompanyItem", new[] { Candidate("Global") });
        Assert.Equal("Global", picked!.TemplateName);
    }

    [Fact]
    public void Two_templates_at_the_winning_level_are_an_error()
    {
        Assert.Throws<TemplateSelectionRequiredException>(() => ImportTemplateService.PickForImport("CompanyItem",
            new[] { Candidate("Global"), Candidate("K1", "KCPI"), Candidate("K2", "KCPI") }));
        Assert.Throws<TemplateSelectionRequiredException>(() => ImportTemplateService.PickForImport("CompanyItem",
            new[] { Candidate("G1"), Candidate("G2") }));
    }

    [Fact]
    public void No_candidates_means_no_template()
    {
        Assert.Null(ImportTemplateService.PickForImport("CompanyItem", Array.Empty<ImportTemplateEditDto>()));
    }
}
