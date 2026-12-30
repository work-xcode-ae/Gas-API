using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SedraPetrol.Api.Common;
using SedraPetrol.Api.Domain.Entities;
using SedraPetrol.Api.Security;
using SedraPetrol.Api.Services;

namespace SedraPetrol.Api.Controllers.Customer;

/// <summary>
/// What a signed-in customer sees in the mobile app (read only). The customer always comes from the token, never from the request,
/// and every query is limited to that customer.
/// </summary>
[Route("api/customer")]
[Authorize(AuthenticationSchemes = CustomerScheme.Name)]
public class CustomerController : ApiControllerBase
{
    private const int ReadingsPerMeter = 24;

    private long TenantId => long.Parse(User.FindFirst(CustomerScheme.TenantClaim)!.Value);
    private BalanceQueries Balances => HttpContext.RequestServices.GetRequiredService<BalanceQueries>();
    private BillingService Billing => HttpContext.RequestServices.GetRequiredService<BillingService>();

    /// <summary>The customer's own information and what they owe.</summary>
    [HttpGet("profile")]
    public async Task<IActionResult> Profile(CancellationToken ct)
    {
        await LoadLookups();
        var id = TenantId;
        var p = await Db.Tenants.AsNoTracking().Where(t => t.Id == id).Select(t => new
        {
            t.Party!.PartyCode, t.Party.NameEn, t.Party.NameAr, t.Party.Phone, t.Party.Email, t.Party.EmiratesId, t.Party.NationalityId, t.Party.Address,
            CityEn = t.Party.City!.NameEn, CityAr = t.Party.City!.NameAr,
        }).FirstAsync(ct);
        var balance = (await Balances.ByTenantAsync(new[] { id })).GetValueOrDefault(id) ?? new BalanceQueries.Balance(0, 0, 0);
        var care = await Db.Companies.AsNoTracking().OrderBy(c => c.Id).Select(c => c.CustomerCarePhone ?? c.Phone).FirstOrDefaultAsync(ct);
        return Ok(new
        {
            code = p.PartyCode, name = Loc(p.NameEn, p.NameAr), p.Phone, p.Email, emiratesId = Mask(p.EmiratesId),
            nationality = Label(p.NationalityId), city = Loc(p.CityEn, p.CityAr), p.Address,
            amountDue = Math.Max(0, balance.Outstanding), overdue = balance.Overdue, credit = await Balances.TenantCreditAsync(id),
            customerCarePhone = care,
        });
    }

    /// <summary>The customer's gas contracts, active first. Empty when there is none; drafts are not shown.</summary>
    [HttpGet("contracts")]
    public async Task<IActionResult> Contracts(CancellationToken ct)
    {
        await LoadLookups();
        var rows = await MyContracts().OrderByDescending(c => c.IsActive).ThenByDescending(c => c.StartDate).Select(c => new
        {
            c.Id, c.ContractNo, c.StatusId, c.IsActive, c.StartDate, c.EndDate, c.AutoRenew, c.DepositAmount, c.DepositPaid,
            UnitNo = c.Unit!.UnitNo, c.Unit.FloorLabel, c.Unit.FloorNo, BEn = c.Unit.Building!.NameEn, BAr = c.Unit.Building.NameAr,
        }).ToListAsync(ct);
        var ids = rows.Select(r => r.Id).ToList();
        var fees = await Db.ContractFees.AsNoTracking()
            .Where(f => ids.Contains(f.ContractId) && f.IsActive && f.EffectiveFrom <= Today && (f.EffectiveTo == null || f.EffectiveTo >= Today))
            .OrderBy(f => f.Id).Select(f => new { f.ContractId, f.FeeTypeId, f.CycleId, f.Amount }).ToListAsync(ct);
        return Ok(rows.Select(c => new
        {
            c.Id, c.ContractNo, status = Code(c.StatusId), statusLabel = Label(c.StatusId), c.IsActive, c.StartDate, c.EndDate, c.AutoRenew,
            c.DepositAmount, c.DepositPaid, building = Loc(c.BEn, c.BAr), unit = c.UnitNo, floor = FloorName.Of(c.FloorLabel, c.FloorNo),
            fees = fees.Where(f => f.ContractId == c.Id).Select(f => new { type = Code(f.FeeTypeId), typeLabel = Label(f.FeeTypeId), cycle = Code(f.CycleId), cycleLabel = Label(f.CycleId), f.Amount }),
        }));
    }

