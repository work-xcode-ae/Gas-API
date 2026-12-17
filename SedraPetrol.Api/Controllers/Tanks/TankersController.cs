using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SedraPetrol.Api.Common;
using SedraPetrol.Api.Domain.Entities;
using SedraPetrol.Api.Security;

namespace SedraPetrol.Api.Controllers;

/// <summary>
/// M-04: gas tankers (vehicles with a capacity): gas in each tanker now, and its statement of purchases and refills.
/// Purchases = collections at the supplier recorded on refill requests + purchases entered here; refills = tank refills done with the
/// tanker + deliveries entered here; a level reading sets the level. Nothing here posts to the ledger.
/// </summary>
[Route("api/tankers")]
[PermissionModule("tanks")]
public class TankersController : ApiControllerBase
{
    /// <summary>Own vehicles have no vendor, or the vendor row of our own company.</summary>
    private const string OwnCompany = "OWN-COMPANY";

    public record MovementInput(string Type, DateTimeOffset? At, decimal Litres, long? VendorId, decimal? Amount, string? Reference, string? Notes);

    private record Move(DateTimeOffset At, int Order, string Type, decimal Litres, string Source, long Id, long? RequestId, string? RequestNo, string? PartyEn, string? PartyAr,
        string? SiteEn, string? SiteAr, string? TankNo, decimal? Amount, string? Reference, string? Notes);
    private record Row(Move M, decimal Change, decimal Balance);

    private async Task<Dictionary<long, List<Row>>> LoadAsync(IReadOnlyCollection<long> ids, CancellationToken ct = default)
    {
        var cols = await Db.RefillCollections.AsNoTracking().Where(c => c.VehicleId != null && ids.Contains(c.VehicleId.Value) && c.CollectedQtyLitres > 0).Select(c => new
        {
            V = c.VehicleId!.Value, At = c.CollectionDate ?? c.CreatedAt, Qty = c.CollectedQtyLitres!.Value, c.Id, c.RefillRequestId, c.RefillRequest!.RequestNo,
            Po = Db.RefillPos.Where(p => p.RefillRequestId == c.RefillRequestId).Select(p => new { p.Vendor!.Party!.NameEn, p.Vendor.Party!.NameAr, p.UnitPrice, p.PoNumber }).FirstOrDefault(),
            Bill = Db.RefillPurchaseInvoices.Where(p => p.RefillRequestId == c.RefillRequestId).Select(p => new { p.VendorBill!.BillNo, p.VendorBill.TotalAmount }).FirstOrDefault(),
        }).ToListAsync(ct);
        var fills = await Db.TankRefills.AsNoTracking().Where(t => t.VehicleId != null && ids.Contains(t.VehicleId.Value)).Select(t => new
        {
            V = t.VehicleId!.Value, At = t.RefillDatetime, Qty = t.DeliveredQtyLitres ?? ((t.LevelAfterLitres ?? 0) - (t.LevelBeforeLitres ?? 0)), t.Id, t.RefillRequestId, t.RefillRequest!.RequestNo, t.TankId, t.Tank!.TankNo,
            BEn = t.Tank.Building!.NameEn, BAr = t.Tank.Building.NameAr,
            Site = Db.PremisesTanks.Where(l => l.TankId == t.TankId).Select(l => new { l.Premises!.NameEn, l.Premises.NameAr }).FirstOrDefault(),
            Station = Db.GasStationTanks.Where(l => l.TankId == t.TankId).Select(l => new { l.GasStation!.NameEn, l.GasStation.NameAr }).FirstOrDefault(),
        }).ToListAsync(ct);
        var manual = await Db.TankerMovements.AsNoTracking().Where(m => ids.Contains(m.VehicleId))
            .Select(m => new { M = m, PEn = m.Vendor!.Party!.NameEn, PAr = m.Vendor.Party!.NameAr }).ToListAsync(ct);

        var all = cols.Select(c => (c.V, new Move(c.At, 1, TankerMovement.Purchase, c.Qty, "refill_request", c.Id, c.RefillRequestId, c.RequestNo, c.Po?.NameEn, c.Po?.NameAr, null, null, null,
                c.Bill?.TotalAmount ?? (c.Po?.UnitPrice == null ? null : Math.Round(c.Po.UnitPrice.Value * c.Qty, 2)), c.Bill?.BillNo ?? c.Po?.PoNumber, null)))
            .Concat(fills.Select(f => (f.V, new Move(f.At, 2, TankerMovement.Delivery, f.Qty, "refill_request", f.Id, f.RefillRequestId, f.RequestNo, null, null,
                f.BEn ?? f.Site?.NameEn ?? f.Station?.NameEn, f.BAr ?? f.Site?.NameAr ?? f.Station?.NameAr, f.TankNo, null, null, null))))
            .Concat(manual.Select(m => (m.M.VehicleId, new Move(m.M.MovementAt, m.M.MovementType == TankerMovement.Reading ? 3 : m.M.MovementType == TankerMovement.Purchase ? 1 : 2, m.M.MovementType, m.M.Litres, "manual", m.M.Id, null, null,
                m.PEn, m.PAr, null, null, null, m.M.Amount, m.M.Reference, m.M.Notes))));
        var result = new Dictionary<long, List<Row>>();
        foreach (var g in all.GroupBy(x => x.Item1))
        {
            decimal balance = 0; var rows = new List<Row>();
            foreach (var m in g.Select(x => x.Item2).OrderBy(m => m.At).ThenBy(m => m.Order).ThenBy(m => m.Id))
            {
                var after = m.Type switch { TankerMovement.Purchase => balance + m.Litres, TankerMovement.Reading => m.Litres, _ => balance - m.Litres };
                rows.Add(new Row(m, after - balance, after)); balance = after;
            }
            result[g.Key] = rows;
        }
        return result;
    }

