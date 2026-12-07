using STTproject.Services;

namespace STTproject.Features.User.SalesInvoice.Components.Modals;

// One short "how to fix" line per error, for the import results screen. Encoders get what they can do themselves;
// admins (IsAdmin, set only by the admin import modal) get the admin action. Unknown errors get nothing.
public static class ImportErrorHelp
{
	private sealed record Fix(string Encoder, string Admin);

	private const string CheckAgain = "then check the file again.";

	private static readonly Dictionary<string, Fix> ByCode = new(StringComparer.OrdinalIgnoreCase)
	{
		[ImportErrorTypes.InvoiceChangedCopy] = new(
			"Compare the lines below. If the file is right, open the saved invoice on Sales Invoices and correct its lines. If the saved one is right, remove these rows from the file. Then check the file again.",
			"Compare the lines below. If the file is right, correct or delete the saved invoice. If the saved one is right, remove these rows from the file. Then check the file again."),
		[ImportErrorTypes.InvoiceNumberReused] = new(
			"Check the invoice date in the file. If the date is wrong, correct it and check again. If this is really a new invoice that reuses an old number, ask an admin.",
			"Check with the subdistributor whether this is a new invoice. If the date is wrong, correct it in the file. If it is a new invoice reusing the number, contact the Entriel team."),
		[ImportErrorTypes.SalesmanMissing] = new(
			$"Fill in the salesman on the rows listed, {CheckAgain}",
			$"Fill in the salesman on the rows listed. If the file has a salesman but it isn't read, use Fix Template; {CheckAgain}"),
		[ImportErrorTypes.InvoiceDateInvalid] = new(
			$"Correct the date in the file (a real date, e.g. 15/03/2026), {CheckAgain} If the date looks right, ask an admin to check the template.",
			$"If the date is wrong, correct it in the file. If it is right but read the wrong way (day and month swapped), use Fix Template; {CheckAgain}"),
		[ImportErrorTypes.InvoiceDateMissing] = new($"Fill in the invoice date on the rows listed, {CheckAgain}", $"Fill in the invoice date on the rows listed, {CheckAgain}"),
		[ImportErrorTypes.InvoiceCodeMissing] = new($"Fill in the invoice number on the rows listed, {CheckAgain}", $"Fill in the invoice number on the rows listed, {CheckAgain}"),
		[ImportErrorTypes.CustomerMissing] = new($"Fill in the customer on the rows listed, {CheckAgain}", $"Fill in the customer on the rows listed, {CheckAgain}"),
		[ImportErrorTypes.SkuMissing] = new($"Fill in the item code or name on the rows listed, {CheckAgain}", $"Fill in the item code or name on the rows listed, {CheckAgain}"),
		[ImportErrorTypes.UomMissing] = new($"Fill in the unit on the rows listed, {CheckAgain}", $"Fill in the unit on the rows listed, {CheckAgain}"),
		[ImportErrorTypes.QuantityMissing] = new($"Fill in the quantity on the rows listed, {CheckAgain}", $"Fill in the quantity on the rows listed, {CheckAgain}"),
		[ImportErrorTypes.NoQuantityColumnValue] = new(
			$"Fill in a quantity (Case, Dozen, Piece or InBox) on the rows listed, {CheckAgain} If the file already has one, ask an admin to check the template.",
			$"If the quantity is missing, fill it in the file. If the file has it but it isn't read, use Fix Template to map the column; {CheckAgain}"),
		[ImportErrorTypes.InvoiceInconsistent] = new(
			$"Make every row of this invoice use the same date and customer in the file, {CheckAgain}",
			$"Make every row of this invoice use the same date and customer in the file, {CheckAgain}"),
		[ImportErrorTypes.InvoiceHeaderInvalid] = new(
			$"Correct the value on every row of this invoice in the file, {CheckAgain}",
			$"Correct the value on every row of this invoice in the file, {CheckAgain}"),
	};

	private static readonly Dictionary<string, Fix> ByType = new(StringComparer.OrdinalIgnoreCase)
	{
		["Customer Not Found"] = new(
			$"If the customer is a typo, correct it in the file. Otherwise ask an admin to map this customer, {CheckAgain}",
			$"Map this customer on the Customers page, or correct a typo in the file; {CheckAgain}"),
		["SKU Not Found"] = new(
			$"If the item is a typo, correct it in the file. Otherwise ask an admin to map this item, {CheckAgain}",
			$"Map this item on Map Item, or correct a typo in the file; {CheckAgain}"),
		["UOM Not Found"] = new(
			$"If the unit is a typo, correct it in the file. Otherwise ask an admin to add this unit for the item, {CheckAgain}",
			$"Add or correct this unit for the item on Map Item, or correct a typo in the file; {CheckAgain}"),
		["Invalid UOM"] = new(
			$"Check the unit in the file. If it is right, ask an admin to set it up for this item, {CheckAgain}",
			$"Set up this unit for the item on Map Item, or correct the file; {CheckAgain}"),
		["UOM Error"] = new(
			$"Check the unit on this line in the file. If it is right, ask an admin to check the item's units, {CheckAgain}",
			$"Check the item's units on Map Item, or correct the file; {CheckAgain}"),
		["Quantity Error"] = new(
			$"Change the quantity to a whole number in the file (e.g. 2, not 2.5), {CheckAgain} If the file already shows a whole number, ask an admin to check the template.",
			$"If the quantity is wrong, correct it in the file. If the file is right but the template reads the wrong column or format, use Fix Template; {CheckAgain}"),
		["Amount Error"] = new(
			$"Correct the amount in the file (a number, e.g. 1250.50), {CheckAgain}",
			$"Correct the amount in the file, or use Fix Template if the wrong column is read; {CheckAgain}"),
		["Order Type Missing"] = new($"Set the order type to Invoice or Credit in the file, {CheckAgain}", $"Set the order type to Invoice or Credit in the file, {CheckAgain}"),
		["Duplicated In Excel"] = new($"Remove the repeated rows from the file, {CheckAgain}", $"Remove the repeated rows from the file, {CheckAgain}"),
		["No Valid Items"] = new(
			"Fix the errors on this invoice's lines; it imports once at least one line is valid.",
			"Fix the errors on this invoice's lines; it imports once at least one line is valid."),
		["Already Exists"] = new(
			"This invoice number is already saved. Check whether it was imported before; if it is a different invoice, ask an admin.",
			"This invoice number is already saved. Check the saved invoice; if it is a different invoice, contact the Entriel team."),
	};

	public static string? For(string? type, string? code, bool isAdmin)
	{
		var fix = (code is not null && ByCode.TryGetValue(code, out var byCode)) ? byCode
			: (type is not null && ByType.TryGetValue(type, out var byType)) ? byType
			: null;
		return fix is null ? null : isAdmin ? fix.Admin : fix.Encoder;
	}
}
