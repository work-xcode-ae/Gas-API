using Microsoft.EntityFrameworkCore;
using SedraPetrol.Api.Common;
using SedraPetrol.Api.Data;
using SedraPetrol.Api.Domain.Entities;

namespace SedraPetrol.Api.Services;

/// <summary>
/// Gas supply contract (tenancy) rules: one active contract per unit, the unit must already have a meter,
/// every tenancy has a duration and its own opening / closing readings, unit occupancy.
/// </summary>
public class ContractService
{
    public record FeeInput
    {
        public string? Type { get; init; }
        public long? FeeTypeId { get; init; }
        /// <summary>monthly | yearly | one_time | per_m3</summary>
        public string? Cycle { get; init; }
        public long? CycleId { get; init; }
        public decimal Amount { get; init; }
        public DateOnly? EffectiveFrom { get; init; }
        public DateOnly? EffectiveTo { get; init; }
        public string? Notes { get; init; }
    }

    /// <summary>One term of a contract: from the setup (TemplateId) — possibly reworded — or written for this contract only.</summary>
    public record TermItemInput
    {
        public long? TemplateId { get; init; }
        public string? Category { get; init; }
        public string Text { get; init; } = "";
    }

    public record ContractInput
    {
        public long? TenantId { get; init; }
        public long? UnitId { get; init; }
        public DateOnly? StartDate { get; init; }
        /// <summary>Empty (and no DurationMonths) = unspecified: the contract stays active until it is ended explicitly.</summary>
        public DateOnly? EndDate { get; init; }
        /// <summary>Alternative to EndDate: contract length in months.</summary>
        public int? DurationMonths { get; init; }
        /// <summary>Meter reading at move-in (required to activate). Saved as the tenancy's opening reading.</summary>
        public decimal? OpeningReading { get; init; }
        public DateTimeOffset? OpeningReadingDate { get; init; }
        public bool AutoRenew { get; init; }
        public short? RenewalPeriodMonths { get; init; }
        public decimal? DepositAmount { get; init; }
        /// <summary>The deposit was received at signing: a deposit invoice and its receipt are recorded (Dr cash / bank, Cr customer deposits).</summary>
        public bool DepositPaid { get; init; }
        /// <summary>How the deposit paid at signing was received (PAYMENT_METHOD code, default cash) and its reference (cheque / transfer no.).</summary>
        public string? DepositMethod { get; init; }
        public string? DepositReference { get; init; }
        public DateOnly? DepositDate { get; init; }
        /// <summary>
        /// A contract that was already running before this system: it keeps its original dates, no initial invoice is issued, and a paid
        /// deposit is taken over as an opening balance (original date / method / reference kept, no receipt, no old fiscal period needed).
        /// </summary>
        public bool ExistingContract { get; init; }
        public string? Terms { get; init; }
        /// <summary>draft | active | pending (default active)</summary>
        public string? Status { get; init; }
        public List<FeeInput>? Fees { get; init; }
        /// <summary>Terms &amp; conditions chosen for this contract (copied — editing the Settings list later does not change them).</summary>
        public List<TermItemInput>? TermItems { get; init; }
        /// <summary>Create an invoice for the one-time fees (connection ...) and the unpaid deposit.</summary>
        public bool IssueInitialInvoice { get; init; }
        /// <summary>CONTRACT_SERVICE_TYPE code (vip, night_shift, contract_delivery, walk_in).</summary>
        public string? ServiceType { get; init; }
        /// <summary>CONTRACT_USAGE_TYPE code (residential, commercial).</summary>
        public string? UsageType { get; init; }
        public bool BillByEmail { get; init; }
        public bool BillByPost { get; init; }
        public short? BillingCycleMonths { get; init; }
    }

    private readonly AppDbContext _db;
    private readonly LookupService _lookups;
    private readonly NumberingService _numbers;
    private readonly ActivityLogger _activity;
    private readonly BillingService _billing;
    private readonly MeterOps _meters;
    private readonly PostingService _posting;

    public ContractService(AppDbContext db, LookupService lookups, NumberingService numbers, ActivityLogger activity, BillingService billing, MeterOps meters, PostingService posting)
    {
        _posting = posting; _db = db; _lookups = lookups; _numbers = numbers; _activity = activity; _billing = billing; _meters = meters;
    }

