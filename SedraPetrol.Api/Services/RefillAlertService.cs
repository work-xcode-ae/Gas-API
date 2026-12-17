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
/// M-03: the same check also creates the refill request of a low tank (is_auto). With both documents valid it is ready for the purchase
/// order; otherwise it is created on hold with the reason and released by the first check that finds both documents valid.
/// A request cancelled by a user is not created again until the tank's level has been back to normal; an automatic request nobody worked on
/// is cancelled when the level is back to normal.
/// </summary>
public class RefillAlertService
{
    /// <summary>Automatic requests fill the tank up to this level (LPG tanks are not filled completely).</summary>
    public const decimal FillTargetPercent = 80m;
    /// <summary>One check at a time: the job, readings and certificate changes must not create two requests for one tank.</summary>
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public const string CertNoc = "noc", CertIstifa = "istifa";

    private readonly AppDbContext _db;
    private readonly LookupService _lookups;
    private readonly TankLevelEstimator _estimator;
    private readonly NotificationService _notifier;
    private readonly ILogger<RefillAlertService> _log;
    private readonly NumberingService _numbers;
    private readonly ActivityLogger _activity;

    public RefillAlertService(AppDbContext db, LookupService lookups, TankLevelEstimator estimator, NotificationService notifier, ILogger<RefillAlertService> log, NumberingService numbers, ActivityLogger activity)
    {
        _numbers = numbers; _activity = activity;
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

    public record Result(int Checked, int Sent, int Withheld, int Resolved, int Created = 0, int Released = 0);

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
        await Gate.WaitAsync(ct);
        try { return await EvaluateCoreAsync(tankIds, buildingIds, ct); }
        finally { Gate.Release(); }
    }

    private async Task<Result> EvaluateCoreAsync(IReadOnlyCollection<long>? tankIds, IReadOnlyCollection<long>? buildingIds, CancellationToken ct)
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
        var stage0 = await _lookups.IdOrNullAsync(LookupTypes.RefillStage, "0");
        var openRequests = (await _db.RefillRequests.Where(r => eligibleIds.Contains(r.TankId) && r.StatusId != completed && r.StatusId != cancelled).ToListAsync(ct))
            .GroupBy(r => r.TankId).ToDictionary(g => g.Key, g => g.OrderByDescending(r => r.Id).First());
        // the request each open episode created earlier (it may have been cancelled or completed since)
        var linkedIds = open.Values.Where(a => a.RefillRequestId != null).Select(a => a.RefillRequestId!.Value).ToList();
        var linked = await _db.RefillRequests.AsNoTracking().Where(r => linkedIds.Contains(r.Id)).Select(r => new { r.Id, r.StatusId }).ToDictionaryAsync(r => r.Id, r => r.StatusId, ct);
        int created = 0, released = 0;

        var lowTanks = eligible.Where(t =>
        {
            var l = levels.GetValueOrDefault(t.Id);
            return l != null ? l.IsLow : (t.CurrentLevelLitres ?? 0) * 100 / t.CapacityLitres < TankRules.LowLevelPercent;
        }).ToList();
        var lowIds = lowTanks.Select(t => t.Id).ToHashSet();
        var docs = await DocumentsAsync(lowTanks.Select(t => t.BuildingId!.Value), today, ct);

