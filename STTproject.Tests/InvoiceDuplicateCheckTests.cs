using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using STTproject.Features.User.SalesInvoice.DTOs;
using STTproject.Features.User.SalesInvoice.Services;
using STTproject.Features.User.SalesInvoice.Validators;
using STTproject.Models;
using STTproject.Services;
using Xunit;

namespace STTproject.Tests.SalesInvoice;

public class InvoiceDuplicateCheckTests
{
	private static readonly DateOnly Jan5 = new(2026, 1, 5);
	private static readonly DateOnly Jan20 = new(2026, 1, 20);
	private static readonly DateOnly Feb5 = new(2026, 2, 5);

	private static ComparableLine L(int item, int uom, int qty, decimal amount, decimal? billed = null, bool free = false) =>
		new(item, uom, free, qty, amount, billed);

	private static SavedInvoiceSnapshot Saved(int id, DateOnly date, params ComparableLine[] lines) =>
		new(id, date, string.Empty, lines);

	[Fact]
	public void An_exact_match_is_identical()
	{
		var lines = new[] { L(1, 10, 5, 500m, 480m), L(2, 20, 1, 0m, null, free: true) };
		Assert.True(InvoiceComparer.AreIdentical(Jan5, lines, Jan5, lines.Reverse().ToList()));
	}

	[Fact]
	public void Same_date_total_and_line_count_but_a_different_item_is_not_identical()
	{
		var saved = new[] { L(1, 10, 10, 5000m, 5000m) };
		var incoming = new[] { L(2, 20, 5, 5000m, 5000m) };
		Assert.False(InvoiceComparer.AreIdentical(Jan5, saved, Jan5, incoming));
	}

	[Fact]
	public void Same_item_with_a_different_quantity_is_not_identical()
	{
		Assert.False(InvoiceComparer.AreIdentical(Jan5, new[] { L(1, 10, 10, 100m, 100m) }, Jan5, new[] { L(1, 10, 11, 100m, 100m) }));
	}

	[Fact]
	public void A_different_date_is_not_identical()
	{
		var lines = new[] { L(1, 10, 10, 100m, 100m) };
		Assert.False(InvoiceComparer.AreIdentical(Jan5, lines, Jan20, lines));
	}

	[Fact]
	public void A_changed_company_price_with_the_same_billed_amount_is_still_identical()
	{
		Assert.True(InvoiceComparer.AreIdentical(Jan5, new[] { L(1, 10, 10, 1000m, 950m) }, Jan5, new[] { L(1, 10, 10, 1100m, 950m) }));
	}

	[Fact]
	public void A_line_saved_before_billed_amounts_existed_matches_on_quantity_alone()
	{
		// Known gap: a legacy line can't be checked against the file's amount.
		Assert.True(InvoiceComparer.AreIdentical(Jan5, new[] { L(1, 10, 10, 1000m, null) }, Jan5, new[] { L(1, 10, 10, 1000m, 950m) }));
		Assert.True(InvoiceComparer.AreIdentical(Jan5, new[] { L(1, 10, 10, 1000m, null) }, Jan5, new[] { L(1, 10, 10, 1000m, 1500m) }));
		Assert.False(InvoiceComparer.AreIdentical(Jan5, new[] { L(1, 10, 10, 1000m, null) }, Jan5, new[] { L(1, 10, 11, 1000m, 950m) }));
	}

	[Fact]
	public void The_company_amount_is_never_compared()
	{
		Assert.True(InvoiceComparer.AreIdentical(Jan5, new[] { L(1, 10, 10, 1000m) }, Jan5, new[] { L(1, 10, 10, 1001m) }));
	}

	[Fact]
	public void A_free_line_against_a_paid_line_of_the_same_item_is_not_identical()
	{
		Assert.False(InvoiceComparer.AreIdentical(Jan5, new[] { L(1, 10, 2, 0m, null, free: true) }, Jan5, new[] { L(1, 10, 2, 0m, null) }));
	}

