using Microsoft.EntityFrameworkCore;
using SedraPetrol.Api.Common;
using SedraPetrol.Api.Data;
using SedraPetrol.Api.Domain.Entities;

namespace SedraPetrol.Api.Services;

/// <summary>
/// Owner receivables: building owners pay us for
///   • maintenance contracts (AMC) — one invoice per payment-schedule instalment. Only the FIRST one is issued automatically, on its date
///     (at contract creation when already due, else by the daily job); every later one is issued by staff after a reminder (AmcReminderService);
///   • Civil Defense certificates — an invoice when the request / renewal is opened: government fees recharged
///     (out of scope of VAT) + our service fee (standard VAT), both per year × duration; a supplementary invoice when
///     the fees actually paid to Civil Defense are higher than invoiced.
/// The owner (a party) is billed through a customer account (tenant table), matched or created automatically.
/// </summary>
public class OwnerBillingService
{
    private readonly AppDbContext _db;
    private readonly LookupService _lookups;
    private readonly NumberingService _numbers;
    private readonly BillingService _billing;
    private readonly ActivityLogger _activity;
    private readonly IConfiguration _cfg;

    private readonly PartyService _parties;
    private readonly AmcRevenueService _amcRevenue;

    public OwnerBillingService(AppDbContext db, LookupService lookups, NumberingService numbers, BillingService billing, ActivityLogger activity, IConfiguration cfg, PartyService parties,
        AmcRevenueService amcRevenue)
    { _db = db; _lookups = lookups; _numbers = numbers; _billing = billing; _activity = activity; _cfg = cfg; _parties = parties; _amcRevenue = amcRevenue; }

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.Today);

    /// <summary>Item type of recharged government fees (FEE_TYPE «gov_fees»).</summary>
    public const string GovFeeType = "gov_fees";
    /// <summary>Item type of our certificate service fee (FEE_TYPE «cd_service»).</summary>
    public const string CdServiceType = "cd_service";

    public decimal DefaultCdServiceFee => _cfg.GetValue<decimal?>("CivilDefense:ServiceFeePerYear") ?? 0m;
    public decimal DefaultCdGovFees => _cfg.GetValue<decimal?>("CivilDefense:GovernmentFeesPerYear") ?? 0m;

    // ------------------------------------------------------------------ owner → customer account

    /// <summary>
    /// The customer account of a building owner: the given party, else the building's primary owner.
    /// The owner is the same party; it only gets the customer role (and its ledger account) when it has none.
    /// </summary>
    public async Task<long> OwnerCustomerIdAsync(long branchId, long buildingId, long? ownerPartyId, string reason)
    {
        var partyId = ownerPartyId ?? await _db.BuildingOwners.Where(o => o.BuildingId == buildingId && o.IsPrimary).Select(o => (long?)o.PartyId).FirstOrDefaultAsync()
                      ?? await _db.BuildingOwners.Where(o => o.BuildingId == buildingId).OrderBy(o => o.Id).Select(o => (long?)o.PartyId).FirstOrDefaultAsync()
                      ?? throw new BusinessRuleException("The building has no owner to invoice. Add the building owner first.");
        if (await _db.Tenants.AnyAsync(t => t.Id == partyId)) return partyId;
        var p = await _db.Parties.FirstOrDefaultAsync(x => x.Id == partyId) ?? throw new NotFoundException("Party", partyId);
        await _parties.EnsureCustomerAsync(p, branchId);
        _activity.Log("tenant", p.Id, "create", $"Customer role added to owner {p.PartyCode} {p.NameAr ?? p.NameEn} ({reason})", buildingId, branchId);
        await _db.SaveChangesAsync();
        return p.Id;
    }

    // ------------------------------------------------------------------ AMC instalments

    /// <summary>Status id of a cancelled instalment (−1 when the lookup is missing, so comparisons stay valid).</summary>
    public async Task<long> CancelledAmcLineAsync() => await _lookups.IdOrNullAsync(LookupTypes.AmcPaymentStatus, "cancelled") ?? -1;

    /// <summary>
    /// The instalments the system still issues by itself: the first one of an active contract that never had an invoice.
    /// A cancelled first invoice does not count as «never», so it is not issued again without a person deciding it.
    /// </summary>
    public async Task<List<(long ContractId, long LineId, DateOnly DueDate)>> AutoIssueLinesAsync(long? contractId = null)
    {
        var active = await _lookups.IdOrNullAsync(LookupTypes.AmcStatus, "active");
        var pending = await _lookups.IdOrNullAsync(LookupTypes.AmcStatus, "pending");
        var cancelled = await CancelledAmcLineAsync();
        var lines = await _db.AmcPaymentSchedules.AsNoTracking()
            .Where(s => s.Contract!.IsActive && (s.Contract.StatusId == active || s.Contract.StatusId == pending) && (contractId == null || s.ContractId == contractId)
                        && !_db.Invoices.Any(i => i.ContractId == s.ContractId)
                        && !_db.AmcPaymentSchedules.Any(x => x.ContractId == s.ContractId && (x.InvoiceId != null || x.VendorBillId != null)))
            .Select(s => new { s.ContractId, s.Id, s.DueDate, s.StatusId }).ToListAsync();
        return lines.GroupBy(x => x.ContractId).Select(g => g.OrderBy(x => x.DueDate).ThenBy(x => x.Id).First())
            .Where(x => x.StatusId != cancelled).Select(x => (x.ContractId, x.Id, x.DueDate)).ToList();
    }

    /// <summary>Service period of every instalment: the stored one, else from its date to the day before the next instalment (contract end for the last).</summary>
    public static Dictionary<long, (DateOnly Start, DateOnly End)> AmcPeriods(AmcContract a, IEnumerable<AmcPaymentSchedule> lines)
    {
        var list = lines.OrderBy(s => s.DueDate).ThenBy(s => s.Id).ToList();
        return list.ToDictionary(s => s.Id, s =>
        {
            var next = list.Where(x => x.DueDate > s.DueDate).Select(x => (DateOnly?)x.DueDate).FirstOrDefault();
            return (s.PeriodStart ?? s.DueDate, s.PeriodEnd ?? next?.AddDays(-1) ?? a.EndDate ?? s.DueDate);
        });
    }

    /// <summary>
    /// Invoice one AMC instalment to the owner (issued and posted). Before the instalment date it can only be dated today (customer paying early).
    /// The row is locked first, so two users cannot invoice the same instalment.
    /// </summary>
    public async Task<Invoice> IssueAmcLineAsync(AmcContract a, AmcPaymentSchedule line, DateOnly? issueDate = null)
    {
        var own = _db.Database.CurrentTransaction == null ? await _db.Database.BeginTransactionAsync() : null;
        try
        {
            await _db.Database.ExecuteSqlInterpolatedAsync($"UPDATE amc_payment_schedule SET updated_at = updated_at WHERE id = {line.Id}");
            await _db.Entry(line).ReloadAsync();
            var inv = await IssueAmcLineCoreAsync(a, line, issueDate);
            if (own != null) await own.CommitAsync();
            return inv;
        }
        finally { if (own != null) await own.DisposeAsync(); }
    }

    private async Task<Invoice> IssueAmcLineCoreAsync(AmcContract a, AmcPaymentSchedule line, DateOnly? issueDate)
    {
        if (line.StatusId == await CancelledAmcLineAsync()) throw new BusinessRuleException("This instalment is cancelled. هذه الدفعة ملغاة.");
        if (line.InvoiceId != null) throw new BusinessRuleException("This instalment is already invoiced. صدرت فاتورة هذه الدفعة مسبقاً.");
        if (line.VendorBillId != null) throw new BusinessRuleException("This instalment is linked to a vendor bill.");
        var date = issueDate ?? Today;
        if (date > Today) throw new AppException("The invoice date cannot be in the future.");
        if (line.DueDate > Today && date < Today) throw new AppException("An invoice issued before its instalment date must be dated today.");
        if (line.DueDate <= Today && date < line.DueDate) throw new AppException($"The invoice date cannot be before the instalment date ({line.DueDate:yyyy-MM-dd}).");

        var customerId = await OwnerCustomerIdAsync(a.BranchId, a.BuildingId!.Value, a.OwnerPartyId, $"AMC {a.ContractNo}");
        var (periodStart, periodEnd) = AmcPeriods(a, await _db.AmcPaymentSchedules.Where(s => s.ContractId == a.Id).ToListAsync())[line.Id];
        // the instalment is earned over its period: item «amc» posts to deferred revenue, recognised monthly (AmcRevenueService);
        // without that mapping (a different chart of accounts) it is revenue on the invoice date as before
        var companyId = await _db.Branches.Where(b => b.Id == a.BranchId).Select(b => b.CompanyId).FirstAsync();
        var amcType = await _lookups.IdOrNullAsync(LookupTypes.FeeType, "amc");
        var deferred = amcType != null && await _db.AccountMappings.AnyAsync(m => m.CompanyId == companyId && m.SourceType == MappingSources.InvoiceItem
                                                                               && m.SourceKeyId == amcType && m.IsActive && m.CreditAccountId != null);
        var inv = await _billing.CreateInvoiceAsync(new InvoiceDraft(a.BranchId, customerId, a.BuildingId, a.Id, "maintenance", null, date, null,
            periodStart, periodEnd, a.CurrencyId, $"AMC {a.ContractNo} — {line.Label}",
            new[] { new InvoiceLineInput(deferred ? "amc" : "maintenance", null, $"Annual maintenance contract {a.ContractNo} — {line.Label} ({periodStart:yyyy-MM-dd} → {periodEnd:yyyy-MM-dd})", 1, "each", line.Amount, null) },
            true));
        line.InvoiceId = inv.Id;
        line.StatusId = await _lookups.IdAsync(LookupTypes.AmcPaymentStatus, "invoiced");
        await _db.SaveChangesAsync();
        // a back-dated instalment: months already passed are recognised at once
        if (deferred)
        {
            try { await _amcRevenue.RecognizeAsync(null, inv.Id); }
            catch (BusinessRuleException) { /* mapping of «maintenance» missing: the daily job / manual run reports it */ }
        }
        _activity.Log("amc_contract", a.Id, "invoice", $"{a.ContractNo}: invoice {inv.InvoiceNo} issued for {line.Label}", a.BuildingId, a.BranchId);
        await _db.SaveChangesAsync();
        return inv;
    }

    /// <summary>
    /// Issue the first invoice of contracts whose first instalment date has come (at contract creation, then by the daily job).
    /// Later instalments are never issued here. One contract failing (e.g. no owner) does not stop the others. Returns the number of invoices issued.
    /// </summary>
    public async Task<int> IssueFirstAmcAsync(long? contractId = null, ILogger? log = null)
    {
        var n = 0;
        foreach (var x in (await AutoIssueLinesAsync(contractId)).Where(x => x.DueDate <= Today))
        {
            var a = await _db.AmcContracts.FirstAsync(c => c.Id == x.ContractId);
            var line = await _db.AmcPaymentSchedules.FirstAsync(s => s.Id == x.LineId);
            try { await IssueAmcLineAsync(a, line, line.DueDate); n++; }
            catch (AppException ex)
            {
                _db.ChangeTracker.Clear();   // drop what the failed invoice left behind, so the next contract does not save it
                log?.LogWarning("AMC {Contract}: first instalment not invoiced: {Message}", a.ContractNo, ex.Message);
                if (contractId != null) throw;
            }
        }
        return n;
    }

    // ------------------------------------------------------------------ Civil Defense certificates

    public record CdBilling(long? OwnerPartyId, short? Years, decimal? GovFeesPerYear, decimal? ServiceFeePerYear, bool Skip = false);

    /// <summary>
    /// Owner invoice when a certificate request / renewal is opened. Lines: government fees (out of scope VAT) and our service fee (standard VAT),
    /// each per year × years. Nothing is issued when both amounts are 0 or Skip is set.
    /// </summary>
    public async Task<Invoice?> IssueCdInvoiceAsync(CdCertificate c, CdRenewal r, CdBilling input, DateOnly? date = null)
    {
        if (input.Skip) return null;
        if (r.OwnerInvoiceId != null) throw new BusinessRuleException("The owner invoice of this request is already issued.");
        var years = Math.Clamp((int)(input.Years ?? 1), 1, 10);
        var gov = Math.Round((input.GovFeesPerYear ?? DefaultCdGovFees) * years, 2);
        var service = Math.Round((input.ServiceFeePerYear ?? DefaultCdServiceFee) * years, 2);
        if (gov < 0 || service < 0) throw new AppException("Fees cannot be negative.");
        if (gov == 0 && service == 0) return null;
        var issue = date ?? r.StartedAt ?? Today;
        if (issue > Today) issue = Today;

        var customerId = await OwnerCustomerIdAsync(c.BranchId, c.BuildingId, input.OwnerPartyId, "Civil Defense certificate");
        var label = c.CertificateNo == null ? "new certificate request" : $"certificate {c.CertificateNo} renewal";
        var lines = new List<InvoiceLineInput>();
        var oos = await OutOfScopeTaxIdAsync(issue);
        if (gov > 0)
            lines.Add(new InvoiceLineInput(GovFeeType, null, $"Civil Defense government fees — {label} ({years} year{(years > 1 ? "s" : "")})", years, "year",
                Math.Round(gov / years, 2), oos == null ? 0 : null, null, oos));
        if (service > 0)
            lines.Add(new InvoiceLineInput(CdServiceType, null, $"Certificate processing service — {label} ({years} year{(years > 1 ? "s" : "")})", years, "year",
                Math.Round(service / years, 2), null));
        var inv = await _billing.CreateInvoiceAsync(new InvoiceDraft(c.BranchId, customerId, c.BuildingId, null, "other", null, issue, null,
            issue, issue.AddYears(years).AddDays(-1), null, $"Civil Defense — {label} (request #{r.Id})", lines, true));
        r.OwnerInvoiceId = inv.Id;
        r.InvoicedGovFees = gov;
        _activity.Log("cd_certificate", c.Id, "invoice", $"Owner invoice {inv.InvoiceNo} issued for {label}: government fees {gov:0.##} + service {service:0.##}", c.BuildingId, c.BranchId);
        await _db.SaveChangesAsync();
        return inv;
    }

    /// <summary>
    /// After a Civil Defense fees bill is recorded: when the fees actually charged exceed what was invoiced to the owner,
    /// issue a supplementary owner invoice for the difference. Returns (supplement invoice, amount invoiced in excess when lower).
    /// </summary>
    public async Task<(Invoice? Supplement, decimal OverInvoiced)> ReconcileCdFeesAsync(CdCertificate c, CdRenewal r, decimal actualGovFees)
    {
        if (r.OwnerInvoiceId == null) return (null, 0);
        var invoiced = r.InvoicedGovFees ?? 0;
        var diff = Math.Round(actualGovFees - invoiced, 2);
        if (diff <= 0) return (null, -diff);
        var owner = await _db.Invoices.AsNoTracking().Where(i => i.Id == r.OwnerInvoiceId).Select(i => new { i.TenantId, i.InvoiceNo }).FirstAsync();
        var oos = await OutOfScopeTaxIdAsync(Today);
        var inv = await _billing.CreateInvoiceAsync(new InvoiceDraft(c.BranchId, owner.TenantId, c.BuildingId, null, "other", null, Today, null, null, null, null,
            $"Additional Civil Defense fees (invoice {owner.InvoiceNo}, request #{r.Id})",
            new[] { new InvoiceLineInput(GovFeeType, null, $"Additional Civil Defense government fees (actual {actualGovFees:0.##} − invoiced {invoiced:0.##})", 1, "each", diff, oos == null ? 0 : null, null, oos) },
            true));
        r.InvoicedGovFees = actualGovFees;
        _activity.Log("cd_certificate", c.Id, "invoice", $"Supplementary owner invoice {inv.InvoiceNo} for additional government fees {diff:0.##}", c.BuildingId, c.BranchId);
        await _db.SaveChangesAsync();
        return (inv, 0);
    }

    /// <summary>The out-of-scope tax code (VAT-OOS) valid on the date, if configured.</summary>
    private async Task<long?> OutOfScopeTaxIdAsync(DateOnly date)
    {
        try
        {
            return await _db.TaxRates.Where(t => t.IsActive && t.Category == "out_of_scope" && t.ValidFrom <= date && (t.ValidTo == null || t.ValidTo >= date))
                .OrderBy(t => t.Code).Select(t => (long?)t.Id).FirstOrDefaultAsync();
        }
        catch { return null; }
    }
}
