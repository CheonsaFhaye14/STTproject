namespace STTproject.Features.Admin.Customers.Services;

// One place for the rule the migration used.
public static class SubdCustomerKey
{
    public const string NoCodePlaceholder = "NoSubdCustomerCode";
    public const int CodeMaxLength = 50;
    public const int NameMaxLength = 200;

    public static string Code(string? value)
    {
        var v = (value ?? string.Empty).Trim();
        return string.Equals(v, NoCodePlaceholder, StringComparison.OrdinalIgnoreCase) ? string.Empty : v;
    }

    public static string Name(string? value) => (value ?? string.Empty).Trim();

    public static bool IsBlank(string? code, string? name) =>
        Code(code).Length == 0 && Name(name).Length == 0;

    // No code, and the name is just the customer's own name.
    public static bool IsRedundant(string? code, string? name, string? customerName) =>
        Code(code).Length == 0 &&
        Name(name).Length > 0 &&
        string.Equals(Name(name), Name(customerName), StringComparison.OrdinalIgnoreCase);

    // In-memory comparison key.
    public static string Compare(string? code, string? name) =>
        $"{Code(code)}|{Name(name)}".ToUpperInvariant();
}