    public async Task<SupplyContract> CreateAsync(ContractInput i)
    {
        var tenant = await _db.Tenants.FirstOrDefaultAsync(t => t.Id == i.TenantId) ?? throw new NotFoundException("Tenant", i.TenantId ?? 0);
        var unit = await _db.Units.Include(u => u.Building).FirstOrDefaultAsync(u => u.Id == i.UnitId) ?? throw new NotFoundException("Unit", i.UnitId ?? 0);
        if (!unit.IsActive) throw new BusinessRuleException($"Unit {unit.UnitNo} is deactivated. Activate it before adding a tenant contract.");
        var start = i.StartDate ?? DateOnly.FromDateTime(DateTime.Today);
        var end = i.EndDate ?? (i.DurationMonths is > 0 ? start.AddMonths(i.DurationMonths.Value).AddDays(-1) : null);
        if (end != null && end < start) throw new AppException("End date must be after the start date.");
        var statusCode = (i.Status ?? "active").ToLowerInvariant();
        if (statusCode is not ("draft" or "active" or "pending")) throw new AppException("A new contract can only be draft, pending or active.");
        var active = statusCode == "active";
        var today = DateOnly.FromDateTime(DateTime.Today);
        // auto-renewal needs an end date to renew from
        var autoRenew = i.AutoRenew && end != null;
        var renewalMonths = autoRenew && i.RenewalPeriodMonths is null or <= 0 ? (short)(i.DurationMonths is > 0 and <= 120 ? i.DurationMonths.Value : DefaultRenewalMonths) : i.RenewalPeriodMonths;
        if (active && end < today && !autoRenew)
            throw new BusinessRuleException($"The end date {end:yyyy-MM-dd} has already passed, so the contract would show as ended. If the tenant is still there, choose «Unspecified» as the end date. " +
                                            $"تاريخ الانتهاء {end:yyyy-MM-dd} مضى وسيظهر العقد منتهياً. إذا كان المستأجر ما زال في الوحدة فاختر «غير محدد» لتاريخ الانتهاء.", "end_date_passed");
        if (i.ExistingContract && start > today) throw new AppException("An existing contract cannot start in the future. العقد القائم لا يمكن أن يبدأ في المستقبل.");
        await EnsurePeriodsOpenAsync(i, unit.Building!.BranchId, start, today);
        Meter? meter = null;
        if (active)
        {
            await EnsureUnitFree(unit.Id, null);
            meter = await RequireMeterAsync(unit);
            if (i.OpeningReading == null) throw new AppException($"The opening reading of meter {meter.MeterNo} is required.");
            var gasType = await _lookups.IdOrNullAsync(LookupTypes.FeeType, "gas_price");
            if (!(i.Fees ?? new()).Any(f => f.Amount > 0 && (f.Type == "gas_price" || f.Cycle == "per_m3" || (gasType != null && f.FeeTypeId == gasType))))
                throw new AppException("The gas price (per m³) is required for an active contract, otherwise its consumption cannot be invoiced.");
        }

        var c = new SupplyContract
        {
            BranchId = unit.Building!.BranchId,
            ContractNo = await _numbers.NextAsync(NumberPrefixes.SupplyContract, date: start),
            TenantId = tenant.Id, UnitId = unit.Id, BuildingId = unit.BuildingId, StartDate = start, EndDate = end,
            AutoRenew = autoRenew, RenewalPeriodMonths = renewalMonths,
            DepositAmount = i.DepositAmount, DepositPaid = i.DepositPaid && !i.ExistingContract, DepositDate = i.DepositDate, Terms = i.Terms,
            DepositMethod = i.DepositPaid ? Clean(i.DepositMethod) ?? "cash" : null, DepositReference = i.DepositPaid ? Clean(i.DepositReference) : null,
            StatusId = await _lookups.IdAsync(LookupTypes.ContractStatus, statusCode), IsActive = active,
            ServiceTypeId = string.IsNullOrWhiteSpace(i.ServiceType) ? null : await _lookups.IdAsync(LookupTypes.ContractServiceType, i.ServiceType.Trim()),
            UsageTypeId = string.IsNullOrWhiteSpace(i.UsageType) ? null : await _lookups.IdAsync(LookupTypes.ContractUsageType, i.UsageType.Trim()),
            BillByEmail = i.BillByEmail, BillByPost = i.BillByPost, BillingCycleMonths = i.BillingCycleMonths is > 0 ? i.BillingCycleMonths : null,
        };
        _db.SupplyContracts.Add(c);
        await _db.SaveChangesAsync();
        if (active) await RecordOpeningAsync(c, meter!, i.OpeningReading!.Value,
            // an existing contract is counted in this system from today's reading, not from its original start
            i.OpeningReadingDate ?? (i.ExistingContract ? DateTimeOffset.Now : null));

        await AddFeesAsync(c, i.Fees ?? new());
        await SetTermsAsync(c.Id, i.TermItems);
        if (active) await SetUnitStatus(unit, "occupied");
        await _db.SaveChangesAsync();

        if (i.ExistingContract)
        {
            if (i.DepositPaid && (i.DepositAmount ?? 0) > 0) await TakeOverDepositAsync(c, i.DepositDate, i.DepositMethod, i.DepositReference);
        }
        else if (i.IssueInitialInvoice) await InitialInvoiceAsync(c, unit.BuildingId);
        if (!i.ExistingContract && c.DepositPaid && (c.DepositAmount ?? 0) > 0) await DepositReceivedAsync(c, unit.BuildingId, i.DepositMethod, i.DepositReference);
        _activity.Log("supply_contract", c.Id, "create", $"Contract {c.ContractNo} created for unit {unit.UnitNo}", unit.BuildingId, c.BranchId);
        await _db.SaveChangesAsync();
        return c;
    }

