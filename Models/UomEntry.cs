namespace STTproject.Models;

using System.Text.Json.Serialization;
using STTproject.Features.User.MapItem.DTOs;

public sealed class UomEntry
{
    public int? ItemsUomId { get; set; }
    public string? ConversionBasedOn { get; set; }

    [JsonConverter(typeof(LenientNullableDecimalConverter))]
    public decimal? Conversion { get; set; }
    public bool IsStockUom { get; set; }
    public decimal? Price { get; set; }
    public bool IsAutoCalculated { get; set; }
    public bool IsActive { get; set; } = true;

    // A unit used on invoices whose lines move to another unit.
    public string? PendingMoveTo { get; set; }
    // The queued move keeps the numbers on the invoices (1 X → 1 Y) instead of the stock amount.
    public bool PendingMoveKeepsQuantity { get; set; }
}