	[Fact]
	public void A_credit_with_opposite_signs_is_not_identical()
	{
		Assert.True(InvoiceComparer.AreIdentical(Jan5, new[] { L(1, 10, 3, -300m, -290m) }, Jan5, new[] { L(1, 10, 3, -300m, -290m) }));
		Assert.False(InvoiceComparer.AreIdentical(Jan5, new[] { L(1, 10, 3, -300m, -290m) }, Jan5, new[] { L(1, 10, 3, 300m, 290m) }));
	}

	[Fact]
	public void Amounts_that_differ_only_below_two_decimals_are_equal()
	{
		Assert.True(InvoiceComparer.AreIdentical(Jan5, new[] { L(1, 10, 1, 10m, 99.994m) }, Jan5, new[] { L(1, 10, 1, 10m, 99.99m) }));
		Assert.False(InvoiceComparer.AreIdentical(Jan5, new[] { L(1, 10, 1, 10m, 99.99m) }, Jan5, new[] { L(1, 10, 1, 10m, 99.98m) }));
	}

	[Fact]
	public void An_extra_or_missing_line_is_not_identical()
	{
		var one = new[] { L(1, 10, 1, 10m, 10m) };
		var two = new[] { L(1, 10, 1, 10m, 10m), L(2, 20, 1, 10m, 10m) };
		Assert.False(InvoiceComparer.AreIdentical(Jan5, one, Jan5, two));
		Assert.False(InvoiceComparer.AreIdentical(Jan5, two, Jan5, one));
	}

	[Fact]
	public void Lines_in_an_unexpected_shape_are_not_identical()
	{
		var repeated = new[] { L(1, 10, 1, 10m, 10m), L(1, 10, 1, 10m, 10m) };
		Assert.False(InvoiceComparer.AreIdentical(Jan5, repeated, Jan5, repeated));
		Assert.False(InvoiceComparer.AreIdentical(Jan5, Array.Empty<ComparableLine>(), Jan5, Array.Empty<ComparableLine>()));
	}

	[Fact]
	public void The_invoice_header_has_no_money_fields_so_lines_carry_all_the_money()
	{
		var moneyProps = typeof(STTproject.Data.SalesInvoice).GetProperties()
			.Where(p => p.PropertyType == typeof(decimal) || p.PropertyType == typeof(decimal?))
			.Select(p => p.Name)
			.ToList();
		Assert.Empty(moneyProps);
	}

	[Fact]
	public void No_saved_invoice_is_new()
	{
		var c = DuplicateClassifier.Classify(Jan5, new[] { L(1, 10, 1, 10m, 10m) }, Array.Empty<SavedInvoiceSnapshot>(), "");
		Assert.Equal(DuplicateKind.New, c.Kind);
		Assert.False(c.IsBlocking);
		Assert.Null(c.Code);
	}

	[Fact]
	public void The_same_invoice_again_is_already_imported_and_not_an_error()
	{
		var lines = new[] { L(1, 10, 1, 10m, 10m) };
		var c = DuplicateClassifier.Classify(Jan5, lines, new[] { Saved(7, Jan5, lines) }, "");
		Assert.Equal(DuplicateKind.AlreadyImported, c.Kind);
		Assert.Equal(7, c.Saved!.SalesInvoiceId);
		Assert.False(c.IsBlocking);
		Assert.Null(c.Code);
	}

	[Fact]
	public void Same_month_with_a_different_date_or_lines_is_a_changed_copy()
	{
		var lines = new[] { L(1, 10, 1, 10m, 10m) };

		var otherDate = DuplicateClassifier.Classify(Jan20, lines, new[] { Saved(7, Jan5, lines) }, "");
		Assert.Equal(DuplicateKind.ChangedCopy, otherDate.Kind);
		Assert.True(otherDate.IsBlocking);
		Assert.Equal(ImportErrorTypes.InvoiceChangedCopy, otherDate.Code);
		Assert.Contains("Jan 5, 2026", otherDate.Message);
		Assert.Contains("Jan 20, 2026", otherDate.Message);

		var otherLines = DuplicateClassifier.Classify(Jan5, new[] { L(1, 10, 2, 20m, 20m) }, new[] { Saved(7, Jan5, lines) }, "");
		Assert.Equal(DuplicateKind.ChangedCopy, otherLines.Kind);
		Assert.Contains("₱10.00", otherLines.Message);
		Assert.Contains("₱20.00", otherLines.Message);
	}

