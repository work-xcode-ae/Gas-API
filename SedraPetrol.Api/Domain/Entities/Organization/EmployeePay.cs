using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;

namespace SedraPetrol.Api.Domain.Entities;

/// <summary>M-11: pay and leave entitlement of an employee (one row per employee). Read only with the «payroll» permission.</summary>
[Table("employee_pay")]
public partial class EmployeePay : AuditableEntity
{
    [Column("employee_id")] public long EmployeeId { get; set; }
    [Column("basic_salary"), Precision(14, 2)] public decimal BasicSalary { get; set; }
    [Column("housing_allowance"), Precision(14, 2)] public decimal HousingAllowance { get; set; }
    [Column("transport_allowance"), Precision(14, 2)] public decimal TransportAllowance { get; set; }
    [Column("other_allowance"), Precision(14, 2)] public decimal OtherAllowance { get; set; }
    [Column("commission_pct"), Precision(6, 3)] public decimal CommissionPct { get; set; }
    /// <summary>Paid annual leave per year (calendar days).</summary>
    [Column("annual_leave_days"), Precision(6, 2)] public decimal AnnualLeaveDays { get; set; } = 30;
    /// <summary>Leave balance carried in on <see cref="LeaveBalanceDate"/>; empty date = counted from the hire date.</summary>
    [Column("leave_balance_opening"), Precision(7, 2)] public decimal LeaveBalanceOpening { get; set; }
    [Column("leave_balance_date")] public DateOnly? LeaveBalanceDate { get; set; }
    [Column("notes"), MaxLength(500)] public string? Notes { get; set; }

    [ForeignKey(nameof(EmployeeId)), JsonIgnore] public Employee? Employee { get; set; }
}

/// <summary>M-11: commissions, incentives, penalties, warnings, leaves and end-of-service payments of an employee.</summary>
[Table("employee_record")]
public partial class EmployeeRecord : AuditableEntity
{
    public const string Commission = "commission", Incentive = "incentive", Penalty = "penalty", Warning = "warning", Leave = "leave", EosPayment = "eos_payment";
    public static readonly string[] Types = { Commission, Incentive, Penalty, Warning, Leave, EosPayment };
    public static readonly string[] LeaveTypes = { "annual", "sick", "unpaid", "other" };

    [Column("employee_id")] public long EmployeeId { get; set; }
    [Column("record_type"), MaxLength(20), Required] public string RecordType { get; set; } = Commission;
    [Column("record_date")] public DateOnly RecordDate { get; set; }
    /// <summary>Last day of a leave.</summary>
    [Column("end_date")] public DateOnly? EndDate { get; set; }
    /// <summary>annual | sick | unpaid | other</summary>
    [Column("leave_type"), MaxLength(20)] public string? LeaveType { get; set; }
    [Column("days"), Precision(7, 2)] public decimal? Days { get; set; }
    [Column("amount"), Precision(14, 2)] public decimal? Amount { get; set; }
    [Column("reason"), MaxLength(500)] public string? Reason { get; set; }

    [ForeignKey(nameof(EmployeeId)), JsonIgnore] public Employee? Employee { get; set; }
}