    /// <summary>
    /// The meter of each active contract with its latest readings, newest first. Readings are found by contract, not by meter,
    /// so that the readings of an earlier tenant of the flat stay hidden.
    /// </summary>
    [HttpGet("meters")]
    public async Task<IActionResult> Meters(CancellationToken ct)
    {
        var contracts = await MyContracts().Where(c => c.IsActive).OrderByDescending(c => c.StartDate).Select(c => new
        {
            c.Id, UnitNo = c.Unit!.UnitNo, BEn = c.Unit.Building!.NameEn, BAr = c.Unit.Building.NameAr,
            MeterNo = Db.MeterAssignments.Where(a => a.UnitId == c.UnitId && a.ToDate == null).Select(a => a.Meter!.MeterNo).FirstOrDefault(),
        }).ToListAsync(ct);
        var result = new List<object>();
        foreach (var c in contracts)
        {
            var readings = await Db.MeterReadings.AsNoTracking().Where(r => r.ContractId == c.Id)
                .OrderByDescending(r => r.ReadingDate).ThenByDescending(r => r.Id).Take(ReadingsPerMeter)
                .Select(r => new { date = r.ReadingDate, value = r.ReadingValue, r.Consumption }).ToListAsync(ct);
            result.Add(new { contractId = c.Id, c.MeterNo, building = Loc(c.BEn, c.BAr), unit = c.UnitNo, readings });
        }
        return Ok(result);
    }

    /// <summary>Issued invoices, newest first. status: unpaid | paid (empty = all).</summary>
    [HttpGet("invoices")]
    public async Task<IActionResult> Invoices([FromQuery] PageQuery q, [FromQuery] string? status, CancellationToken ct)
    {
        await LoadLookups();
        var query = await MyInvoicesAsync();
        var paid = await Lookups.IdOrNullAsync(LookupTypes.InvoiceStatus, "paid");
        if (status == "paid") query = query.Where(i => i.StatusId == paid);
        else if (status == "unpaid") query = query.Where(i => i.StatusId != paid);
        var page = await query.OrderByDescending(i => i.IssueDate).ThenByDescending(i => i.Id)
            .Select(i => new { i.Id, i.InvoiceNo, i.IssueDate, i.DueDate, i.BillingPeriodStart, i.BillingPeriodEnd, i.TotalAmount, i.StatusId, i.InvoiceTypeId }).ToPagedAsync(q, ct);
        return Ok(new PagedResult<object>(page.Items.Select(i => (object)new
        {
            i.Id, i.InvoiceNo, i.IssueDate, i.DueDate, periodStart = i.BillingPeriodStart, periodEnd = i.BillingPeriodEnd, total = i.TotalAmount ?? 0,
            status = Status(i.StatusId, i.DueDate), type = Code(i.InvoiceTypeId), typeLabel = Label(i.InvoiceTypeId),
        }).ToList(), page.Total, page.Page, page.PageSize));
    }

