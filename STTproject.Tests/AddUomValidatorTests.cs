using STTproject.Features.User.MapItem.Validators;
using STTproject.Models;
using Xunit;

namespace STTproject.Tests.MapItem;

public class AddUomValidatorTests
{
    private static Dictionary<string, UomEntry> Units(params (string Name, decimal Conversion)[] units) =>
        units.ToDictionary(u => u.Name, u => new UomEntry { Conversion = u.Conversion, IsActive = true },
            StringComparer.OrdinalIgnoreCase);

    [Fact]
    public void A_new_unit_may_share_a_conversion_with_an_existing_one()
    {
        var errors = AddUomValidator.ValidateUomEntry("BOX", "12", 12m, Units(("PC", 1m), ("CASE", 12m)), conversionRequired: true);
        Assert.Empty(errors);
    }

    [Fact]
    public void Saved_units_may_share_a_conversion()
    {
        var units = Units(("PC", 1m), ("CASE", 12m), ("BOX", 12m));

        Assert.Empty(AddUomValidator.ValidateFinalUomEntries(units, conversionRequired: true));
        Assert.Empty(AddUomValidator.ValidateUomConversion("BOX", 12m, units, isStock: false));
    }

    [Fact]
    public void A_repeated_unit_name_is_still_rejected()
    {
        var errors = AddUomValidator.ValidateUomEntry("case", "6", 6m, Units(("CASE", 12m)), conversionRequired: true);
        Assert.True(errors.ContainsKey("uom"));
    }
}