    /// <summary>Replace the terms of a contract. A term is «modified» when its text differs from the setup it came from.</summary>
    public async Task SetTermsAsync(long contractId, IEnumerable<TermItemInput>? items)
    {
        if (items == null) return;
        var list = items.Where(x => !string.IsNullOrWhiteSpace(x.Text)).ToList();
        var ids = list.Where(x => x.TemplateId != null).Select(x => x.TemplateId!.Value).Distinct().ToList();
        var templates = await _db.ContractTerms.IgnoreQueryFilters().Where(t => ids.Contains(t.Id) && t.ContractId == null).ToDictionaryAsync(t => t.Id);
        _db.ContractTerms.RemoveRange(await _db.ContractTerms.Where(t => t.ContractType == "supply" && t.ContractId == contractId).ToListAsync());
        var order = 0;
        foreach (var x in list)
        {
            var tpl = x.TemplateId != null && templates.TryGetValue(x.TemplateId.Value, out var t) ? t : null;
            var text = x.Text.Trim();
            _db.ContractTerms.Add(new ContractTerm
            {
                ContractType = "supply", ContractId = contractId, SourceId = tpl?.Id, Category = (x.Category ?? tpl?.Category ?? "general").Trim().ToLowerInvariant(),
                TextAr = text, IsCustom = tpl == null, IsModified = tpl != null && !string.Equals(tpl.TextAr.Trim(), text, StringComparison.Ordinal)
                    && !string.Equals(tpl.TextEn?.Trim(), text, StringComparison.Ordinal),
                SortOrder = (++order) * 10,
            });
        }
        await _db.SaveChangesAsync();
    }

    public async Task AddFeesAsync(SupplyContract c, IEnumerable<FeeInput> fees)
    {
        var aed = await _db.Currencies.Where(x => x.Code == "AED").Select(x => (long?)x.Id).FirstOrDefaultAsync();
        foreach (var f in fees)
        {
            if (f.Amount < 0) throw new AppException("Fee amounts cannot be negative.");
            var typeId = await _lookups.ResolveAsync(LookupTypes.FeeType, f.FeeTypeId, f.Type, true, "fee type");
            var defaultCycle = await _lookups.CodeAsync(typeId) switch
            {
                "gas_price" => "per_m3",
                "connection" or "disconnection" or "inspection" or "deposit" => "one_time",
                _ => "monthly"
            };
            _db.ContractFees.Add(new ContractFee
            {
                ContractId = c.Id, FeeTypeId = typeId!.Value,
                CycleId = (await _lookups.ResolveAsync(LookupTypes.FeeCycle, f.CycleId, f.Cycle ?? defaultCycle, true, "cycle"))!.Value,
                Amount = f.Amount, CurrencyId = aed, EffectiveFrom = f.EffectiveFrom ?? c.StartDate, EffectiveTo = f.EffectiveTo, Notes = f.Notes, IsActive = true,
            });
        }
        await _db.SaveChangesAsync();
    }

