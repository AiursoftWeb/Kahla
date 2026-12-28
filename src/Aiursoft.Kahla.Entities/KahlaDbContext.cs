using System.Diagnostics.CodeAnalysis;
using Aiursoft.DbTools;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.Kahla.Entities;

[ExcludeFromCodeCoverage]
public abstract class TemplateDbContext(DbContextOptions options) : IdentityDbContext<User>(options), ICanMigrate
{
    public DbSet<GlobalSetting> GlobalSettings => Set<GlobalSetting>();
    public DbSet<ChatThread> ChatThreads => Set<ChatThread>();
    public DbSet<UserThreadRelation> UserThreadRelations => Set<UserThreadRelation>();
    public DbSet<ContactRecord> ContactRecords => Set<ContactRecord>();
    public DbSet<BlockRecord> BlockRecords => Set<BlockRecord>();
    public DbSet<Device> Devices => Set<Device>();
    public DbSet<Report> Reports => Set<Report>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.Entity<ChatThread>(entity =>
        {
            entity.HasIndex(t => t.DirectMessageKey).IsUnique();
            entity.HasIndex(t => new { t.IsDirectMessage, t.AllowSearchByName });
            entity.HasOne(t => t.OwnerUser)
                .WithMany()
                .HasForeignKey(t => t.OwnerUserId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        builder.Entity<UserThreadRelation>(entity =>
        {
            entity.HasIndex(r => new { r.UserId, r.ThreadId }).IsUnique();
            entity.HasIndex(r => new { r.ThreadId, r.JoinTime });
            entity.HasOne(r => r.User)
                .WithMany(u => u.ThreadsRelations)
                .HasForeignKey(r => r.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(r => r.Thread)
                .WithMany(t => t.Members)
                .HasForeignKey(r => r.ThreadId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<ContactRecord>(entity =>
        {
            entity.HasIndex(c => new { c.CreatorId, c.TargetId }).IsUnique();
            entity.HasOne(c => c.Creator)
                .WithMany(u => u.KnownContacts)
                .HasForeignKey(c => c.CreatorId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(c => c.Target)
                .WithMany(u => u.OfKnownContacts)
                .HasForeignKey(c => c.TargetId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<BlockRecord>(entity =>
        {
            entity.HasIndex(b => new { b.CreatorId, b.TargetId }).IsUnique();
            entity.HasOne(b => b.Creator)
                .WithMany(u => u.BlockList)
                .HasForeignKey(b => b.CreatorId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(b => b.Target)
                .WithMany(u => u.BlockedBy)
                .HasForeignKey(b => b.TargetId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<Device>(entity =>
        {
            entity.HasOne(d => d.Owner)
                .WithMany(u => u.Devices)
                .HasForeignKey(d => d.OwnerId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<Report>(entity =>
        {
            entity.HasOne(r => r.Trigger)
                .WithMany(u => u.Reported)
                .HasForeignKey(r => r.TriggerId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(r => r.Target)
                .WithMany(u => u.ByReported)
                .HasForeignKey(r => r.TargetId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(r => r.TargetThread)
                .WithMany()
                .HasForeignKey(r => r.TargetThreadId)
                .OnDelete(DeleteBehavior.SetNull);
        });
    }

    public virtual Task MigrateAsync(CancellationToken cancellationToken) =>
        Database.MigrateAsync(cancellationToken);

    public virtual Task<bool> CanConnectAsync() =>
        Database.CanConnectAsync();
}
