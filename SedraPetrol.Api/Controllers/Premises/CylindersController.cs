using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SedraPetrol.Api.Common;
using SedraPetrol.Api.Domain.Entities;
using SedraPetrol.Api.Security;
using SedraPetrol.Api.Services;

namespace SedraPetrol.Api.Controllers;

/// <summary>
/// M-10: gas cylinders of restaurants (standalone or inside a building): price per cylinder, deliveries with the empties taken back,
/// the cylinders each restaurant holds, and one customer invoice per delivery (button) → gas sales 4101.
/// </summary>
[Route("api/cylinders")]
[PermissionModule("buildings")]
public class CylindersController : ApiControllerBase
{
    private const string DeliveryPrefix = "CYD";

    public record PriceInput(long SizeId, decimal Price, int OpeningQty = 0);
    public record LineInput(long SizeId, int Delivered, int Returned);
    public record DeliveryInput(long PremisesId, DateOnly? DeliveryDate, long? VehicleId, long? DriverId, string? ReceivedBy, string? Notes, List<LineInput>? Lines);
    public record InvoiceInput(DateOnly? IssueDate, string? Notes);
    public record CancelInput(string? Reason);

    private async Task<Restaurant> Site(long id)
    {
        var r = await Db.Restaurants.FirstOrDefaultAsync(x => x.Id == id) ?? throw new NotFoundException("Restaurant", id);
        EnsureBranchAccess(r.BranchId);
        return r;
    }

    /// <summary>Cylinders at the restaurant now, per size = opening + delivered − returned.</summary>
    private async Task<Dictionary<long, int>> HeldAsync(long premisesId)
    {
        var held = await Db.PremisesCylinders.Where(c => c.PremisesId == premisesId).ToDictionaryAsync(c => c.SizeId, c => c.OpeningQty);
        var moved = await Db.CylinderDeliveryLines.Where(l => l.Delivery!.PremisesId == premisesId && l.Delivery.Status == "delivered")
            .GroupBy(l => l.SizeId).Select(g => new { g.Key, Qty = g.Sum(l => l.DeliveredQty - l.ReturnedQty) }).ToListAsync();
        foreach (var m in moved) held[m.Key] = held.GetValueOrDefault(m.Key) + m.Qty;
        return held;
    }

    /// <summary>Price list and cylinders held.</summary>
    [HttpGet("prices/{premisesId:long}")]
    public async Task<IActionResult> Prices(long premisesId)
    {
        await LoadLookups();
        var r = await Site(premisesId);
        var held = await HeldAsync(premisesId);
        var rows = await Db.PremisesCylinders.AsNoTracking().Where(c => c.PremisesId == premisesId).OrderBy(c => c.Size!.SortOrder).ToListAsync();
        return Ok(new
        {
            premisesId, supplyMode = r.SupplyMode,
            items = rows.Select(c => new { c.Id, c.SizeId, size = Label(c.SizeId), c.Price, c.OpeningQty, held = held.GetValueOrDefault(c.SizeId) }),
        });
    }

    /// <summary>Save the price list. Changing an existing price needs «contracts.price» (M-05).</summary>
    [HttpPut("prices/{premisesId:long}")]
    public async Task<IActionResult> SavePrices(long premisesId, [FromBody] List<PriceInput> input)
    {
        var r = await Site(premisesId);
        await SavePricesAsync(this, r, input);
        Activity.Log(r.PremisesType, r.Id, "update", $"{r.Code}: cylinder prices updated", r.BuildingId, r.BranchId);
        await Db.SaveChangesAsync();
        return await Prices(premisesId);
    }