    public async Task ActivateAsync(SupplyContract c, decimal? openingReading = null, DateTimeOffset? openingDate = null)
    {
        var code = await _lookups.CodeAsync(c.StatusId);
        if (code is not ("draft" or "pending")) throw new BusinessRuleException($"Only draft or pending contracts can be activated (status: {code}).");
        await EnsureUnitFree(c.UnitId!.Value, c.Id);
        if (c.EndDate < DateOnly.FromDateTime(DateTime.Today) && !c.AutoRenew)
            throw new BusinessRuleException($"The end date {c.EndDate:yyyy-MM-dd} has already passed. Change it, or leave it unspecified, before activating. تاريخ الانتهاء مضى — عدّله أو اجعله غير محدد قبل التفعيل.", "end_date_passed");
        var unit = await _db.Units.FirstAsync(u => u.Id == c.UnitId);
        var meter = await RequireMeterAsync(unit);
        var gasType = await _lookups.IdOrNullAsync(LookupTypes.FeeType, "gas_price");
        var perM3 = await _lookups.IdOrNullAsync(LookupTypes.FeeCycle, "per_m3");
        if (!await _db.ContractFees.AnyAsync(f => f.ContractId == c.Id && f.IsActive && f.Amount > 0 && (f.FeeTypeId == gasType || f.CycleId == perM3)))
            throw new BusinessRuleException($"Contract {c.ContractNo} has no gas price (per m³). Add it to the contract fees before activating.");
        var openingType = await _lookups.IdAsync(LookupTypes.ReadingType, "opening");
        if (!await _db.MeterReadings.AnyAsync(r => r.ContractId == c.Id && r.ReadingTypeId == openingType))
        {
            if (openingReading == null) throw new AppException($"The opening reading of meter {meter.MeterNo} is required.");
            await RecordOpeningAsync(c, meter, openingReading.Value, openingDate);
        }
        c.StatusId = await _lookups.IdAsync(LookupTypes.ContractStatus, "active");
        c.IsActive = true;
        await SetUnitStatus(unit, "occupied");
        _activity.Log("supply_contract", c.Id, "status_change", $"Contract {c.ContractNo} activated", unit.BuildingId, c.BranchId);
        await _db.SaveChangesAsync();
    }

    /// <summary>
    /// Ends the tenancy. For an active contract on a unit with a meter the closing reading is required; it is saved as the
    /// tenancy's closing reading. With <paramref name="finalInvoice"/> the unbilled consumption is invoiced. Returns the final invoice id.
    /// </summary>
    public async Task<long?> TerminateAsync(SupplyContract c, DateOnly date, string? reason, decimal? closingReading = null, bool finalInvoice = false)
    {
        var code = await _lookups.CodeAsync(c.StatusId);
        if (code is "terminated" or "expired") throw new BusinessRuleException($"The contract is already {code}.");
        if (date < c.StartDate) throw new AppException("Termination date cannot be before the start date.");
        if (c.IsActive && await _meters.CurrentMeterAsync(c.UnitId!.Value) is { } meter)
        {
            if (closingReading == null) throw new AppException($"The closing reading of meter {meter.MeterNo} is required.");
            // the closing reading is the last one of the tenancy: never place it before a reading already taken that day
            var at = MeterOps.At(date);
            var sameDay = await _db.MeterReadings.Where(r => r.MeterId == meter.Id && r.ReadingDate > at).OrderByDescending(r => r.ReadingDate)
                .Select(r => (DateTimeOffset?)r.ReadingDate).FirstOrDefaultAsync();
            if (sameDay != null && DateOnly.FromDateTime(sameDay.Value.ToLocalTime().DateTime) == date) at = sameDay.Value.AddMinutes(1);
            await _meters.AddReadingAsync(meter, closingReading.Value, at, "manual", $"Closing reading – contract {c.ContractNo}",
                type: "closing", contractId: c.Id, unitId: c.UnitId);
        }
        long? invoiceId = null;
        if (finalInvoice)
            invoiceId = (await _billing.GenerateConsumptionInvoiceAsync(c.Id, c.StartDate, date, issue: true, includeMonthlyFees: false))?.Id;
        c.StatusId = await _lookups.IdAsync(LookupTypes.ContractStatus, "terminated");
        c.IsActive = false;
        c.TerminatedAt = date;
        if (c.EndDate == null || c.EndDate > date) c.EndDate = date;
        if (!string.IsNullOrWhiteSpace(reason)) c.Terms = $"{c.Terms}\n[Terminated {date:yyyy-MM-dd}] {reason}".Trim();
        await _db.ContractFees.Where(f => f.ContractId == c.Id && f.EffectiveTo == null)
            .ExecuteUpdateAsync(s => s.SetProperty(f => f.EffectiveTo, date));
        var unit = await _db.Units.FirstAsync(u => u.Id == c.UnitId);
        await SetUnitStatus(unit, "vacant");
        _activity.Log("supply_contract", c.Id, "status_change", $"Contract {c.ContractNo} terminated{(reason == null ? "" : ": " + reason)}", unit.BuildingId, c.BranchId);
        await _db.SaveChangesAsync();
        return invoiceId;
    }

