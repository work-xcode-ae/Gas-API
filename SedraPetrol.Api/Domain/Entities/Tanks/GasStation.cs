using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json.Serialization;

namespace SedraPetrol.Api.Domain.Entities;

/// <summary>
/// UAT R2-04.3: a gas station of Bin Sidra whose tanks are refilled by a gas supplier.
/// Its tanks are ordinary asset_tank rows with building_id = NULL (never part of a building's tanks or insights),
/// linked through <see cref="GasStationTank"/> — the same pattern as restaurant tanks (premises_tank).
/// </summary>
[Table("gas_station")]
public partial class GasStation : AuditableEntity
{
    [Column("branch_id")]
    public long BranchId { get; set; }

    /// <summary>GS-001, GS-002 …</summary>
    [Column("code")]
    [MaxLength(30)]
    [Required]
    public string Code { get; set; } = string.Empty;

    [Column("name_ar")]
    [MaxLength(200)]
    public string? NameAr { get; set; }

    [Column("name_en")]
    [MaxLength(200)]
    public string? NameEn { get; set; }

    [Column("city_id")]
    public long? CityId { get; set; }

    [Column("address")]
    [MaxLength(300)]
    public string? Address { get; set; }

    [Column("contact_name")]
    [MaxLength(150)]
    public string? ContactName { get; set; }

    [Column("contact_phone")]
    [MaxLength(30)]
    public string? ContactPhone { get; set; }

    [Column("notes")]
    public string? Notes { get; set; }

    [Column("is_active")]
    public bool IsActive { get; set; } = true;

    [ForeignKey(nameof(BranchId)), JsonIgnore]
    public Branch? Branch { get; set; }

    [ForeignKey(nameof(CityId)), JsonIgnore]
    public City? City { get; set; }
}

/// <summary>Links a tank (asset_tank, building_id NULL) to its gas station. One station per tank.</summary>
[Table("gas_station_tank")]
public partial class GasStationTank : AuditableEntity
{
    [Column("gas_station_id")]
    public long GasStationId { get; set; }

    [Column("tank_id")]
    public long TankId { get; set; }

    [ForeignKey(nameof(GasStationId)), JsonIgnore]
    public GasStation? GasStation { get; set; }

    [ForeignKey(nameof(TankId)), JsonIgnore]
    public Tank? Tank { get; set; }
}
