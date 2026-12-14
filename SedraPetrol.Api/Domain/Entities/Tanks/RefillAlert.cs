using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;

namespace SedraPetrol.Api.Domain.Entities;

/// <summary>
/// UAT R2-04.1: one row per low-level episode of a building tank. The refill alert (portal + mobile feed) is sent only
/// when the tank needs refilling AND the building's NOC and Istifa are both valid on the check date; otherwise the
/// row stays "withheld" with the reason, and is sent as soon as both documents become valid while the tank is still low.
/// The episode is closed (resolved_at) when the level is back to normal or a refill request is opened for the tank.
/// </summary>
[Table("refill_alert")]
public partial class RefillAlert : AuditableEntity
{
    [Column("tank_id")]
    public long TankId { get; set; }

    /// <summary>Copied from the tank for filtering (no foreign key: the building clean-up scripts stay unchanged).</summary>
    [Column("building_id")]
    public long? BuildingId { get; set; }

    [Column("branch_id")]
    public long? BranchId { get; set; }

    /// <summary>withheld | sent</summary>
    [Column("status")]
    [MaxLength(20)]
    [Required]
    public string Status { get; set; } = "withheld";

    [Column("level_litres")]
    [Precision(14, 3)]
    public decimal? LevelLitres { get; set; }

    [Column("level_pct")]
    [Precision(6, 2)]
    public decimal? LevelPct { get; set; }

    [Column("noc_valid")]
    public bool NocValid { get; set; }

    [Column("noc_expiry")]
    public DateOnly? NocExpiry { get; set; }

    [Column("istifa_valid")]
    public bool IstifaValid { get; set; }

    [Column("istifa_expiry")]
    public DateOnly? IstifaExpiry { get; set; }

    /// <summary>Why the alert is withheld (empty once sent).</summary>
    [Column("reason")]
    [MaxLength(300)]
    public string? Reason { get; set; }

    [Column("detected_at")]
    public DateTimeOffset DetectedAt { get; set; }

    [Column("checked_at")]
    public DateTimeOffset CheckedAt { get; set; }

    [Column("sent_at")]
    public DateTimeOffset? SentAt { get; set; }

    [Column("resolved_at")]
    public DateTimeOffset? ResolvedAt { get; set; }

    /// <summary>level_restored | refill_requested | tank_inactive</summary>
    [Column("resolution")]
    [MaxLength(30)]
    public string? Resolution { get; set; }

    [Column("refill_request_id")]
    public long? RefillRequestId { get; set; }

    [ForeignKey(nameof(TankId)), JsonIgnore]
    public Tank? Tank { get; set; }
}
