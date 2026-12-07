using STTproject.Features.User.SalesInvoice.DTOs;
using STTproject.Features.User.SalesInvoice.Validators;
using STTproject.Models;
using STTproject.Services;
using Xunit;

namespace STTproject.Tests.SalesInvoice;

public class UpdateSavedInvoiceTests
{
	private static readonly DateOnly Apr29 = new(2026, 4, 29);

	private static SavedInvoiceSnapshot Saved(int id = 7, int qty = 24, DateOnly? date = null) =>
		new(id, date ?? Apr29, string.Empty, new[] { new ComparableLine(1, 1, false, qty, 100m, null) });

	// As prepared: a changed copy with nothing else wrong has no issues, only the conflict.
	private static PreparedInvoice ChangedCopy(DuplicateKind kind = DuplicateKind.ChangedCopy) => new()
	{
		InvoiceNumber = "INV167568",
		Invoice = new InputInvoiceModel { InvoiceNumber = "INV167568", InvoiceDate = Apr29, CustomerId = 3, SubdistributorId = 46, OrderType = "Invoice" },
		Items = new List<InputItemModel> { new() { SubdItemId = 1, ItemsUomId = 1, Quantity = 23, SourceRows = new() { new SourceRowKey(1, 2254) } } },
		SourceRows = new List<SourceRowKey> { new(1, 2254) },
		DuplicateConflict = new DuplicateClassification(kind, Saved(), "conflict"),
	};

	[Fact]
	public void A_changed_copy_with_nothing_else_wrong_is_a_valid_update_that_starts_unselected()
	{
		var p = ChangedCopy();

		Assert.True(p.IsSavedInvoiceUpdate);
		Assert.True(p.IsReadyToCommit);
		Assert.False(p.Selected);
	}

	[Fact]
	public void A_reused_number_is_never_an_update()
	{
		Assert.False(ChangedCopy(DuplicateKind.PossiblyReusedNumber).IsSavedInvoiceUpdate);
	}

	[Fact]
	public void A_failed_update_is_an_error_again()
	{
		var p = ChangedCopy();
		p.Issues.Add(new ImportSalesInvoiceIssue(2254, "INV167568", "The saved invoice changed after the file was checked.", string.Empty, string.Empty,
			SheetIndex: 1, Code: ImportErrorTypes.InvoiceSaveFailed));

		Assert.False(p.IsSavedInvoiceUpdate);
		Assert.False(p.IsReadyToCommit);
	}

	[Fact]
	public void After_the_update_the_invoice_is_saved_and_no_longer_an_update()
	{
		var p = ChangedCopy();
		p.Selected = true;

		p.MarkUpdatedSaved(7);

		Assert.True(p.IsSaved && p.IsResolved);
		Assert.False(p.Selected);
		Assert.Equal(7, p.UpdatedSavedInvoiceId);
		Assert.Null(p.DuplicateConflict);
		Assert.False(p.IsSavedInvoiceUpdate);
	}

	[Fact]
	public void The_saved_invoice_must_be_exactly_as_it_was_when_the_file_was_checked()
	{
		Assert.True(InvoiceComparer.SameSaved(Saved(), Saved()));
		Assert.False(InvoiceComparer.SameSaved(Saved(), Saved(qty: 25)));
		Assert.False(InvoiceComparer.SameSaved(Saved(), Saved(id: 8)));
		Assert.False(InvoiceComparer.SameSaved(Saved(), Saved(date: Apr29.AddDays(1))));

		var reordered = new SavedInvoiceSnapshot(7, Apr29, string.Empty, new[]
		{
			new ComparableLine(2, 1, true, 1, 0m, 0m),
			new ComparableLine(1, 1, false, 24, 100m, null),
		});
		var original = new SavedInvoiceSnapshot(7, Apr29, string.Empty, new[]
		{
			new ComparableLine(1, 1, false, 24, 100m, null),
			new ComparableLine(2, 1, true, 1, 0m, 0m),
		});
		Assert.True(InvoiceComparer.SameSaved(original, reordered));

		var billedLater = new SavedInvoiceSnapshot(7, Apr29, string.Empty, new[] { new ComparableLine(1, 1, false, 24, 100m, 99m) });
		Assert.False(InvoiceComparer.SameSaved(Saved(), billedLater));
	}
}