    /// <summary>
    /// Extends a contract to a new end date, or makes it open-ended (no end date: active until it is ended explicitly).
    /// A contract that only ran out («expired», never terminated) becomes active again, so it can be invoiced and paid as before.
    /// </summary>
    public async Task RenewAsync(SupplyContract c, DateOnly? newEnd, int? months, bool openEnded = false)
    {
        var expired = !c.IsActive && await _lookups.CodeAsync(c.StatusId) == "expired";
        if (!c.IsActive && !expired) throw new BusinessRuleException("Only active or expired contracts can be renewed. يمكن تجديد العقود النشطة أو المنتهية فقط.");
        var today = DateOnly.FromDateTime(DateTime.Today);
        var oldEnd = c.EndDate;
        if (openEnded)
        {
            if (c.IsActive && c.EndDate == null) throw new AppException("The contract already has no end date. العقد بلا تاريخ انتهاء بالفعل.");
            c.EndDate = null;
            c.AutoRenew = false;
        }
        else
        {
            var baseDate = c.EndDate ?? today;
            var end = newEnd ?? baseDate.AddMonths(months ?? c.RenewalPeriodMonths ?? DefaultRenewalMonths);
            if (end <= baseDate) throw new AppException("The new end date must be after the current end date. يجب أن يكون تاريخ الانتهاء الجديد بعد الحالي.");
            if (end < today) throw new AppException($"The new end date {end:yyyy-MM-dd} has already passed. Choose a later date or «Unspecified». تاريخ الانتهاء الجديد {end:yyyy-MM-dd} مضى — اختر تاريخاً لاحقاً أو «غير محدد».");
            c.EndDate = end;
        }
        var until = c.EndDate == null ? "no end date" : $"until {c.EndDate:yyyy-MM-dd}";
        if (expired) await ReactivateAsync(c, oldEnd);
        _activity.Log("supply_contract", c.Id, expired ? "status_change" : "update", $"Contract {c.ContractNo} {(expired ? "active again" : "renewed")} ({until})", c.BuildingId, c.BranchId);
        await _db.SaveChangesAsync();
    }

    private async Task ReactivateAsync(SupplyContract c, DateOnly? oldEnd)
    {
        await EnsureUnitFree(c.UnitId!.Value, c.Id);
        var draft = await _lookups.IdOrNullAsync(LookupTypes.ContractStatus, "draft");
        var later = await _db.SupplyContracts.Where(x => x.UnitId == c.UnitId && x.Id != c.Id && x.StatusId != draft && x.StartDate > c.StartDate).Select(x => x.ContractNo).FirstOrDefaultAsync();
        if (later != null) throw new BusinessRuleException($"The unit had a later contract ({later}), so this one cannot be made active again. للوحدة عقد أحدث ({later}) ولا يمكن إعادة تفعيل هذا العقد.");
        var unit = await _db.Units.FirstAsync(u => u.Id == c.UnitId);
        if (!unit.IsActive) throw new BusinessRuleException($"Unit {unit.UnitNo} is deactivated. Activate it first. الوحدة {unit.UnitNo} موقوفة — فعّلها أولاً.");
        c.StatusId = await _lookups.IdAsync(LookupTypes.ContractStatus, "active");
        c.IsActive = true;
        await SetUnitStatus(unit, "occupied");
        // readings taken in the unit after the contract ran out belong to no contract: they are this tenant's consumption
        var since = new DateTimeOffset((oldEnd ?? c.StartDate).ToDateTime(TimeOnly.MinValue));
        await _db.MeterReadings.Where(r => r.UnitId == c.UnitId && r.ContractId == null && r.InvoiceId == null && r.ReadingDate >= since)
            .ForEachAsync(r => r.ContractId = c.Id);
    }