	[Fact]
	public void Another_month_is_a_possibly_reused_number_and_stays_blocked()
	{
		var lines = new[] { L(1, 10, 1, 10m, 10m) };
		var c = DuplicateClassifier.Classify(Feb5, lines, new[] { Saved(7, Jan5, lines) }, "");
		Assert.Equal(DuplicateKind.PossiblyReusedNumber, c.Kind);
		Assert.True(c.IsBlocking);
		Assert.Equal(ImportErrorTypes.InvoiceNumberReused, c.Code);
		Assert.Contains("another month", c.Message);
	}

	[Fact]
	public void Monthly_scope_forward_looking_cases()
	{
		var lines = new[] { L(1, 10, 1, 10m, 10m) };
		var janSaved = new SavedInvoiceSnapshot(7, Jan5, "202601", lines);

		Assert.Equal(DuplicateKind.New, DuplicateClassifier.Classify(Feb5, lines, new[] { janSaved }, "202602").Kind);
		Assert.Equal(DuplicateKind.AlreadyImported, DuplicateClassifier.Classify(Jan5, lines, new[] { janSaved }, "202601").Kind);
		Assert.Equal(DuplicateKind.ChangedCopy, DuplicateClassifier.Classify(Jan20, lines, new[] { janSaved }, "202601").Kind);
	}

	[Fact]
	public void Yearly_scope_forward_looking_cases()
	{
		var lines = new[] { L(1, 10, 1, 10m, 10m) };
		var mar2026 = new SavedInvoiceSnapshot(7, new DateOnly(2026, 3, 1), "2026", lines);

		Assert.Equal(DuplicateKind.New,
			DuplicateClassifier.Classify(new DateOnly(2027, 3, 1), lines, new[] { mar2026 }, "2027").Kind);
		Assert.Equal(DuplicateKind.PossiblyReusedNumber,
			DuplicateClassifier.Classify(new DateOnly(2026, 7, 1), lines, new[] { mar2026 }, "2026").Kind);
	}

	[Fact]
	public void Several_saved_invoices_with_the_same_identity_are_judged_against_the_one_in_the_same_period()
	{
		var lines = new[] { L(1, 10, 1, 10m, 10m) };
		var matches = new[]
		{
			new SavedInvoiceSnapshot(1, Jan5, "202601", lines),
			new SavedInvoiceSnapshot(2, Feb5, "202602", new[] { L(9, 90, 1, 1m, 1m) })
		};

		var c = DuplicateClassifier.Classify(Jan5, lines, matches, "202601");
		Assert.Equal(DuplicateKind.AlreadyImported, c.Kind);
		Assert.Equal(1, c.Saved!.SalesInvoiceId);
	}

	[Fact]
	public void Exactly_one_candidate_with_the_same_saved_invoice_is_picked_and_two_are_left_to_the_user()
	{
		var lines = new[] { L(1, 10, 1, 10m, 10m) };
		var same = DuplicateClassifier.Classify(Jan5, lines, new[] { Saved(7, Jan5, lines) }, "");
		var none = DuplicateClassification.New;
		var a = new CustomerCandidateOption(1, "A", "Store A", null);
		var b = new CustomerCandidateOption(2, "B", "Store B", null);

		Assert.Same(b, DuplicateClassifier.SingleAlreadyImported(new[] { (a, none), (b, same) }));
		Assert.Null(DuplicateClassifier.SingleAlreadyImported(new[] { (a, same), (b, same) }));
		Assert.Null(DuplicateClassifier.SingleAlreadyImported(new[] { (a, none), (b, none) }));
	}