    [HttpGet("invoices/{id:long}")]
    public async Task<IActionResult> Invoice(long id, CancellationToken ct)
    {
        await LoadLookups();
        var i = await (await MyInvoicesAsync()).Where(x => x.Id == id).Select(x => new
        {
            x.Id, x.InvoiceNo, x.IssueDate, x.DueDate, x.BillingPeriodStart, x.BillingPeriodEnd, x.Subtotal, x.VatAmount, x.TotalAmount, x.StatusId, x.InvoiceTypeId,
            ContractNo = x.Contract!.ContractNo, UnitNo = x.Contract.Unit!.UnitNo, BEn = x.Contract.Building!.NameEn, BAr = x.Contract.Building.NameAr,
        }).FirstOrDefaultAsync(ct) ?? throw new NotFoundException("Invoice", id);
        var items = await Db.InvoiceItems.AsNoTracking().Where(x => x.InvoiceId == id).OrderBy(x => x.Id)
            .Select(x => new { x.ItemTypeId, x.Description, x.Quantity, x.Uom, x.UnitPrice, x.VatRate, x.Amount }).ToListAsync(ct);
        var readings = await Db.MeterReadings.AsNoTracking().Where(r => r.InvoiceId == id).OrderBy(r => r.ReadingDate).ThenBy(r => r.Id)
            .Select(r => new { r.ReadingDate, r.ReadingValue, r.Consumption, r.Meter!.MeterNo }).ToListAsync(ct);
        var paid = (await Billing.PaidByInvoiceAsync(new[] { id })).GetValueOrDefault(id);
        var payNote = await Db.Companies.AsNoTracking().OrderBy(c => c.Id).Select(c => c.InvoicePaymentNote).FirstOrDefaultAsync(ct);
        return Ok(new
        {
            i.Id, i.InvoiceNo, i.IssueDate, i.DueDate, periodStart = i.BillingPeriodStart, periodEnd = i.BillingPeriodEnd,
            status = Status(i.StatusId, i.DueDate), type = Code(i.InvoiceTypeId), typeLabel = Label(i.InvoiceTypeId),
            i.ContractNo, unit = i.UnitNo, building = Loc(i.BEn, i.BAr),
            subtotal = i.Subtotal ?? 0, vat = i.VatAmount ?? 0, total = i.TotalAmount ?? 0, paid, outstanding = Math.Max(0, (i.TotalAmount ?? 0) - paid),
            reading = readings.Count == 0 ? null : new
            {
                meterNo = readings[^1].MeterNo, date = readings[^1].ReadingDate, current = readings[^1].ReadingValue,
                previous = readings[0].ReadingValue - (readings[0].Consumption ?? 0), consumption = readings.Sum(r => r.Consumption ?? 0),
            },
            items = items.Select(x => new { type = Code(x.ItemTypeId), typeLabel = Label(x.ItemTypeId), x.Description, x.Quantity, x.Uom, x.UnitPrice, x.VatRate, x.Amount }),
            paymentNote = payNote,
        });
    }

    // ------------------------------------------------------------------ PDF data (the app lays them out like the portal's printed forms)

    /// <summary>The printed forms' data, from the same code as the portal's. Call it only after checking that the record is the customer's own.</summary>
    private PrintController Forms => new() { ControllerContext = ControllerContext };

    [HttpGet("invoices/{id:long}/print")]
    public async Task<IActionResult> InvoicePrint(long id, CancellationToken ct)
    {
        if (!await (await MyInvoicesAsync()).AnyAsync(i => i.Id == id, ct)) throw new NotFoundException("Invoice", id);
        return WithoutInvoiceNotes(await Forms.Invoice(id, ct));
    }

    [HttpGet("contracts/{id:long}/print")]
    public async Task<IActionResult> ContractPrint(long id, CancellationToken ct)
    {
        if (!await MyContracts().AnyAsync(c => c.Id == id, ct)) throw new NotFoundException("SupplyContract", id);
        return await Forms.SupplyContract(id, ct);
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>The staff's notes on an invoice are not printed on it, so the customer does not get them.</summary>
    private IActionResult WithoutInvoiceNotes(IActionResult result)
    {
        var json = HttpContext.RequestServices.GetRequiredService<Microsoft.Extensions.Options.IOptions<JsonOptions>>().Value.JsonSerializerOptions;
        var data = System.Text.Json.JsonSerializer.SerializeToNode(((OkObjectResult)result).Value, json)!;
        data["invoice"]!.AsObject().Remove("notes");
        return Ok(data);
    }

    private IQueryable<SupplyContract> MyContracts()
    {
        var id = TenantId;
        return Db.SupplyContracts.AsNoTracking().Where(c => c.TenantId == id && c.Status!.Code != "draft");
    }

    private async Task<IQueryable<Invoice>> MyInvoicesAsync()
    {
        var id = TenantId;
        var (dead, _) = await Balances.DeadStatusesAsync();
        return Db.Invoices.AsNoTracking().Where(i => i.TenantId == id && !dead.Contains(i.StatusId));
    }

    /// <summary>paid | overdue | partial | pending. The stored status becomes overdue only when the background job runs, so the due date decides.</summary>
    private string Status(long? statusId, DateOnly? due)
    {
        var code = Code(statusId) ?? "pending";
        return code == "paid" ? code : due < Today ? "overdue" : code;
    }

    /// <summary>784-1990-1234567-1 → 784-••••-•••••••-1</summary>
    private static string? Mask(string? eid) =>
        eid is not { Length: > 4 } ? eid : eid[..3] + string.Concat(eid[3..^1].Select(ch => char.IsLetterOrDigit(ch) ? '•' : ch)) + eid[^1];
}
