using STTproject.Features.User.SalesInvoice.Validators;
using Xunit;

namespace STTproject.Tests.SalesInvoice;

public class InvoiceDiffTests
{
	private static readonly DateOnly Apr29 = new(2026, 4, 29);
	private static readonly DateOnly Mar29 = new(2026, 3, 29);

	private static ComparableLine L(int item, int qty, decimal? billed, bool free = false, int uom = 1, decimal company = 100m) =>
		new(item, uom, free, qty, company, billed, $"SKU{item}", $"Item {item}", "CS");

	[Fact]
	public void Same_item_with_a_different_quantity_is_changed()
	{
		var d = InvoiceDiff.Compare(Apr29, new[] { L(1, 10, 100m) }, Apr29, new[] { L(1, 12, 100m) });

		var line = Assert.Single(d.Lines);
		Assert.Equal(LineDiffStatus.Changed, line.Status);
		Assert.True(line.QuantityDiffers);
		Assert.False(line.AmountDiffers);
		Assert.Equal((10, 12), (line.SavedQuantity, line.FileQuantity));
	}

	[Fact]
	public void Same_item_with_a_different_file_amount_on_both_sides_is_changed_and_explains_the_total()
	{
		var d = InvoiceDiff.Compare(Apr29, new[] { L(1, 10, 298.68m), L(2, 1, 50m) }, Apr29, new[] { L(1, 10, 298.71m), L(2, 1, 50m) });

		var line = Assert.Single(d.Lines);
		Assert.Equal(LineDiffStatus.Changed, line.Status);
		Assert.True(line.AmountDiffers && line.AmountCompared);
		Assert.Equal(0.03m, d.TotalDifference);
		Assert.False(d.TotalNotExplainedByLines);
	}

	[Fact]
	public void A_legacy_saved_line_without_a_file_amount_is_compared_on_quantity_only_and_claims_no_money_difference()
	{
		var same = InvoiceDiff.Compare(Apr29, new[] { L(1, 10, null) }, Apr29, new[] { L(1, 10, 999m) });
		Assert.Empty(same.Lines);
		Assert.Null(same.TotalDifference);
		Assert.False(same.TotalDiffers);

		var qty = InvoiceDiff.Compare(Apr29, new[] { L(1, 10, null) }, Apr29, new[] { L(1, 11, 999m) });
		var line = Assert.Single(qty.Lines);
		Assert.True(line.QuantityDiffers);
		Assert.False(line.AmountCompared);
		Assert.False(line.AmountDiffers);
		Assert.Null(line.SavedAmount);
		Assert.Null(qty.TotalDifference);
	}

	[Fact]
	public void Items_only_on_one_side_are_reported_as_such()
	{
		var d = InvoiceDiff.Compare(Apr29, new[] { L(1, 1, 10m), L(2, 1, 20m) }, Apr29, new[] { L(1, 1, 10m), L(3, 2, 30m) });

		Assert.Equal(2, d.Lines.Count);
		var onlySaved = d.Lines.Single(l => l.Status == LineDiffStatus.OnlyInSaved);
		var onlyFile = d.Lines.Single(l => l.Status == LineDiffStatus.OnlyInFile);
		Assert.Equal(("SKU2", 1, (int?)null), (onlySaved.ItemCode, onlySaved.SavedQuantity, onlySaved.FileQuantity));
		Assert.Equal(("SKU3", (int?)null, 2), (onlyFile.ItemCode, onlyFile.SavedQuantity, onlyFile.FileQuantity));
		Assert.Equal(10m, d.TotalDifference);
	}

	[Fact]
	public void Free_and_paid_lines_of_the_same_item_are_kept_separate()
	{
		var d = InvoiceDiff.Compare(Apr29, new[] { L(1, 5, 50m), L(1, 1, 0m, free: true) }, Apr29, new[] { L(1, 5, 50m), L(1, 2, 0m, free: true) });

		var line = Assert.Single(d.Lines);
		Assert.True(line.IsFree);
		Assert.True(line.QuantityDiffers);
		Assert.False(line.AmountCompared);
	}

	[Fact]
	public void Same_lines_with_a_different_date_show_only_the_date_difference()
	{
		var lines = new[] { L(1, 10, 100m), L(2, 3, 45m) };
		var d = InvoiceDiff.Compare(Mar29, lines, Apr29, lines);

		Assert.True(d.DateDiffers);
		Assert.Empty(d.Lines);
		Assert.False(d.TotalDiffers);
	}

	[Fact]
	public void Same_lines_with_legacy_null_amounts_claim_no_money_difference()
	{
		var d = InvoiceDiff.Compare(Apr29, new[] { L(1, 10, null, company: 298.68m) }, Apr29, new[] { L(1, 10, 298.71m, company: 300m) });

		Assert.Empty(d.Lines);
		Assert.Null(d.SavedTotal);
		Assert.Null(d.TotalDifference);
		Assert.False(d.TotalNotExplainedByLines);
	}

	[Fact]
	public void A_total_difference_is_explained_only_by_lines_whose_amount_differs()
	{
		var explained = InvoiceDiff.Compare(Apr29, new[] { L(1, 10, 100m), L(2, 1, 5m) }, Apr29, new[] { L(1, 12, 100m), L(2, 1, 5.01m) });
		Assert.Equal(2, explained.Lines.Count);
		Assert.False(explained.TotalNotExplainedByLines);

		// Every line rounds to the same ₱0.00, but the totals round to ₱0.01 and ₱0.00.
		var saved = new[] { L(1, 1, 0.004m), L(2, 1, 0.004m), L(3, 1, 0.004m) };
		var file = new[] { L(1, 1, 0.001m), L(2, 1, 0.001m), L(3, 1, 0.001m) };
		var notExplained = InvoiceDiff.Compare(Apr29, saved, Apr29, file);
		Assert.Empty(notExplained.Lines);
		Assert.Equal(-0.01m, notExplained.TotalDifference);
		Assert.True(notExplained.TotalNotExplainedByLines);
	}

	[Fact]
	public void An_empty_side_does_not_break_the_diff()
	{
		var d = InvoiceDiff.Compare(Apr29, Array.Empty<ComparableLine>(), Apr29, new[] { L(1, 1, 10m) });

		Assert.Equal(LineDiffStatus.OnlyInFile, Assert.Single(d.Lines).Status);
		Assert.Null(d.TotalDifference);
	}

	[Fact]
	public void When_the_comparer_says_identical_the_diff_shows_nothing()
	{
		var saved = new[] { L(1, 10, null), L(2, 1, 0m, free: true), L(3, 4, 40m) };
		var file = new[] { L(3, 4, 40m, company: 41m), L(1, 10, 123m), L(2, 1, 0m, free: true) };

		Assert.True(InvoiceComparer.AreIdentical(Apr29, saved, Apr29, file));
		var d = InvoiceDiff.Compare(Apr29, saved, Apr29, file);
		Assert.Empty(d.Lines);
		Assert.False(d.DateDiffers);
		Assert.False(d.TotalDiffers);
	}
}
