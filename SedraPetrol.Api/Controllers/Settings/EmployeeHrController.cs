using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SedraPetrol.Api.Common;
using SedraPetrol.Api.Domain.Entities;
using SedraPetrol.Api.Security;

namespace SedraPetrol.Api.Controllers;

/// <summary>
/// M-11: salary, commissions, incentives, leave balances, penalties, warnings and end-of-service benefits of an employee.
/// Own permission module «payroll» (salaries are not part of the employees list). Records only: nothing is posted to the ledger.
/// </summary>
[Route("api/employees/{employeeId:long}/hr")]
[PermissionModule("payroll")]
public class EmployeeHrController : ApiControllerBase
{
    public record PayInput(decimal BasicSalary, decimal HousingAllowance, decimal TransportAllowance, decimal OtherAllowance, decimal CommissionPct,
        decimal AnnualLeaveDays, decimal LeaveBalanceOpening, DateOnly? LeaveBalanceDate, string? Notes);
    public record RecordInput(string Type, DateOnly Date, DateOnly? EndDate, string? LeaveType, decimal? Days, decimal? Amount, string? Reason);

    private async Task<Employee> Load(long id)
    {
        var e = await Db.Employees.FirstOrDefaultAsync(x => x.Id == id) ?? throw new NotFoundException("Employee", id);
        EnsureBranchAccess(e.BranchId);
        return e;
    }

    /// <summary>
    /// End-of-service benefit on the basic salary (UAE Federal Decree-Law 33 of 2021, art. 51): nothing before one full year; 21 days per year
    /// for the first five years, 30 days per year after that, part years in proportion; at most two years' pay. Unpaid leave days do not count.
    /// </summary>
    public static (decimal ServiceDays, decimal Years, decimal BenefitDays, decimal Amount) EndOfService(decimal basicSalary, DateOnly? hired, DateOnly asOf, decimal unpaidDays)
    {
        if (hired == null || asOf < hired) return (0, 0, 0, 0);
        var days = Math.Max(0, asOf.DayNumber - hired.Value.DayNumber + 1 - unpaidDays);
        var years = days / 365m;
        if (years < 1) return (days, Math.Round(years, 2), 0, 0);
        var benefit = Math.Min(years, 5) * 21 + Math.Max(0, years - 5) * 30;
        var amount = Math.Min(benefit * basicSalary / 30m, basicSalary * 24);
        return (days, Math.Round(years, 2), Math.Round(benefit, 2), Math.Round(amount, 2, MidpointRounding.AwayFromZero));
    }

    [HttpGet]
    public async Task<IActionResult> Get(long employeeId, [FromQuery] DateOnly? asOf)
    {
        var e = await Load(employeeId);
        var on = asOf ?? Today;
        var pay = await Db.EmployeePays.AsNoTracking().FirstOrDefaultAsync(p => p.EmployeeId == employeeId);
        var rows = await Db.EmployeeRecords.AsNoTracking().Where(r => r.EmployeeId == employeeId).OrderByDescending(r => r.RecordDate).ThenByDescending(r => r.Id).ToListAsync();
        var p = pay ?? new EmployeePay();

        // leave balance = carried in + entitlement earned since − annual leave taken since
        var since = p.LeaveBalanceDate ?? e.HireDate;
        var accrued = since == null || on < since ? 0 : Math.Round((on.DayNumber - since.Value.DayNumber) / 365m * p.AnnualLeaveDays, 2);
        decimal Days(string leaveType, DateOnly? from) => rows.Where(r => r.RecordType == EmployeeRecord.Leave && r.LeaveType == leaveType && r.RecordDate <= on && (from == null || r.RecordDate >= from)).Sum(r => r.Days ?? 0);
        var taken = Days("annual", since);
        var eos = EndOfService(p.BasicSalary, e.HireDate, on, Days("unpaid", null));
        var eosPaid = rows.Where(r => r.RecordType == EmployeeRecord.EosPayment).Sum(r => r.Amount ?? 0);
        var yearStart = new DateOnly(on.Year, 1, 1);
        decimal Sum(string type) => rows.Where(r => r.RecordType == type && r.RecordDate >= yearStart && r.RecordDate <= on).Sum(r => r.Amount ?? 0);
        return Ok(new
        {
            employeeId, e.HireDate, asOf = on, hasPay = pay != null,
            pay = new { p.BasicSalary, p.HousingAllowance, p.TransportAllowance, p.OtherAllowance, total = p.BasicSalary + p.HousingAllowance + p.TransportAllowance + p.OtherAllowance, p.CommissionPct, p.AnnualLeaveDays, p.LeaveBalanceOpening, p.LeaveBalanceDate, p.Notes },
            leave = new { since, opening = p.LeaveBalanceOpening, accrued, taken, balance = p.LeaveBalanceOpening + accrued - taken, sickThisYear = Days("sick", yearStart), unpaid = Days("unpaid", null) },
            endOfService = new { eos.ServiceDays, eos.Years, eos.BenefitDays, eos.Amount, paid = eosPaid, due = Math.Max(0, eos.Amount - eosPaid) },
            thisYear = new { commissions = Sum(EmployeeRecord.Commission), incentives = Sum(EmployeeRecord.Incentive), penalties = Sum(EmployeeRecord.Penalty), warnings = rows.Count(r => r.RecordType == EmployeeRecord.Warning && r.RecordDate >= yearStart && r.RecordDate <= on) },
            records = rows.Select(r => new { r.Id, type = r.RecordType, date = r.RecordDate, r.EndDate, r.LeaveType, r.Days, r.Amount, r.Reason }),
        });
    }

