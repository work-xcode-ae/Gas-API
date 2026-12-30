using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using SedraPetrol.Api.Common;
using SedraPetrol.Api.Data;
using SedraPetrol.Api.Domain.Entities;
using SedraPetrol.Api.Services;

namespace SedraPetrol.Api.Security;

/// <summary>
/// The authentication scheme of the customer mobile app. Its tokens have their own audience, so staff endpoints refuse customer tokens
/// and customer endpoints refuse staff tokens.
/// </summary>
public static class CustomerScheme
{
    public const string Name = "Customer";
    public const string Audience = "SedraPetrol.Customer";
    public const string TenantClaim = "tid";
    public const string SessionClaim = "sid";

    public static void Configure(JwtBearerOptions o, JwtOptions jwt)
    {
        o.MapInboundClaims = false;
        o.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true, ValidIssuer = jwt.Issuer,
            ValidateAudience = true, ValidAudience = Audience,
            ValidateIssuerSigningKey = true, IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.Key)),
            ValidateLifetime = true, ClockSkew = TimeSpan.FromMinutes(2),
        };
        // a signed-out device or a deactivated customer is refused at once
        o.Events = new JwtBearerEvents
        {
            OnTokenValidated = async ctx =>
            {
                if (!Guid.TryParse(ctx.Principal?.FindFirst(SessionClaim)?.Value, out var sid)
                    || !long.TryParse(ctx.Principal?.FindFirst(TenantClaim)?.Value, out var tenantId)) { ctx.Fail("Invalid token."); return; }
                var db = ctx.HttpContext.RequestServices.GetRequiredService<AppDbContext>();
                var now = DateTimeOffset.UtcNow;
                var alive = await db.CustomerSessions.AnyAsync(s => s.Id == sid && s.RevokedAt == null && s.ExpiresAt > now && s.Account!.TenantId == tenantId)
                            && await db.Tenants.AnyAsync(t => t.Id == tenantId && t.IsActive);
                if (!alive) ctx.Fail("Session ended.");
            },
        };
    }
}

/// <summary>Email + password login of customers, and the emailed code that sets a first or a new password.</summary>
public class CustomerAuthService
{
    public const int CodeMinutes = 15;
    private const int MaxCodeAttempts = 5, MaxCodesPerHour = 5, MaxFailedLogins = 5, LockMinutes = 15, SessionDays = 60, RotationGraceSeconds = 60;

    private static readonly PasswordHasher<CustomerAccount> Hasher = new();
    /// <summary>Checked when the email is unknown, so that the answer takes as long as for a known one.</summary>
    private static readonly string DummyHash = Hasher.HashPassword(new CustomerAccount(), Guid.NewGuid().ToString());

    private readonly AppDbContext _db;
    private readonly JwtOptions _jwt;
    private readonly IEmailSender _email;
    private readonly ILogger<CustomerAuthService> _log;

    public CustomerAuthService(AppDbContext db, IOptions<JwtOptions> jwt, IEmailSender email, ILogger<CustomerAuthService> log)
    { _db = db; _jwt = jwt.Value; _email = email; _log = log; }

    public record Tokens(string Token, DateTime ExpiresAt, string RefreshToken, DateTimeOffset RefreshExpiresAt);

    /// <summary>
    /// The active customer with this email. An email shared by several customers identifies nobody: signing in could open the wrong account.
    /// </summary>
    private async Task<long?> TenantIdAsync(string? email)
    {
        email = email?.Trim();
        if (string.IsNullOrEmpty(email)) return null;
        var ids = await _db.Tenants.Where(t => t.IsActive && t.Party!.Email == email).Select(t => t.Id).Take(2).ToListAsync();
        if (ids.Count > 1) _log.LogWarning("Customer app: customers {First} and {Second} share one email, so neither can sign in.", ids[0], ids[1]);
        return ids.Count == 1 ? ids[0] : null;
    }

    public async Task<Tokens> LoginAsync(string? email, string? password)
    {
        var tenantId = await TenantIdAsync(email);
        var account = tenantId == null ? null : await _db.CustomerAccounts.FirstOrDefaultAsync(a => a.TenantId == tenantId);
        var now = DateTimeOffset.UtcNow;
        var valid = Hasher.VerifyHashedPassword(account ?? new CustomerAccount(), account?.PasswordHash ?? DummyHash, password ?? string.Empty) != PasswordVerificationResult.Failed;
        if (account?.PasswordHash == null) throw InvalidLogin();
        if (account.LockedUntil > now)
            throw new AppException("Too many attempts. Try again in 15 minutes, or reset your password. محاولات كثيرة. حاول بعد 15 دقيقة أو أعد تعيين كلمة المرور.", StatusCodes.Status429TooManyRequests, "locked");
        if (!valid)
        {
            // one statement, so that parallel guesses are all counted
            await _db.CustomerAccounts.Where(a => a.Id == account.Id).ExecuteUpdateAsync(u => u
                .SetProperty(a => a.LockedUntil, a => a.FailedLogins + 1 >= MaxFailedLogins ? now.AddMinutes(LockMinutes) : a.LockedUntil)
                .SetProperty(a => a.FailedLogins, a => a.FailedLogins + 1 >= MaxFailedLogins ? 0 : a.FailedLogins + 1));
            throw InvalidLogin();
        }
        return await StartSessionAsync(account);
    }