	[Fact]
	public void Only_a_duplicate_key_on_the_invoice_index_counts_as_a_duplicate()
	{
		var idx = SalesInvoiceService.InvoiceUniqueIndexName;
		Assert.True(SalesInvoiceService.IsInvoiceUniqueViolation(2601, $"Cannot insert duplicate key row in object 'dbo.SalesInvoice' with unique index '{idx}'."));
		Assert.True(SalesInvoiceService.IsInvoiceUniqueViolation(2627, $"Violation of UNIQUE KEY constraint '{idx}'."));
		Assert.False(SalesInvoiceService.IsInvoiceUniqueViolation(2627, "Violation of UNIQUE KEY constraint 'UQ_SomethingElse'."));
		Assert.False(SalesInvoiceService.IsInvoiceUniqueViolation(547, $"FK conflict mentioning {idx}"));
		Assert.False(SalesInvoiceService.IsInvoiceUniqueViolation(2601, null));
	}

	[Fact]
	public void A_non_sql_exception_is_not_a_duplicate()
	{
		Assert.False(SalesInvoiceService.IsInvoiceUniqueViolation((Exception?)null));
		Assert.False(SalesInvoiceService.IsInvoiceUniqueViolation(
			new DbUpdateException("save failed", new InvalidOperationException(SalesInvoiceService.InvoiceUniqueIndexName))));
	}

	[Fact]
	public void The_same_number_in_different_months_gets_different_group_keys()
	{
		var jan = InvoiceGroupKey.Build("si-1001 ", "12", "INVOICE", "JUAN", InvoiceGroupKey.Period(Jan5));
		var janLater = InvoiceGroupKey.Build("SI-1001", "12", "INVOICE", "JUAN", InvoiceGroupKey.Period(Jan20));
		var feb = InvoiceGroupKey.Build("SI-1001", "12", "INVOICE", "JUAN", InvoiceGroupKey.Period(Feb5));

		Assert.Equal(jan, janLater);
		Assert.NotEqual(jan, feb);
		Assert.Equal("2026-01", InvoiceGroupKey.Period(Jan5));
		Assert.Equal(string.Empty, InvoiceGroupKey.Period(default));
	}

	[Fact]
	public void The_same_day_written_two_ways_lands_in_the_same_group()
	{
		using var wb = new XLWorkbook();
		var ws = wb.AddWorksheet("S");
		ws.Cell(1, 1).Value = new DateTime(2026, 1, 15);
		ws.Cell(2, 1).Value = "2026-01-15";

		Assert.True(ImportSalesInvoiceService.TryGetDateOnly(ws.Cell(1, 1), out var a));
		Assert.True(ImportSalesInvoiceService.TryGetDateOnly(ws.Cell(2, 1), out var b, "yyyy-MM-dd"));
		Assert.Equal(InvoiceGroupKey.Period(a), InvoiceGroupKey.Period(b));
	}

	[Fact]
	public void Two_dates_in_the_same_month_still_fail_the_consistency_check()
	{
		var rows = new List<ImportedInvoiceRow> { Row(1, "SI-1", Jan5), Row(2, "SI-1", Jan20) };
		Assert.False(string.IsNullOrEmpty(InvoiceDataValidator.ValidateGroupConsistency(rows)));
	}

	[Fact]
	public void A_hold_note_does_not_spill_into_another_months_invoice()
	{
		var errored = new List<ErroredRowInfo>
		{
			new(9, "SI-1", "12", "INVOICE", "JUAN", false, null, 1, Period: "2026-02"),
		};

		Assert.Empty(ImportSalesInvoiceService.FindBlockingRows(errored, "SI-1", Row(1, "SI-1", Jan5)));
		Assert.Single(ImportSalesInvoiceService.FindBlockingRows(errored, "SI-1", Row(1, "SI-1", Feb5)));
	}

	[Fact]
	public void A_row_whose_date_could_not_be_read_holds_every_months_invoice()
	{
		var errored = new List<ErroredRowInfo> { new(9, "SI-1", "12", "INVOICE", "JUAN", false, null, 1, Period: "") };

		Assert.Single(ImportSalesInvoiceService.FindBlockingRows(errored, "SI-1", Row(1, "SI-1", Jan5)));
		Assert.Single(ImportSalesInvoiceService.FindBlockingRows(errored, "SI-1", Row(1, "SI-1", Feb5)));
	}

