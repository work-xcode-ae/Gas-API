using Microsoft.EntityFrameworkCore;
using SedraPetrol.Api.Domain.Entities;

namespace SedraPetrol.Api.Data;

/// <summary>
/// UAT R2-04 Refilling Requests (additive): gas stations and their tanks, refill alerts gated on NOC + Istifa,
/// and the request type column on refill_request. Existing keys and indexes are unchanged.
/// </summary>
public partial class AppDbContext
{
    public DbSet<GasStation> GasStations => Set<GasStation>();
    public DbSet<GasStationTank> GasStationTanks => Set<GasStationTank>();
    public DbSet<RefillAlert> RefillAlerts => Set<RefillAlert>();

    /// <summary>Runs after the global "Restrict everywhere" loop, so these delete behaviours apply to the new foreign keys only.</summary>
    private static void ConfigureRefilling(ModelBuilder mb)
    {
        const string notDeleted = "[is_deleted] = 0";

        // existing rows become Bin Sidra building refills
        mb.Entity<RefillRequest>().Property(e => e.RequestType).HasDefaultValue(RefillRequestTypes.Building);
        mb.Entity<RefillRequest>().HasIndex(e => e.RequestType).HasDatabaseName("ix_refill_request_type");

        mb.Entity<GasStation>().HasIndex(e => e.Code).IsUnique().HasDatabaseName("ux_gas_station_code");
        mb.Entity<GasStationTank>().HasIndex(e => e.TankId).IsUnique().HasFilter(notDeleted).HasDatabaseName("ux_gas_station_tank_tank");
        mb.Entity<GasStationTank>().HasIndex(e => e.GasStationId).HasDatabaseName("ix_gas_station_tank_station");
        mb.Entity<RefillAlert>().HasIndex(e => new { e.TankId, e.ResolvedAt }).HasDatabaseName("ix_refill_alert_tank_open");
        mb.Entity<RefillAlert>().HasIndex(e => new { e.Status, e.SentAt }).HasDatabaseName("ix_refill_alert_status_sent");
        mb.Entity<RefillAlert>().HasIndex(e => e.BuildingId).HasDatabaseName("ix_refill_alert_building");

        // the SQL clean-up scripts delete tanks before buildings: the links and alerts go with the tank
        mb.Entity<GasStationTank>().HasOne(e => e.GasStation).WithMany().HasForeignKey(e => e.GasStationId).OnDelete(DeleteBehavior.Cascade);
        mb.Entity<GasStationTank>().HasOne(e => e.Tank).WithMany().HasForeignKey(e => e.TankId).OnDelete(DeleteBehavior.Cascade);
        mb.Entity<RefillAlert>().HasOne(e => e.Tank).WithMany().HasForeignKey(e => e.TankId).OnDelete(DeleteBehavior.Cascade);
    }
}
