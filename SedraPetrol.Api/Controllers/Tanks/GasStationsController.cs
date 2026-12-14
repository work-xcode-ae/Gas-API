using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SedraPetrol.Api.Common;
using SedraPetrol.Api.Domain.Entities;
using SedraPetrol.Api.Security;
using SedraPetrol.Api.Services;

namespace SedraPetrol.Api.Controllers;

/// <summary>
/// UAT R2-04.3: gas stations and their tanks (refilled through supplier refill requests).
/// Station tanks are asset_tank rows with building_id NULL linked through gas_station_tank, so no building
/// figure (tank list, insights, refill tab) ever includes them. Level readings and edits use /api/tanks/{id}.
/// </summary>
[Route("api/gas-stations")]
[PermissionModule("tanks")]
public class GasStationsController : ApiControllerBase
{
    public record StationInput(string? NameAr, string? NameEn, long? BranchId, long? CityId, string? Address, string? ContactName, string? ContactPhone,
        string? Notes, bool IsActive = true);

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] PageQuery q, [FromQuery] bool activeOnly = false, CancellationToken ct = default)
    {
        var query = Db.GasStations.AsNoTracking().Where(s => Me.IsAdmin || Me.BranchIds.Count == 0 || Me.BranchIds.Contains(s.BranchId));
        if (activeOnly) query = query.Where(s => s.IsActive);
        if (!string.IsNullOrWhiteSpace(q.Search))
            query = query.Where(s => s.Code.Contains(q.Search) || (s.NameAr ?? "").Contains(q.Search) || (s.NameEn ?? "").Contains(q.Search) || (s.Address ?? "").Contains(q.Search));
        var page = await query.OrderBy(s => s.Code).ToPagedAsync(q, ct);
        var ids = page.Items.Select(s => s.Id).ToList();
        var links = await Db.GasStationTanks.AsNoTracking().Where(l => ids.Contains(l.GasStationId))
            .Select(l => new { l.GasStationId, l.TankId, l.Tank!.CapacityLitres, l.Tank.IsActive }).ToListAsync(ct);
        var levels = await HttpContext.RequestServices.GetRequiredService<TankLevelEstimator>().ForTanksAsync(links.Select(l => l.TankId), ct);
        var cities = await CityNames(page.Items.Select(s => s.CityId));
        var items = page.Items.Select(s =>
        {
            var tanks = links.Where(l => l.GasStationId == s.Id && l.IsActive).ToList();
            var cap = tanks.Sum(t => t.CapacityLitres);
            var now = tanks.Sum(t => levels.GetValueOrDefault(t.TankId)?.Now ?? 0);
            return (object)new
            {
                s.Id, s.Code, name = Loc(s.NameEn, s.NameAr), s.NameAr, s.NameEn, s.BranchId, s.CityId, city = s.CityId == null ? null : cities.GetValueOrDefault(s.CityId.Value),
                s.Address, s.ContactName, s.ContactPhone, s.Notes, s.IsActive,
                tanks = tanks.Count, capacity = cap, level = now, levelPct = cap > 0 ? Math.Round(now / cap * 100, 1) : 0,
                lowTanks = tanks.Count(t => levels.GetValueOrDefault(t.TankId)?.IsLow == true),
            };
        }).ToList();
        return Ok(new PagedResult<object>(items, page.Total, page.Page, page.PageSize));
    }

    /// <summary>Stations with their active tanks, for the supplier refill request form.</summary>
    [HttpGet("options")]
    public async Task<IActionResult> Options(CancellationToken ct = default)
    {
        await LoadLookups();
        var stations = await Db.GasStations.AsNoTracking().Where(s => s.IsActive && (Me.IsAdmin || Me.BranchIds.Count == 0 || Me.BranchIds.Contains(s.BranchId)))
            .OrderBy(s => s.Code).ToListAsync(ct);
        var ids = stations.Select(s => s.Id).ToList();
        var tanks = await Db.GasStationTanks.AsNoTracking().Where(l => ids.Contains(l.GasStationId) && l.Tank!.IsActive)
            .Select(l => new { l.GasStationId, Tank = l.Tank!, l.Tank.GasType }).ToListAsync(ct);
        var levels = await HttpContext.RequestServices.GetRequiredService<TankLevelEstimator>().ForTanksAsync(tanks.Select(t => t.Tank.Id), ct);
        return Ok(stations.Select(s => new
        {
            s.Id, s.Code, name = Loc(s.NameEn, s.NameAr),
            tanks = tanks.Where(t => t.GasStationId == s.Id).OrderBy(t => t.Tank.TankNo).Select(t =>
            {
                t.Tank.GasType = t.GasType;
                return TanksController.ToDto(t.Tank, Code, Label, Loc, levels.GetValueOrDefault(t.Tank.Id));
            }).ToList(),
        }));
    }

    [HttpGet("{id:long}")]
    public async Task<IActionResult> Get(long id, CancellationToken ct = default)
    {
        await LoadLookups();
        var s = await Db.GasStations.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("GasStation", id);
        EnsureBranchAccess(s.BranchId);
        var tanks = await Db.GasStationTanks.AsNoTracking().Where(l => l.GasStationId == id)
            .Select(l => new { Tank = l.Tank!, l.Tank.GasType }).ToListAsync(ct);
        var levels = await HttpContext.RequestServices.GetRequiredService<TankLevelEstimator>().ForTanksAsync(tanks.Select(t => t.Tank.Id), ct);
        var tankIds = tanks.Select(t => t.Tank.Id).ToList();
        var completed = await Lookups.IdOrNullAsync(LookupTypes.RefillStatus, "completed");
        var cancelled = await Lookups.IdOrNullAsync(LookupTypes.RefillStatus, "cancelled");
        var openReq = await Db.RefillRequests.AsNoTracking().Where(r => tankIds.Contains(r.TankId) && r.StatusId != completed && r.StatusId != cancelled)
            .Select(r => new { r.TankId, r.Id, r.RequestNo }).ToListAsync(ct);
        var city = s.CityId == null ? null : (await CityNames(new[] { s.CityId })).GetValueOrDefault(s.CityId.Value);
        return Ok(new
        {
            s.Id, s.Code, name = Loc(s.NameEn, s.NameAr), s.NameAr, s.NameEn, s.BranchId, s.CityId, city, s.Address, s.ContactName, s.ContactPhone, s.Notes, s.IsActive,
            tanks = tanks.OrderBy(t => t.Tank.TankNo).Select(t =>
            {
                t.Tank.GasType = t.GasType;
                var req = openReq.FirstOrDefault(r => r.TankId == t.Tank.Id);
                return new { tank = TanksController.ToDto(t.Tank, Code, Label, Loc, levels.GetValueOrDefault(t.Tank.Id)), openRequestId = req?.Id, openRequest = req?.RequestNo };
            }).ToList(),
        });
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] StationInput input)
    {
        Validate(input);
        var s = new GasStation { BranchId = RequireBranch(input.BranchId), Code = await Numbers.NextAsync(NumberPrefixes.GasStation, yearly: false, padding: 3) };
        Apply(s, input);
        Db.GasStations.Add(s);
        await Db.SaveChangesAsync();
        Activity.Log("gas_station", s.Id, "create", $"Gas station {s.Code} added", null, s.BranchId);
        await Db.SaveChangesAsync();
        return CreatedAtAction(nameof(Get), new { id = s.Id }, new { s.Id, s.Code });
    }

    [HttpPut("{id:long}")]
    public async Task<IActionResult> Update(long id, [FromBody] StationInput input)
    {
        var s = await Db.GasStations.FirstOrDefaultAsync(x => x.Id == id) ?? throw new NotFoundException("GasStation", id);
        EnsureBranchAccess(s.BranchId);
        Validate(input);
        Apply(s, input);
        if (input.BranchId != null && input.BranchId != s.BranchId) { EnsureBranchAccess(input.BranchId); s.BranchId = input.BranchId.Value; }
        Activity.Log("gas_station", s.Id, "update", $"Gas station {s.Code} updated", null, s.BranchId);
        await Db.SaveChangesAsync();
        return NoContent();
    }

    /// <summary>Removes a station that never had a refill request (otherwise deactivate it).</summary>
    [HttpDelete("{id:long}")]
    public async Task<IActionResult> Delete(long id)
    {
        var s = await Db.GasStations.FirstOrDefaultAsync(x => x.Id == id) ?? throw new NotFoundException("GasStation", id);
        EnsureBranchAccess(s.BranchId);
        var links = await Db.GasStationTanks.Where(l => l.GasStationId == id).ToListAsync();
        var tankIds = links.Select(l => l.TankId).ToList();
        if (await Db.RefillRequests.AnyAsync(r => tankIds.Contains(r.TankId)))
            throw new BusinessRuleException("The station has refill requests. Deactivate it instead.");
        foreach (var l in links) Db.GasStationTanks.Remove(l);
        foreach (var t in await Db.Tanks.Where(t => tankIds.Contains(t.Id)).ToListAsync()) Db.Tanks.Remove(t);
        Db.GasStations.Remove(s);
        Activity.Log("gas_station", s.Id, "delete", $"Gas station {s.Code} deleted", null, s.BranchId);
        await Db.SaveChangesAsync();
        return NoContent();
    }

    // ------------------------------------------------------------------ tanks of a station

    /// <summary>
    /// Adds a station tank: asset_tank with building_id NULL, code TK-GS-001-T1, plus its initial level reading.
    /// Edit it, record readings or set its status through /api/tanks/{tankId}.
    /// </summary>
    [HttpPost("{id:long}/tanks")]
    public async Task<IActionResult> AddTank(long id, [FromBody] BuildingsController.TankInput i)
    {
        var s = await Db.GasStations.FirstOrDefaultAsync(x => x.Id == id) ?? throw new NotFoundException("GasStation", id);
        EnsureBranchAccess(s.BranchId);
        if (i.CapacityLitres <= 0) throw new AppException("Tank capacity must be greater than zero.");
        if ((i.CurrentLevelLitres ?? 0) < 0 || (i.CurrentLevelLitres ?? 0) > i.CapacityLitres) throw new AppException("Tank level must be between 0 and the capacity.");
        var existing = await Db.GasStationTanks.Where(l => l.GasStationId == id).Select(l => l.Tank!.TankNo).ToListAsync();
        var tankNo = string.IsNullOrWhiteSpace(i.TankNo) ? $"T{existing.Count + 1}" : i.TankNo.Trim();
        if (existing.Contains(tankNo)) throw new BusinessRuleException($"Tank {tankNo} already exists at {s.Code}.");
        var level = i.CurrentLevelLitres;
        var t = new Tank
        {
            BranchId = s.BranchId, BuildingId = null, TankNo = tankNo, AssetCode = $"TK-{s.Code}-{tankNo}",
            GasTypeId = await TanksController.ResolveGasType(Db, i.GasTypeId, i.GasType ?? "LPG") ?? throw new AppException("Gas type is required."),
            CapacityLitres = i.CapacityLitres, CurrentLevelLitres = level ?? 0, SerialNo = i.SerialNo, Manufacturer = i.Manufacturer,
            InstallDate = i.InstallDate, LastInspectionDate = i.LastInspectionDate, NextInspectionDate = i.NextInspectionDate, IsActive = true,
            StatusId = await Lookups.ResolveAsync(LookupTypes.TankStatus, null, i.Status ?? ((level ?? 0) * 100 / i.CapacityLitres < TankRules.LowLevelPercent ? "low" : "ok"), field: "status"),
            NameEn = $"Gas tank {tankNo} — {s.Code}", NameAr = $"خزان غاز {tankNo} — {s.Code}",
        };
        await using var tx = await Db.Database.BeginTransactionAsync();
        Db.Tanks.Add(t);
        await Db.SaveChangesAsync();
        Db.GasStationTanks.Add(new GasStationTank { GasStationId = s.Id, TankId = t.Id });
        if (level != null)
            Db.TankLevelHistories.Add(new TankLevelHistory { TankId = t.Id, EventDate = DateTimeOffset.UtcNow, LevelLitres = level.Value, Notes = "Initial level",
                EventTypeId = await Lookups.IdOrNullAsync(LookupTypes.TankEventType, "manual_reading") });
        Activity.Log("gas_station", s.Id, "update", $"{s.Code}: tank {tankNo} added", null, s.BranchId);
        await Db.SaveChangesAsync();
        await tx.CommitAsync();
        return Ok(new { t.Id, t.TankNo });
    }

    /// <summary>Removes a station tank that never had a refill request (otherwise set it out of service).</summary>
    [HttpDelete("{id:long}/tanks/{tankId:long}")]
    public async Task<IActionResult> RemoveTank(long id, long tankId)
    {
        var s = await Db.GasStations.FirstOrDefaultAsync(x => x.Id == id) ?? throw new NotFoundException("GasStation", id);
        EnsureBranchAccess(s.BranchId);
        var link = await Db.GasStationTanks.FirstOrDefaultAsync(l => l.GasStationId == id && l.TankId == tankId) ?? throw new NotFoundException("GasStationTank", tankId);
        if (await Db.RefillRequests.AnyAsync(r => r.TankId == tankId)) throw new BusinessRuleException("The tank has refill requests. Set its status to out of service instead.");
        Db.GasStationTanks.Remove(link);
        var t = await Db.Tanks.FirstOrDefaultAsync(x => x.Id == tankId);
        if (t != null) Db.Tanks.Remove(t);
        Activity.Log("gas_station", s.Id, "update", $"{s.Code}: tank removed", null, s.BranchId);
        await Db.SaveChangesAsync();
        return NoContent();
    }

    // ------------------------------------------------------------------ helpers

    private static void Validate(StationInput i)
    {
        if (string.IsNullOrWhiteSpace(i.NameAr) && string.IsNullOrWhiteSpace(i.NameEn)) throw new AppException("The station name is required.");
        var phoneError = ContactValidation.PhoneError(i.ContactPhone);
        if (phoneError != null) throw new AppException(phoneError);
    }

    private static void Apply(GasStation s, StationInput i)
    {
        s.NameAr = string.IsNullOrWhiteSpace(i.NameAr) ? i.NameEn?.Trim() : i.NameAr.Trim();
        s.NameEn = string.IsNullOrWhiteSpace(i.NameEn) ? null : i.NameEn.Trim();
        s.CityId = i.CityId; s.Address = i.Address?.Trim(); s.ContactName = i.ContactName?.Trim(); s.ContactPhone = i.ContactPhone?.Trim();
        s.Notes = i.Notes; s.IsActive = i.IsActive;
    }

    private async Task<Dictionary<long, string?>> CityNames(IEnumerable<long?> ids)
    {
        var list = ids.Where(x => x != null).Select(x => x!.Value).Distinct().ToList();
        return list.Count == 0 ? new() : await Db.Cities.AsNoTracking().Where(c => list.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => Loc(c.NameEn, c.NameAr));
    }
}
