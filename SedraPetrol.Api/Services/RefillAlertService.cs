using Microsoft.EntityFrameworkCore;
using SedraPetrol.Api.Data;
using SedraPetrol.Api.Domain.Entities;

namespace SedraPetrol.Api.Services;

/// <summary>
/// UAT R2-04.1 — refill alerts for Bin Sidra buildings.
/// A building tank that needs refilling (estimated level below <see cref="TankRules.LowLevelPercent"/>) raises a refill alert
/// (portal notification «tank.low» + the /api/refill-alerts feed read by the mobile app) only when the building's
/// NOC and Istifa (Civil Defense certificates of type noc / istifa) are BOTH valid on the alert date.
/// Otherwise the alert is withheld with the reason, and sent on a later check once both documents are valid.
/// Checked every 15 minutes (<see cref="RefillAlertJob"/>), after a level reading, after a Civil Defense certificate change,
/// and on demand. Villa host buildings, restaurants and gas stations are not gated (their tank.low notice is unchanged).
/// </summary>
public class RefillAlertService
{
    public const string CertNoc = "noc", CertIstifa = "istifa";

    private readonly AppDbContext _db;
    private readonly LookupService _lookups;
    private readonly TankLevelEstimator _estimator;
    private readonly NotificationService _notifier;
    private readonly ILogger<RefillAlertService> _log;

    public RefillAlertService(AppDbContext db, LookupService lookups, TankLevelEstimator estimator, NotificationService notifier, ILogger<RefillAlertService> log)
    {
        _db = db; _lookups = lookups; _estimator = estimator; _notifier = notifier; _log = log;
    }

    /// <summary>State of one document on a date. Problem: null when valid, else missing | expired | not_yet_valid | pending | no_expiry.</summary>
    public record DocStatus(bool Valid, DateOnly? Expiry, string? CertificateNo, string? Problem);

    public record BuildingDocs(DocStatus Noc, DocStatus Istifa)
    {
        public bool BothValid => Noc.Valid && Istifa.Valid;
        /// <summary>e.g. "noc:expired,istifa:missing" (portal shows it in the user's language).</summary>
        public string? Reason => BothValid ? null
            : string.Join(",", new[] { Noc.Valid ? null : $"noc:{Noc.Problem}", Istifa.Valid ? null : $"istifa:{Istifa.Problem}" }.Where(x => x != null));
    }

    public record Result(int Checked, int Sent, int Withheld, int Resolved);

    /// <summary>NOC and Istifa of each building on <paramref name="onDate"/>. Each one is checked on its own; any valid certificate of the type counts.</summary>
    public async Task<Dictionary<long, BuildingDocs>> DocumentsAsync(IEnumerable<long> buildingIds, DateOnly onDate, CancellationToken ct = default)
    {
        var ids = buildingIds.Distinct().ToList();
        var noc = await _lookups.IdOrNullAsync(LookupTypes.CdCertType, CertNoc);
        var istifa = await _lookups.IdOrNullAsync(LookupTypes.CdCertType, CertIstifa);
        var pending = await _lookups.IdOrNullAsync(LookupTypes.CdStatus, "pending");
        var expired = await _lookups.IdOrNullAsync(LookupTypes.CdStatus, "expired");
        var certs = ids.Count == 0 ? new() : await _db.CdCertificates.AsNoTracking()
            .Where(c => ids.Contains(c.BuildingId) && (c.CertTypeId == noc || c.CertTypeId == istifa))
            .Select(c => new { c.BuildingId, c.CertTypeId, c.CertificateNo, c.IssueDate, c.ExpiryDate, c.StatusId })
            .ToListAsync(ct);

        DocStatus Check(long buildingId, long? typeId)
        {
            var list = certs.Where(c => c.BuildingId == buildingId && c.CertTypeId == typeId && typeId != null).ToList();
            if (list.Count == 0) return new DocStatus(false, null, null, "missing");
            var valid = list.Where(c => c.StatusId != pending && c.StatusId != expired && c.ExpiryDate != null && c.ExpiryDate >= onDate && (c.IssueDate == null || c.IssueDate <= onDate))
                .OrderByDescending(c => c.ExpiryDate).FirstOrDefault();
            if (valid != null) return new DocStatus(true, valid.ExpiryDate, valid.CertificateNo, null);
            var latest = list.OrderByDescending(c => c.ExpiryDate ?? DateOnly.MinValue).First();
            if (list.All(c => c.StatusId == pending)) return new DocStatus(false, latest.ExpiryDate, latest.CertificateNo, "pending");
            if (list.Any(c => c.StatusId == expired || (c.StatusId != pending && c.ExpiryDate != null && c.ExpiryDate < onDate))) return new DocStatus(false, latest.ExpiryDate, latest.CertificateNo, "expired");
            if (list.Any(c => c.IssueDate > onDate)) return new DocStatus(false, latest.ExpiryDate, latest.CertificateNo, "not_yet_valid");
            return new DocStatus(false, null, latest.CertificateNo, "no_expiry");
        }

        return ids.ToDictionary(b => b, b => new BuildingDocs(Check(b, noc), Check(b, istifa)));
    }