    public const short DefaultRenewalMonths = 12;

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    // ------------------------------------------------------------------ fiscal periods and contracts that started before the system

    /// <summary>Is there an open fiscal period on this date, and from which date are periods open?</summary>
    public async Task<(bool Open, DateOnly? FirstOpen)> PeriodOnAsync(long branchId, DateOnly date)
    {
        var companyId = await _db.Branches.Where(b => b.Id == branchId).Select(b => b.CompanyId).FirstAsync();
        var periods = _db.FiscalPeriods.AsNoTracking().Where(p => p.CompanyId == companyId && !p.IsClosed);
        return (await periods.AnyAsync(p => p.StartDate <= date && p.EndDate >= date), await periods.MinAsync(p => (DateOnly?)p.StartDate));
    }

    /// <summary>The first invoice and the deposit receipt are posted on their own dates: say so before anything is saved.</summary>
    private async Task EnsurePeriodsOpenAsync(ContractInput i, long branchId, DateOnly start, DateOnly today)
    {
        if (i.ExistingContract) return;
        async Task Check(DateOnly date, string en, string ar)
        {
            var (open, first) = await PeriodOnAsync(branchId, date);
            if (open) return;
            throw new BusinessRuleException($"{en} would be dated {date:yyyy-MM-dd}, but no fiscal period is open on that date{(first == null ? "" : $" (open from {first:yyyy-MM-dd})")}. " +
                $"If the contract was running before this system, turn on «Existing contract». " +
                $"{ar} بتاريخ {date:yyyy-MM-dd} ولا توجد فترة مالية مفتوحة لهذا التاريخ. إذا كان العقد قائماً قبل استخدام النظام فعّل خيار «عقد قائم قبل النظام».", "period_not_open");
        }
        var earliest = start < today ? start : today;
        var deposit = i.DepositAmount ?? 0;
        if (i.IssueInitialInvoice && ((deposit > 0 && !i.DepositPaid) || (i.Fees ?? new()).Any(f => f.Amount > 0 && (f.Cycle == "one_time" || f.Type is "connection" or "disconnection" or "inspection"))))
            await Check(earliest, "The initial invoice", "ستكون الفاتورة الأولية");
        if (i.DepositPaid && deposit > 0)
            await Check(i.DepositDate is { } d && d < today ? d : i.DepositDate == null ? earliest : today, "The deposit receipt", "سيكون سند قبض الوديعة");
    }

    public const string OpeningDepositSource = "opening_deposit";

    /// <summary>
    /// Takes over a deposit received before the system: Cr customer deposits (tagged with the contract, so it can be settled at move-out)
    /// against the deposits already entered in the branch's opening journal while any are left, then opening-balance equity.
    /// Posted today; no invoice, receipt or cash movement. Only once per contract.
    /// </summary>
    public async Task TakeOverDepositAsync(SupplyContract c, DateOnly? receivedOn, string? method, string? reference)
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        var amount = BillingService.R2(c.DepositAmount ?? 0);
        if (amount <= 0) throw new AppException("The contract has no deposit amount. لا يوجد مبلغ وديعة على العقد.");
        if (c.DepositPaid || c.DepositBeforeSystem) throw new BusinessRuleException($"The deposit of contract {c.ContractNo} is already recorded as paid. وديعة العقد {c.ContractNo} مسجلة كمسددة بالفعل.");
        if (receivedOn > today) throw new AppException("The deposit date cannot be in the future. تاريخ الوديعة لا يمكن أن يكون في المستقبل.");
        var depositType = await _lookups.IdOrNullAsync(LookupTypes.FeeType, "deposit");
        var cancelled = await _lookups.IdOrNullAsync(LookupTypes.InvoiceStatus, "cancelled");
        var billed = await _db.InvoiceItems.Where(x => x.Invoice!.ContractId == c.Id && x.ItemTypeId == depositType && x.Invoice.StatusId != cancelled).Select(x => x.Invoice!.InvoiceNo).FirstOrDefaultAsync();
        if (billed != null) throw new BusinessRuleException($"The deposit is already on invoice {billed}. Cancel that invoice first, or record its payment. الوديعة مدرجة في الفاتورة {billed} — ألغها أولاً أو سجّل سدادها.");
        var code = Clean(method) ?? "cash";
        await _lookups.IdAsync(LookupTypes.PaymentMethod, code);   // refuses an unknown method

