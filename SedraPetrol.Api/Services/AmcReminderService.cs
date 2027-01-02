using Microsoft.EntityFrameworkCore;
using SedraPetrol.Api.Data;

namespace SedraPetrol.Api.Services;

/// <summary>
/// Reminds staff of maintenance (AMC) invoices they have to issue: <see cref="DaysBefore"/> days before the instalment date, on the date,
/// then every <see cref="RepeatDays"/> days until the invoice is issued or the instalment is cancelled, also when the contract has ended.
/// One notification per contract. The receivers are the roles of the event in Settings → Notifications.
/// </summary>
public class AmcReminderService
{
    public const int DaysBefore = 7;
    public const int RepeatDays = 3;

    private readonly AppDbContext _db;
    private readonly OwnerBillingService _billing;
    private readonly NotificationService _notifier;
    public AmcReminderService(AppDbContext db, OwnerBillingService billing, NotificationService notifier) { _db = db; _billing = billing; _notifier = notifier; }

    /// <summary>Is a reminder due today for an instalment dated <paramref name="due"/> last reminded on <paramref name="last"/>?</summary>
    public static bool IsDue(DateOnly due, DateOnly? last, DateOnly today)
    {
        if (due > today.AddDays(DaysBefore)) return false;
        if (last == null) return true;
        if (due > today) return false;                       // the early reminder was sent
        return last < due || last.Value.AddDays(RepeatDays) <= today;
    }

    /// <summary>Send the reminders due today. Returns the number of contracts reminded.</summary>
    public async Task<int> RunAsync(CancellationToken ct = default)
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        var limit = today.AddDays(DaysBefore);
        var cancelled = await _billing.CancelledAmcLineAsync();
        // the first invoice is issued by the system, so it is not announced before its date (after it, something stopped it: staff must look)
        var auto = (await _billing.AutoIssueLinesAsync()).Where(x => x.DueDate > today).Select(x => x.LineId).ToHashSet();
        var lines = (await _db.AmcPaymentSchedules.Include(s => s.Contract)
                .Where(s => s.InvoiceId == null && s.VendorBillId == null && (s.StatusId == null || s.StatusId != cancelled) && s.DueDate <= limit && !s.Contract!.IsDeleted)
                .ToListAsync(ct))
            .Where(s => !auto.Contains(s.Id)).ToList();
        var send = lines.Where(s => IsDue(s.DueDate, s.LastReminderOn, today)).Select(s => s.ContractId).ToHashSet();
        if (send.Count == 0) return 0;
        var bIds = lines.Where(s => send.Contains(s.ContractId)).Select(s => s.Contract!.BuildingId).Distinct().ToList();
        var names = await _db.Buildings.AsNoTracking().Where(b => bIds.Contains(b.Id)).Select(b => new { b.Id, b.NameAr, b.NameEn, b.Code }).ToDictionaryAsync(b => b.Id, ct);

        foreach (var g in lines.Where(s => send.Contains(s.ContractId)).GroupBy(s => s.ContractId))
        {
            var c = g.First().Contract!;
            var due = g.OrderBy(s => s.DueDate).ToList();
            var first = due[0].DueDate;
            names.TryGetValue(c.BuildingId ?? 0, out var b);
            var late = first < today;
            var whenAr = late ? $"متأخرة منذ {first:yyyy-MM-dd}" : first == today ? "مستحقة اليوم" : $"بتاريخ {first:yyyy-MM-dd}";
            var whenEn = late ? $"late since {first:yyyy-MM-dd}" : first == today ? "due today" : $"on {first:yyyy-MM-dd}";
            var sum = due.Sum(s => s.Amount);
            foreach (var s in due) s.LastReminderOn = today;
            // saved together with the notification rows
            await _notifier.NotifyAsync(NotificationEvents.AmcInvoiceDue, new NotificationService.Content(
                $"فاتورة صيانة بانتظار الإصدار — {c.ContractNo}", $"Maintenance invoice to issue — {c.ContractNo}",
                $"{b?.NameAr ?? b?.NameEn ?? b?.Code} — {(due.Count > 1 ? $"{due.Count} دفعات، الأولى " : "")}{whenAr} — {sum:#,0.##} د.إ قبل الضريبة",
                $"{b?.NameEn ?? b?.NameAr ?? b?.Code} — {(due.Count > 1 ? $"{due.Count} instalments, the first " : "")}{whenEn} — AED {sum:#,0.##} before VAT",
                $"/maintenance-contracts?open={c.Id}&tab=invoices", "amc_contract", c.Id), c.BranchId, null, ct);
        }
        await _db.SaveChangesAsync(ct);
        return send.Count;
    }
}