    /// <summary>
    /// Emails a code to the customer. Never says whether the email is known; the limits are silent for the same reason.
    /// </summary>
    public async Task SendCodeAsync(string? email)
    {
        var tenantId = await TenantIdAsync(email);
        if (tenantId == null) return;
        var now = DateTimeOffset.UtcNow;
        if (!await _db.CustomerAccounts.AnyAsync(a => a.TenantId == tenantId))
        {
            var created = new CustomerAccount { TenantId = tenantId.Value, CreatedAt = now };
            _db.CustomerAccounts.Add(created);
            try { await _db.SaveChangesAsync(); }
            catch (DbUpdateException) { _db.Entry(created).State = EntityState.Detached; }   // a parallel request created it
        }

        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        var hash = Hasher.HashPassword(new CustomerAccount(), code);
        DateTimeOffset minuteAgo = now.AddMinutes(-1), hourAgo = now.AddHours(-1);
        // the limits are checked in the same statement that takes the slot: one code a minute, five an hour
        var taken = await _db.CustomerAccounts
            .Where(a => a.TenantId == tenantId && (a.CodeSentAt == null || a.CodeSentAt < minuteAgo)
                        && (a.CodeWindowStart == null || a.CodeWindowStart < hourAgo || a.CodesInWindow < MaxCodesPerHour))
            .ExecuteUpdateAsync(u => u
                .SetProperty(a => a.CodesInWindow, a => a.CodeWindowStart == null || a.CodeWindowStart < hourAgo ? 1 : a.CodesInWindow + 1)
                .SetProperty(a => a.CodeWindowStart, a => a.CodeWindowStart == null || a.CodeWindowStart < hourAgo ? now : a.CodeWindowStart)
                .SetProperty(a => a.CodeHash, hash)
                .SetProperty(a => a.CodeExpiresAt, now.AddMinutes(CodeMinutes))
                .SetProperty(a => a.CodeAttempts, 0)
                .SetProperty(a => a.CodeSentAt, now));
        if (taken == 0) return;

        var to = await _db.Tenants.Where(t => t.Id == tenantId).Select(t => t.Party!.Email).FirstAsync();
        var body = $"""
            Your Bin Sidra Gas code is {code}
            Enter it in the app to set your password. It works for {CodeMinutes} minutes.
            If you did not ask for it, ignore this email.

            رمز بن سدرة للغاز هو {code}
            أدخله في التطبيق لتعيين كلمة المرور. الرمز صالح لمدة {CodeMinutes} دقيقة.
            إذا لم تطلب هذا الرمز فتجاهل هذه الرسالة.
            """;
        // not awaited: the time to send would tell a known email from an unknown one
        _ = Task.Run(async () =>
        {
            try { await _email.SendAsync(to!, "Bin Sidra Gas code | رمز بن سدرة للغاز", body); }
            catch (Exception ex) { _log.LogError(ex, "Customer app: the password code of customer {TenantId} was not sent.", tenantId); }
        });
    }

    /// <summary>Sets the password with an emailed code, signs out the customer's other devices and signs in this one.</summary>
    public async Task<Tokens> ResetPasswordAsync(string? email, string? code, string? newPassword)
    {
        Controllers.UsersController.ValidatePassword(newPassword);
        var now = DateTimeOffset.UtcNow;
        var tenantId = await TenantIdAsync(email) ?? throw InvalidCode();
        // count the attempt before checking it, so that parallel guesses cannot pass the limit
        var counted = await _db.CustomerAccounts
            .Where(a => a.TenantId == tenantId && a.CodeHash != null && a.CodeExpiresAt > now && a.CodeAttempts < MaxCodeAttempts)
            .ExecuteUpdateAsync(u => u.SetProperty(a => a.CodeAttempts, a => a.CodeAttempts + 1));
        if (counted == 0) throw InvalidCode();
        var account = await _db.CustomerAccounts.AsNoTracking().FirstAsync(a => a.TenantId == tenantId);
        if (account.CodeHash == null || Hasher.VerifyHashedPassword(account, account.CodeHash, code?.Trim() ?? string.Empty) == PasswordVerificationResult.Failed) throw InvalidCode();

        var passwordHash = Hasher.HashPassword(account, newPassword!);
        await using var tx = await _db.Database.BeginTransactionAsync();
        // a code works once
        var used = await _db.CustomerAccounts.Where(a => a.Id == account.Id && a.CodeHash == account.CodeHash).ExecuteUpdateAsync(u => u
            .SetProperty(a => a.PasswordHash, passwordHash)
            .SetProperty(a => a.CodeHash, (string?)null)
            .SetProperty(a => a.FailedLogins, 0)
            .SetProperty(a => a.LockedUntil, (DateTimeOffset?)null));
        if (used == 0) throw InvalidCode();
        await _db.CustomerSessions.Where(s => s.AccountId == account.Id && s.RevokedAt == null).ExecuteUpdateAsync(u => u.SetProperty(s => s.RevokedAt, now));
        var tokens = await StartSessionAsync(account);
        await tx.CommitAsync();
        return tokens;
    }