    [HttpPut("pay")]
    public async Task<IActionResult> SavePay(long employeeId, [FromBody] PayInput i)
    {
        var e = await Load(employeeId);
        if (new[] { i.BasicSalary, i.HousingAllowance, i.TransportAllowance, i.OtherAllowance, i.CommissionPct, i.AnnualLeaveDays }.Any(x => x < 0)) throw new AppException("Amounts cannot be negative. القيم لا يمكن أن تكون سالبة.");
        if (i.CommissionPct > 100) throw new AppException("The commission must be between 0 and 100%.");
        if (i.AnnualLeaveDays > 365) throw new AppException("The annual leave entitlement is not valid.");
        var p = await Db.EmployeePays.FirstOrDefaultAsync(x => x.EmployeeId == employeeId);
        if (p == null) { p = new EmployeePay { EmployeeId = employeeId }; Db.EmployeePays.Add(p); }
        p.BasicSalary = i.BasicSalary; p.HousingAllowance = i.HousingAllowance; p.TransportAllowance = i.TransportAllowance; p.OtherAllowance = i.OtherAllowance; p.CommissionPct = i.CommissionPct;
        p.AnnualLeaveDays = i.AnnualLeaveDays; p.LeaveBalanceOpening = i.LeaveBalanceOpening; p.LeaveBalanceDate = i.LeaveBalanceDate; p.Notes = string.IsNullOrWhiteSpace(i.Notes) ? null : i.Notes.Trim();
        await Db.SaveChangesAsync();
        return await Get(employeeId, null);
    }

    private static void Apply(EmployeeRecord r, RecordInput i)
    {
        var type = (i.Type ?? "").Trim().ToLowerInvariant();
        if (!EmployeeRecord.Types.Contains(type)) throw new AppException($"type must be one of: {string.Join(", ", EmployeeRecord.Types)}.");
        r.RecordType = type; r.RecordDate = i.Date; r.Reason = string.IsNullOrWhiteSpace(i.Reason) ? null : i.Reason.Trim();
        r.EndDate = null; r.LeaveType = null; r.Days = null; r.Amount = null;
        if (type == EmployeeRecord.Leave)
        {
            r.LeaveType = (i.LeaveType ?? "annual").Trim().ToLowerInvariant();
            if (!EmployeeRecord.LeaveTypes.Contains(r.LeaveType)) throw new AppException("Unknown leave type.");
            r.EndDate = i.EndDate ?? i.Date;
            if (r.EndDate < i.Date) throw new AppException("The leave cannot end before it starts. نهاية الإجازة قبل بدايتها.");
            r.Days = i.Days ?? r.EndDate.Value.DayNumber - i.Date.DayNumber + 1;
            if (r.Days <= 0 || r.Days > r.EndDate.Value.DayNumber - i.Date.DayNumber + 1) throw new AppException("The number of days does not match the leave dates. عدد الأيام لا يطابق التواريخ.");
        }
        else if (type == EmployeeRecord.Warning || type == EmployeeRecord.Penalty)
        {
            if (r.Reason == null) throw new AppException("The reason is required. السبب مطلوب.");
            if (type == EmployeeRecord.Penalty) { if (i.Amount < 0) throw new AppException("The amount cannot be negative."); r.Amount = i.Amount; }
        }
        else
        {
            if (i.Amount is null or <= 0) throw new AppException("The amount must be greater than zero. المبلغ يجب أن يكون أكبر من صفر.");
            r.Amount = i.Amount;
        }
    }

    private async Task CheckLeaveOverlap(EmployeeRecord r)
    {
        if (r.RecordType == EmployeeRecord.Leave && await Db.EmployeeRecords.AnyAsync(x => x.EmployeeId == r.EmployeeId && x.Id != r.Id && x.RecordType == EmployeeRecord.Leave && x.RecordDate <= r.EndDate && x.EndDate >= r.RecordDate))
            throw new BusinessRuleException("The employee already has a leave in these dates. توجد إجازة أخرى في نفس التواريخ.");
    }

    [HttpPost("records")]
    public async Task<IActionResult> AddRecord(long employeeId, [FromBody] RecordInput input)
    {
        await Load(employeeId);
        var r = new EmployeeRecord { EmployeeId = employeeId };
        Apply(r, input); await CheckLeaveOverlap(r);
        Db.EmployeeRecords.Add(r);
        await Db.SaveChangesAsync();
        return Ok(new { r.Id });
    }

    [HttpPut("records/{recordId:long}")]
    public async Task<IActionResult> UpdateRecord(long employeeId, long recordId, [FromBody] RecordInput input)
    {
        await Load(employeeId);
        var r = await Db.EmployeeRecords.FirstOrDefaultAsync(x => x.Id == recordId && x.EmployeeId == employeeId) ?? throw new NotFoundException("EmployeeRecord", recordId);
        Apply(r, input); await CheckLeaveOverlap(r);
        await Db.SaveChangesAsync();
        return NoContent();
    }

    [HttpDelete("records/{recordId:long}")]
    public async Task<IActionResult> DeleteRecord(long employeeId, long recordId)
    {
        await Load(employeeId);
        var r = await Db.EmployeeRecords.FirstOrDefaultAsync(x => x.Id == recordId && x.EmployeeId == employeeId) ?? throw new NotFoundException("EmployeeRecord", recordId);
        Db.EmployeeRecords.Remove(r);
        await Db.SaveChangesAsync();
        return NoContent();
    }
}
