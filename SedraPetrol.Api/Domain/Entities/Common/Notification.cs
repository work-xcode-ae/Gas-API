using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;

namespace SedraPetrol.Api.Domain.Entities;

/// <summary>
/// Table <c>notification</c>: one row per recipient (UAT-16). The same event sent to a role creates one row for each
/// user of that role, so every employee reads (and marks read) their own copy.
/// </summary>
[Table("notification")]
[Index(nameof(UserId), nameof(ReadAt))]
public partial class Notification : AuditableEntity
{
    [Column("user_id")]
    public long UserId { get; set; }

    /// <summary>Event code, see <c>NotificationEvents</c> (service_request.assigned …).</summary>
    [Column("event_code")]
    [MaxLength(60)]
    public string EventCode { get; set; } = string.Empty;

    [Column("title_ar")]
    [MaxLength(200)]
    public string? TitleAr { get; set; }

    [Column("title_en")]
    [MaxLength(200)]
    public string? TitleEn { get; set; }

    [Column("body_ar")]
    [MaxLength(500)]
    public string? BodyAr { get; set; }

    [Column("body_en")]
    [MaxLength(500)]
    public string? BodyEn { get; set; }

    /// <summary>Portal route that opens the record, e.g. /service-requests?id=12.</summary>
    [Column("link")]
    [MaxLength(300)]
    public string? Link { get; set; }

    [Column("entity_type")]
    [MaxLength(50)]
    public string? EntityType { get; set; }

    [Column("entity_id")]
    public long? EntityId { get; set; }

    [Column("branch_id")]
    public long? BranchId { get; set; }

    [Column("read_at")]
    public DateTimeOffset? ReadAt { get; set; }

    // ---- navigation properties (not serialized) ----
    [ForeignKey(nameof(UserId)), JsonIgnore]
    public AppUser? User { get; set; }
}

/// <summary>Table <c>notification_rule</c>: which roles receive an event (Settings → Notifications).</summary>
[Table("notification_rule")]
[Index(nameof(EventCode), nameof(RoleId))]
public partial class NotificationRule : AuditableEntity
{
    [Column("event_code")]
    [MaxLength(60)]
    public string EventCode { get; set; } = string.Empty;

    [Column("role_id")]
    public long RoleId { get; set; }

    // ---- navigation properties (not serialized) ----
    [ForeignKey(nameof(RoleId)), JsonIgnore]
    public Role? Role { get; set; }
}
