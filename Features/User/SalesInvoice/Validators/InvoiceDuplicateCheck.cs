using System.Globalization;
using STTproject.Models;
using STTproject.Services;

namespace STTproject.Features.User.SalesInvoice.Validators;

public static class InvoiceGroupKey
{
	public static string Period(DateOnly date) =>
		date == default ? string.Empty : date.ToString("yyyy-MM", CultureInfo.InvariantCulture);

	public static string Build(string invoiceCode, string customerPart, string orderTypeKey, string salesManKey, string period) =>
		string.Join("|",
			(invoiceCode ?? string.Empty).Trim().ToUpperInvariant(),
			customerPart ?? string.Empty,
			orderTypeKey ?? string.Empty,
			salesManKey ?? string.Empty,
			period ?? string.Empty);
}

// ItemCode/ItemName/UomName are for display only; InvoiceComparer never reads them.
public sealed record ComparableLine(int SubdItemId, int ItemsUomId, bool IsFree, int Quantity, decimal Amount, decimal? BilledAmount,
	string? ItemCode = null, string? ItemName = null, string? UomName = null)
{
	public static ComparableLine From(InputItemModel item) =>
		new(item.SubdItemId, item.ItemsUomId, item.IsFreeItem, item.Quantity, item.Amount, item.BilledAmount,
			item.ItemCode, item.IsFreeItem && item.ItemName.EndsWith(" (Free)", StringComparison.Ordinal) ? item.ItemName[..^7] : item.ItemName, item.UomName);
}

public sealed record SavedInvoiceSnapshot(int SalesInvoiceId, DateOnly SalesInvoiceDate, string UniquenessPeriod, IReadOnlyList<ComparableLine> Lines);

public sealed record SavedInvoiceHeader(string Code, string OrderType, int CustomerId, string? SalesMan, SavedInvoiceSnapshot Snapshot);

// Saved invoices preloaded for a whole file. Matches the per-invoice SQL lookup: same business identity,
// compared the way SQL Server does (case-insensitive, trailing spaces ignored, a NULL salesman only matches NULL).
public sealed class SavedInvoiceIndex
{
	private readonly ILookup<(string Code, string OrderType, int CustomerId), SavedInvoiceHeader> _byKey;

	public SavedInvoiceIndex(IEnumerable<SavedInvoiceHeader> headers)
	{
		var list = headers.ToList();
		Count = list.Count;
		_byKey = list.ToLookup(h => (Fold(h.Code), Fold(h.OrderType), h.CustomerId));
	}

	public int Count { get; }

	public IReadOnlyList<SavedInvoiceSnapshot> Find(string? code, string? orderType, int customerId, string? normalizedSalesMan) =>
		_byKey[(Fold(code), Fold(orderType), customerId)]
			.Where(h => SameSalesMan(h.SalesMan, normalizedSalesMan))
			.Select(h => h.Snapshot)
			.ToList();

	private static string Fold(string? value) => (value ?? string.Empty).TrimEnd().ToUpperInvariant();

	private static bool SameSalesMan(string? saved, string? wanted) =>
		saved is null || wanted is null ? saved is null && wanted is null : Fold(saved) == Fold(wanted);
}

public static class InvoiceComparer
{
	public static bool AreIdentical(DateOnly savedDate, IReadOnlyList<ComparableLine> saved, DateOnly incomingDate, IReadOnlyList<ComparableLine> incoming)
	{
		if (savedDate == default || savedDate != incomingDate) return false;
		if (saved.Count == 0 || saved.Count != incoming.Count) return false;

		var savedByKey = new Dictionary<(int, int, bool), ComparableLine>();
		foreach (var line in saved)
			if (!savedByKey.TryAdd((line.SubdItemId, line.ItemsUomId, line.IsFree), line)) return false;

		var seen = new HashSet<(int, int, bool)>();
		foreach (var line in incoming)
		{
			var key = (line.SubdItemId, line.ItemsUomId, line.IsFree);
			if (!seen.Add(key)) return false;
			if (!savedByKey.TryGetValue(key, out var match)) return false;
			if (!SameLine(match, line)) return false;
		}

		return true;
	}

	private static bool SameLine(ComparableLine saved, ComparableLine incoming)
	{
		if (saved.Quantity != incoming.Quantity) return false;
		if (saved.IsFree) return true;

		// Amount follows company prices, which change. Lines saved before BilledAmount existed can only be matched on quantity.
		if (saved.BilledAmount is decimal savedBilled && incoming.BilledAmount is decimal fileBilled)
			return Round(savedBilled) == Round(fileBilled);

		return true;
	}

	private static decimal Round(decimal value) => RoundMoney(value);

