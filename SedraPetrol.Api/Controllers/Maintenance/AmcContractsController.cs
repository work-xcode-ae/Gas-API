using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SedraPetrol.Api.Common;
using SedraPetrol.Api.Domain.Entities;
using SedraPetrol.Api.Security;
using SedraPetrol.Api.Services;

namespace SedraPetrol.Api.Controllers;

/// <summary>Annual maintenance contracts (AddAmcContractModal) with scope, terms, payment schedule and generated visits.</summary>
[Route("api/amc-contracts")]
[PermissionModule("amc")]
public class AmcContractsController : ApiControllerBase
{
    /// <summary>A contract term: from the Settings setup (TemplateId, possibly reworded) or written for this contract.</summary>
    public record TermInput(string? Type, string Text, long? TemplateId = null);
    /// <summary>PeriodStart / PeriodEnd: the service days the instalment covers (empty → from its date to the next instalment).</summary>
    public record ScheduleInput(string? Label, DateOnly DueDate, decimal Amount, string? Notes, DateOnly? PeriodStart = null, DateOnly? PeriodEnd = null);
    /// <summary>VendorId empty → our own company is the service provider (second party).</summary>
    public record AmcInput(long BuildingId, long? VendorId, long? OwnerPartyId, DateOnly StartDate, DateOnly EndDate, decimal? AnnualValue,
        string? VisitFrequency, short? VisitsTotal, short? ResponseTimeHours, bool EmergencyIncluded, string? Status, string? Notes,
        List<string>? Scope, List<string>? ExcludedScope, List<TermInput>? Terms, List<string>? CustomTerms, List<ScheduleInput>? PaymentSchedule,
        bool GenerateVisits = true, bool AutoPaymentSchedule = true, long? PremisesId = null);
    public record BillInput(string BillNo, DateOnly? BillDate, decimal? VatRate);

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] PageQuery q, [FromQuery] long? buildingId, [FromQuery] long? vendorId, [FromQuery] string? status,
        [FromQuery] long? premisesId, CancellationToken ct)
    {
        await LoadLookups();
        var query = Db.AmcContracts.AsNoTracking().Where(a => Me.IsAdmin || Me.BranchIds.Count == 0 || Me.BranchIds.Contains(a.BranchId));
        // a restaurant's own AMC is not an AMC of its host building
        if (premisesId != null) query = query.Where(a => a.PremisesId == premisesId);
        else if (buildingId != null) query = query.Where(a => a.BuildingId == buildingId && a.PremisesId == null);
        if (vendorId != null) query = query.Where(a => a.VendorId == vendorId);
        if (!string.IsNullOrEmpty(status)) { var s = await Lookups.IdOrNullAsync(LookupTypes.AmcStatus, status); query = query.Where(a => a.StatusId == s); }
        if (!string.IsNullOrWhiteSpace(q.Search)) query = query.Where(a => a.ContractNo.Contains(q.Search) || (a.Vendor!.Party!.NameAr ?? "").Contains(q.Search) || (a.Vendor.Party!.NameEn ?? "").Contains(q.Search));
        var page = await query.OrderByDescending(a => a.StartDate).ToPagedAsync(q, ct);
        return Ok(new PagedResult<object>(await ToDtos(page.Items), page.Total, page.Page, page.PageSize));
    }

    /// <summary>Recognise the AMC revenue earned up to a date (default today): deferred revenue → maintenance revenue, per month. The daily job runs it too.</summary>
    [HttpPost("recognize-revenue")]
    [RequirePermission("accounting.post")]
    public async Task<IActionResult> RecognizeRevenue([FromQuery] DateOnly? asOf) =>
        Ok(await HttpContext.RequestServices.GetRequiredService<AmcRevenueService>().RecognizeAsync(asOf));

    [HttpGet("{id:long}")]
    public async Task<IActionResult> Get(long id)
    {
        await LoadLookups();
        var a = await Db.AmcContracts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id) ?? throw new NotFoundException("AmcContract", id);
        EnsureBranchAccess(a.BranchId);
        return Ok((await ToDtos(new[] { a }))[0]);
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] AmcInput input)
    {
        var b = await Db.Buildings.FirstOrDefaultAsync(x => x.Id == input.BuildingId) ?? throw new NotFoundException("Building", input.BuildingId);
        EnsureBranchAccess(b.BranchId);
        Validate(input);
        // restaurant AMC: linked to the restaurant (it is inside another building); a villa uses its own host building (PremisesId stays NULL)
        long? premisesId = null; long? premisesOwner = null;
        if (input.PremisesId != null)
        {
            var p = await Db.Premises.AsNoTracking().FirstOrDefaultAsync(x => x.Id == input.PremisesId) ?? throw new NotFoundException("Premises", input.PremisesId.Value);
            if (p.BuildingId != b.Id) throw new AppException("The restaurant / villa is not in this building.");
            if (p is Restaurant) { premisesId = p.Id; premisesOwner = p.OwnerPartyId; }
        }
        await using var tx = await Db.Database.BeginTransactionAsync();
        var a = new AmcContract { BranchId = b.BranchId, BuildingId = b.Id, PremisesId = premisesId, ContractNo = await Numbers.NextAsync(NumberPrefixes.Amc, date: input.StartDate), IsActive = true };
        await Apply(a, premisesOwner != null && input.OwnerPartyId == null ? input with { OwnerPartyId = premisesOwner } : input);
        Db.AmcContracts.Add(a);
        await Db.SaveChangesAsync();
        await ReplaceChildren(a, input, replaceSchedule: true);
        if (input.GenerateVisits) await GenerateVisits(a);
        Activity.Log("amc_contract", a.Id, "create", $"AMC {a.ContractNo} created", a.BuildingId, a.BranchId);
        await Db.SaveChangesAsync();
        await tx.CommitAsync();
        // only the first instalment is invoiced by the system (now when already due, else by the daily job on its date); staff issue the others
        var issued = 0; string? invoiceWarning = null;
        try { issued = await OwnerBilling.IssueFirstAmcAsync(a.Id); }
        catch (AppException ex) { invoiceWarning = ex.Message; }
        return CreatedAtAction(nameof(Get), new { id = a.Id }, new { a.Id, a.ContractNo, invoicesIssued = issued, invoiceWarning });
    }

    public record RenewAmcInput(DateOnly? StartDate, DateOnly? EndDate, decimal? AnnualValue, string? VisitFrequency, string? Notes);

    /// <summary>
    /// Renew a contract: a new AMC contract for the next period (default: the day after the old end date, for one year) with the same
    /// provider, client, value, visit frequency, scope and terms. Visits and the payment schedule are generated for the new period.
    /// </summary>
    [HttpPost("{id:long}/renew")]
    public async Task<IActionResult> Renew(long id, [FromBody] RenewAmcInput input)
    {
        var a = await Db.AmcContracts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id) ?? throw new NotFoundException("AmcContract", id);
        EnsureBranchAccess(a.BranchId);
        var start = input.StartDate ?? a.EndDate!.Value.AddDays(1);
        var end = input.EndDate ?? start.AddYears(1).AddDays(-1);
        if (end <= start) throw new AppException("The end date must be after the start date.");
        if (input.AnnualValue != null && input.AnnualValue != a.AnnualValue) ContractGuard.EnsurePrice(Me);
        if (await Db.AmcContracts.AnyAsync(x => x.BuildingId == a.BuildingId && x.PremisesId == a.PremisesId && x.Id != id && x.IsActive && x.StartDate <= end && x.EndDate >= start))
            throw new BusinessRuleException("Another active AMC contract already covers this period for the building.");
        // same number of instalments per year as the old contract
        var oldPlan = await Db.AmcPaymentSchedules.AsNoTracking().Where(s => s.ContractId == id).Select(s => new { s.DueDate, s.PeriodStart }).ToListAsync();
        var value = input.AnnualValue ?? a.AnnualValue ?? 0;
        var perYear = AmcPlan.PerYear(a.StartDate, a.EndDate ?? a.StartDate.AddYears(1), oldPlan.Select(s => s.PeriodStart ?? s.DueDate).ToList());
        var plan = value > 0 ? PlanLines(start, end, value, perYear) : new List<ScheduleInput>();
        var inc = await LkId(LookupTypes.ScopeItemType, "included");
        var scope = await Db.AmcScopeItems.AsNoTracking().Where(s => s.ContractId == id).ToListAsync();
        var terms = await Db.ContractTerms.AsNoTracking().Where(t => t.ContractType == "amc" && t.ContractId == id).OrderBy(t => t.SortOrder).ToListAsync();
        var renewed = new AmcInput(a.BuildingId!.Value, a.VendorId, a.OwnerPartyId, start, end, input.AnnualValue ?? a.AnnualValue,
            input.VisitFrequency ?? await Lookups.CodeAsync(a.VisitFrequencyId), null, a.ResponseTimeHours, a.EmergencyIncluded, null,
            input.Notes ?? $"Renewal of {a.ContractNo}",
            scope.Where(s => s.ItemTypeId == inc).Select(s => s.Description).ToList(),
            scope.Where(s => s.ItemTypeId != inc).Select(s => s.Description).ToList(),
            terms.Select(t => new TermInput(t.Category, t.TextAr, t.SourceId)).ToList(),
            null, plan, AutoPaymentSchedule: false, PremisesId: a.PremisesId);
        var result = await Create(renewed);
        Activity.Log("amc_contract", a.Id, "renew", $"AMC {a.ContractNo} renewed for {start:yyyy-MM-dd} → {end:yyyy-MM-dd}", a.BuildingId, a.BranchId);
        await Db.SaveChangesAsync();
        return result;
    }

    /// <summary>Update the contract. Scope / terms are replaced when sent; the payment plan can be replaced only while none of it is invoiced.</summary>
    [HttpPut("{id:long}")]
    public async Task<IActionResult> Update(long id, [FromBody] AmcInput input)
    {
        var a = await Db.AmcContracts.FirstOrDefaultAsync(x => x.Id == id) ?? throw new NotFoundException("AmcContract", id);
        EnsureBranchAccess(a.BranchId);
        Validate(input);
        ContractGuard.EnsureNotSigned(a);
        if (input.AnnualValue != a.AnnualValue || input.PaymentSchedule != null) ContractGuard.EnsurePrice(Me);
        await using var tx = await Db.Database.BeginTransactionAsync();
        await Apply(a, input);
        await ReplaceChildren(a, input, replaceSchedule: input.PaymentSchedule != null);
        await Db.SaveChangesAsync();
        await tx.CommitAsync();
        return NoContent();
    }

    /// <summary>CancelLineIds: instalments already due that will not be invoiced, when the contract is terminated.</summary>
    public record AmcStatusInput(string Status, List<long>? CancelLineIds = null, string? Reason = null);
    public record LineDateInput(DateOnly DueDate, string Reason);
    public record LineReasonInput(string Reason);

    /// <summary>Instalments of the contract that are neither invoiced, billed nor cancelled.</summary>
    private IQueryable<AmcPaymentSchedule> OpenLines(long contractId)
    {
        var cancelled = Db.LookupValues.Where(v => v.Code == "cancelled" && v.LookupType!.Code == LookupTypes.AmcPaymentStatus).Select(v => v.Id);
        return Db.AmcPaymentSchedules.Where(s => s.ContractId == contractId && s.InvoiceId == null && s.VendorBillId == null && (s.StatusId == null || !cancelled.Contains(s.StatusId.Value)));
    }

    private async Task<(AmcContract A, AmcPaymentSchedule Line)> OpenLineAsync(long id, long lineId)
    {
        var a = await Db.AmcContracts.FirstOrDefaultAsync(x => x.Id == id) ?? throw new NotFoundException("AmcContract", id);
        EnsureBranchAccess(a.BranchId);
        if (!await Db.AmcPaymentSchedules.AnyAsync(s => s.Id == lineId && s.ContractId == id)) throw new NotFoundException("Instalment", lineId);
        // same row lock as issuing: a date change or a cancellation never overlaps with an invoice being issued
        await Db.Database.ExecuteSqlInterpolatedAsync($"UPDATE amc_payment_schedule SET updated_at = updated_at WHERE id = {lineId}");
        var line = await OpenLines(id).FirstOrDefaultAsync(s => s.Id == lineId)
                   ?? throw new BusinessRuleException("This instalment is already invoiced or cancelled. هذه الدفعة مفوترة أو ملغاة.");
        return (a, line);
    }

    private static string Note(string? notes, string text) => $"{notes}\n{Today:yyyy-MM-dd}: {text}".Trim();

    private async Task CancelLineAsync(AmcContract a, AmcPaymentSchedule s, string reason)
    {
        s.StatusId = await LkId(LookupTypes.AmcPaymentStatus, "cancelled");
        s.Notes = Note(s.Notes, reason);
        Activity.Log("amc_contract", a.Id, "instalment_cancel", $"{a.ContractNo}: {s.Label} ({s.DueDate:yyyy-MM-dd}) cancelled: {reason}", a.BuildingId, a.BranchId);
    }

    /// <summary>
    /// Move the invoice date of an instalment that is not invoiced yet (signed contracts too: the price and the service period do not change).
    /// The service periods are fixed first, so the revenue months stay the same.
    /// </summary>
    [HttpPost("{id:long}/schedule/{lineId:long}/date")]
    [RequirePermission("amc.manage")]
    public async Task<IActionResult> ChangeInstalmentDate(long id, long lineId, [FromBody] LineDateInput input)
    {
        if (string.IsNullOrWhiteSpace(input.Reason)) throw new AppException("Enter the reason. اكتب السبب.");
        await using var tx = await Db.Database.BeginTransactionAsync();
        var (a, line) = await OpenLineAsync(id, lineId);
        if (input.DueDate < a.StartDate || input.DueDate > a.EndDate) throw new AppException("The date must be inside the contract period. يجب أن يكون التاريخ داخل مدة العقد.");
        if (input.DueDate == line.DueDate) throw new AppException("Choose a different date. اختر تاريخاً مختلفاً.");
        var all = await Db.AmcPaymentSchedules.Where(s => s.ContractId == id).ToListAsync();
        var periods = OwnerBillingService.AmcPeriods(a, all);
        foreach (var s in all) (s.PeriodStart, s.PeriodEnd) = periods[s.Id];
        var text = $"{line.DueDate:yyyy-MM-dd} → {input.DueDate:yyyy-MM-dd}: {input.Reason.Trim()}";
        line.DueDate = input.DueDate; line.LastReminderOn = null; line.Notes = Note(line.Notes, text);
        Activity.Log("amc_contract", a.Id, "instalment_date", $"{a.ContractNo}: {line.Label} {text}", a.BuildingId, a.BranchId);
        await Db.SaveChangesAsync();
        await tx.CommitAsync();
        return NoContent();
    }

    /// <summary>Cancel an instalment that will not be invoiced (e.g. left over after the contract ended). Its reminders stop.</summary>
    [HttpPost("{id:long}/schedule/{lineId:long}/cancel")]
    [RequirePermission("amc.manage")]
    public async Task<IActionResult> CancelInstalment(long id, long lineId, [FromBody] LineReasonInput input)
    {
        if (string.IsNullOrWhiteSpace(input.Reason)) throw new AppException("Enter the reason. اكتب السبب.");
        await using var tx = await Db.Database.BeginTransactionAsync();
        var (a, line) = await OpenLineAsync(id, lineId);
        await CancelLineAsync(a, line, input.Reason.Trim());
        await Db.SaveChangesAsync();
        await tx.CommitAsync();
        return NoContent();
    }

    [HttpPatch("{id:long}/status")]
    public async Task<IActionResult> SetStatus(long id, [FromBody] AmcStatusInput input)
    {
        var a = await Db.AmcContracts.FirstOrDefaultAsync(x => x.Id == id) ?? throw new NotFoundException("AmcContract", id);
        EnsureBranchAccess(a.BranchId);
        var wasTerminated = await Lookups.CodeAsync(a.StatusId) == "terminated";
        a.StatusId = await Lk(LookupTypes.AmcStatus, null, input.Status, true, "status");
        a.IsActive = input.Status is "active" or "pending";
        if (input.Status == "terminated")
        {
            var scheduled = await Lookups.IdOrNullAsync(LookupTypes.VisitStatus, "scheduled");
            var cancelled = await LkId(LookupTypes.VisitStatus, "cancelled");
            await Db.MaintenanceVisits.Where(v => v.AmcContractId == id && v.StatusId == scheduled && v.ScheduledDate >= Today).ForEachAsync(v => v.StatusId = cancelled);
            // instalments not invoiced: later ones are cancelled; of those already due only the ones the user chose (the rest wait to be invoiced)
            var chosen = input.CancelLineIds ?? new();
            var open = await OpenLines(id).Where(s => s.DueDate > Today || chosen.Contains(s.Id)).ToListAsync();
            foreach (var s in open) await CancelLineAsync(a, s, string.IsNullOrWhiteSpace(input.Reason) ? "contract terminated" : input.Reason.Trim());
        }
        else if (wasTerminated && a.IsActive)
        {
            // terminated by mistake: its later instalments come back to the plan
            var pendingLine = await LkId(LookupTypes.AmcPaymentStatus, "pending");
            var lineCancelled = await OwnerBilling.CancelledAmcLineAsync();
            await Db.AmcPaymentSchedules.Where(s => s.ContractId == id && s.StatusId == lineCancelled && s.DueDate > Today)
                .ForEachAsync(s => { s.StatusId = pendingLine; s.LastReminderOn = null; });
        }
        Activity.Log("amc_contract", a.Id, "status_change", $"AMC {a.ContractNo} → {input.Status}", a.BuildingId, a.BranchId);
        await Db.SaveChangesAsync();
        return NoContent();
    }

    [HttpDelete("{id:long}")]
    public async Task<IActionResult> Delete(long id)
    {
        var a = await Db.AmcContracts.FirstOrDefaultAsync(x => x.Id == id) ?? throw new NotFoundException("AmcContract", id);
        if (await Db.AmcPaymentSchedules.AnyAsync(s => s.ContractId == id && s.VendorBillId != null)) throw new BusinessRuleException("The contract has billed instalments.");
        var completed = await Lookups.IdOrNullAsync(LookupTypes.VisitStatus, "completed");
        if (await Db.MaintenanceVisits.AnyAsync(v => v.AmcContractId == id && v.StatusId == completed)) throw new BusinessRuleException("The contract has completed visits; terminate it instead.");
        ContractGuard.EnsureNotSigned(a);
        Db.AmcContracts.Remove(a);
        await Db.SaveChangesAsync();
        return NoContent();
    }

    /// <summary>Turn a payment-schedule instalment into a vendor bill (A/P).</summary>
    [HttpPost("{id:long}/payment-schedule/{scheduleId:long}/bill")]
    [RequirePermission("payables.manage")]
    public async Task<IActionResult> BillInstalment(long id, long scheduleId, [FromBody] BillInput input)
    {
        var a = await Db.AmcContracts.FirstOrDefaultAsync(x => x.Id == id) ?? throw new NotFoundException("AmcContract", id);
        var s = await Db.AmcPaymentSchedules.FirstOrDefaultAsync(x => x.Id == scheduleId && x.ContractId == id) ?? throw new NotFoundException("AmcPaymentSchedule", scheduleId);
        if (s.VendorBillId != null) throw new BusinessRuleException("This instalment is already billed.");
        await using var tx = await Db.Database.BeginTransactionAsync();
        var bill = await HttpContext.RequestServices.GetRequiredService<BillingService>().CreateVendorBillAsync(a.BranchId, a.VendorId, input.BillNo.Trim(),
            input.BillDate ?? Today, s.DueDate, "amc_contract", a.Id,
            new[] { new BillingService.BillLineInput("maintenance", null, $"AMC {a.ContractNo} – {s.Label}", 1, "each", s.Amount, input.VatRate, null) }, null, a.CurrencyId, a.BuildingId);
        s.VendorBillId = bill.Id;
        s.StatusId = await LkId(LookupTypes.AmcPaymentStatus, "billed");
        await Db.SaveChangesAsync();
        await tx.CommitAsync();
        return Ok(new { bill.Id, bill.TotalAmount });
    }

    // ------------------------------------------------------------------ helpers

    // ------------------------------------------------------------------ client invoices (our company → building owner)

    public record IssueInvoiceInput(DateOnly? IssueDate);

    /// <summary>
    /// Issue the invoice of one instalment to the client (the signing owner). Not allowed before the instalment date —
    /// the invoice date is the instalment date (or a later date given by the user, never before it).
    /// </summary>
    [HttpPost("{id:long}/schedule/{lineId:long}/invoice")]
    public async Task<IActionResult> IssueInstalmentInvoice(long id, long lineId, [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] IssueInvoiceInput? input)
    {
        var a = await Db.AmcContracts.FirstOrDefaultAsync(x => x.Id == id) ?? throw new NotFoundException("AmcContract", id);
        EnsureBranchAccess(a.BranchId);
        var line = await Db.AmcPaymentSchedules.FirstOrDefaultAsync(s => s.Id == lineId && s.ContractId == id) ?? throw new NotFoundException("Instalment", lineId);
        await using var tx = await Db.Database.BeginTransactionAsync();
        var inv = await IssueLineAsync(a, line, input?.IssueDate);
        await tx.CommitAsync();
        return Ok(new { inv.Id, inv.InvoiceNo, inv.IssueDate, inv.DueDate, inv.TotalAmount });
    }

    /// <summary>Issue the invoices of every instalment whose date has come (and that is not invoiced yet).</summary>
    [HttpPost("{id:long}/invoice-due")]
    public async Task<IActionResult> IssueDueInvoices(long id)
    {
        var a = await Db.AmcContracts.FirstOrDefaultAsync(x => x.Id == id) ?? throw new NotFoundException("AmcContract", id);
        EnsureBranchAccess(a.BranchId);
        var lines = await OpenLines(id).Where(s => s.DueDate <= Today)
            .OrderBy(s => s.DueDate).ToListAsync();
        if (lines.Count == 0) throw new BusinessRuleException("No instalment is due for invoicing yet.");
        await using var tx = await Db.Database.BeginTransactionAsync();
        var issued = new List<object>();
        foreach (var line in lines)
        {
            var inv = await IssueLineAsync(a, line, null);
            issued.Add(new { inv.Id, inv.InvoiceNo, inv.TotalAmount });
        }
        await tx.CommitAsync();
        return Ok(issued);
    }

    private OwnerBillingService OwnerBilling => HttpContext.RequestServices.GetRequiredService<OwnerBillingService>();

    private Task<Invoice> IssueLineAsync(AmcContract a, AmcPaymentSchedule line, DateOnly? issueDate) => OwnerBilling.IssueAmcLineAsync(a, line, issueDate);

    /// <summary>
    /// The client of an AMC contract is the signing owner (a party). Invoices are addressed to customer accounts (tenant table),
    /// so the owner gets one: matched by Emirates ID, otherwise by name + phone, otherwise created from the party.
    /// </summary>
    private Task<long> OwnerCustomerIdAsync(AmcContract a) => OwnerBilling.OwnerCustomerIdAsync(a.BranchId, a.BuildingId!.Value, a.OwnerPartyId, $"AMC {a.ContractNo}");

    /// <summary>Our company as the AMC service provider: the vendor row coded «OWN-COMPANY», created from the company record when missing.</summary>
    private async Task<long> OwnCompanyVendorIdAsync()
    {
        var id = await Db.Vendors.Where(v => v.Party!.PartyCode == "OWN-COMPANY").Select(v => (long?)v.Id).FirstOrDefaultAsync();
        if (id != null) return id.Value;
        var c = await Db.Companies.AsNoTracking().OrderBy(x => x.Id).FirstOrDefaultAsync() ?? throw new BusinessRuleException("Set up the company record first.");
        var parties = HttpContext.RequestServices.GetRequiredService<PartyService>();
        var p = await parties.NewAsync(null, new PartyService.PartyInput
        {
            PartyType = "company", NameEn = c.NameEn, NameAr = c.NameAr, Phone = c.Phone, Email = c.Email, Address = c.Address, TaxNumber = c.Trn,
        });
        p.PartyCode = "OWN-COMPANY";
        var v = await parties.EnsureVendorAsync(p, null, await LkId(LookupTypes.VendorType, "maintenance_vendor"));
        return v.Id;
    }

    /// <summary>Our company (second party of every AMC contract) — for the contract form.</summary>
    [HttpGet("our-company")]
    [RequirePermission("dashboard.view")]
    public async Task<IActionResult> OurCompany()
    {
        var c = await Db.Companies.AsNoTracking().OrderBy(x => x.Id).FirstOrDefaultAsync();
        if (c == null) return Ok(null);
        return Ok(new { c.Id, c.Code, name = c.NameAr, c.NameAr, c.NameEn, c.Phone, c.Email, c.Address, c.Trn, c.Website });
    }

    private static void Validate(AmcInput i)
    {
        if (i.EndDate <= i.StartDate) throw new AppException("End date must be after the start date.");
        if (i.PaymentSchedule is not { Count: > 0 } plan) return;
        if (plan.Any(p => p.Amount <= 0)) throw new AppException("Every instalment needs an amount. أدخل مبلغ كل دفعة.");
        if (plan.Any(p => p.DueDate < i.StartDate || p.DueDate > i.EndDate)) throw new AppException("Instalment dates must be inside the contract period. يجب أن تكون تواريخ الدفعات داخل مدة العقد.");
        if (plan.Any(p => p.PeriodStart > p.PeriodEnd)) throw new AppException("The period of an instalment ends before it starts.");
        // the value is per year: the first year must match it; later years may have another price. A contract shorter than a year is charged for its part.
        if (i.AnnualValue == null || i.EndDate < i.StartDate.AddYears(1).AddDays(-AmcPlan.MinPeriodDays)) return;
        var firstYear = plan.Where(p => (p.PeriodStart ?? p.DueDate) < i.StartDate.AddYears(1)).Sum(p => p.Amount);
        if (firstYear != i.AnnualValue)
            throw new AppException($"The instalments of the first year ({firstYear}) must equal the annual value ({i.AnnualValue}). مجموع دفعات السنة الأولى يجب أن يساوي القيمة السنوية.");
    }

    private static List<ScheduleInput> PlanLines(DateOnly start, DateOnly end, decimal annual, int perYear)
    {
        var lines = AmcPlan.Build(start, end, annual, perYear);
        return lines.Select(l => new ScheduleInput(lines.Count == 1 ? "الدفعة الكاملة" : $"دفعة {l.No}", l.PeriodStart, l.Amount, null, l.PeriodStart, l.PeriodEnd)).ToList();
    }

    private async Task Apply(AmcContract a, AmcInput i)
    {
        var vendorId = i.VendorId ?? await OwnCompanyVendorIdAsync();
        if (!await Db.Vendors.AnyAsync(v => v.Id == vendorId)) throw new NotFoundException("Vendor", vendorId);
        a.VendorId = vendorId; a.OwnerPartyId = i.OwnerPartyId ?? await Db.BuildingOwners.Where(o => o.BuildingId == a.BuildingId && o.IsPrimary).Select(o => (long?)o.PartyId).FirstOrDefaultAsync();
        a.StartDate = i.StartDate; a.EndDate = i.EndDate; a.AnnualValue = i.AnnualValue;
        a.CurrencyId ??= await Db.Currencies.Where(c => c.Code == "AED").Select(c => (long?)c.Id).FirstOrDefaultAsync();
        a.VisitFrequencyId = await Lk(LookupTypes.VisitFrequency, null, i.VisitFrequency ?? "quarterly", field: "visitFrequency");
        a.VisitsTotal = i.VisitsTotal ?? (short)VisitDates(i.StartDate, i.EndDate, i.VisitFrequency ?? "quarterly").Count;
        a.ResponseTimeHours = i.ResponseTimeHours; a.EmergencyIncluded = i.EmergencyIncluded; a.Notes = i.Notes;
        var status = i.Status ?? (i.StartDate > Today ? "pending" : "active");
        a.StatusId = await Lk(LookupTypes.AmcStatus, null, status, field: "status");
        a.IsActive = status is "active" or "pending";
    }

    private async Task ReplaceChildren(AmcContract a, AmcInput i, bool replaceSchedule)
    {
        if (i.Scope != null || i.ExcludedScope != null)
        {
            Db.AmcScopeItems.RemoveRange(await Db.AmcScopeItems.Where(s => s.ContractId == a.Id).ToListAsync());
            var inc = await LkId(LookupTypes.ScopeItemType, "included");
            var exc = await LkId(LookupTypes.ScopeItemType, "excluded");
            foreach (var s in (i.Scope ?? new()).Where(x => !string.IsNullOrWhiteSpace(x))) Db.AmcScopeItems.Add(new AmcScopeItem { ContractId = a.Id, ItemTypeId = inc, Description = s.Trim() });
            foreach (var s in (i.ExcludedScope ?? new()).Where(x => !string.IsNullOrWhiteSpace(x))) Db.AmcScopeItems.Add(new AmcScopeItem { ContractId = a.Id, ItemTypeId = exc, Description = s.Trim() });
        }
        if (i.Terms != null || i.CustomTerms != null)
        {
            // terms live in contract_term (contract_type «amc»), like every other contract
            Db.ContractTerms.RemoveRange(await Db.ContractTerms.Where(t => t.ContractType == "amc" && t.ContractId == a.Id).ToListAsync());
            var ids = (i.Terms ?? new()).Where(x => x.TemplateId != null).Select(x => x.TemplateId!.Value).ToList();
            var setup = await Db.ContractTerms.IgnoreQueryFilters().Where(t => ids.Contains(t.Id) && t.ContractId == null).ToDictionaryAsync(t => t.Id);
            var order = 0;
            foreach (var t in (i.Terms ?? new()).Where(x => !string.IsNullOrWhiteSpace(x.Text)))
            {
                var src = t.TemplateId != null && setup.TryGetValue(t.TemplateId.Value, out var st) ? st : null;
                var text = t.Text.Trim();
                Db.ContractTerms.Add(new ContractTerm
                {
                    ContractType = "amc", ContractId = a.Id, SourceId = src?.Id, Category = (t.Type ?? src?.Category ?? "general").Trim().ToLowerInvariant(),
                    TextAr = text, IsCustom = src == null, IsModified = src != null && src.TextAr.Trim() != text && src.TextEn?.Trim() != text, SortOrder = (++order) * 10,
                });
            }
            foreach (var t in (i.CustomTerms ?? new()).Where(x => !string.IsNullOrWhiteSpace(x)))
                Db.ContractTerms.Add(new ContractTerm { ContractType = "amc", ContractId = a.Id, Category = "other", TextAr = t.Trim(), IsCustom = true, SortOrder = (++order) * 10 });
        }
        if (replaceSchedule)
        {
            if (await Db.AmcPaymentSchedules.AnyAsync(s => s.ContractId == a.Id && (s.InvoiceId != null || s.VendorBillId != null)))
                throw new BusinessRuleException("Part of the payment plan is already invoiced, so the plan cannot be replaced. جزء من خطة الدفع مفوتر ولا يمكن استبدالها.");
            Db.AmcPaymentSchedules.RemoveRange(await Db.AmcPaymentSchedules.Where(s => s.ContractId == a.Id && s.VendorBillId == null).ToListAsync());
            var pending = await LkId(LookupTypes.AmcPaymentStatus, "pending");
            var lines = i.PaymentSchedule ?? new();
            if (lines.Count == 0 && i.AutoPaymentSchedule && (a.AnnualValue ?? 0) > 0)
            {
                // default: one instalment per quarter in every contract year
                lines = PlanLines(a.StartDate, a.EndDate!.Value, a.AnnualValue!.Value, 4);
            }
            foreach (var s in lines) Db.AmcPaymentSchedules.Add(new AmcPaymentSchedule { ContractId = a.Id, Label = s.Label, DueDate = s.DueDate, Amount = s.Amount, StatusId = pending, Notes = s.Notes, PeriodStart = s.PeriodStart, PeriodEnd = s.PeriodEnd });
        }
        await Db.SaveChangesAsync();
    }

    internal static List<DateOnly> VisitDates(DateOnly start, DateOnly end, string frequency)
    {
        var months = frequency switch { "monthly" => 1, "bimonthly" => 2, "quarterly" => 3, "semi_annual" => 6, "annual" => 12, _ => 3 };
        return AmcPlan.Starts(start, end, months);   // every contract year
    }

    private async Task GenerateVisits(AmcContract a)
    {
        var freq = await Lookups.CodeAsync(a.VisitFrequencyId) ?? "quarterly";
        var scheduled = await LkId(LookupTypes.VisitStatus, "scheduled");
        var preventive = await LkId(LookupTypes.VisitType, "preventive");
        var template = await Db.ChecklistTemplates.Where(t => t.VisitTypeId == preventive && t.IsActive).Select(t => (long?)t.Id).FirstOrDefaultAsync();
        var n = 0;
        foreach (var d in VisitDates(a.StartDate, a.EndDate!.Value, freq).Take(a.VisitsTotal ?? int.MaxValue))
        {
            n++;
            var v = new MaintenanceVisit
            {
                BranchId = a.BranchId, VisitNo = await Numbers.NextAsync(NumberPrefixes.Visit, date: d), AmcContractId = a.Id, BuildingId = a.BuildingId!.Value,
                VisitTypeId = preventive, PeriodLabel = freq == "quarterly" ? $"Q{(d.Month - 1) / 3 + 1} {d.Year}" : $"{d:MMM yyyy}",
                ScheduledDate = d, StatusId = scheduled,
                VendorContactId = await Db.VendorContacts.Where(c => c.VendorId == a.VendorId && c.IsDefault).Select(c => (long?)c.Id).FirstOrDefaultAsync(),
            };
            Db.MaintenanceVisits.Add(v);
            await Db.SaveChangesAsync();
            if (template != null) await MaintenanceVisitsController.CopyChecklist(Db, v.Id, template.Value);
        }
    }

    private async Task<List<object>> ToDtos(IReadOnlyList<AmcContract> list)
    {
        var ids = list.Select(a => a.Id).ToList();
        var vendorIds = list.Select(a => a.VendorId).Distinct().ToList();
        var vendors = await Db.Vendors.AsNoTracking().Where(v => vendorIds.Contains(v.Id)).ToDictionaryAsync(v => v.Id);
        var contacts = await Db.VendorContacts.AsNoTracking().Where(c => vendorIds.Contains(c.VendorId)).OrderByDescending(c => c.IsDefault).ToListAsync();
        var partyIds = list.Where(a => a.OwnerPartyId != null).Select(a => a.OwnerPartyId!.Value).Distinct().ToList();
        var parties = await Db.Parties.AsNoTracking().Where(p => partyIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id);
        var partyContacts = await Db.PartyContacts.AsNoTracking().Where(c => partyIds.Contains(c.PartyId)).ToListAsync();
        var scope = await Db.AmcScopeItems.AsNoTracking().Where(s => ids.Contains(s.ContractId)).ToListAsync();
        var terms = (await Db.ContractTerms.AsNoTracking().Where(t => t.ContractType == "amc" && t.ContractId != null && ids.Contains(t.ContractId.Value))
                .OrderBy(t => t.SortOrder).ToListAsync())
            .Select(t => new { ContractId = t.ContractId!.Value, Description = t.TextAr, t.IsCustom }).ToList();
        var schedule = await Db.AmcPaymentSchedules.AsNoTracking().Where(s => ids.Contains(s.ContractId)).OrderBy(s => s.DueDate).ToListAsync();
        var visits = await Db.MaintenanceVisits.AsNoTracking().Where(v => ids.Contains(v.AmcContractId)).OrderBy(v => v.ScheduledDate).ToListAsync();
        var buildings = await Db.Buildings.AsNoTracking().Where(b => list.Select(a => a.BuildingId).Contains(b.Id)).ToDictionaryAsync(b => b.Id);
        // restaurant AMCs: the restaurant; villa AMCs: the villa that owns the building (shown instead of a plain building)
        var bIds = list.Select(a => a.BuildingId).ToList();
        var sites = await Db.Premises.AsNoTracking().Where(p => list.Select(a => a.PremisesId).Contains(p.Id) || (p.PremisesType == PremisesTypes.Villa && bIds.Contains(p.BuildingId)))
            .Select(p => new { p.Id, p.Code, p.NameEn, p.NameAr, p.PremisesType, p.BuildingId }).ToListAsync();
        var billing = HttpContext.RequestServices.GetRequiredService<BillingService>();
        var paidBills = await billing.PaidByBillAsync(schedule.Where(s => s.VendorBillId != null).Select(s => s.VendorBillId!.Value));
        var bills = await Db.VendorBills.AsNoTracking().Where(b => schedule.Select(s => s.VendorBillId).Contains(b.Id)).ToDictionaryAsync(b => b.Id, b => b.TotalAmount ?? 0);
        var emailType = await Lookups.IdOrNullAsync(LookupTypes.ContactType, "email");
        // client invoices of the instalments
        var invIds = schedule.Where(s => s.InvoiceId != null).Select(s => s.InvoiceId!.Value).ToList();
        var invoices = await Db.Invoices.AsNoTracking().Where(i => invIds.Contains(i.Id))
            .Select(i => new { i.Id, i.InvoiceNo, i.IssueDate, i.DueDate, i.TotalAmount, i.TenantId }).ToDictionaryAsync(i => i.Id);
        var paidInv = await billing.PaidByInvoiceAsync(invIds);
        var vatRate = billing.DefaultVatRate;
        var dueDays = billing.DueDays;
        var lineCancelled = await OwnerBilling.CancelledAmcLineAsync();
        var autoLines = (await OwnerBilling.AutoIssueLinesAsync(list.Count == 1 ? list[0].Id : null)).Select(x => x.LineId).ToHashSet();

        return list.Select(a =>
        {
            var v = vendors.GetValueOrDefault(a.VendorId);
            var vc = contacts.FirstOrDefault(c => c.VendorId == a.VendorId);
            var p = a.OwnerPartyId == null ? null : parties.GetValueOrDefault(a.OwnerPartyId.Value);
            var pcs = partyContacts.Where(c => c.PartyId == a.OwnerPartyId).ToList();
            var mv = visits.Where(x => x.AmcContractId == a.Id).ToList();
            var done = mv.Where(x => Code(x.StatusId) == "completed").OrderBy(x => x.VisitDate ?? x.ScheduledDate).ToList();
            var next = mv.Where(x => Code(x.StatusId) is "scheduled" or "in_progress" && x.ScheduledDate >= Today).OrderBy(x => x.ScheduledDate).FirstOrDefault();
            var b = buildings.GetValueOrDefault(a.BuildingId!.Value);
            var periods = OwnerBillingService.AmcPeriods(a, schedule.Where(s => s.ContractId == a.Id));
            var site = a.PremisesId != null ? sites.FirstOrDefault(x => x.Id == a.PremisesId) : sites.FirstOrDefault(x => x.PremisesType == PremisesTypes.Villa && x.BuildingId == a.BuildingId);
            return (object)new
            {
                a.Id, a.ContractNo, a.BuildingId, buildingCode = b?.Code, building = Loc(b?.NameEn, b?.NameAr), a.PremisesId,
                siteId = site?.Id, siteType = site?.PremisesType, siteCode = site?.Code, site = site == null ? null : Loc(site.NameEn, site.NameAr),
                vendorId = a.VendorId, vendor = Loc(v?.Party!.NameEn, v?.Party!.NameAr), vendorContact = vc == null ? v?.Party!.Phone : $"{Loc(vc.NameEn, vc.NameAr)} {vc.Phone}".Trim(),
                vendorEmail = vc?.Email ?? v?.Party!.Email, ownerPartyId = a.OwnerPartyId, ownerName = Loc(p?.NameEn, p?.NameAr),
                ownerPhone = pcs.FirstOrDefault(c => c.ContactTypeId != emailType)?.Value, ownerEmail = pcs.FirstOrDefault(c => c.ContactTypeId == emailType)?.Value,
                a.StartDate, a.EndDate, a.IsSigned, a.SignedOn, a.AnnualValue, currency = "AED", status = Code(a.StatusId), statusLabel = Label(a.StatusId),
                scope = scope.Where(s => s.ContractId == a.Id && Code(s.ItemTypeId) == "included").Select(s => s.Description),
                excludedScope = scope.Where(s => s.ContractId == a.Id && Code(s.ItemTypeId) == "excluded").Select(s => s.Description),
                visitFrequency = Code(a.VisitFrequencyId), visitsTotal = a.VisitsTotal, visitSchedule = mv.Select(x => x.ScheduledDate),
                visits = mv.Select(x => new { x.Id, x.VisitNo, x.ScheduledDate, x.VisitDate, x.PeriodLabel, status = Code(x.StatusId) }),
                // status: scheduled (date not reached) → ready (date reached, not invoiced) → issued → partial → paid; overdue = invoice due date passed with a balance
                paymentSchedule = schedule.Where(s => s.ContractId == a.Id).Select(s =>
                {
                    var inv = s.InvoiceId == null ? null : invoices.GetValueOrDefault(s.InvoiceId.Value);
                    if (inv != null)
                    {
                        var total = inv.TotalAmount ?? 0;
                        var paid = paidInv.GetValueOrDefault(inv.Id);
                        var balance = Math.Max(0, total - paid);
                        var st = total > 0 && balance <= 0 ? "paid" : Today > inv.DueDate ? "overdue" : paid > 0 ? "partial" : "issued";
                        return (object)new
                        {
                            s.Id, s.DueDate, s.Amount, s.Label, s.VendorBillId, invoiceId = (long?)inv.Id, inv.InvoiceNo, issueDate = (DateOnly?)inv.IssueDate,
                            invoiceDueDate = (DateOnly?)inv.DueDate, total, paid, balance, customerId = (long?)inv.TenantId, status = st,
                            daysLate = st == "overdue" ? Today.DayNumber - inv.DueDate.DayNumber : 0,
                            periodStart = periods[s.Id].Start, periodEnd = periods[s.Id].End, s.Notes,
                        };
                    }
                    if (s.VendorBillId != null)
                    {
                        var billPaid = paidBills.GetValueOrDefault(s.VendorBillId.Value) >= bills.GetValueOrDefault(s.VendorBillId.Value) && bills.GetValueOrDefault(s.VendorBillId.Value) > 0;
                        return new { s.Id, s.DueDate, s.Amount, s.Label, s.VendorBillId, status = billPaid ? "paid" : "issued" };
                    }
                    var expected = BillingService.R2(s.Amount * (1 + vatRate / 100m));
                    var off = s.StatusId == lineCancelled;
                    var ready = !off && s.DueDate <= Today;
                    return new
                    {
                        s.Id, s.DueDate, s.Amount, s.Label, s.VendorBillId, invoiceId = (long?)null, invoiceNo = (string?)null, issueDate = (DateOnly?)null,
                        invoiceDueDate = (DateOnly?)s.DueDate.AddDays(dueDays), total = expected, paid = 0m, balance = expected, customerId = (long?)null,
                        status = off ? "cancelled" : ready ? "ready" : "scheduled", daysLate = ready ? Today.DayNumber - s.DueDate.DayNumber : 0,
                        periodStart = periods[s.Id].Start, periodEnd = periods[s.Id].End, s.Notes, autoIssue = autoLines.Contains(s.Id),
                    };
                }),
                terms = terms.Where(t => t.ContractId == a.Id && !t.IsCustom).Select(t => t.Description),
                customTerms = terms.Where(t => t.ContractId == a.Id && t.IsCustom).Select(t => t.Description),
                visitsDone = done.Count, lastVisit = done.LastOrDefault()?.VisitDate ?? done.LastOrDefault()?.ScheduledDate, lastVisitReport = done.LastOrDefault()?.ReportSummary,
                nextVisit = next?.ScheduledDate, responseTime = a.ResponseTimeHours == null ? null : $"{a.ResponseTimeHours}h", responseTimeHours = a.ResponseTimeHours,
                a.EmergencyIncluded, a.Notes,
            };
        }).ToList();
    }
}

