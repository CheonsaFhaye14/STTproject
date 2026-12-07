using STTproject.Features.User.SalesInvoice.Validators;
using Xunit;

namespace STTproject.Tests.SalesInvoice;

public class SavedInvoiceIndexTests
{
	private static SavedInvoiceHeader Saved(int id, string code, string orderType, int customerId, string? salesMan) =>
		new(code, orderType, customerId, salesMan,
			new SavedInvoiceSnapshot(id, new DateOnly(2026, 1, 5), string.Empty, new[] { new ComparableLine(1, 1, false, 2, 10m, 10m) }));

	private static readonly SavedInvoiceIndex Index = new(new[]
	{
		Saved(1, "INV-100", "Invoice", 7, "JUAN DELA CRUZ"),
		Saved(2, "INV-100", "Invoice", 8, "JUAN DELA CRUZ"),
		Saved(3, "INV-100", "Credit", 7, "JUAN DELA CRUZ"),
		Saved(4, "INV-200", "Invoice", 7, null),
		Saved(5, "INV-300", "Invoice", 7, ""),
	});

	private static int[] Ids(IReadOnlyList<SavedInvoiceSnapshot> found) => found.Select(f => f.SalesInvoiceId).ToArray();

	[Fact]
	public void Matches_the_full_identity_only()
	{
		Assert.Equal(new[] { 1 }, Ids(Index.Find("INV-100", "Invoice", 7, "JUAN DELA CRUZ")));
		Assert.Equal(new[] { 2 }, Ids(Index.Find("INV-100", "Invoice", 8, "JUAN DELA CRUZ")));
		Assert.Equal(new[] { 3 }, Ids(Index.Find("INV-100", "Credit", 7, "JUAN DELA CRUZ")));
		Assert.Empty(Index.Find("INV-100", "Invoice", 9, "JUAN DELA CRUZ"));
		Assert.Empty(Index.Find("INV-100", "Invoice", 7, "PEDRO"));
		Assert.Empty(Index.Find("INV-999", "Invoice", 7, "JUAN DELA CRUZ"));
	}

	[Fact]
	public void Compares_like_sql_server_case_insensitive_and_ignoring_trailing_spaces()
	{
		Assert.Equal(new[] { 1 }, Ids(Index.Find("inv-100  ", "INVOICE", 7, "juan dela cruz ")));
		Assert.Empty(Index.Find(" INV-100", "Invoice", 7, "JUAN DELA CRUZ"));
	}

	[Fact]
	public void A_null_salesman_only_matches_null()
	{
		Assert.Equal(new[] { 4 }, Ids(Index.Find("INV-200", "Invoice", 7, null)));
		Assert.Empty(Index.Find("INV-200", "Invoice", 7, ""));
		Assert.Empty(Index.Find("INV-300", "Invoice", 7, null));
		Assert.Equal(new[] { 5 }, Ids(Index.Find("INV-300", "Invoice", 7, "")));
	}
}