    private static DateTimeOffset StartOf(DateOnly d) => new(d.ToDateTime(TimeOnly.MinValue), TimeZoneInfo.Local.GetUtcOffset(d.ToDateTime(TimeOnly.MinValue)));

    /// <summary>Tankers with the gas in each one now. own = only our fleet (default); false = hired tankers too.</summary>
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] bool own = true, [FromQuery] bool active = true, CancellationToken ct = default)
    {
        var vehicles = await Db.Vehicles.AsNoTracking().Where(v => (!own || v.VendorId == null || v.Vendor!.Party!.PartyCode == OwnCompany) && (!active || v.IsActive) && v.CapacityLitres > 0)
            .Where(v => Me.IsAdmin || Me.BranchIds.Count == 0 || v.BranchId == null || Me.BranchIds.Contains(v.BranchId.Value))
            .Select(v => new { v.Id, v.PlateNo, v.CapacityLitres, v.VendorId, VCode = v.Vendor!.Party!.PartyCode, VEn = v.Vendor.Party!.NameEn, VAr = v.Vendor.Party!.NameAr, DEn = v.DefaultDriver!.Party!.NameEn, DAr = v.DefaultDriver.Party!.NameAr, v.IsActive, v.RegistrationExpiry })
            .OrderBy(v => v.PlateNo).ToListAsync(ct);
        var noCapacity = await Db.Vehicles.CountAsync(v => (v.VendorId == null || v.Vendor!.Party!.PartyCode == OwnCompany) && v.IsActive && (v.CapacityLitres ?? 0) <= 0, ct);
        var moves = await LoadAsync(vehicles.Select(v => v.Id).ToList(), ct);
        var month = StartOf(new DateOnly(Today.Year, Today.Month, 1));
        return Ok(new
        {
            vehiclesWithoutCapacity = noCapacity,
            items = vehicles.Select(v =>
            {
                var rows = moves.GetValueOrDefault(v.Id) ?? new(); var level = rows.LastOrDefault()?.Balance ?? 0;
                var lastBuy = rows.LastOrDefault(r => r.M.Type == TankerMovement.Purchase); var lastFill = rows.LastOrDefault(r => r.M.Type == TankerMovement.Delivery);
                return new
                {
                    v.Id, v.PlateNo, capacity = v.CapacityLitres, owned = v.VendorId == null || v.VCode == OwnCompany, owner = Loc(v.VEn, v.VAr), driver = Loc(v.DEn, v.DAr), v.IsActive, v.RegistrationExpiry,
                    level, levelPct = Math.Round(level * 100 / v.CapacityLitres!.Value, 1), free = v.CapacityLitres - level, hasMovements = rows.Count > 0,
                    // a level below zero or above the capacity means a missing entry: a level reading corrects it
                    needsReading = level < 0 || level > v.CapacityLitres,
                    lastPurchaseAt = lastBuy?.M.At, lastPurchaseLitres = lastBuy?.M.Litres, lastRefillAt = lastFill?.M.At, lastRefillLitres = lastFill?.M.Litres,
                    purchasedThisMonth = rows.Where(r => r.M.Type == TankerMovement.Purchase && r.M.At >= month).Sum(r => r.M.Litres),
                    deliveredThisMonth = rows.Where(r => r.M.Type == TankerMovement.Delivery && r.M.At >= month).Sum(r => r.M.Litres),
                };
            }),
        });
    }

    /// <summary>Statement of one tanker for a period: opening level, purchases (+), refills (−), level readings, closing level.</summary>
    [HttpGet("{id:long}/statement")]
    public async Task<IActionResult> Statement(long id, [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, CancellationToken ct = default)
    {
        var v = await Vehicle(id);
        var f = StartOf(from ?? Today.AddMonths(-1)); var t = StartOf((to ?? Today).AddDays(1));
        if (t <= f) throw new AppException("The end date must be after the start date.");
        var rows = (await LoadAsync(new[] { id }, ct)).GetValueOrDefault(id) ?? new();
        var opening = rows.LastOrDefault(r => r.M.At < f)?.Balance ?? 0;
        var inside = rows.Where(r => r.M.At >= f && r.M.At < t).ToList();
        return Ok(new
        {
            id, v.PlateNo, capacity = v.CapacityLitres, from = from ?? Today.AddMonths(-1), to = to ?? Today, opening, closing = inside.LastOrDefault()?.Balance ?? opening,
            purchased = inside.Where(r => r.M.Type == TankerMovement.Purchase).Sum(r => r.M.Litres), delivered = inside.Where(r => r.M.Type == TankerMovement.Delivery).Sum(r => r.M.Litres),
            corrections = inside.Where(r => r.M.Type == TankerMovement.Reading).Sum(r => r.Change), purchaseAmount = inside.Where(r => r.M.Type == TankerMovement.Purchase).Sum(r => r.M.Amount ?? 0),
            rows = inside.AsEnumerable().Reverse().Select(r => new
            {
                key = $"{r.M.Source}-{r.M.Type}-{r.M.Id}", r.M.Id, r.M.At, r.M.Type, r.M.Source, litres = r.M.Litres, change = r.Change, balance = r.Balance, r.M.RequestId, r.M.RequestNo,
                supplier = Loc(r.M.PartyEn, r.M.PartyAr), site = Loc(r.M.SiteEn, r.M.SiteAr), r.M.TankNo, r.M.Amount, r.M.Reference, r.M.Notes,
            }),
        });
    }

    private async Task<Vehicle> Vehicle(long id)
    {
        var v = await Db.Vehicles.FirstOrDefaultAsync(x => x.Id == id) ?? throw new NotFoundException("Vehicle", id);
        EnsureBranchAccess(v.BranchId);
        if ((v.CapacityLitres ?? 0) <= 0) throw new BusinessRuleException($"Vehicle {v.PlateNo} has no tank capacity. Set it in Vehicles. لا توجد سعة مسجلة لهذه المركبة.");
        return v;
    }

    /// <summary>Enter a purchase, a delivery made outside a refill request, or a measured level.</summary>
    [HttpPost("{id:long}/movements")]
    public async Task<IActionResult> Add(long id, [FromBody] MovementInput input)
    {
        var v = await Vehicle(id);
        var type = (input.Type ?? "").Trim().ToLowerInvariant();
        if (!TankerMovement.Types.Contains(type)) throw new AppException("type must be purchase, delivery or reading.");
        if (input.Litres < 0 || (type != TankerMovement.Reading && input.Litres == 0)) throw new AppException("The quantity must be greater than zero. الكمية يجب أن تكون أكبر من صفر.");
        if (input.Amount < 0) throw new AppException("The amount cannot be negative.");
        var at = input.At ?? DateTimeOffset.Now;
        if (at > DateTimeOffset.Now.AddMinutes(5)) throw new AppException("The time cannot be in the future. الوقت لا يمكن أن يكون في المستقبل.");
        if (input.VendorId != null && !await Db.Vendors.AnyAsync(x => x.Id == input.VendorId)) throw new NotFoundException("Vendor", input.VendorId);
        await using var tx = await Db.Database.BeginTransactionAsync();
        var m = new TankerMovement
        {
            VehicleId = id, MovementType = type, MovementAt = at, Litres = input.Litres, VendorId = type == TankerMovement.Purchase ? input.VendorId : null, Amount = type == TankerMovement.Purchase ? input.Amount : null,
            Reference = string.IsNullOrWhiteSpace(input.Reference) ? null : input.Reference.Trim(), Notes = string.IsNullOrWhiteSpace(input.Notes) ? null : input.Notes.Trim(),
        };
        Db.TankerMovements.Add(m);
        await Db.SaveChangesAsync();
        var row = (await LoadAsync(new[] { id }))[id].First(r => r.M.Source == "manual" && r.M.Id == m.Id);
        if (row.Balance > v.CapacityLitres) throw new BusinessRuleException($"The level would be {row.Balance:0.##} L, more than the tanker's capacity ({v.CapacityLitres:0.##} L). الكمية تتجاوز سعة الصهريج.", "over_capacity");
        if (row.Balance < 0) throw new BusinessRuleException($"The tanker has only {row.Balance + row.M.Litres:0.##} L at that time. الكمية أكبر من الموجود في الصهريج.", "not_enough_gas");
        Activity.Log("vehicle", id, "tanker_movement", $"{v.PlateNo}: {type} {input.Litres:0.##} L → {row.Balance:0.##} L", null, v.BranchId);
        await Db.SaveChangesAsync();
        await tx.CommitAsync();
        return Ok(new { m.Id, level = row.Balance });
    }

    /// <summary>Delete an entry made by hand (entries of refill requests are changed on the request).</summary>
    [HttpDelete("{id:long}/movements/{movementId:long}")]
    public async Task<IActionResult> Delete(long id, long movementId)
    {
        var v = await Vehicle(id);
        var m = await Db.TankerMovements.FirstOrDefaultAsync(x => x.Id == movementId && x.VehicleId == id) ?? throw new NotFoundException("TankerMovement", movementId);
        Db.TankerMovements.Remove(m);
        Activity.Log("vehicle", id, "tanker_movement", $"{v.PlateNo}: {m.MovementType} {m.Litres:0.##} L deleted", null, v.BranchId);
        await Db.SaveChangesAsync();
        return NoContent();
    }
}