	public static decimal RoundMoney(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

	// The saved invoice is exactly as it was when the file was checked (used before replacing its lines).
	public static bool SameSaved(SavedInvoiceSnapshot checkedSnapshot, SavedInvoiceSnapshot live)
	{
		if (checkedSnapshot.SalesInvoiceId != live.SalesInvoiceId || checkedSnapshot.SalesInvoiceDate != live.SalesInvoiceDate) return false;
		if (checkedSnapshot.Lines.Count != live.Lines.Count) return false;

		static IEnumerable<(int, int, bool, int, decimal, decimal?)> Facts(IEnumerable<ComparableLine> lines) =>
			lines.Select(l => (l.SubdItemId, l.ItemsUomId, l.IsFree, l.Quantity, l.Amount, l.BilledAmount)).Order();

		return Facts(checkedSnapshot.Lines).SequenceEqual(Facts(live.Lines));
	}

	public static bool AllBilled(IEnumerable<ComparableLine> lines) => lines.All(l => l.IsFree || l.BilledAmount.HasValue);

	public static decimal DisplayTotal(IEnumerable<ComparableLine> lines, bool billed) =>
		billed ? lines.Sum(l => l.IsFree ? 0m : l.BilledAmount ?? 0m) : lines.Sum(l => l.Amount);
}

public enum DuplicateKind
{
	New,
	AlreadyImported,
	ChangedCopy,
	PossiblyReusedNumber
}

public sealed record DuplicateClassification(DuplicateKind Kind, SavedInvoiceSnapshot? Saved, string? Message)
{
	public static readonly DuplicateClassification New = new(DuplicateKind.New, null, null);

	public bool IsBlocking => Kind is DuplicateKind.ChangedCopy or DuplicateKind.PossiblyReusedNumber;

	public string? Code => Kind switch
	{
		DuplicateKind.ChangedCopy => ImportErrorTypes.InvoiceChangedCopy,
		DuplicateKind.PossiblyReusedNumber => ImportErrorTypes.InvoiceNumberReused,
		_ => null
	};
}

public static class DuplicateClassifier
{
	public static DuplicateClassification Classify(
		DateOnly incomingDate,
		IReadOnlyList<ComparableLine> incomingLines,
		IReadOnlyList<SavedInvoiceSnapshot> matches,
		string uniquenessPeriod)
	{
		var same = matches
			.Where(m => string.Equals(m.UniquenessPeriod ?? string.Empty, uniquenessPeriod ?? string.Empty, StringComparison.Ordinal))
			.OrderBy(m => m.SalesInvoiceDate).ThenBy(m => m.SalesInvoiceId)
			.FirstOrDefault();

		if (same is null) return DuplicateClassification.New;

		if (InvoiceComparer.AreIdentical(same.SalesInvoiceDate, same.Lines, incomingDate, incomingLines))
			return new(DuplicateKind.AlreadyImported, same,
				$"Already imported: the same invoice was saved before (dated {Date(same.SalesInvoiceDate)}).");

		var billed = InvoiceComparer.AllBilled(same.Lines) && InvoiceComparer.AllBilled(incomingLines);
		var savedPart = $"dated {Date(same.SalesInvoiceDate)}, {Lines(same.Lines.Count)}, total ₱{InvoiceComparer.DisplayTotal(same.Lines, billed):N2}";
		var filePart = $"{Date(incomingDate)}, {Lines(incomingLines.Count)}, total ₱{InvoiceComparer.DisplayTotal(incomingLines, billed):N2}";

		if (InvoiceGroupKey.Period(same.SalesInvoiceDate) == InvoiceGroupKey.Period(incomingDate))
			return new(DuplicateKind.ChangedCopy, same,
				$"This invoice number is already saved, {savedPart}. The file has {filePart}. Check which one is right; the saved invoice was not changed.");

		return new(DuplicateKind.PossiblyReusedNumber, same,
			$"A saved invoice with this number is from another month ({savedPart}). The file has {filePart}. " +
			"This may be a new invoice that reuses the number. Ask an admin to check how this subdistributor numbers its invoices.");
	}

	// The one candidate customer that already has this exact invoice; null when none or more than one does.
	public static T? SingleAlreadyImported<T>(IEnumerable<(T Candidate, DuplicateClassification Result)> results) where T : class
	{
		var hits = results.Where(r => r.Result.Kind == DuplicateKind.AlreadyImported).Take(2).ToList();
		return hits.Count == 1 ? hits[0].Candidate : null;
	}

