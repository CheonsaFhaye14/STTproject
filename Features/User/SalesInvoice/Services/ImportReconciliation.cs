using STTproject.Models;
using STTproject.Features.User.SalesInvoice.DTOs;

namespace STTproject.Features.User.SalesInvoice.Services;

public enum RowOutcome
{
	Imported,
	AlreadyImported,
	Waiting,
	Blocked,
	NotPrepared
}

public sealed record OutcomeTotal(RowOutcome Outcome, int Rows, int Invoices, decimal Amount, int UnquantifiedRows);

public sealed record ImportReconciliationSummary(
	IReadOnlyList<OutcomeTotal> Outcomes,
	int TotalRows,
	decimal QuantifiedTotal,
	int UnquantifiedRows,
	IReadOnlyList<SourceRowKey> UnquantifiedRowKeys,
	bool HasNetAmountColumn,
	decimal ImportedCompanyTotal)
{
	public bool IsComplete => TotalRows > 0 && UnquantifiedRows == 0;

	public OutcomeTotal For(RowOutcome outcome) =>
		Outcomes.FirstOrDefault(o => o.Outcome == outcome) ?? new OutcomeTotal(outcome, 0, 0, 0m, 0);
}

public static class ImportReconciliation
{
	public static ImportReconciliationSummary Build(ImportSalesInvoiceResult result)
	{
		var outcomes = AssignOutcomes(result);

		var invoicesByOutcome = result.PreparedInvoices
			.Where(p => p.SourceRows.Count > 0)
			.GroupBy(OutcomeOf)
			.ToDictionary(g => g.Key, g => g.Count());

		var totals = new List<OutcomeTotal>();
		var unquantifiedKeys = new List<SourceRowKey>();
		decimal quantifiedTotal = 0m;

		foreach (var outcome in Enum.GetValues<RowOutcome>())
		{
			var rows = outcomes.Where(kv => kv.Value == outcome).Select(kv => kv.Key).ToList();
			decimal amount = 0m;
			var unquantified = 0;
			foreach (var key in rows)
			{
				if (result.NetAmountByRow.TryGetValue(key, out var net) && net is decimal value)
					amount += value;
				else
				{
					unquantified++;
					unquantifiedKeys.Add(key);
				}
			}
			quantifiedTotal += amount;
			totals.Add(new OutcomeTotal(outcome, rows.Count, invoicesByOutcome.GetValueOrDefault(outcome), amount, unquantified));
		}

		var importedCompanyTotal = result.PreparedInvoices
			.Where(p => p.IsSaved)
			.Sum(p => p.Items.Sum(i => i.Amount));

		return new ImportReconciliationSummary(
			totals,
			outcomes.Count,
			quantifiedTotal,
			unquantifiedKeys.Count,
			unquantifiedKeys.OrderBy(k => k.SheetIndex).ThenBy(k => k.RowNumber).ToList(),
			result.NetAmountByRow.Count > 0,
			importedCompanyTotal);
	}

	public static Dictionary<SourceRowKey, RowOutcome> AssignOutcomes(ImportSalesInvoiceResult result)
	{
		var map = new Dictionary<SourceRowKey, RowOutcome>();

		foreach (var prepared in result.PreparedInvoices)
		{
			var outcome = OutcomeOf(prepared);
			foreach (var key in prepared.SourceRows)
				map.TryAdd(key, outcome);
		}

		var processed = new Dictionary<SourceRowKey, RowOutcome>();
		foreach (var key in result.RawValuesByRow.Keys)
			processed[key] = map.TryGetValue(key, out var o) ? o : RowOutcome.NotPrepared;

		return processed;
	}

	public static RowOutcome OutcomeOf(PreparedInvoice prepared) =>
		prepared.IsSaved ? RowOutcome.Imported
		: prepared.IsAlreadyImported ? RowOutcome.AlreadyImported
		: prepared.HasErrors || prepared.Invoice is null ? RowOutcome.Blocked
		: RowOutcome.Waiting;
}
