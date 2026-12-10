using System.Reflection;
using ClosedXML.Excel;
using STTproject.Features.Admin.CompanyItem.DTOs;
using STTproject.Features.Admin.CompanyItem.Services;
using STTproject.Features.Admin.ImportTemplate.DTOs;
using STTproject.Features.Admin.ImportTemplate.Services;
using Xunit;

namespace STTproject.Tests.CompanyItem;

// The Company Item importer reading through a template, with no database.
public class ImportCompanyItemsTemplateTests
{
    // Answers only the calls named in the handler map; anything else fails the test.
    public class Fake<T> : DispatchProxy where T : class
    {
        public Dictionary<string, Func<object?[]?, object?>> Handlers { get; } = new();
        public List<(string Method, object?[]? Args)> Calls { get; } = new();

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            Calls.Add((method!.Name, args));
            return Handlers.TryGetValue(method.Name, out var h)
                ? h(args)
                : throw new NotSupportedException($"Unexpected call {method.Name}");
        }

        public static (T Proxy, Fake<T> Fake) Create()
        {
            var proxy = DispatchProxy.Create<T, Fake<T>>();
            return (proxy, (Fake<T>)(object)proxy);
        }
    }

    private static (ImportCompanyItemsService Service, Fake<IImportTemplateService> Templates) Build(
        ImportTemplateEditDto? template, Dictionary<string, CompanyItemListDto>? existing = null)
    {
        var (items, itemsFake) = Fake<IAdminCompanyItemService>.Create();
        itemsFake.Handlers[nameof(IAdminCompanyItemService.GetByItemCodesAsync)] =
            _ => Task.FromResult(existing ?? new Dictionary<string, CompanyItemListDto>(StringComparer.OrdinalIgnoreCase));
        itemsFake.Handlers[nameof(IAdminCompanyItemService.GetPriceHistoryRowsAsync)] =
            _ => Task.FromResult(new Dictionary<int, List<ExistingPriceHistoryRow>>());

        var (templates, templatesFake) = Fake<IImportTemplateService>.Create();
        templatesFake.Handlers[nameof(IImportTemplateService.ResolveForImportAsync)] = _ => Task.FromResult(template);

        return (new ImportCompanyItemsService(items, templates), templatesFake);
    }

    private static MemoryStream File(params string[][] rows)
    {
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("Items");
        for (var r = 0; r < rows.Length; r++)
            for (var c = 0; c < rows[r].Length; c++)
                ws.Cell(r + 1, c + 1).Value = rows[r][c];
        var ms = new MemoryStream();
        wb.SaveAs(ms);
        ms.Position = 0;
        return ms;
    }

    [Fact]
    public async Task Picked_principal_wins_over_the_file_column_and_chooses_the_template()
    {
        var (service, templates) = Build(CompanyItemDefaultTemplate.Build());
        using var file = File(
            new[] { "Sku Code", "Item Description", "UOM", "Principal", "Sheet 1 Price", "List Price" },
            new[] { "K1", "Item K", "PC", "Principal B", "9.00", "10.00" });

        var result = await service.PrepareFromExcelAsync(file, "KCPI");

        var resolveArgs = templates.Calls.Single().Args!;
        Assert.Equal("CompanyItem", resolveArgs[0]);
        Assert.Equal("KCPI", resolveArgs[2]);

        Assert.False(result.HasIssues);
        var row = Assert.Single(result.Rows);
        Assert.Equal("KCPI", row.Principal);
        Assert.Equal(9.00m, row.StockPriceRegional);
        Assert.Equal(10.00m, row.StockPriceNational);
        Assert.True(row.IsSuccess);
    }

    [Fact]
    public async Task File_principal_is_used_when_none_is_picked()
    {
        var (service, _) = Build(CompanyItemDefaultTemplate.Build());
        using var file = File(
            new[] { "SKU", "SKU Description", "Stock UOM", "Principals", "Price" },
            new[] { "B1", "Item B", "CS", "Principal B", "25" });

        var result = await service.PrepareFromExcelAsync(file, null);

        var row = Assert.Single(result.Rows);
        Assert.Equal("Principal B", row.Principal);
        Assert.Equal(25m, row.StockPrice);
        Assert.Equal("CS", row.StockUomName);
        Assert.True(row.IsSuccess);
        Assert.Equal("Price", result.HeaderFields["Price"]);
        Assert.Equal("25", row.RawValues["Price"]);
    }

    [Fact]
    public async Task No_template_is_a_clear_error()
    {
        var (service, _) = Build(null);
        using var file = File(new[] { "SKU", "Price" }, new[] { "B1", "25" });

        var result = await service.PrepareFromExcelAsync(file, null);

        Assert.Empty(result.Rows);
        Assert.Contains(result.Issues, i => i.Message.Contains("Import Templates"));
    }
}