	private static string Date(DateOnly d) => d.ToString("MMM d, yyyy", CultureInfo.InvariantCulture);
	private static string Lines(int n) => n == 1 ? "1 line" : $"{n} lines";
}

public enum LineDiffStatus
{
	Changed,
	OnlyInSaved,
	OnlyInFile,
	Repeated
}

// AmountCompared is false when either side has no file amount (or the line is free): only the quantity was compared.
public sealed record LineDiff(
	string ItemCode, string ItemName, string UomName, bool IsFree,
	int? SavedQuantity, decimal? SavedAmount, int? FileQuantity, decimal? FileAmount,
	LineDiffStatus Status, bool QuantityDiffers, bool AmountDiffers, bool AmountCompared,
	int SubdItemId = 0, int ItemsUomId = 0);

public sealed record InvoiceDiffResult(
	DateOnly SavedDate, DateOnly FileDate,
	int SavedLines, int FileLines,
	decimal? SavedTotal, decimal? FileTotal,
	IReadOnlyList<LineDiff> Lines)
{
	public bool DateDiffers => SavedDate != FileDate;

	// Null when the totals can't be compared (a side has lines without a file amount).
	public decimal? TotalDifference => SavedTotal is decimal s && FileTotal is decimal f ? InvoiceComparer.RoundMoney(f - s) : null;

	public bool TotalDiffers => TotalDifference is decimal d && d != 0m;

	// The totals differ but no line has a different amount, or is missing or repeated on one side.
	public bool TotalNotExplainedByLines => TotalDiffers && !Lines.Any(l => l.AmountDiffers || l.Status != LineDiffStatus.Changed);
}

// Saved invoice vs the file, using the same keys and rules as InvoiceComparer. Only lines that differ are returned.
public static class InvoiceDiff
{
	public static InvoiceDiffResult Compare(DateOnly savedDate, IReadOnlyList<ComparableLine> saved, DateOnly fileDate, IReadOnlyList<ComparableLine> file)
	{
		var billed = saved.Count > 0 && file.Count > 0 && InvoiceComparer.AllBilled(saved) && InvoiceComparer.AllBilled(file);
		var savedTotal = billed ? InvoiceComparer.RoundMoney(InvoiceComparer.DisplayTotal(saved, true)) : (decimal?)null;
		var fileTotal = billed ? InvoiceComparer.RoundMoney(InvoiceComparer.DisplayTotal(file, true)) : (decimal?)null;

		var savedByKey = saved.GroupBy(Key).ToDictionary(g => g.Key, g => g.ToList());
		var fileByKey = file.GroupBy(Key).ToDictionary(g => g.Key, g => g.ToList());
		var diffs = new List<LineDiff>();

		foreach (var key in savedByKey.Keys.Concat(fileByKey.Keys).Distinct())
		{
			savedByKey.TryGetValue(key, out var s);
			fileByKey.TryGetValue(key, out var f);
			var named = (s ?? new()).Concat(f ?? new()).FirstOrDefault(l => !string.IsNullOrWhiteSpace(l.ItemName)) ?? (s ?? f)![0];

			int? sQty = s?.Sum(l => l.Quantity);
			int? fQty = f?.Sum(l => l.Quantity);
			decimal? sAmt = s is not null && s.All(l => l.BilledAmount.HasValue) ? s.Sum(l => l.BilledAmount!.Value) : null;
			decimal? fAmt = f is not null && f.All(l => l.BilledAmount.HasValue) ? f.Sum(l => l.BilledAmount!.Value) : null;

			LineDiff Make(LineDiffStatus status, bool qtyDiff, bool amtDiff, bool compared) => new(
				named.ItemCode ?? string.Empty, named.ItemName ?? string.Empty, named.UomName ?? string.Empty, key.IsFree,
				sQty, sAmt, fQty, fAmt, status, qtyDiff, amtDiff, compared, key.SubdItemId, key.ItemsUomId);

			if (s is null) { diffs.Add(Make(LineDiffStatus.OnlyInFile, false, false, false)); continue; }
			if (f is null) { diffs.Add(Make(LineDiffStatus.OnlyInSaved, false, false, false)); continue; }

			var compared = !key.IsFree && sAmt.HasValue && fAmt.HasValue;
			if (s.Count > 1 || f.Count > 1) { diffs.Add(Make(LineDiffStatus.Repeated, sQty != fQty, compared && InvoiceComparer.RoundMoney(sAmt!.Value) != InvoiceComparer.RoundMoney(fAmt!.Value), compared)); continue; }

			var qtyDiffers = sQty != fQty;
			var amtDiffers = compared && InvoiceComparer.RoundMoney(sAmt!.Value) != InvoiceComparer.RoundMoney(fAmt!.Value);
			if (qtyDiffers || amtDiffers) diffs.Add(Make(LineDiffStatus.Changed, qtyDiffers, amtDiffers, compared));
		}

		var ordered = diffs
			.OrderBy(d => d.Status)
			.ThenBy(d => d.ItemName, StringComparer.OrdinalIgnoreCase)
			.ThenBy(d => d.UomName, StringComparer.OrdinalIgnoreCase)
			.ThenBy(d => d.IsFree)
			.ToList();

		return new InvoiceDiffResult(savedDate, fileDate, saved.Count, file.Count, savedTotal, fileTotal, ordered);
	}

	private static (int SubdItemId, int ItemsUomId, bool IsFree) Key(ComparableLine l) => (l.SubdItemId, l.ItemsUomId, l.IsFree);
}
