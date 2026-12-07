using STTproject.Features.Pricing;
using STTproject.Features.User.SalesInvoice.DTOs;
using STTproject.Features.User.SalesInvoice.Services;
using STTproject.Models;
using Xunit;

namespace STTproject.Tests.SalesInvoice;

// The import no longer looks up a unit price per line before invoice pricing; this proves that value never reached the result.
public class ImportInvoicePricingTests
{
	private static readonly DateOnly InvoiceDate = new(2026, 3, 10);

	private static readonly Dictionary<int, UomPriceInfo> Prices = new()
	{
		[10] = new(10, 1, "A", "CS", 1m, 12.345m, 100, null),
		[11] = new(11, 2, "B", "PC", 0.25m, 80m, 101, null, IsFallbackPrice: true, PriceEffectiveDate: new DateOnly(2026, 4, 1)),
		[12] = new(12, 3, "C", "CS", 1m, null, null, "no company price on the invoice date"),
		[13] = new(13, 4, "D", "PC", 1m, null, null, null, IsFree: true),
	};

	private static List<(InputItemModel Item, bool IsFreeItem)> Lines(Func<int, decimal> initialAmount)
	{
		(InputItemModel, bool) Line(int lineId, int subdItemId, int uomId, string code, string uom, int qty, bool free, int row) =>
			(new InputItemModel
			{
				LineItemId = lineId,
				ItemCode = code,
				ItemName = code,
				SubdItemId = subdItemId,
				ItemsUomId = uomId,
				UomName = uom,
				Quantity = qty,
				Amount = free ? 0m : initialAmount(qty),
				BilledAmount = 5m * qty,
				IsFreeItem = free,
				PriceSource = "Import",
				SourceRowNumber = row,
				SourceSheetIndex = 1,
				SourceRows = new List<SourceRowKey> { new(1, row) }
			}, free);

		return new List<(InputItemModel, bool)>
		{
			Line(1, 1, 10, "A", "CS", 3, false, 2),   // priced
			Line(2, 1, 10, "A", "CS", 2, false, 3),   // same item again: aggregated
			Line(3, 1, 10, "A", "CS", 1, true, 4),    // free
			Line(4, 2, 11, "B", "PC", 3, false, 5),   // older than the first company price
			Line(5, 3, 12, "C", "CS", 4, false, 6),   // no price
			Line(6, 4, 13, "D", "PC", 2, false, 7),   // free company item
			Line(7, 5, 14, "E", "CS", 1, false, 8),   // no price info at all
			Line(8, 3, 12, "C", "CS", 1, false, 9),   // unpriced but has an open pick: no issue
		};
	}

	private static (List<(InputItemModel Item, bool IsFreeItem)> Lines, PreparedInvoice Prepared, ImportSalesInvoiceResult Result) Run(Func<int, decimal> initialAmount)
	{
		var lines = Lines(initialAmount);
		var prepared = new PreparedInvoice { InvoiceNumber = "SI-1" };
		prepared.ItemChoices.Add(new PendingItemChoice { LineItemId = 8 });
		var result = new ImportSalesInvoiceResult();
		ImportSalesInvoiceService.ApplyInvoicePrices(lines, Prices, prepared, result, "SI-1", "C001 - Store", InvoiceDate);
		return (lines, prepared, result);
	}

	[Theory]
	[InlineData("Invoice")]
	[InlineData("Credit")]
	public void Line_amounts_do_not_depend_on_the_amount_set_before_pricing(string orderType)
	{
		var withOldUnitPrice = Run(qty => 777.77m * qty);
		var withZero = Run(_ => 0m);

		Assert.Equal(withOldUnitPrice.Lines.Select(l => l.Item.Amount), withZero.Lines.Select(l => l.Item.Amount));
		Assert.Equal(withOldUnitPrice.Prepared.Warnings, withZero.Prepared.Warnings);
		Assert.Equal(withOldUnitPrice.Prepared.Issues.Select(i => i.Message), withZero.Prepared.Issues.Select(i => i.Message));
		Assert.Equal(withOldUnitPrice.Result.Issues.Select(i => i.Message), withZero.Result.Issues.Select(i => i.Message));

		var aggregatedOld = ImportSalesInvoiceService.BuildAggregatedItems(withOldUnitPrice.Lines, orderType);
		var aggregatedNew = ImportSalesInvoiceService.BuildAggregatedItems(withZero.Lines, orderType);
		Assert.Equal(aggregatedOld.Select(i => (i.ItemsUomId, i.IsFreeItem, i.Quantity, i.Amount, i.BilledAmount)),
			aggregatedNew.Select(i => (i.ItemsUomId, i.IsFreeItem, i.Quantity, i.Amount, i.BilledAmount)));
	}

	[Fact]
	public void Pricing_rules_are_unchanged()
	{
		var (lines, prepared, result) = Run(_ => 0m);

		Assert.Equal(new[] { 37.04m, 24.69m, 0m, 60m, 0m, 0m, 0m, 0m }, lines.Select(l => l.Item.Amount));
		Assert.Equal("SKU 'B' (PC) has no company price on Mar 10, 2026, so its first price (from Apr 1, 2026) was used.", Assert.Single(prepared.Warnings));
		Assert.Equal(new[]
		{
			"SKU 'C' (CS) can't be priced: no company price on the invoice date.",
			"SKU 'E' (CS) can't be priced: no company price on the invoice date."
		}, prepared.Issues.Select(i => i.Message));
		Assert.Equal(2, result.Issues.Count);

		var credit = ImportSalesInvoiceService.BuildAggregatedItems(lines, "Credit");
		Assert.Equal(-61.73m, credit.Single(i => i.ItemsUomId == 10 && !i.IsFreeItem).Amount);
	}
}
