using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SedraPetrol.Api.Common;
using SedraPetrol.Api.Security;

namespace SedraPetrol.Api.Controllers;

/// <summary>
/// STAFF (portal) side of the customer mobile app: switch a customer's app access on or off, send them a code, sign them out.
/// A normal portal endpoint (portal token, permission "tenants"); the mobile app itself never calls it.
/// New routes only — the existing /api/tenants endpoints are unchanged.
/// </summary>
[Route("api/tenants/{id:long}/mobile-access")]
[PermissionModule("tenants")]
public class TenantMobileAccessController : ApiControllerBase
{
    private MobileAuthService Auth => HttpContext.RequestServices.GetRequiredService<MobileAuthService>();
    private MobileOptions Opt => HttpContext.RequestServices.GetRequiredService<IOptions<MobileOptions>>().Value;

    public record AccessInput(bool Enabled);

    /// <summary>App access of the customer: on/off, password set, last sign-in, signed-in devices, whether the email can be used.</summary>
    [HttpGet]
    public async Task<IActionResult> Get(long id, CancellationToken ct)
    {
        var t = await Db.Tenants.AsNoTracking().Where(x => x.Id == id).Select(x => new { x.Id, x.IsActive, x.BranchId, x.Party!.Email }).FirstOrDefaultAsync(ct)
                ?? throw new NotFoundException("Tenant", id);
        EnsureBranchAccess(t.BranchId);
        var email = t.Email?.Trim();
        var shared = !string.IsNullOrEmpty(email) && await Db.Tenants.AnyAsync(x => x.Id != id && x.IsActive && x.Party!.Email == email, ct);
        var a = await Db.CustomerAccounts.AsNoTracking().FirstOrDefaultAsync(x => x.TenantId == id, ct);
        var now = DateTimeOffset.UtcNow;
        var devices = a == null ? 0 : await Db.CustomerSessions.CountAsync(s => s.AccountId == a.Id && s.RevokedAt == null && s.ExpiresAt > now, ct);
        string? problem = !t.IsActive ? "customer_inactive" : string.IsNullOrEmpty(email) ? "no_email" : shared ? "email_shared" : null;
        return Ok(new
        {
            enabled = a?.IsEnabled ?? false,
            passwordSet = a?.PasswordHash != null,
            lastLoginAt = a?.LastLoginAt,
            changedAt = a?.ChangedAt,
            activeDevices = devices,
            email,
            // customer_inactive | no_email | email_shared — the customer cannot sign in until it is fixed
            problem,
            testMode = !string.IsNullOrWhiteSpace(Opt.FixedOtp),
        });
    }

    /// <summary>Switch app access on (the customer can then get a code and set a password) or off (all devices signed out).</summary>
    [HttpPut]
    public async Task<IActionResult> Set(long id, [FromBody] AccessInput input)
    {
        var t = await Db.Tenants.AsNoTracking().Where(x => x.Id == id).Select(x => new { x.Id, x.BranchId, x.Party!.PartyCode }).FirstOrDefaultAsync()
                ?? throw new NotFoundException("Tenant", id);
        EnsureBranchAccess(t.BranchId);
        await Auth.SetAccessAsync(id, input.Enabled, Me.UserId);
        Activity.Log("Tenant", id, input.Enabled ? "mobile_access_on" : "mobile_access_off",
            $"Mobile app access {(input.Enabled ? "switched on" : "switched off")} – {t.PartyCode}", branchId: t.BranchId);
        await Db.SaveChangesAsync();
        return await Get(id, HttpContext.RequestAborted);
    }

    /// <summary>Send the customer a code (first password / forgotten password). In test mode the code is the fixed one and no email is sent.</summary>
    [HttpPost("send-code")]
    public async Task<IActionResult> SendCode(long id)
    {
        var t = await Db.Tenants.AsNoTracking().Where(x => x.Id == id).Select(x => new { x.Id, x.BranchId, x.Party!.PartyCode }).FirstOrDefaultAsync()
                ?? throw new NotFoundException("Tenant", id);
        EnsureBranchAccess(t.BranchId);
        if (!await Auth.SendCodeByStaffAsync(id))
            throw new AppException("Switch on app access and make sure the customer has an email first. فعّل دخول التطبيق وتأكد من وجود بريد إلكتروني للعميل أولاً.", code: "no_access");
        Activity.Log("Tenant", id, "mobile_code_sent", $"Mobile app code sent – {t.PartyCode}", branchId: t.BranchId);
        await Db.SaveChangesAsync();
        return Ok(new { sent = true, testMode = !string.IsNullOrWhiteSpace(Opt.FixedOtp) });
    }

    /// <summary>Sign the customer out of every device (e.g. a lost phone).</summary>
    [HttpPost("sign-out")]
    public async Task<IActionResult> SignOut(long id)
    {
        var t = await Db.Tenants.AsNoTracking().Where(x => x.Id == id).Select(x => new { x.Id, x.BranchId, x.Party!.PartyCode }).FirstOrDefaultAsync()
                ?? throw new NotFoundException("Tenant", id);
        EnsureBranchAccess(t.BranchId);
        var n = await Auth.SignOutEverywhereAsync(id);
        Activity.Log("Tenant", id, "mobile_signed_out", $"Mobile app signed out on {n} device(s) – {t.PartyCode}", branchId: t.BranchId);
        await Db.SaveChangesAsync();
        return Ok(new { signedOut = n });
    }
}