[Route("api/amc-scope-items")]
[PermissionModule("amc")]
public class AmcScopeItemsController : CrudController<AmcScopeItem>
{
    protected override Task OnCreatingAsync(AmcScopeItem entity) => ContractGuard.EnsureNotSignedAsync(Db, entity.ContractId);
    protected override Task OnUpdatingAsync(AmcScopeItem existing, AmcScopeItem incoming) => ContractGuard.EnsureNotSignedAsync(Db, existing.ContractId);
    protected override Task OnDeletingAsync(AmcScopeItem entity) => ContractGuard.EnsureNotSignedAsync(Db, entity.ContractId);
}

[Route("api/amc-payment-schedules")]
[PermissionModule("amc")]
public class AmcPaymentSchedulesController : CrudController<AmcPaymentSchedule>
{
    private Task Guard(long contractId) { ContractGuard.EnsurePrice(Me); return ContractGuard.EnsureNotSignedAsync(Db, contractId); }
    private static void EnsureNotInvoiced(AmcPaymentSchedule s)
    {
        if (s.InvoiceId != null || s.VendorBillId != null) throw new BusinessRuleException("This instalment is already invoiced and cannot be changed. هذه الدفعة مفوترة ولا يمكن تعديلها.");
    }
    protected override Task OnCreatingAsync(AmcPaymentSchedule entity) => Guard(entity.ContractId);
    protected override Task OnUpdatingAsync(AmcPaymentSchedule existing, AmcPaymentSchedule incoming) { EnsureNotInvoiced(existing); return Guard(existing.ContractId); }
    protected override Task OnDeletingAsync(AmcPaymentSchedule entity) { EnsureNotInvoiced(entity); return Guard(entity.ContractId); }
}