        var toNotify = new List<RefillAlert>();
        foreach (var t in eligible)
        {
            open.TryGetValue(t.Id, out var a);
            if (!lowIds.Contains(t.Id))
            {
                if (a != null) { a.ResolvedAt = now; a.Resolution = "level_restored"; resolved++; }
                // an automatic request nobody worked on is no longer needed
                if (openRequests.TryGetValue(t.Id, out var idle) && idle.IsAuto && idle.CurrentStageId == stage0)
                    await SetStageAsync(idle, cancelled, "Cancelled automatically: the tank level is back to normal", t.BuildingId, ct);
                continue;
            }
            openRequests.TryGetValue(t.Id, out var req);
            if (req != null && (!req.IsAuto || req.CurrentStageId != stage0))
            {
                // the refill is already under way: the alert has done its job
                if (a != null) { a.ResolvedAt = now; a.Resolution = "refill_requested"; a.RefillRequestId = req.Id; resolved++; }
                continue;
            }
            if (req == null && a?.RefillRequestId != null && linked.GetValueOrDefault(a.RefillRequestId.Value) == completed)
            {
                // refilled but still low: close this episode, the next check opens a new one
                a.ResolvedAt = now; a.Resolution = "refill_requested"; resolved++;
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
            if (req == null && a.RefillRequestId == null)
            {
                req = await CreateRequestAsync(t.Id, t.TankNo, t.BranchId, t.BuildingId!.Value, t.CapacityLitres, lv, d, stage0, ct);
                a.RefillRequestId = req.Id; created++;
            }
            else if (req != null)
            {
                a.RefillRequestId ??= req.Id;
                if (req.OnHold != !d.BothValid || req.HoldReason != d.Reason)
                {
                    if (req.OnHold && d.BothValid) { released++; _activity.Log("refill_request", req.Id, "released", $"{req.RequestNo}: NOC and Istifa are valid — request released", t.BuildingId, t.BranchId); }
                    req.OnHold = !d.BothValid; req.HoldReason = d.Reason;
                }
            }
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
            var rIds = toNotify.Where(a => a.RefillRequestId != null).Select(a => a.RefillRequestId!.Value).ToList();
            var nos = await _db.RefillRequests.AsNoTracking().Where(r => rIds.Contains(r.Id) && r.StatusId != cancelled).ToDictionaryAsync(r => r.Id, r => r.RequestNo, ct);
            string No(RefillAlert a, string label) => a.RefillRequestId != null && nos.TryGetValue(a.RefillRequestId.Value, out var n) ? label + n : "";
            foreach (var a in toNotify)
            {
                var t = byId[a.TankId];
                names.TryGetValue(a.BuildingId!.Value, out var b);
                await _notifier.TryNotifyAsync(_log, NotificationEvents.TankLow,
                    new NotificationService.Content($"الخزان {t.TankNo} يحتاج إلى تعبئة", $"Tank {t.TankNo} needs refilling",
                        $"{b?.NameAr ?? b?.NameEn ?? b?.Code} — {a.LevelPct:0}%{No(a, " — طلب ")} — شهادة عدم الممانعة والاستيفاء ساريتان",
                        $"{b?.NameEn ?? b?.NameAr ?? b?.Code} — {a.LevelPct:0}%{No(a, " — request ")} — NOC and Istifa valid",
                        $"/buildings?open={a.BuildingId}&tab=tanks", "refill_alert", a.Id), t.BranchId);
            }
        }
        return new Result(eligible.Count, sent, withheld, resolved, created, released);
    }

    private async Task<RefillRequest> CreateRequestAsync(long tankId, string tankNo, long? branchId, long buildingId, decimal capacity, decimal level, BuildingDocs d, long? stage0, CancellationToken ct)
    {
        var r = new RefillRequest
        {
            BranchId = branchId ?? await _db.Buildings.Where(b => b.Id == buildingId).Select(b => b.BranchId).FirstAsync(ct),
            RequestNo = await _numbers.NextAsync(NumberPrefixes.Refill), TankId = tankId, RequestDate = DateOnly.FromDateTime(DateTime.Now),
            RequestedQtyLitres = Math.Max(1, Math.Floor(capacity * FillTargetPercent / 100 - Math.Max(0, level))), LevelAtRequestLitres = level,
            PriorityId = await _lookups.IdOrNullAsync(LookupTypes.Priority, "high"), CurrentStageId = stage0, StatusId = await _lookups.IdOrNullAsync(LookupTypes.RefillStatus, "requested"),
            RequestType = RefillRequestTypes.Building, IsAuto = true, OnHold = !d.BothValid, HoldReason = d.Reason,
        };
        _db.RefillRequests.Add(r);
        await _db.SaveChangesAsync(ct);
        _db.RefillStageHistories.Add(new RefillStageHistory
        {
            RefillRequestId = r.Id, ToStageId = stage0!.Value, ChangedAt = DateTimeOffset.UtcNow,
            Remarks = r.OnHold ? "Created automatically (low level) — on hold: NOC / Istifa not valid" : "Created automatically (low level)",
        });
        _activity.Log("refill_request", r.Id, "create", $"Refill {r.RequestNo} created automatically for tank {tankNo} ({r.RequestedQtyLitres:0.##} L){(r.OnHold ? " — on hold" : "")}", buildingId, r.BranchId);
        await _db.SaveChangesAsync(ct);
        return r;
    }

    private async Task SetStageAsync(RefillRequest r, long? statusId, string remarks, long? buildingId, CancellationToken ct)
    {
        r.StatusId = statusId; r.OnHold = false; r.HoldReason = null;
        _db.RefillStageHistories.Add(new RefillStageHistory { RefillRequestId = r.Id, FromStageId = r.CurrentStageId, ToStageId = r.CurrentStageId!.Value, ChangedAt = DateTimeOffset.UtcNow, Remarks = remarks });
        _activity.Log("refill_request", r.Id, "status_change", $"{r.RequestNo}: {remarks}", buildingId, r.BranchId);
        await _db.SaveChangesAsync(ct);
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
                if (r.Sent > 0 || r.Withheld > 0 || r.Created > 0) _log.LogInformation("Refill alerts: {Sent} sent, {Withheld} withheld, {Resolved} closed, {Created} requests created.", r.Sent, r.Withheld, r.Resolved, r.Created);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.LogWarning(ex, "Refill alert check failed (will retry).");
            }
            await Task.Delay(TimeSpan.FromMinutes(15), stoppingToken);
        }
    }
}
