using Microsoft.EntityFrameworkCore;
using SedraPetrol.Api.Domain.Entities;

namespace SedraPetrol.Api.Data;

/// <summary>Management review Dec 2026 (additive): cylinder sales (M-10), gas tankers (M-04), employee pay and HR records (M-11).</summary>
public partial class AppDbContext
{
    public DbSet<PremisesCylinder> PremisesCylinders => Set<PremisesCylinder>();
    public DbSet<CylinderDelivery> CylinderDeliveries => Set<CylinderDelivery>();
    public DbSet<CylinderDeliveryLine> CylinderDeliveryLines => Set<CylinderDeliveryLine>();
    public DbSet<TankerMovement> TankerMovements => Set<TankerMovement>();
    public DbSet<EmployeePay> EmployeePays => Set<EmployeePay>();
    public DbSet<EmployeeRecord> EmployeeRecords => Set<EmployeeRecord>();

    /// <summary>Audit rows of these tables carry salaries: shown only to users with «payroll.view».</summary>
    public static readonly string[] PayEntities = { nameof(EmployeePay), nameof(EmployeeRecord) };

    private static void ConfigureManagement(ModelBuilder mb)
    {
        const string notDeleted = "[is_deleted] = 0";
        mb.Entity<Restaurant>().Property(e => e.SupplyMode).HasDefaultValue(SupplyModes.Tank);   // existing restaurants use tanks
        mb.Entity<PremisesCylinder>().HasIndex(e => new { e.PremisesId, e.SizeId }).IsUnique().HasFilter(notDeleted).HasDatabaseName("ux_premises_cylinder_size");
        mb.Entity<CylinderDelivery>().HasIndex(e => e.DeliveryNo).IsUnique().HasDatabaseName("ux_cylinder_delivery_no");
        mb.Entity<CylinderDelivery>().HasIndex(e => new { e.PremisesId, e.DeliveryDate }).HasDatabaseName("ix_cylinder_delivery_premises");
        mb.Entity<CylinderDeliveryLine>().HasIndex(e => e.DeliveryId).HasDatabaseName("ix_cylinder_delivery_line_delivery");
        mb.Entity<TankerMovement>().HasIndex(e => new { e.VehicleId, e.MovementAt }).HasDatabaseName("ix_tanker_movement_vehicle");
        mb.Entity<EmployeePay>().HasIndex(e => e.EmployeeId).IsUnique().HasFilter(notDeleted).HasDatabaseName("ux_employee_pay_employee");
        mb.Entity<EmployeeRecord>().HasIndex(e => new { e.EmployeeId, e.RecordType, e.RecordDate }).HasDatabaseName("ix_employee_record_employee");

        // the SQL clean-up scripts delete premises with their building: these rows go with them
        mb.Entity<PremisesCylinder>().HasOne(e => e.Premises).WithMany().HasForeignKey(e => e.PremisesId).OnDelete(DeleteBehavior.Cascade);
        mb.Entity<CylinderDelivery>().HasOne(e => e.Premises).WithMany().HasForeignKey(e => e.PremisesId).OnDelete(DeleteBehavior.Cascade);
        mb.Entity<CylinderDelivery>().HasOne(e => e.Invoice).WithMany().HasForeignKey(e => e.InvoiceId).OnDelete(DeleteBehavior.SetNull);
        mb.Entity<CylinderDeliveryLine>().HasOne(e => e.Delivery).WithMany().HasForeignKey(e => e.DeliveryId).OnDelete(DeleteBehavior.Cascade);
    }
}
