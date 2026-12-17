using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SedraPetrol.Api.Common;
using SedraPetrol.Api.Security;
using SedraPetrol.Api.Services;

namespace SedraPetrol.Api.Controllers;

/// <summary>
/// UAT R2-04.1: refill alerts of Bin Sidra building tanks (see <see cref="RefillAlertService"/>).
/// The mobile app reads the same feed: <c>GET /api/refill-alerts?status=sent&amp;since=…</c> returns the alerts sent after a time
/// (each alert has a stable id, so the app can show each one once).
/// </summary>
[Route("api/refill-alerts")]
[PermissionModule("tanks")]
public class RefillAlertsController : ApiControllerBase
{
    private RefillAlertService Alerts => HttpContext.RequestServices.GetRequiredService<RefillAlertService>();

    /// <param name="status">sent | withheld (both when empty)</param>
    /// <param name="openOnly">only episodes still open (tank still needs refilling and no refill request yet); default true</param>
    /// <param name="since">only alerts sent at or after this time (mobile polling)</param>
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] PageQuery q, [FromQuery] string? status, [FromQuery] long? buildingId,
        [FromQuery] DateTimeOffset? since, [FromQuery] bool openOnly = true, CancellationToken ct = default)
    {
        var query = Db.RefillAlerts.AsNoTracking().Where(a => Me.IsAdmin || Me.BranchIds.Count == 0 || a.BranchId == null || Me.BranchIds.Contains(a.BranchId.Value));
        if (openOnly) query = query.Where(a => a.ResolvedAt == null);
        if (!string.IsNullOrEmpty(status)) query = query.Where(a => a.Status == status);
        if (buildingId != null) query = query.Where(a => a.BuildingId == buildingId);
        if (since != null) query = query.Where(a => a.SentAt >= since);
        if (!string.IsNullOrWhiteSpace(q.Search))
            query = query.Where(a => a.Tank!.TankNo.Contains(q.Search) || Db.Buildings.Any(b => b.Id == a.BuildingId && (b.Code.Contains(q.Search) || (b.NameAr ?? "").Contains(q.Search) || (b.NameEn ?? "").Contains(q.Search))));
        var page = await query.OrderByDescending(a => a.SentAt ?? a.CheckedAt).ThenByDescending(a => a.Id)
            .Select(a => new { A = a, a.Tank!.TankNo, a.Tank.CapacityLitres }).ToPagedAsync(q, ct);
        var bIds = page.Items.Where(x => x.A.BuildingId != null).Select(x => x.A.BuildingId!.Value).Distinct().ToList();
        var buildings = await Db.Buildings.AsNoTracking().Where(b => bIds.Contains(b.Id)).Select(b => new { b.Id, b.Code, b.NameEn, b.NameAr }).ToDictionaryAsync(b => b.Id, ct);
        var items = page.Items.Select(x =>
        {
            var a = x.A;
            var b = a.BuildingId == null ? null : buildings.GetValueOrDefault(a.BuildingId.Value);
            return (object)new
            {
                a.Id, a.TankId, tankNo = x.TankNo, capacity = x.CapacityLitres, a.BuildingId, buildingCode = b?.Code, building = b == null ? null : Loc(b.NameEn, b.NameAr),
                a.Status, a.LevelLitres, a.LevelPct, a.NocValid, a.NocExpiry, a.IstifaValid, a.IstifaExpiry,
                a.Reason, reasonText = ReasonText(a.Reason), a.DetectedAt, a.CheckedAt, a.SentAt, a.ResolvedAt, a.Resolution, a.RefillRequestId,
            };
        }).ToList();
        return Ok(new PagedResult<object>(items, page.Total, page.Page, page.PageSize));
    }

    /// <summary>Counts for the Refilling Requests header: open alerts sent / withheld.</summary>
    [HttpGet("summary")]
    public async Task<IActionResult> Summary(CancellationToken ct = default)
    {
        var open = Db.RefillAlerts.AsNoTracking().Where(a => a.ResolvedAt == null && (Me.IsAdmin || Me.BranchIds.Count == 0 || a.BranchId == null || Me.BranchIds.Contains(a.BranchId.Value)));
        return Ok(new { sent = await open.CountAsync(a => a.Status == "sent", ct), withheld = await open.CountAsync(a => a.Status == "withheld", ct) });
    }

    /// <summary>NOC and Istifa of a building on a date (default today): valid, expiry, certificate no., problem.</summary>
    [HttpGet("documents")]
    public async Task<IActionResult> Documents([FromQuery] long buildingId, [FromQuery] DateOnly? date, CancellationToken ct = default)
    {
        var b = await Db.Buildings.AsNoTracking().FirstOrDefaultAsync(x => x.Id == buildingId, ct) ?? throw new NotFoundException("Building", buildingId);
        EnsureBranchAccess(b.BranchId);
        var d = (await Alerts.DocumentsAsync(new[] { buildingId }, date ?? Today, ct))[buildingId];
        return Ok(new { buildingId, date = date ?? Today, bothValid = d.BothValid, noc = d.Noc, istifa = d.Istifa, reason = d.Reason, reasonText = ReasonText(d.Reason) });
    }

    /// <summary>Runs the check now (otherwise every 15 minutes, after level readings and after NOC / Istifa changes).</summary>
    [HttpPost("check")]
    public async Task<IActionResult> Check([FromQuery] long? buildingId, CancellationToken ct = default)
    {
        var r = await Alerts.EvaluateAsync(null, buildingId == null ? null : new[] { buildingId.Value }, ct);
        return Ok(r);
    }

    /// <summary>"noc:expired,istifa:missing" → readable text in the request language.</summary>
    private string? ReasonText(string? reason) => ReasonText(reason, IsEnglish);

    internal static string? ReasonText(string? reason, bool isEnglish)
    {
        string Loc(string en, string ar) => isEnglish ? en : ar;
        if (string.IsNullOrWhiteSpace(reason)) return null;
        string Doc(string d) => d == RefillAlertService.CertNoc ? Loc("NOC", "شهادة عدم الممانعة") : Loc("Istifa", "الاستيفاء");
        string Problem(string p) => p switch
        {
            "missing" => Loc("missing", "غير موجودة"),
            "expired" => Loc("expired", "منتهية"),
            "not_yet_valid" => Loc("not valid yet", "لم تبدأ صلاحيتها بعد"),
            "pending" => Loc("not issued yet", "قيد الإصدار"),
            "no_expiry" => Loc("no expiry date", "بدون تاريخ انتهاء"),
            _ => p,
        };
        return string.Join(isEnglish ? "; " : " — ", reason.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(part =>
        {
            var kv = part.Split(':');
            return $"{Doc(kv[0])} {Problem(kv.Length > 1 ? kv[1] : "")}";
        }));
    }
}
