using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;

namespace SedraPetrol.Api.Domain.Entities;

/// <summary>
/// M-04: movements of a gas tanker entered by hand. Collections at the supplier (+) and tank refills (−) of the refill workflow are
/// not copied here: the tanker statement reads them from <c>refill_collection</c> and <c>tank_refill</c>.
/// </summary>
[Table("tanker_movement")]
public partial class TankerMovement : AuditableEntity
{
    public const string Purchase = "purchase", Delivery = "delivery", Reading = "reading";
    public static readonly string[] Types = { Purchase, Delivery, Reading };

    [Column("vehicle_id")] public long VehicleId { get; set; }
    /// <summary>purchase (gas loaded) | delivery (gas taken out, outside a refill request) | reading (measured level)</summary>
    [Column("movement_type"), MaxLength(20), Required] public string MovementType { get; set; } = Purchase;
    [Column("movement_at")] public DateTimeOffset MovementAt { get; set; }
    /// <summary>Litres in / out; for a reading: the measured level.</summary>
    [Column("litres"), Precision(14, 3)] public decimal Litres { get; set; }
    [Column("vendor_id")] public long? VendorId { get; set; }
    [Column("amount"), Precision(14, 2)] public decimal? Amount { get; set; }
    [Column("reference"), MaxLength(60)] public string? Reference { get; set; }
    [Column("notes"), MaxLength(500)] public string? Notes { get; set; }

    [ForeignKey(nameof(VehicleId)), JsonIgnore] public Vehicle? Vehicle { get; set; }
    [ForeignKey(nameof(VendorId)), JsonIgnore] public Vendor? Vendor { get; set; }
}