    internal static async Task SavePricesAsync(ApiControllerBase c, Restaurant r, List<PriceInput> input)
    {
        var sp = c.HttpContext.RequestServices;
        var db = sp.GetRequiredService<Data.AppDbContext>();
        var lookups = sp.GetRequiredService<LookupService>();
        if (input.Select(i => i.SizeId).Distinct().Count() != input.Count) throw new AppException("Each cylinder size can be listed once. | كل حجم أسطوانة مرة واحدة فقط.".Replace(" | ", " "));
        var rows = await db.PremisesCylinders.Where(x => x.PremisesId == r.Id).ToListAsync();
        foreach (var i in input)
        {
            if ((await lookups.GetAsync(i.SizeId))?.TypeCode != "CYLINDER_SIZE") throw new AppException("Unknown cylinder size.");
            if (i.Price <= 0) throw new AppException("The price per cylinder must be greater than zero. سعر الأسطوانة يجب أن يكون أكبر من صفر.");
            if (i.OpeningQty < 0) throw new AppException("The number of cylinders cannot be negative.");
            var row = rows.FirstOrDefault(x => x.SizeId == i.SizeId);
            if (row == null) db.PremisesCylinders.Add(new PremisesCylinder { PremisesId = r.Id, SizeId = i.SizeId, Price = i.Price, OpeningQty = i.OpeningQty });
            else
            {
                if (row.Price != i.Price) ContractGuard.EnsurePrice(sp.GetRequiredService<ICurrentUser>());
                row.Price = i.Price; row.OpeningQty = i.OpeningQty;
            }
        }
        foreach (var gone in rows.Where(x => input.All(i => i.SizeId != x.SizeId)))
        {
            if (await db.CylinderDeliveryLines.AnyAsync(l => l.SizeId == gone.SizeId && l.Delivery!.PremisesId == r.Id))
                throw new BusinessRuleException("A cylinder size that was already delivered cannot be removed. لا يمكن حذف حجم تم توصيله من قبل.");
            ContractGuard.EnsurePrice(sp.GetRequiredService<ICurrentUser>());
            db.PremisesCylinders.Remove(gone);
        }
    }

    /// <summary>Deliveries, newest first. readyOnly = delivered and not invoiced.</summary>
    [HttpGet("deliveries")]
    public async Task<IActionResult> Deliveries([FromQuery] PageQuery q, [FromQuery] long? premisesId, [FromQuery] bool readyOnly = false, [FromQuery] DateOnly? from = null, [FromQuery] DateOnly? to = null, CancellationToken ct = default)
    {
        await LoadLookups();
        var cancelled = await Lookups.IdOrNullAsync(LookupTypes.InvoiceStatus, "cancelled");
        var query = Db.CylinderDeliveries.AsNoTracking().Where(d => Me.IsAdmin || Me.BranchIds.Count == 0 || Me.BranchIds.Contains(d.BranchId));
        if (premisesId != null) query = query.Where(d => d.PremisesId == premisesId);
        if (from != null) query = query.Where(d => d.DeliveryDate >= from);
        if (to != null) query = query.Where(d => d.DeliveryDate <= to);
        if (readyOnly) query = query.Where(d => d.Status == "delivered" && (d.InvoiceId == null || d.Invoice!.StatusId == cancelled));
        if (!string.IsNullOrWhiteSpace(q.Search)) query = query.Where(d => d.DeliveryNo.Contains(q.Search) || d.Premises!.Code.Contains(q.Search) || (d.Premises.NameAr ?? "").Contains(q.Search) || (d.Premises.NameEn ?? "").Contains(q.Search));
        var page = await query.OrderByDescending(d => d.DeliveryDate).ThenByDescending(d => d.Id).Select(d => new
        {
            d.Id, d.DeliveryNo, d.DeliveryDate, d.PremisesId, PCode = d.Premises!.Code, PEn = d.Premises.NameEn, PAr = d.Premises.NameAr, Plate = d.Vehicle!.PlateNo,
            DEn = d.Driver!.Party!.NameEn, DAr = d.Driver.Party!.NameAr, d.ReceivedBy, d.Notes, d.Status, d.InvoiceId, d.Invoice!.InvoiceNo, d.Invoice.TotalAmount, InvStatus = d.Invoice.StatusId,
        }).ToPagedAsync(q, ct);
        var ids = page.Items.Select(d => d.Id).ToList();
        var lines = await Db.CylinderDeliveryLines.AsNoTracking().Where(l => ids.Contains(l.DeliveryId)).OrderBy(l => l.Id).ToListAsync(ct);
        return Ok(new PagedResult<object>(page.Items.Select(d =>
        {
            var ls = lines.Where(l => l.DeliveryId == d.Id).ToList();
            var live = d.InvoiceId != null && d.InvStatus != cancelled;
            return (object)new
            {
                d.Id, d.DeliveryNo, d.DeliveryDate, d.PremisesId, premisesCode = d.PCode, premises = Loc(d.PEn, d.PAr), vehicle = d.Plate, driver = Loc(d.DEn, d.DAr), d.ReceivedBy, d.Notes, d.Status,
                lines = ls.Select(l => new { l.SizeId, size = Label(l.SizeId), delivered = l.DeliveredQty, returned = l.ReturnedQty, l.UnitPrice }),
                delivered = ls.Sum(l => l.DeliveredQty), returned = ls.Sum(l => l.ReturnedQty), amount = ls.Sum(l => l.DeliveredQty * l.UnitPrice),
                invoiceId = live ? d.InvoiceId : null, invoiceNo = live ? d.InvoiceNo : null, invoiceTotal = live ? d.TotalAmount : null,
                readyToInvoice = d.Status == "delivered" && !live && ls.Sum(l => l.DeliveredQty * l.UnitPrice) > 0,
            };
        }).ToList(), page.Total, page.Page, page.PageSize));
    }

