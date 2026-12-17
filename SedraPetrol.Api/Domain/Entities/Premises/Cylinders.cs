using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;

namespace SedraPetrol.Api.Domain.Entities;

/// <summary>How a restaurant gets its gas (<c>premises_restaurant_spec.supply_mode</c>).</summary>
public static class SupplyModes
{
    public const string Tank = "tank", Cylinder = "cylinder";
    public static readonly string[] All = { Tank, Cylinder };
}

/// <summary>M-10: price list of one restaurant: price per cylinder (before VAT) of a size, and the cylinders it already had.</summary>
[Table("premises_cylinder")]
public partial class PremisesCylinder : AuditableEntity
{
    [Column("premises_id")] public long PremisesId { get; set; }
    /// <summary>Lookup CYLINDER_SIZE.</summary>
    [Column("size_id")] public long SizeId { get; set; }
    [Column("price"), Precision(14, 2)] public decimal Price { get; set; }
    /// <summary>Cylinders at the restaurant before the first delivery recorded here.</summary>
    [Column("opening_qty")] public int OpeningQty { get; set; }

    [ForeignKey(nameof(PremisesId)), JsonIgnore] public Premises? Premises { get; set; }
    [ForeignKey(nameof(SizeId)), JsonIgnore] public LookupValue? Size { get; set; }
}

/// <summary>M-10: one delivery of full cylinders to a restaurant (empties taken back), invoiced by a user button.</summary>
[Table("cylinder_delivery")]
public partial class CylinderDelivery : AuditableEntity
{
    [Column("branch_id")] public long BranchId { get; set; }
    [Column("premises_id")] public long PremisesId { get; set; }
    [Column("delivery_no"), MaxLength(30), Required] public string DeliveryNo { get; set; } = string.Empty;
    [Column("delivery_date")] public DateOnly DeliveryDate { get; set; }
    [Column("vehicle_id")] public long? VehicleId { get; set; }
    [Column("driver_id")] public long? DriverId { get; set; }
    [Column("received_by"), MaxLength(150)] public string? ReceivedBy { get; set; }
    [Column("notes"), MaxLength(500)] public string? Notes { get; set; }
    /// <summary>delivered | cancelled</summary>
    [Column("status"), MaxLength(20), Required] public string Status { get; set; } = "delivered";
    [Column("invoice_id")] public long? InvoiceId { get; set; }

    [ForeignKey(nameof(BranchId)), JsonIgnore] public Branch? Branch { get; set; }
    [ForeignKey(nameof(PremisesId)), JsonIgnore] public Premises? Premises { get; set; }
    [ForeignKey(nameof(VehicleId)), JsonIgnore] public Vehicle? Vehicle { get; set; }
    [ForeignKey(nameof(DriverId)), JsonIgnore] public Driver? Driver { get; set; }
    [ForeignKey(nameof(InvoiceId)), JsonIgnore] public Invoice? Invoice { get; set; }
}

[Table("cylinder_delivery_line")]
public partial class CylinderDeliveryLine : AuditableEntity
{
    [Column("delivery_id")] public long DeliveryId { get; set; }
    [Column("size_id")] public long SizeId { get; set; }
    [Column("delivered_qty")] public int DeliveredQty { get; set; }
    [Column("returned_qty")] public int ReturnedQty { get; set; }
    /// <summary>Price per cylinder on the delivery day (before VAT).</summary>
    [Column("unit_price"), Precision(14, 2)] public decimal UnitPrice { get; set; }

    [ForeignKey(nameof(DeliveryId)), JsonIgnore] public CylinderDelivery? Delivery { get; set; }
    [ForeignKey(nameof(SizeId)), JsonIgnore] public LookupValue? Size { get; set; }
}