    /// <summary>Building tanks that are gated by NOC + Istifa: active, with a capacity, in a building that is not a villa host.</summary>
    private async Task<IQueryable<Tank>> GatedTanksAsync()
    {
        var villa = await _lookups.IdOrNullAsync(LookupTypes.BuildingType, "villa");
        return _db.Tanks.Where(t => t.BuildingId != null && t.CapacityLitres > 0 && (villa == null || t.Building!.BuildingTypeId == null || t.Building.BuildingTypeId != villa));
    }

    /// <summary>True when the tank's low-level notice goes through the refill alert (so the plain tank.low notice must not be sent).</summary>
    public async Task<HashSet<long>> GatedTankIdsAsync(IEnumerable<long> tankIds, CancellationToken ct = default)
    {
        var ids = tankIds.ToList();
        return (await (await GatedTanksAsync()).Where(t => ids.Contains(t.Id)).Select(t => t.Id).ToListAsync(ct)).ToHashSet();
    }

    /// <summary>Checks the given tanks / buildings (all gated tanks when both are null), sends due alerts and closes finished episodes.</summary>
    public async Task<Result> EvaluateAsync(IReadOnlyCollection<long>? tankIds = null, IReadOnlyCollection<long>? buildingIds = null, CancellationToken ct = default)
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        var now = DateTimeOffset.UtcNow;
        var maintenance = await _lookups.IdOrNullAsync(LookupTypes.TankStatus, "maintenance");
        var outOfService = await _lookups.IdOrNullAsync(LookupTypes.TankStatus, "out_of_service");

        var q = await GatedTanksAsync();
        if (tankIds != null) q = q.Where(t => tankIds.Contains(t.Id));
        if (buildingIds != null) q = q.Where(t => buildingIds.Contains(t.BuildingId!.Value));
        var tanks = await q.Select(t => new { t.Id, t.TankNo, t.BuildingId, t.BranchId, t.CapacityLitres, t.CurrentLevelLitres, t.IsActive, t.StatusId }).ToListAsync(ct);
        var eligible = tanks.Where(t => t.IsActive && t.StatusId != maintenance && t.StatusId != outOfService).ToList();
        var scopeIds = tanks.Select(t => t.Id).ToList();

        var openQ = _db.RefillAlerts.Where(a => a.ResolvedAt == null);
        if (tankIds != null || buildingIds != null) openQ = openQ.Where(a => scopeIds.Contains(a.TankId));
        var open = (await openQ.ToListAsync(ct)).GroupBy(a => a.TankId).ToDictionary(g => g.Key, g => g.OrderByDescending(a => a.Id).First());

        int sent = 0, withheld = 0, resolved = 0;
        // tanks that are no longer eligible (inactive, under maintenance, removed): close their episode
        var eligibleIds = eligible.Select(t => t.Id).ToHashSet();
        foreach (var a in open.Values.Where(a => !eligibleIds.Contains(a.TankId)))
        {
            a.ResolvedAt = now; a.Resolution = "tank_inactive"; resolved++;
        }

        var levels = await _estimator.ForTanksAsync(eligibleIds, ct);
        var completed = await _lookups.IdOrNullAsync(LookupTypes.RefillStatus, "completed");
        var cancelled = await _lookups.IdOrNullAsync(LookupTypes.RefillStatus, "cancelled");
        var openRequests = await _db.RefillRequests.AsNoTracking()
            .Where(r => eligibleIds.Contains(r.TankId) && r.StatusId != completed && r.StatusId != cancelled)
            .GroupBy(r => r.TankId).Select(g => new { TankId = g.Key, Id = g.Max(r => r.Id) }).ToDictionaryAsync(x => x.TankId, x => x.Id, ct);

        var lowTanks = eligible.Where(t =>
        {
            var l = levels.GetValueOrDefault(t.Id);
            return l != null ? l.IsLow : (t.CurrentLevelLitres ?? 0) * 100 / t.CapacityLitres < TankRules.LowLevelPercent;
        }).ToList();
        var lowIds = lowTanks.Select(t => t.Id).ToHashSet();
        var docs = await DocumentsAsync(lowTanks.Where(t => !openRequests.ContainsKey(t.Id)).Select(t => t.BuildingId!.Value), today, ct);

