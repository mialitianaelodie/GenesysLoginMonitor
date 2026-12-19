using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using GenesysLoginMonitor.Models;

namespace GenesysLoginMonitor.Data;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    public DbSet<MonitoredAgent> MonitoredAgents => Set<MonitoredAgent>();
    public DbSet<AuthEvent> AuthEvents => Set<AuthEvent>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<MonitoredAgent>().HasKey(a => a.Id);
        // Index unique : la base elle-même refuse deux fois le même événement.
        b.Entity<AuthEvent>().HasIndex(e => e.EventId).IsUnique();
        b.Entity<AuthEvent>().HasIndex(e => new { e.AgentId, e.LoginDateTime });
    }

    // Toutes les dates sont lues comme des dates UTC (SQLite ne conserve pas le fuseau).
    protected override void ConfigureConventions(ModelConfigurationBuilder c)
    {
        c.Properties<DateTime>().HaveConversion<UtcDateTimeConverter>();
    }
}

public class UtcDateTimeConverter : ValueConverter<DateTime, DateTime>
{
    public UtcDateTimeConverter()
        : base(v => v.ToUniversalTime(), v => DateTime.SpecifyKind(v, DateTimeKind.Utc)) { }
}
