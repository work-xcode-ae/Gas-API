using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;

namespace SedraPetrol.Api.Domain.Entities;

/// <summary>Table <c>amc_payment_schedule</c> (auto-generated from sedra_schema_v2.2_sqlserver.sql).</summary>
[Table("amc_payment_schedule")]
public partial class AmcPaymentSchedule : AuditableEntity
{
    [Column("contract_id")]
    public long ContractId { get; set; }

    [Column("label")]
    [MaxLength(100)]
    public string? Label { get; set; }

    [Column("due_date")]
    public DateOnly DueDate { get; set; }

    [Column("amount")]
    [Precision(14, 2)]
    public decimal Amount { get; set; }

    [Column("status_id")]
    public long? StatusId { get; set; }

    [Column("vendor_bill_id")]
    public long? VendorBillId { get; set; }

    /// <summary>Invoice sent to the client (building owner) for this instalment — issued on / after the instalment date.</summary>
    [Column("invoice_id")]
    public long? InvoiceId { get; set; }

    /// <summary>First day of service this instalment covers. Fixed when the instalment is planned: moving the invoice date never moves it.
    /// NULL (instalments planned before this column) → the instalment date.</summary>
    [Column("period_start")]
    public DateOnly? PeriodStart { get; set; }

    /// <summary>Last day of service this instalment covers. NULL → the day before the next instalment (or the contract end).</summary>
    [Column("period_end")]
    public DateOnly? PeriodEnd { get; set; }

    /// <summary>Date of the last «maintenance invoice to issue» reminder (<c>AmcReminderService</c>).</summary>
    [Column("last_reminder_on")]
    public DateOnly? LastReminderOn { get; set; }

    [Column("notes")]
    public string? Notes { get; set; }

    // ---- navigation properties (not serialized) ----
    [ForeignKey(nameof(ContractId)), JsonIgnore]
    public AmcContract? Contract { get; set; }

    [ForeignKey(nameof(StatusId)), JsonIgnore]
    public LookupValue? Status { get; set; }

    [ForeignKey(nameof(InvoiceId)), JsonIgnore]
    public Invoice? Invoice { get; set; }

    [ForeignKey(nameof(VendorBillId)), JsonIgnore]
    public VendorBill? VendorBill { get; set; }
}