    [HttpPost("deliveries")]
    public async Task<IActionResult> Deliver([FromBody] DeliveryInput input)
    {
        await LoadLookups();
        var r = await Site(input.PremisesId);
        if (!r.IsActive) throw new BusinessRuleException($"{r.Code} is inactive.");
        var date = input.DeliveryDate ?? Today;
        if (date > Today) throw new AppException("The delivery date cannot be in the future. تاريخ التوصيل لا يمكن أن يكون في المستقبل.");
        var lines = (input.Lines ?? new()).Where(l => l.Delivered != 0 || l.Returned != 0).ToList();
        if (lines.Count == 0) throw new AppException("Enter at least one delivered or returned cylinder. أدخل أسطوانة واحدة على الأقل.");
        if (lines.Any(l => l.Delivered < 0 || l.Returned < 0)) throw new AppException("Quantities cannot be negative.");
        if (lines.Select(l => l.SizeId).Distinct().Count() != lines.Count) throw new AppException("Each cylinder size can be listed once.");
        if (input.VehicleId != null && !await Db.Vehicles.AnyAsync(v => v.Id == input.VehicleId)) throw new NotFoundException("Vehicle", input.VehicleId);
        if (input.DriverId != null && !await Db.Drivers.AnyAsync(v => v.Id == input.DriverId)) throw new NotFoundException("Driver", input.DriverId);

        await using var tx = await Db.Database.BeginTransactionAsync();
        var prices = await Db.PremisesCylinders.Where(c => c.PremisesId == r.Id).ToDictionaryAsync(c => c.SizeId, c => c.Price);
        var held = await HeldAsync(r.Id);
        var d = new CylinderDelivery
        {
            BranchId = r.BranchId, PremisesId = r.Id, DeliveryNo = await Numbers.NextAsync(DeliveryPrefix, date: date), DeliveryDate = date, VehicleId = input.VehicleId, DriverId = input.DriverId,
            ReceivedBy = string.IsNullOrWhiteSpace(input.ReceivedBy) ? null : input.ReceivedBy.Trim(), Notes = string.IsNullOrWhiteSpace(input.Notes) ? null : input.Notes.Trim(),
        };
        Db.CylinderDeliveries.Add(d);
        await Db.SaveChangesAsync();
        foreach (var l in lines)
        {
            if (!prices.TryGetValue(l.SizeId, out var price))
                throw new BusinessRuleException($"{r.Code} has no price for cylinder size {Label(l.SizeId) ?? l.SizeId.ToString()}. لا يوجد سعر لهذا الحجم — أضفه إلى أسعار الأسطوانات.");
            if (l.Returned > held.GetValueOrDefault(l.SizeId) + l.Delivered)
                throw new BusinessRuleException($"{l.Returned} empties returned but {r.Code} has only {held.GetValueOrDefault(l.SizeId)} cylinders of {Label(l.SizeId)}. الأسطوانات المرتجعة أكثر من الموجودة لدى المطعم.", "too_many_returned");
            Db.CylinderDeliveryLines.Add(new CylinderDeliveryLine { DeliveryId = d.Id, SizeId = l.SizeId, DeliveredQty = l.Delivered, ReturnedQty = l.Returned, UnitPrice = price });
        }
        Activity.Log(r.PremisesType, r.Id, "cylinder_delivery", $"{r.Code}: {d.DeliveryNo} — {lines.Sum(l => l.Delivered)} cylinders delivered, {lines.Sum(l => l.Returned)} returned", r.BuildingId, r.BranchId);
        await Db.SaveChangesAsync();
        await tx.CommitAsync();
        return Ok(new { d.Id, d.DeliveryNo });
    }

