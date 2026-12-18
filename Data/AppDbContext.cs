using Microsoft.EntityFrameworkCore;
using ReserveCore.Domain.Entities;

namespace ReserveCore.Data;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();
    public DbSet<Resource> Resources => Set<Resource>();
    public DbSet<AvailabilityRule> AvailabilityRules => Set<AvailabilityRule>();
    public DbSet<Booking> Bookings => Set<Booking>();
    public DbSet<IdempotencyKey> IdempotencyKeys => Set<IdempotencyKey>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<DateTime>().HaveColumnType("datetime(6)");
        configurationBuilder.Properties<DateTime?>().HaveColumnType("datetime(6)");
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<User>(entity =>
        {
            entity.ToTable("Users");
            entity.HasKey(u => u.Id);

            entity.Property(u => u.Email)
                .IsRequired()
                .HasMaxLength(255);

            entity.HasIndex(u => u.Email)
                .IsUnique()
                .HasDatabaseName("IX_Users_Email");

            entity.Property(u => u.FullName)
                .IsRequired()
                .HasMaxLength(150);

            entity.Property(u => u.PasswordHash)
                .IsRequired()
                .HasMaxLength(512);

            entity.Property(u => u.Role)
                .IsRequired()
                .HasConversion<string>()
                .HasMaxLength(20);

            entity.Property(u => u.CreatedAtUtc)
                .IsRequired();
        });

        modelBuilder.Entity<Resource>(entity =>
        {
            entity.ToTable("Resources");
            entity.HasKey(r => r.Id);

            entity.Property(r => r.Name)
                .IsRequired()
                .HasMaxLength(150);

            entity.Property(r => r.Type)
                .IsRequired()
                .HasMaxLength(100);

            entity.Property(r => r.Capacity)
                .IsRequired();

            entity.Property(r => r.PricePerHour)
                .IsRequired()
                .HasPrecision(10, 2);

            entity.Property(r => r.CancellationDeadlineMinutes)
                .IsRequired()
                .HasDefaultValue(120);

            entity.Property(r => r.IsActive)
                .IsRequired()
                .HasDefaultValue(true);

            entity.Property(r => r.RowVersion)
                .IsRequired()
                .HasDefaultValue(1L)
                .IsConcurrencyToken();

            entity.Property(r => r.CreatedAtUtc)
                .IsRequired();
        });

        modelBuilder.Entity<AvailabilityRule>(entity =>
        {
            entity.ToTable("AvailabilityRules");
            entity.HasKey(a => a.Id);

            entity.Property(a => a.DayOfWeek)
                .IsRequired()
                .HasConversion<int>();

            entity.Property(a => a.OpenTimeUtc)
                .IsRequired()
                .HasColumnType("time(6)");

            entity.Property(a => a.CloseTimeUtc)
                .IsRequired()
                .HasColumnType("time(6)");

            entity.Property(a => a.MinDurationMinutes)
                .IsRequired();

            entity.Property(a => a.MaxDurationMinutes)
                .IsRequired();

            entity.HasIndex(a => new { a.ResourceId, a.DayOfWeek })
                .HasDatabaseName("IX_AvailabilityRules_ResourceId_DayOfWeek");

            entity.HasOne(a => a.Resource)
                .WithMany(r => r.AvailabilityRules)
                .HasForeignKey(a => a.ResourceId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Booking>(entity =>
        {
            entity.ToTable("Bookings");
            entity.HasKey(b => b.Id);

            entity.Property(b => b.StartUtc)
                .IsRequired();

            entity.Property(b => b.EndUtc)
                .IsRequired();

            entity.Property(b => b.TotalPrice)
                .IsRequired()
                .HasPrecision(10, 2);

            entity.Property(b => b.Status)
                .IsRequired()
                .HasConversion<string>()
                .HasMaxLength(20);

            entity.Property(b => b.CreatedAtUtc)
                .IsRequired();

            entity.HasIndex(b => new { b.ResourceId, b.StartUtc, b.EndUtc })
                .HasDatabaseName("IX_Bookings_ResourceId_StartUtc_EndUtc");

            entity.HasIndex(b => new { b.UserId, b.StartUtc })
                .HasDatabaseName("IX_Bookings_UserId_StartUtc");

            entity.HasOne(b => b.Resource)
                .WithMany(r => r.Bookings)
                .HasForeignKey(b => b.ResourceId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(b => b.User)
                .WithMany(u => u.Bookings)
                .HasForeignKey(b => b.UserId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<IdempotencyKey>(entity =>
        {
            entity.ToTable("IdempotencyKeys");
            entity.HasKey(k => k.Id);

            entity.Property(k => k.UserId)
                .IsRequired();

            entity.Property(k => k.Key)
                .IsRequired()
                .HasMaxLength(128);

            entity.Property(k => k.RequestHash)
                .IsRequired()
                .HasMaxLength(64);

            entity.Property(k => k.ResponseStatusCode)
                .IsRequired();

            entity.Property(k => k.ResponseBody)
                .IsRequired()
                .HasColumnType("longtext");

            entity.Property(k => k.CreatedAtUtc)
                .IsRequired();

            entity.Property(k => k.ExpiresAtUtc)
                .IsRequired();

            entity.HasIndex(k => new { k.UserId, k.Key })
                .IsUnique()
                .HasDatabaseName("IX_IdempotencyKeys_UserId_Key");

            entity.HasIndex(k => k.ExpiresAtUtc)
                .HasDatabaseName("IX_IdempotencyKeys_ExpiresAtUtc");
        });
    }
}