        var companyId = await _db.Branches.Where(b => b.Id == c.BranchId).Select(b => b.CompanyId).FirstAsync();
        var account = await _db.AccountMappings.Where(m => m.CompanyId == companyId && m.SourceType == MappingSources.Deposit && m.IsActive).Select(m => m.CreditAccountId).FirstOrDefaultAsync()
                      ?? throw new BusinessRuleException("Map the customer deposits account (Accounting > mappings).");
        // deposits entered as one total in the opening journal of the branch, less what other contracts already took from it
        var lines = _db.JournalLines.Where(l => l.AccountId == account && l.JournalEntry!.BranchId == c.BranchId && l.JournalEntry.Status!.Code != "draft");
        var opening = await lines.Where(l => l.JournalEntry!.SourceType == "opening").SumAsync(l => (decimal?)((l.Credit ?? 0) - (l.Debit ?? 0))) ?? 0;
        var taken = await lines.Where(l => l.JournalEntry!.SourceType == OpeningDepositSource && l.ContractId == null).SumAsync(l => (decimal?)((l.Debit ?? 0) - (l.Credit ?? 0))) ?? 0;
        var fromOpening = Math.Min(amount, Math.Max(0, opening - taken));

        c.DepositPaid = true; c.DepositBeforeSystem = true;
        c.DepositDate = receivedOn ?? c.StartDate; c.DepositMethod = code; c.DepositReference = Clean(reference);
        var text = $"Deposit received before the system – {c.ContractNo} ({c.DepositDate:yyyy-MM-dd}, {code}{(c.DepositReference == null ? "" : ", " + c.DepositReference)})";
        var post = new List<PostingService.Line>();
        if (fromOpening > 0) post.Add(new(account, fromOpening, 0, text));
        if (amount > fromOpening) post.Add(new(await OpeningEquity.AccountAsync(_db, _lookups, companyId), amount - fromOpening, 0, text));
        post.Add(new(account, 0, amount, text, c.BuildingId, c.UnitId, c.TenantId, null, c.Id));
        await _posting.CreateEntryAsync(c.BranchId, today, text, OpeningDepositSource, c.Id, post, true);
        _activity.Log("supply_contract", c.Id, "deposit", text, c.BuildingId, c.BranchId);
        await _db.SaveChangesAsync();
    }

    /// <summary>Undo a deposit taken over by mistake: its opening entry is reversed and the deposit is unpaid again. Not after a settlement.</summary>
    public async Task UndoDepositTakeOverAsync(SupplyContract c)
    {
        if (!c.DepositBeforeSystem) throw new BusinessRuleException("The deposit of this contract was not recorded as received before the system.");
        if (await _db.JournalLines.AnyAsync(l => l.ContractId == c.Id && (l.JournalEntry!.SourceType == "deposit_offset" || l.JournalEntry.SourceType == "deposit_refund")))
            throw new BusinessRuleException("The deposit has already been settled, so it cannot be undone. تمت تسوية الوديعة ولا يمكن التراجع عنها.");
        var posted = await _lookups.IdAsync(LookupTypes.JournalStatus, "posted");
        // the reversal of an earlier undo has the same source; only the entry that credits the deposit is reversed
        var je = await _db.JournalLines.Where(l => l.ContractId == c.Id && (l.Credit ?? 0) > 0 && l.JournalEntry!.SourceType == OpeningDepositSource && l.JournalEntry.StatusId == posted)
            .OrderByDescending(l => l.JournalEntryId).Select(l => (long?)l.JournalEntryId).FirstOrDefaultAsync();
        if (je != null) await _posting.ReverseAsync(je.Value, DateOnly.FromDateTime(DateTime.Today), $"deposit of {c.ContractNo} was not received before the system");
        c.DepositPaid = false; c.DepositBeforeSystem = false; c.DepositDate = null; c.DepositMethod = null; c.DepositReference = null;
        _activity.Log("supply_contract", c.Id, "deposit", $"Deposit of {c.ContractNo} set back to unpaid", c.BuildingId, c.BranchId);
        await _db.SaveChangesAsync();
    }

    private async Task EnsureUnitFree(long unitId, long? exceptContractId)
    {
        var other = await _db.SupplyContracts.Where(x => x.UnitId == unitId && x.IsActive && x.Id != exceptContractId).Select(x => x.ContractNo).FirstOrDefaultAsync();
        if (other != null) throw new BusinessRuleException($"The unit already has an active contract ({other}).");
    }

    /// <summary>A tenant can only move into a unit that already has a gas meter installed.</summary>
    private async Task<Meter> RequireMeterAsync(Unit unit) =>
        await _meters.CurrentMeterAsync(unit.Id)
        ?? throw new BusinessRuleException($"Unit {unit.UnitNo} has no gas meter. Install a meter on the unit before adding a tenant.");

    private async Task RecordOpeningAsync(SupplyContract c, Meter meter, decimal value, DateTimeOffset? when)
    {
        var at = when ?? (c.StartDate >= DateOnly.FromDateTime(DateTime.Today) ? DateTimeOffset.Now : MeterOps.At(c.StartDate));
        await _meters.AddReadingAsync(meter, value, at, "manual", $"Opening reading – contract {c.ContractNo}", type: "opening", contractId: c.Id, unitId: c.UnitId);
    }

    private async Task SetUnitStatus(Unit u, string code)
    {
        var current = await _lookups.CodeAsync(u.StatusId);
        if (current is "maintenance" or "reserved" && code == "vacant") return;
        u.StatusId = await _lookups.IdOrNullAsync(LookupTypes.UnitStatus, code) ?? u.StatusId;
    }

    /// <summary>
    /// Deposit received at signing: a deposit invoice (Dr customer / Cr 2301 customer deposits, tagged with the contract so the
    /// deposit counts as held) and a receipt allocated to it (Dr cash / bank / Cr customer). Dated the deposit date (default the
    /// contract start), never in the future.
    /// </summary>
    private async Task DepositReceivedAsync(SupplyContract c, long buildingId, string? method, string? reference)
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        var date = c.DepositDate ?? (c.StartDate < today ? c.StartDate : today);
        if (date > today) date = today;
        c.DepositDate = date;
        var inv = await _billing.CreateInvoiceAsync(new InvoiceDraft(c.BranchId, c.TenantId, buildingId, c.Id, "deposit", null,
            date, date, null, null, null, $"Security deposit received at signing – {c.ContractNo}",
            new[] { new InvoiceLineInput("deposit", null, "Security deposit", 1, "each", c.DepositAmount!.Value, 0) }, true));
        await _billing.ReceiveAsync(c.BranchId, c.TenantId, c.DepositAmount!.Value, date, method, reference,
            $"Security deposit – {c.ContractNo}", new[] { new AllocationInput(inv.Id, c.DepositAmount!.Value) });
    }

    private async Task InitialInvoiceAsync(SupplyContract c, long buildingId)
    {
        var oneTime = await _lookups.IdOrNullAsync(LookupTypes.FeeCycle, "one_time");
        // all one-time fees (connection, disconnection, inspection …) go on the first invoice
        var fees = await _db.ContractFees.Where(f => f.ContractId == c.Id && f.CycleId == oneTime && f.Amount > 0).ToListAsync();
        var lines = new List<InvoiceLineInput>();
        foreach (var f in fees)
        {
            var lk = await _lookups.GetAsync(f.FeeTypeId);
            lines.Add(new InvoiceLineInput(null, f.FeeTypeId, lk?.NameEn ?? "Fee", 1, "each", f.Amount, lk?.Code == "deposit" ? 0 : null));
        }
        var depositType = await _lookups.IdOrNullAsync(LookupTypes.FeeType, "deposit");
        if ((c.DepositAmount ?? 0) > 0 && !c.DepositPaid && fees.All(f => f.FeeTypeId != depositType))
            lines.Add(new InvoiceLineInput("deposit", null, "Security deposit", 1, "each", c.DepositAmount!.Value, 0));
        if (lines.Count == 0) return;
        // the initial charges belong to the contract start (a back-dated contract is invoiced on its start date, never in the future)
        var today = DateOnly.FromDateTime(DateTime.Today);
        await _billing.CreateInvoiceAsync(new InvoiceDraft(c.BranchId, c.TenantId, buildingId, c.Id, "connection", null,
            c.StartDate < today ? c.StartDate : today, null, null, null, null, $"Initial charges – {c.ContractNo}", lines, true));
    }
}