    /// <summary>Issue (and post) the customer invoice of one delivery.</summary>
    [HttpPost("deliveries/{id:long}/invoice")]
    [RequirePermission("invoices.manage")]
    public async Task<IActionResult> Invoice(long id, [FromBody] InvoiceInput? input)
    {
        await LoadLookups();
        var d = await Db.CylinderDeliveries.FirstOrDefaultAsync(x => x.Id == id) ?? throw new NotFoundException("CylinderDelivery", id);
        var r = await Site(d.PremisesId);
        if (d.Status != "delivered") throw new BusinessRuleException($"Delivery {d.DeliveryNo} is cancelled.");
        var cancelled = await Lookups.IdOrNullAsync(LookupTypes.InvoiceStatus, "cancelled");
        if (d.InvoiceId != null && await Db.Invoices.AnyAsync(i => i.Id == d.InvoiceId && i.StatusId != cancelled)) throw new BusinessRuleException($"Delivery {d.DeliveryNo} is already invoiced. تم إصدار فاتورة لهذا التوصيل.");
        var lines = await Db.CylinderDeliveryLines.Where(l => l.DeliveryId == id && l.DeliveredQty > 0).OrderBy(l => l.Id).ToListAsync();
        if (lines.Count == 0) throw new BusinessRuleException("Only empties were returned: there is nothing to invoice.");
        var date = input?.IssueDate ?? Today;
        if (date > Today) throw new AppException("The invoice date cannot be in the future.");
        if (date < d.DeliveryDate) throw new AppException($"The invoice date cannot be before the delivery date ({d.DeliveryDate:yyyy-MM-dd}).");

        await using var tx = await Db.Database.BeginTransactionAsync();
        var party = await Db.Parties.FirstAsync(p => p.Id == r.OwnerPartyId);
        if (!await Db.Tenants.AnyAsync(t => t.Id == party.Id)) await HttpContext.RequestServices.GetRequiredService<PartyService>().EnsureCustomerAsync(party, r.BranchId);
        var aed = await Db.Currencies.Where(c => c.Code == "AED").Select(c => (long?)c.Id).FirstOrDefaultAsync();
        var inv = await HttpContext.RequestServices.GetRequiredService<BillingService>().CreateInvoiceAsync(new InvoiceDraft(
            r.BranchId, party.Id, r.BuildingId, null, "gas_delivery", null, date, null, d.DeliveryDate, d.DeliveryDate, aed,
            string.IsNullOrWhiteSpace(input?.Notes) ? $"{r.Code} — cylinders {d.DeliveryNo}" : input!.Notes!.Trim(),
            lines.Select(l => new InvoiceLineInput("cylinder", null, $"Gas cylinder {Lookups.GetAsync(l.SizeId).Result?.NameEn} — {d.DeliveryNo}, {d.DeliveryDate:yyyy-MM-dd}", l.DeliveredQty, "each", l.UnitPrice, null)).ToList(), true));
        d.InvoiceId = inv.Id;
        Activity.Log(r.PremisesType, r.Id, "invoice", $"{r.Code}: invoice {inv.InvoiceNo} issued for {d.DeliveryNo}", r.BuildingId, r.BranchId);
        await Db.SaveChangesAsync();
        await tx.CommitAsync();
        return Ok(new { inv.Id, inv.InvoiceNo, inv.Subtotal, inv.VatAmount, inv.TotalAmount });
    }

    /// <summary>Cancel a delivery entered by mistake (its invoice must be cancelled first).</summary>
    [HttpPost("deliveries/{id:long}/cancel")]
    public async Task<IActionResult> Cancel(long id, [FromBody] CancelInput input)
    {
        var d = await Db.CylinderDeliveries.FirstOrDefaultAsync(x => x.Id == id) ?? throw new NotFoundException("CylinderDelivery", id);
        var r = await Site(d.PremisesId);
        if (d.Status != "delivered") throw new BusinessRuleException($"Delivery {d.DeliveryNo} is already cancelled.");
        if (string.IsNullOrWhiteSpace(input.Reason)) throw new AppException("The reason is required. السبب مطلوب.");
        var cancelled = await Lookups.IdOrNullAsync(LookupTypes.InvoiceStatus, "cancelled");
        if (d.InvoiceId != null && await Db.Invoices.AnyAsync(i => i.Id == d.InvoiceId && i.StatusId != cancelled)) throw new BusinessRuleException("Cancel its invoice first. ألغِ الفاتورة أولاً.");
        var held = await HeldAsync(r.Id);
        foreach (var l in await Db.CylinderDeliveryLines.Where(l => l.DeliveryId == id).ToListAsync())
            if (held.GetValueOrDefault(l.SizeId) - l.DeliveredQty + l.ReturnedQty < 0) throw new BusinessRuleException("Some of these cylinders were already returned in a later delivery. Cancel the later delivery first.");
        d.Status = "cancelled"; d.Notes = $"{d.Notes}\nCancelled: {input.Reason.Trim()}".Trim(); if (d.Notes.Length > 500) d.Notes = d.Notes[..500];
        Activity.Log(r.PremisesType, r.Id, "cylinder_delivery", $"{r.Code}: {d.DeliveryNo} cancelled — {input.Reason.Trim()}", r.BuildingId, r.BranchId);
        await Db.SaveChangesAsync();
        return NoContent();
    }
}