	[Fact]
	public void An_already_imported_invoice_is_resolved_not_ready_and_not_selectable()
	{
		var p = Prepared("SI-1", 1);
		Assert.True(p.IsReadyToCommit);

		p.MarkAlreadyImported(7, Jan5, "Already imported.");

		Assert.True(p.IsResolved);
		Assert.False(p.IsReadyToCommit);
		Assert.False(p.HasErrors);
		Assert.False(p.TrySetSelected(true));
		Assert.False(p.Selected);
	}

	[Fact]
	public void A_reupload_of_a_fully_imported_file_ends_committed()
	{
		var result = new ImportSalesInvoiceResult();
		var a = Prepared("SI-1", 1); a.MarkAlreadyImported(1, Jan5, null);
		var b = Prepared("SI-2", 2); b.MarkAlreadyImported(2, Jan5, null);
		result.PreparedInvoices.AddRange(new[] { a, b });

		Assert.Equal(ImportBatchStatus.Committed, ImportSalesInvoiceService.DecideCommitOutcome(result, null));
	}

	[Fact]
	public void Saved_plus_already_imported_is_committed_and_anything_left_is_partial()
	{
		var result = new ImportSalesInvoiceResult();
		var saved = Prepared("SI-1", 1); saved.IsSaved = true;
		var already = Prepared("SI-2", 2); already.MarkAlreadyImported(2, Jan5, null);
		result.PreparedInvoices.AddRange(new[] { saved, already });
		Assert.Equal(ImportBatchStatus.Committed, ImportSalesInvoiceService.DecideCommitOutcome(result, new ImportSalesInvoiceResult { ImportedInvoiceCount = 1 }));

		result.PreparedInvoices.Add(Prepared("SI-3", 3));
		Assert.Equal(ImportBatchStatus.PartiallyCommitted, ImportSalesInvoiceService.DecideCommitOutcome(result, new ImportSalesInvoiceResult { ImportedInvoiceCount = 1 }));
	}

	[Fact]
	public void Nothing_saved_and_only_failures_is_failed_and_nothing_at_all_leaves_the_status_alone()
	{
		var result = new ImportSalesInvoiceResult();
		result.PreparedInvoices.Add(Prepared("SI-1", 1));

		var failed = new ImportSalesInvoiceResult();
		failed.AddError(new SourceRowKey(1, 1), "SI-1", "Save failed.");
		Assert.Equal(ImportBatchStatus.Failed, ImportSalesInvoiceService.DecideCommitOutcome(result, failed));
		Assert.Null(ImportSalesInvoiceService.DecideCommitOutcome(result, null));
	}

	[Fact]
	public void Merging_combines_source_rows_and_refuses_an_already_imported_invoice()
	{
		var target = Prepared("SI-1", 1, 2);
		var source = Prepared("SI-1", 5);
		Assert.Null(ImportSalesInvoiceService.TryMergeInvoices(target, source));
		Assert.Equal(new[] { 1, 2, 5 }, target.SourceRows.Select(k => k.RowNumber));

		var done = Prepared("SI-1", 7); done.MarkAlreadyImported(9, Jan5, null);
		Assert.NotNull(ImportSalesInvoiceService.TryMergeInvoices(target, done));
	}

