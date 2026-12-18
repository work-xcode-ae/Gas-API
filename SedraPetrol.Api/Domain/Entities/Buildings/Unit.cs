using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;

namespace SedraPetrol.Api.Domain.Entities;

/// <summary>Table <c>unit</c> (auto-generated from sedra_schema_v2.2_sqlserver.sql).</summary>
[Table("unit")]
public partial class Unit : AuditableEntity
{
    [Column("building_id")]
    public long BuildingId { get; set; }

    [Column("unit_no")]
    [MaxLength(20)]
    [Required]
    public string UnitNo { get; set; } = string.Empty;

    /// <summary>Numeric floor (G = 0, B2 = −2). Null for named floors such as M or P1 — use <see cref="FloorLabel"/>.</summary>
    [Column("floor_no")]
    public int? FloorNo { get; set; }

    /// <summary>Floor name as written in the UAE: G, GF, M, P1, B1, 7, PH, R … (see <c>Common/FloorName</c>).</summary>
    [Column("floor_label")]
    [MaxLength(10)]
    public string? FloorLabel { get; set; }

    /// <summary>Order of the floor from the bottom of the building to the top (FloorName.SortKey).</summary>
    [Column("floor_sort")]
    public int? FloorSort { get; set; }

    [Column("unit_type_id")]
    public long? UnitTypeId { get; set; }

    [Column("area_sqm")]
    [Precision(10, 2)]
    public decimal? AreaSqm { get; set; }

    [Column("bedrooms")]
    public short? Bedrooms { get; set; }

    [Column("bathrooms")]
    public short? Bathrooms { get; set; }

    [Column("rent_amount")]
    [Precision(14, 2)]
    public decimal? RentAmount { get; set; }

    [Column("status_id")]
    public long? StatusId { get; set; }

    [Column("last_inspection_date")]
    public DateOnly? LastInspectionDate { get; set; }

    [Column("notes")]
    public string? Notes { get; set; }

    [Column("is_active")]
    public bool IsActive { get; set; } = true;

    // ---- navigation properties (not serialized) ----
    [ForeignKey(nameof(BuildingId)), JsonIgnore]
    public Building? Building { get; set; }

    [ForeignKey(nameof(UnitTypeId)), JsonIgnore]
    public LookupValue? UnitType { get; set; }

    [ForeignKey(nameof(StatusId)), JsonIgnore]
    public LookupValue? Status { get; set; }
}