        var toNotify = new List<RefillAlert>();
        foreach (var t in eligible)
        {
            open.TryGetValue(t.Id, out var a);
            if (!lowIds.Contains(t.Id))
            {
                if (a != null) { a.ResolvedAt = now; a.Resolution = "level_restored"; resolved++; }
                continue;
            }
            if (openRequests.TryGetValue(t.Id, out var reqId))
            {
                // the refill is already under way: the alert has done its job
                if (a != null) { a.ResolvedAt = now; a.Resolution = "refill_requested"; a.RefillRequestId = reqId; resolved++; }
                continue;
            }
            var d = docs[t.BuildingId!.Value];
            if (a == null)
            {
                a = new RefillAlert { TankId = t.Id, BuildingId = t.BuildingId, BranchId = t.BranchId, DetectedAt = now, Status = "withheld" };
                _db.RefillAlerts.Add(a);
            }
            var lv = levels.GetValueOrDefault(t.Id)?.Now ?? t.CurrentLevelLitres ?? 0;
            a.LevelLitres = lv;
            a.LevelPct = Math.Round(lv * 100 / t.CapacityLitres, 2);
            a.NocValid = d.Noc.Valid; a.NocExpiry = d.Noc.Expiry;
            a.IstifaValid = d.Istifa.Valid; a.IstifaExpiry = d.Istifa.Expiry;
            a.CheckedAt = now;
            if (a.Status == "sent") continue;   // already alerted in this episode (a document expiring later does not take it back)
            if (d.BothValid)
            {
                a.Status = "sent"; a.SentAt = now; a.Reason = null;
                toNotify.Add(a); sent++;
            }
            else { a.Reason = d.Reason; withheld++; }
        }
        await _db.SaveChangesAsync(ct);

        if (toNotify.Count > 0)
        {
            var byId = eligible.ToDictionary(t => t.Id);
            var bIds = toNotify.Select(a => a.BuildingId!.Value).Distinct().ToList();
            var names = await _db.Buildings.AsNoTracking().Where(b => bIds.Contains(b.Id))
                .Select(b => new { b.Id, b.NameAr, b.NameEn, b.Code }).ToDictionaryAsync(b => b.Id, ct);
            foreach (var a in toNotify)
            {
                var t = byId[a.TankId];
                names.TryGetValue(a.BuildingId!.Value, out var b);
                await _notifier.TryNotifyAsync(_log, NotificationEvents.TankLow,
                    new NotificationService.Content($"الخزان {t.TankNo} يحتاج إلى تعبئة", $"Tank {t.TankNo} needs refilling",
                        $"{b?.NameAr ?? b?.NameEn ?? b?.Code} — {a.LevelPct:0}% — شهادة عدم الممانعة والاستيفاء ساريتان",
                        $"{b?.NameEn ?? b?.NameAr ?? b?.Code} — {a.LevelPct:0}% — NOC and Istifa valid",
                        $"/buildings?open={a.BuildingId}&tab=tanks", "refill_alert", a.Id), t.BranchId);
            }
        }
        return new Result(eligible.Count, sent, withheld, resolved);
    }

    /// <summary>Never let an alert check break the action that triggered it (level reading, certificate change …).</summary>
    public async Task TryEvaluateAsync(IReadOnlyCollection<long>? tankIds = null, IReadOnlyCollection<long>? buildingIds = null)
    {
        try { await EvaluateAsync(tankIds, buildingIds); }
        catch (Exception ex) { _log.LogWarning(ex, "Refill alert check failed"); }
    }
}

/// <summary>Runs the refill alert check every 15 minutes («monitor tank levels continuously»).</summary>
public class RefillAlertJob : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<RefillAlertJob> _log;
    public RefillAlertJob(IServiceScopeFactory scopes, ILogger<RefillAlertJob> log) { _scopes = scopes; _log = log; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(60), stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopes.CreateScope();
                var r = await scope.ServiceProvider.GetRequiredService<RefillAlertService>().EvaluateAsync(ct: stoppingToken);
                if (r.Sent > 0 || r.Withheld > 0) _log.LogInformation("Refill alerts: {Sent} sent, {Withheld} withheld, {Resolved} closed.", r.Sent, r.Withheld, r.Resolved);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.LogWarning(ex, "Refill alert check failed (will retry).");
            }
            await Task.Delay(TimeSpan.FromMinutes(15), stoppingToken);
        }
    }
}