	[Fact]
	public void Every_processed_row_gets_exactly_one_outcome_and_the_parts_add_up()
	{
		var r = new ImportSalesInvoiceResult();
		r.GetOrAddSheet(1, "S");
		foreach (var row in Enumerable.Range(1, 7)) Processed(r, row, 100m * row);

		var imported = Prepared("SI-1", 1, 2, 3); imported.IsSaved = true;
		imported.Items.Add(new InputItemModel { Amount = 555m });
		var already = Prepared("SI-2", 4); already.MarkAlreadyImported(1, Jan5, null);
		var blocked = Prepared("SI-3", 5); blocked.Issues.Add(new ImportSalesInvoiceIssue(5, "SI-3", "dup", "", ""));
		var waiting = Prepared("SI-4", 6);
		r.PreparedInvoices.AddRange(new[] { imported, already, blocked, waiting });
		r.TotalRowsProcessed = 7;

		var outcomes = ImportReconciliation.AssignOutcomes(r);
		Assert.Equal(r.TotalRowsProcessed, outcomes.Count);
		Assert.Equal(RowOutcome.NotPrepared, outcomes[new SourceRowKey(1, 7)]);

		var s = ImportReconciliation.Build(r);
		Assert.True(s.IsComplete);
		Assert.Equal(2800m, s.QuantifiedTotal);
		Assert.Equal(600m, s.For(RowOutcome.Imported).Amount);
		Assert.Equal(1, s.For(RowOutcome.Imported).Invoices);
		Assert.Equal(3, s.For(RowOutcome.Imported).Rows);
		Assert.Equal(400m, s.For(RowOutcome.AlreadyImported).Amount);
		Assert.Equal(500m, s.For(RowOutcome.Blocked).Amount);
		Assert.Equal(600m, s.For(RowOutcome.Waiting).Amount);
		Assert.Equal(700m, s.For(RowOutcome.NotPrepared).Amount);
		Assert.Equal(s.QuantifiedTotal, s.Outcomes.Sum(o => o.Amount));
		Assert.Equal(555m, s.ImportedCompanyTotal);
	}

	[Fact]
	public void A_row_without_a_readable_amount_makes_the_total_incomplete()
	{
		var r = new ImportSalesInvoiceResult();
		r.GetOrAddSheet(1, "S");
		Processed(r, 1, 100m);
		Processed(r, 2, null);
		r.PreparedInvoices.Add(Prepared("SI-1", 1, 2));

		var s = ImportReconciliation.Build(r);
		Assert.False(s.IsComplete);
		Assert.True(s.HasNetAmountColumn);
		Assert.Equal(1, s.UnquantifiedRows);
		Assert.Equal(new SourceRowKey(1, 2), Assert.Single(s.UnquantifiedRowKeys));
		Assert.Equal(100m, s.QuantifiedTotal);
		Assert.Equal(2, s.TotalRows);
	}

	[Fact]
	public void A_file_without_a_net_amount_column_counts_rows_only()
	{
		var r = new ImportSalesInvoiceResult();
		r.RawValuesByRow[new SourceRowKey(1, 1)] = new();
		r.PreparedInvoices.Add(Prepared("SI-1", 1));

		var s = ImportReconciliation.Build(r);
		Assert.False(s.HasNetAmountColumn);
		Assert.False(s.IsComplete);
		Assert.Equal(1, s.For(RowOutcome.Waiting).Rows);
	}

	private static void Processed(ImportSalesInvoiceResult r, int row, decimal? net)
	{
		var key = new SourceRowKey(1, row);
		r.RawValuesByRow[key] = new Dictionary<string, string?>();
		r.NetAmountByRow[key] = net;
	}

	private static PreparedInvoice Prepared(string number, params int[] rows) => new()
	{
		InvoiceNumber = number,
		Invoice = new InputInvoiceModel { InvoiceNumber = number, InvoiceDate = Jan5, OrderType = "Invoice", CustomerId = 12 },
		SourceRows = rows.Select(r => new SourceRowKey(1, r)).ToList(),
		Selected = false
	};

	private static ImportedInvoiceRow Row(int rowNumber, string code, DateOnly date) => new(
		RowNumber: rowNumber, InvoiceCode: code, InvoiceDate: date, CustomerCode: "C1", CustomerName: "Cust", OrderType: "Invoice",
		SalesManName: "Juan", SkuCode: "SKU", ItemName: "Item", UOM: "PC", Quantity: 1, Province: null, CityMunicipality: null,
		CustomerType: null, AddressLine: null, ResolvedCustomerId: 12, ResolvedCustomerCode: "C1", ResolvedCustomerName: "Cust",
		ResolvedSubdItemId: 1, ResolvedSubdItemCode: "SKU", ResolvedItemsUomId: 10, IsFreeItem: false, SheetIndex: 1);
}
