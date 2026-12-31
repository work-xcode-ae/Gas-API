using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace SedraPetrol.Api.Domain.Entities;

/// <summary>
/// Table <c>customer_account</c>: the mobile app login of a customer (one per <c>party_customer</c>). Separate from <c>app_user</c>,
/// which is for staff only: a customer can never sign in to the portal, and staff cannot sign in to the app.
/// The login email is not copied here: it is always the customer's current email on <c>party</c>.
/// Staff switch app access on or off per customer (<see cref="IsEnabled"/>); a customer without access cannot get a code or sign in.
/// </summary>
[Table("customer_account")]
[Index(nameof(TenantId), IsUnique = true, Name = "ux_customer_account_tenant")]
public class CustomerAccount
{
    [Key, Column("id")]
    public long Id { get; set; }

    [Column("tenant_id")]
    public long TenantId { get; set; }

    /// <summary>Null until the customer sets a first password with an emailed code.</summary>
    [Column("password_hash"), MaxLength(255)]
    public string? PasswordHash { get; set; }

    [Column("created_at")]
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>App access switched on by staff (portal → customer → mobile app). Off = no code, no sign-in, every device signed out.</summary>
    [Column("is_enabled")]
    public bool IsEnabled { get; set; }

    /// <summary>Staff user (app_user.id) who last switched access on or off.</summary>
    [Column("changed_by")]
    public long? ChangedBy { get; set; }

    [Column("changed_at")]
    public DateTimeOffset? ChangedAt { get; set; }

    [Column("last_login_at")]
    public DateTimeOffset? LastLoginAt { get; set; }

    // ---- wrong passwords ----
    [Column("failed_logins")]
    public int FailedLogins { get; set; }

    [Column("locked_until")]
    public DateTimeOffset? LockedUntil { get; set; }

    // ---- emailed code (only its hash is stored) ----
    [Column("code_hash"), MaxLength(255)]
    public string? CodeHash { get; set; }

    [Column("code_expires_at")]
    public DateTimeOffset? CodeExpiresAt { get; set; }

    [Column("code_attempts")]
    public int CodeAttempts { get; set; }

    [Column("code_sent_at")]
    public DateTimeOffset? CodeSentAt { get; set; }

    /// <summary>Codes sent since <see cref="CodeWindowStart"/> (hourly limit).</summary>
    [Column("codes_in_window")]
    public int CodesInWindow { get; set; }

    [Column("code_window_start")]
    public DateTimeOffset? CodeWindowStart { get; set; }

    [ForeignKey(nameof(TenantId))]
    public Tenant? Tenant { get; set; }
}

/// <summary>
/// Table <c>customer_session</c>: one signed-in device. The refresh token is replaced on every use; only SHA-256 hashes are stored.
/// The previous token stays valid for a short time, because a phone can lose the connection before it receives the new one.
/// </summary>
[Table("customer_session")]
[Index(nameof(TokenHash), IsUnique = true, Name = "ux_customer_session_token")]
[Index(nameof(PreviousTokenHash), Name = "ix_customer_session_previous")]
[Index(nameof(AccountId), Name = "ix_customer_session_account")]
public class CustomerSession
{
    [Key, Column("id")]
    public Guid Id { get; set; }

    [Column("account_id")]
    public long AccountId { get; set; }

    [Column("token_hash"), MaxLength(100)]
    public string TokenHash { get; set; } = string.Empty;

    [Column("previous_token_hash"), MaxLength(100)]
    public string? PreviousTokenHash { get; set; }

    [Column("rotated_at")]
    public DateTimeOffset RotatedAt { get; set; }

    [Column("created_at")]
    public DateTimeOffset CreatedAt { get; set; }

    [Column("expires_at")]
    public DateTimeOffset ExpiresAt { get; set; }

    [Column("revoked_at")]
    public DateTimeOffset? RevokedAt { get; set; }

    [ForeignKey(nameof(AccountId))]
    public CustomerAccount? Account { get; set; }
}
