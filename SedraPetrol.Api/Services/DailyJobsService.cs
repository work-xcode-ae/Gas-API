using Microsoft.EntityFrameworkCore;
using SedraPetrol.Api.Data;
using SedraPetrol.Api.Domain.Entities;

namespace SedraPetrol.Api.Services;

/// <summary>
/// Background housekeeping every few hours: overdue invoices, expired / auto-renewed contracts,
/// expired AMC contracts and Civil Defense certificates, and low tank status.
/// </summary>
public class DailyJobsService : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<DailyJobsService> _log;

    public DailyJobsService(IServiceScopeFactory scopes, ILogger<DailyJobsService> log)
    {
        _scopes = scopes; _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopes.CreateScope();
                await RunOnceAsync(scope.ServiceProvider, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.LogWarning(ex, "Daily jobs failed (will retry).");
            }
            await Task.Delay(TimeSpan.FromHours(6), stoppingToken);
        }
    }

    public static async Task RunOnceAsync(IServiceProvider sp, CancellationToken ct = default)
    {
        var db = sp.GetRequiredService<AppDbContext>();
        if (!await db.Database.CanConnectAsync(ct)) return;
        var lookups = sp.GetRequiredService<LookupService>();
        var today = DateOnly.FromDateTime(DateTime.Today);

        // 1. Overdue invoices
        var overdue = await lookups.IdOrNullAsync(LookupTypes.InvoiceStatus, "overdue");
        var pending = await lookups.IdOrNullAsync(LookupTypes.InvoiceStatus, "pending");
        var partial = await lookups.IdOrNullAsync(LookupTypes.InvoiceStatus, "partial");
        if (overdue != null)
            await db.Invoices.Where(i => i.DueDate < today && (i.StatusId == pending || i.StatusId == partial))
                .ExecuteUpdateAsync(s => s.SetProperty(i => i.StatusId, overdue).SetProperty(i => i.UpdatedAt, DateTimeOffset.UtcNow), ct);

        // 2. Supply contracts: auto-renew or expire. A contract without an end date never expires: it stays active until it is terminated.
        var active = await lookups.IdOrNullAsync(LookupTypes.ContractStatus, "active");
        var expired = await lookups.IdOrNullAsync(LookupTypes.ContractStatus, "expired");
        var ending = await db.SupplyContracts.Where(c => c.StatusId == active && c.EndDate != null && c.EndDate < today).ToListAsync(ct);
        foreach (var c in ending)
        {
            // «renews automatically» without a period renews yearly (12 months is also what the contract screen shows)
            if (c.AutoRenew)
                while (c.EndDate < today) c.EndDate = c.EndDate!.Value.AddMonths(c.RenewalPeriodMonths is > 0 ? c.RenewalPeriodMonths.Value : ContractService.DefaultRenewalMonths);
            else { c.StatusId = expired; c.IsActive = false; }
        }

        // 3. AMC contracts
        var amcActive = await lookups.IdOrNullAsync(LookupTypes.AmcStatus, "active");
        var amcExpired = await lookups.IdOrNullAsync(LookupTypes.AmcStatus, "expired");
        foreach (var a in await db.AmcContracts.Where(a => a.StatusId == amcActive && a.EndDate < today).ToListAsync(ct))
            a.StatusId = amcExpired;
        // a contract signed for a later start becomes active on its start date
        var amcPending = await lookups.IdOrNullAsync(LookupTypes.AmcStatus, "pending");
        foreach (var a in await db.AmcContracts.Where(a => a.StatusId == amcPending && a.IsActive && a.StartDate <= today && a.EndDate >= today).ToListAsync(ct))
            a.StatusId = amcActive;

        // 4. Civil Defense certificates
        var cdValid = await lookups.IdOrNullAsync(LookupTypes.CdStatus, "valid");
        var cdExpired = await lookups.IdOrNullAsync(LookupTypes.CdStatus, "expired");
        foreach (var cert in await db.CdCertificates.Where(c => c.StatusId == cdValid && c.ExpiryDate < today).ToListAsync(ct))
            cert.StatusId = cdExpired;

        // 5. Tank status from level
        var ok = await lookups.IdOrNullAsync(LookupTypes.TankStatus, "ok");
        var low = await lookups.IdOrNullAsync(LookupTypes.TankStatus, "low");
        var statusTanks = await db.Tanks.Where(t => (t.StatusId == ok || t.StatusId == low) && t.CapacityLitres > 0).ToListAsync(ct);
        // judged on the gas in the tank now (last measurement − meter usage since); the measured level itself is not changed
        var est = await new TankLevelEstimator(db).ForTanksAsync(statusTanks.Select(t => t.Id), ct);
        var turnedLow = new List<Tank>();
        foreach (var t in statusTanks)
        {
            var isLow = est.TryGetValue(t.Id, out var l) ? l.IsLow : (t.CurrentLevelLitres ?? 0) / t.CapacityLitres * 100 < TankRules.LowLevelPercent;
            if (isLow && t.StatusId != low) turnedLow.Add(t);
            t.StatusId = isLow ? low : ok;
        }
        await db.SaveChangesAsync(ct);

        // UAT-16: a tank that just became low notifies the roles of «tank.low» (once, on the change).
        // UAT R2-04.1: Bin Sidra building tanks are alerted by RefillAlertService instead, only while NOC + Istifa are valid.
        if (turnedLow.Count > 0)
        {
            var gated = await sp.GetRequiredService<RefillAlertService>().GatedTankIdsAsync(turnedLow.Select(t => t.Id), ct);
            turnedLow.RemoveAll(t => gated.Contains(t.Id));
        }
        if (turnedLow.Count > 0)
        {
            var notifier = sp.GetRequiredService<NotificationService>();
            var log = sp.GetRequiredService<ILogger<DailyJobsService>>();
            var bIds = turnedLow.Where(t => t.BuildingId != null).Select(t => t.BuildingId!.Value).Distinct().ToList();
            var names = await db.Buildings.AsNoTracking().Where(b => bIds.Contains(b.Id))
                .Select(b => new { b.Id, b.NameAr, b.NameEn, b.Code }).ToDictionaryAsync(b => b.Id, ct);
            foreach (var t in turnedLow)
            {
                names.TryGetValue(t.BuildingId ?? 0, out var b);
                var pct = est.TryGetValue(t.Id, out var lv) && t.CapacityLitres > 0 ? lv.Now / t.CapacityLitres * 100 : (t.CurrentLevelLitres ?? 0) / t.CapacityLitres * 100;
                await notifier.TryNotifyAsync(log, NotificationEvents.TankLow,
                    new NotificationService.Content($"مستوى الخزان {t.TankNo} منخفض", $"Tank {t.TankNo} is low",
                        $"{b?.NameAr ?? b?.NameEn ?? b?.Code} — {pct:0}%", $"{b?.NameEn ?? b?.NameAr ?? b?.Code} — {pct:0}%",
                        $"/buildings?open={t.BuildingId}&tab=tanks", "tank", t.Id), t.BranchId);
            }
        }

        // 6. Owner billing: only the first instalment of an AMC contract is invoiced automatically; staff are reminded of the others
        try
        {
            var n = await sp.GetRequiredService<OwnerBillingService>().IssueFirstAmcAsync(null, sp.GetRequiredService<ILogger<DailyJobsService>>());
            if (n > 0) sp.GetRequiredService<ILogger<DailyJobsService>>().LogInformation("Daily jobs: {Count} first AMC invoices issued.", n);
            // AMC revenue earned up to today: deferred revenue → maintenance revenue, month by month
            var rec = await sp.GetRequiredService<AmcRevenueService>().RecognizeAsync();
            if (rec.Entries > 0) sp.GetRequiredService<ILogger<DailyJobsService>>().LogInformation("Daily jobs: AMC revenue recognised {Amount} in {Entries} entries.", rec.Amount, rec.Entries);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            sp.GetRequiredService<ILogger<DailyJobsService>>().LogWarning(ex, "AMC auto-invoicing failed (will retry).");
        }

        // 7. Reminders: maintenance invoices that staff have to issue
        try
        {
            var n = await sp.GetRequiredService<AmcReminderService>().RunAsync(ct);
            if (n > 0) sp.GetRequiredService<ILogger<DailyJobsService>>().LogInformation("Daily jobs: {Count} maintenance invoice reminders sent.", n);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            sp.GetRequiredService<ILogger<DailyJobsService>>().LogWarning(ex, "Maintenance invoice reminders failed (will retry).");
        }
    }
}

public static class TankRules
{
    /// <summary>Below this percentage a tank is flagged "low" and shows in refill alerts.</summary>
    public const decimal LowLevelPercent = 25m;
}
