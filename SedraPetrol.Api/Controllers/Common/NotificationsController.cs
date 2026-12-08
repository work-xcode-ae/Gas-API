using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SedraPetrol.Api.Common;
using SedraPetrol.Api.Domain.Entities;
using SedraPetrol.Api.Security;
using SedraPetrol.Api.Services;

namespace SedraPetrol.Api.Controllers;

/// <summary>The signed-in user's own notifications (bell). Every user sees and reads only their own rows.</summary>
[Route("api/notifications")]
public class NotificationsController : ApiControllerBase
{
    private long MeId => Me.UserId ?? throw new AppException("Not signed in.", StatusCodes.Status401Unauthorized);

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] bool unreadOnly = false, [FromQuery] int take = 30, CancellationToken ct = default)
    {
        var q = Db.Notifications.AsNoTracking().Where(n => n.UserId == MeId);
        if (unreadOnly) q = q.Where(n => n.ReadAt == null);
        var items = await q.OrderByDescending(n => n.Id).Take(Math.Clamp(take, 1, 100))
            .Select(n => new { n.Id, n.EventCode, n.TitleAr, n.TitleEn, n.BodyAr, n.BodyEn, n.Link, n.EntityType, n.EntityId, n.CreatedAt, n.ReadAt }).ToListAsync(ct);
        var unread = await Db.Notifications.CountAsync(n => n.UserId == MeId && n.ReadAt == null, ct);
        return Ok(new { unread, items });
    }

    [HttpGet("unread-count")]
    public async Task<IActionResult> UnreadCount(CancellationToken ct) =>
        Ok(new { count = await Db.Notifications.CountAsync(n => n.UserId == MeId && n.ReadAt == null, ct) });

    [HttpPost("{id:long}/read")]
    public async Task<IActionResult> Read(long id)
    {
        var n = await Db.Notifications.FirstOrDefaultAsync(x => x.Id == id && x.UserId == MeId) ?? throw new NotFoundException("Notification", id);
        n.ReadAt ??= DateTimeOffset.UtcNow;
        await Db.SaveChangesAsync();
        return NoContent();
    }

    [HttpPost("read-all")]
    public async Task<IActionResult> ReadAll()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var n in await Db.Notifications.Where(x => x.UserId == MeId && x.ReadAt == null).ToListAsync()) n.ReadAt = now;
        await Db.SaveChangesAsync();
        return NoContent();
    }
}

/// <summary>Settings → Notifications: which roles receive each event.</summary>
[Route("api/notification-rules")]
[PermissionModule("settings")]
public class NotificationRulesController : ApiControllerBase
{
    public record RuleInput(List<long> RoleIds);

    [HttpGet]
    public async Task<IActionResult> List()
    {
        var rules = await Db.NotificationRules.AsNoTracking().ToListAsync();
        var roles = await Db.Roles.AsNoTracking().OrderBy(r => r.NameAr ?? r.NameEn).Select(r => new { r.Id, r.Code, name = r.NameAr ?? r.NameEn ?? r.Code, nameEn = r.NameEn ?? r.Code }).ToListAsync();
        return Ok(new
        {
            roles,
            events = NotificationEvents.All.Select(e => new
            {
                e.Code, e.NameAr, e.NameEn, e.DirectAr, e.DirectEn,
                roleIds = rules.Where(r => r.EventCode == e.Code).Select(r => r.RoleId).ToList(),
            }),
        });
    }

    [HttpPut("{eventCode}")]
    public async Task<IActionResult> Save(string eventCode, [FromBody] RuleInput input)
    {
        if (NotificationEvents.All.All(e => e.Code != eventCode)) throw new NotFoundException("Notification event", eventCode);
        var wanted = (input.RoleIds ?? new()).Distinct().ToHashSet();
        if (wanted.Count > 0 && await Db.Roles.CountAsync(r => wanted.Contains(r.Id)) != wanted.Count) throw new AppException("Unknown role.");
        var current = await Db.NotificationRules.Where(r => r.EventCode == eventCode).ToListAsync();
        foreach (var r in current.Where(r => !wanted.Contains(r.RoleId))) Db.NotificationRules.Remove(r);
        foreach (var id in wanted.Where(id => current.All(r => r.RoleId != id))) Db.NotificationRules.Add(new NotificationRule { EventCode = eventCode, RoleId = id });
        await Db.SaveChangesAsync();
        return NoContent();
    }
}
