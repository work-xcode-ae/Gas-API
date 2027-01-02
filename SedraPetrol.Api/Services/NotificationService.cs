using Microsoft.EntityFrameworkCore;
using SedraPetrol.Api.Common;
using SedraPetrol.Api.Data;
using SedraPetrol.Api.Domain.Entities;

namespace SedraPetrol.Api.Services;

/// <summary>The events that can notify users. Settings → Notifications chooses the roles of each one.</summary>
public static class NotificationEvents
{
    public record Def(string Code, string NameAr, string NameEn, string? DirectAr, string? DirectEn);

    public const string SrCreated = "service_request.created";
    public const string SrAssigned = "service_request.assigned";
    public const string SrCompleted = "service_request.completed";
    public const string RefillRequested = "refill.requested";
    public const string RefillAwaitingApproval = "refill.awaiting_approval";
    public const string TankLow = "tank.low";
    public const string AmcInvoiceDue = "amc.invoice_due";

    public static readonly Def[] All =
    {
        new(SrCreated, "طلب خدمة جديد", "New service request", null, null),
        new(SrAssigned, "إسناد طلب خدمة", "Service request assigned", "الفني المُسند إليه الطلب يُبلَّغ دائماً", "The assigned technician is always notified"),
        new(SrCompleted, "إنجاز طلب خدمة", "Service request completed", "منشئ الطلب يُبلَّغ دائماً", "The user who created the request is always notified"),
        new(RefillRequested, "طلب تعبئة خزان", "Tank refill requested", null, null),
        new(RefillAwaitingApproval, "تعبئة بانتظار اعتماد الإدارة", "Refill awaiting management approval", null, null),
        new(TankLow, "خزان منخفض المستوى", "Tank level low", null, null),
        new(AmcInvoiceDue, "فاتورة صيانة بانتظار الإصدار", "Maintenance invoice to issue", null, null),
    };
}

/// <summary>Creates notification rows: the direct recipients plus every active user of the event's roles (with access to the branch).</summary>
public class NotificationService
{
    private readonly AppDbContext _db;
    private readonly ICurrentUser _me;
    public NotificationService(AppDbContext db, ICurrentUser me) { _db = db; _me = me; }

    public record Content(string TitleAr, string TitleEn, string? BodyAr, string? BodyEn, string? Link, string? EntityType, long? EntityId);

    /// <param name="direct">Users notified whatever the rules say (the assignee …). The user who did the action is never notified.</param>
    public async Task NotifyAsync(string eventCode, Content c, long? branchId, IEnumerable<long?>? direct = null, CancellationToken ct = default)
    {
        var roleIds = await _db.NotificationRules.AsNoTracking().Where(r => r.EventCode == eventCode).Select(r => r.RoleId).ToListAsync(ct);
        var users = new HashSet<long>(direct?.Where(x => x != null).Select(x => x!.Value) ?? Enumerable.Empty<long>());
        if (roleIds.Count > 0)
        {
            var q = _db.UserRoles.AsNoTracking().Where(ur => roleIds.Contains(ur.RoleId) && ur.User!.IsActive);
            if (branchId != null)
                q = q.Where(ur => ur.User!.BranchId == branchId
                               || _db.UserBranches.Any(b => b.UserId == ur.UserId && b.BranchId == branchId)
                               || (ur.User!.BranchId == null && !_db.UserBranches.Any(b => b.UserId == ur.UserId)));
            foreach (var id in await q.Select(ur => ur.UserId).Distinct().ToListAsync(ct)) users.Add(id);
        }
        if (_me.UserId is long self) users.Remove(self);
        if (users.Count == 0) return;
        foreach (var u in users)
            _db.Notifications.Add(new Notification
            {
                UserId = u, EventCode = eventCode, TitleAr = Cut(c.TitleAr, 200), TitleEn = Cut(c.TitleEn, 200), BodyAr = Cut(c.BodyAr, 500), BodyEn = Cut(c.BodyEn, 500),
                Link = c.Link, EntityType = c.EntityType, EntityId = c.EntityId, BranchId = branchId,
            });
        await _db.SaveChangesAsync(ct);
    }

    /// <summary>Never let a notification failure break the business action that triggered it.</summary>
    public async Task TryNotifyAsync(ILogger log, string eventCode, Content c, long? branchId, IEnumerable<long?>? direct = null)
    {
        try { await NotifyAsync(eventCode, c, branchId, direct); }
        catch (Exception ex) { log.LogWarning(ex, "Notification {Event} failed", eventCode); }
    }

    private static string? Cut(string? s, int n) => s == null ? null : s.Length > n ? s[..n] : s;
}
