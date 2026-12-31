using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SedraPetrol.Api.Common;
using SedraPetrol.Api.Data;
using SedraPetrol.Api.Security;
using SedraPetrol.Api.Services;

namespace SedraPetrol.Api.Controllers.Mobile.V1;

/// <summary>
/// Base of every customer mobile app endpoint, API version 1 (<c>/api/mobile/v1/...</c>).
/// <para>
/// Separate from the portal: it does NOT derive from <see cref="ApiControllerBase"/>, it only accepts mobile tokens
/// (<see cref="MobileScheme"/>: own key, issuer and audience), and the customer always comes from the token, never from the request.
/// Portal (staff) tokens are refused here, and mobile tokens are refused by every portal endpoint.
/// </para>
/// A later, incompatible version goes in <c>Controllers/Mobile/V2</c> under <c>/api/mobile/v2</c>, so older app installs keep working.
/// </summary>
[ApiController]
[Authorize(AuthenticationSchemes = MobileScheme.Name)]
[Produces("application/json")]
[ApiExplorerSettings(GroupName = MobileApi.V1)]
public abstract class MobileControllerBase : ControllerBase
{
    private T Svc<T>() where T : notnull => HttpContext.RequestServices.GetRequiredService<T>();

    protected AppDbContext Db => Svc<AppDbContext>();
    protected LookupService Lookups => Svc<LookupService>();

    /// <summary>The signed-in customer (party_customer id), from the token.</summary>
    protected long TenantId => long.Parse(User.FindFirst(MobileScheme.TenantClaim)!.Value);

    protected static DateOnly Today => DateOnly.FromDateTime(DateTime.Today);

    // ---------- language (Accept-Language: ar | en, default ar) ----------
    protected bool IsEnglish =>
        Request.Headers.AcceptLanguage.ToString().StartsWith("en", StringComparison.OrdinalIgnoreCase)
        || string.Equals(Request.Query["lang"], "en", StringComparison.OrdinalIgnoreCase);

    protected string? Loc(string? en, string? ar) => IsEnglish ? (en ?? ar) : (ar ?? en);

    // ---------- lookups: call "await LoadLookups()" once, then Code()/Label() ----------
    private IReadOnlyDictionary<long, LookupInfo>? _lk;
    protected async Task LoadLookups() => _lk ??= await Lookups.AllAsync();
    protected string? Code(long? id) => id != null && _lk != null && _lk.TryGetValue(id.Value, out var v) ? v.Code : null;
    protected string? Label(long? id) => id != null && _lk != null && _lk.TryGetValue(id.Value, out var v) ? Loc(v.NameEn, v.NameAr) : null;
}

/// <summary>Swagger groups of the mobile API.</summary>
public static class MobileApi
{
    public const string V1 = "mobile-v1";
}