    /// <summary>New access token from a refresh token. The refresh token is replaced as well.</summary>
    public async Task<Tokens> RefreshAsync(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) throw SessionEnded();
        var now = DateTimeOffset.UtcNow;
        var hash = RefreshTokenService.Hash(raw.Trim());
        var s = await _db.CustomerSessions.AsNoTracking().Include(x => x.Account).FirstOrDefaultAsync(x => x.TokenHash == hash || x.PreviousTokenHash == hash);
        if (s == null || s.RevokedAt != null || s.ExpiresAt <= now) throw SessionEnded();
        if (s.TokenHash != hash && s.RotatedAt < now.AddSeconds(-RotationGraceSeconds))
        {
            // an old token was used again: someone else may hold it
            await RevokeAsync(s.Id);
            _log.LogWarning("Customer app: an old refresh token of session {Session} was reused; the session was ended.", s.Id);
            throw SessionEnded();
        }
        if (!await _db.Tenants.AnyAsync(t => t.Id == s.Account!.TenantId && t.IsActive)) { await RevokeAsync(s.Id); throw SessionEnded(); }

        var next = NewRefreshToken();
        var expires = now.AddDays(SessionDays);
        await _db.CustomerSessions.Where(x => x.Id == s.Id && x.RevokedAt == null).ExecuteUpdateAsync(u => u
            .SetProperty(x => x.PreviousTokenHash, hash).SetProperty(x => x.TokenHash, RefreshTokenService.Hash(next))
            .SetProperty(x => x.RotatedAt, now).SetProperty(x => x.ExpiresAt, expires));
        var (token, tokenExpires) = AccessToken(s.Account!, s.Id);
        return new Tokens(token, tokenExpires, next, expires);
    }

    public async Task LogoutAsync(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return;
        var hash = RefreshTokenService.Hash(raw.Trim());
        await _db.CustomerSessions.Where(s => (s.TokenHash == hash || s.PreviousTokenHash == hash) && s.RevokedAt == null)
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.RevokedAt, DateTimeOffset.UtcNow));
    }

    private Task RevokeAsync(Guid id) =>
        _db.CustomerSessions.Where(s => s.Id == id && s.RevokedAt == null).ExecuteUpdateAsync(u => u.SetProperty(s => s.RevokedAt, DateTimeOffset.UtcNow));

    private async Task<Tokens> StartSessionAsync(CustomerAccount account)
    {
        var now = DateTimeOffset.UtcNow;
        await _db.CustomerSessions.Where(s => s.AccountId == account.Id && (s.ExpiresAt < now || s.RevokedAt < now.AddDays(-30))).ExecuteDeleteAsync();
        await _db.CustomerAccounts.Where(a => a.Id == account.Id).ExecuteUpdateAsync(u => u
            .SetProperty(a => a.LastLoginAt, now).SetProperty(a => a.FailedLogins, 0).SetProperty(a => a.LockedUntil, (DateTimeOffset?)null));
        var raw = NewRefreshToken();
        var session = new CustomerSession { Id = Guid.NewGuid(), AccountId = account.Id, TokenHash = RefreshTokenService.Hash(raw), CreatedAt = now, RotatedAt = now, ExpiresAt = now.AddDays(SessionDays) };
        _db.CustomerSessions.Add(session);
        await _db.SaveChangesAsync();
        var (token, expires) = AccessToken(account, session.Id);
        return new Tokens(token, expires, raw, session.ExpiresAt);
    }

    private (string Token, DateTime ExpiresAt) AccessToken(CustomerAccount account, Guid sessionId)
    {
        var claims = new[]
        {
            new Claim(JwtRegisteredClaimNames.Sub, account.Id.ToString()),
            new Claim(CustomerScheme.TenantClaim, account.TenantId.ToString()),
            new Claim(CustomerScheme.SessionClaim, sessionId.ToString()),
            new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")),
        };
        var expires = DateTime.UtcNow.AddMinutes(_jwt.ExpiryMinutes);
        var creds = new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_jwt.Key)), SecurityAlgorithms.HmacSha256);
        return (new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(_jwt.Issuer, CustomerScheme.Audience, claims, expires: expires, signingCredentials: creds)), expires);
    }

    private static string NewRefreshToken() => Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(64));

    private static AppException InvalidLogin() =>
        new("Wrong email or password. البريد الإلكتروني أو كلمة المرور غير صحيحة.", StatusCodes.Status401Unauthorized, "invalid_credentials");
    private static AppException InvalidCode() =>
        new("The code is wrong or has expired. الرمز غير صحيح أو انتهت صلاحيته.", StatusCodes.Status400BadRequest, "invalid_code");
    private static AppException SessionEnded() =>
        new("Please sign in again. يرجى تسجيل الدخول مرة أخرى.", StatusCodes.Status401Unauthorized, "session_ended");
}
