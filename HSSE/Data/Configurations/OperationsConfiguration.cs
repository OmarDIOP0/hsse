using HSSE.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace HSSE.Data.Configurations;

internal sealed class ReadingCampaignConfiguration : IEntityTypeConfiguration<ReadingCampaign>
{
    public void Configure(EntityTypeBuilder<ReadingCampaign> b)
    {
        b.ToTable("ReadingCampaigns");
        b.HasIndex(c => new { c.Status, c.DueAt });
        b.HasIndex(c => c.DocumentId);
        b.HasOne(c => c.Document).WithMany().HasForeignKey(c => c.DocumentId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(c => c.Version).WithMany().HasForeignKey(c => c.VersionId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(c => c.LaunchedById).OnDelete(DeleteBehavior.Restrict);
        b.HasMany(c => c.Signatures).WithOne(s => s.Campaign).HasForeignKey(s => s.CampaignId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class ReadSignatureConfiguration : IEntityTypeConfiguration<ReadSignature>
{
    public void Configure(EntityTypeBuilder<ReadSignature> b)
    {
        b.ToTable("ReadSignatures");
        b.Property(s => s.VersionHash).HasMaxLength(64);
        b.Property(s => s.IpAddress).HasMaxLength(64);
        b.Property(s => s.UserAgent).HasMaxLength(400);
        b.Property(s => s.SealProvider).HasMaxLength(40);
        b.Property(s => s.Seal).HasMaxLength(1000);
        b.HasIndex(s => new { s.CampaignId, s.UserId }).IsUnique();
        b.HasIndex(s => new { s.UserId, s.Status });
        b.HasOne(s => s.User).WithMany().HasForeignKey(s => s.UserId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<StoredFile>().WithMany().HasForeignKey(s => s.SignatureImageId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class EvidenceConfiguration : IEntityTypeConfiguration<Evidence>
{
    public void Configure(EntityTypeBuilder<Evidence> b)
    {
        b.ToTable("Evidences");
        b.Property(e => e.Title).HasMaxLength(200).IsRequired();
        b.Property(e => e.Description).HasMaxLength(2000);
        b.HasIndex(e => e.ClientId).IsUnique();
        b.HasIndex(e => e.DocumentId);
        b.HasIndex(e => e.CapturedAt);
        b.HasIndex(e => new { e.Type, e.DepartmentId });
        b.HasOne(e => e.Document).WithMany().HasForeignKey(e => e.DocumentId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(e => e.File).WithMany().HasForeignKey(e => e.FileId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(e => e.Author).WithMany().HasForeignKey(e => e.AuthorId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(e => e.Department).WithMany().HasForeignKey(e => e.DepartmentId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class StoredFileConfiguration : IEntityTypeConfiguration<StoredFile>
{
    public void Configure(EntityTypeBuilder<StoredFile> b)
    {
        b.ToTable("StoredFiles");
        b.Property(f => f.OriginalName).HasMaxLength(260).IsRequired();
        b.Property(f => f.StoredName).HasMaxLength(100).IsRequired();
        b.Property(f => f.ContentType).HasMaxLength(120).IsRequired();
        b.Property(f => f.Sha256).HasMaxLength(64).IsRequired();
        b.Property(f => f.Provider).HasMaxLength(20).IsRequired();
        b.HasIndex(f => f.StoredName).IsUnique();
        b.HasIndex(f => f.DocumentId);
        b.HasOne<Document>().WithMany().HasForeignKey(f => f.DocumentId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(f => f.UploadedById).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<StoredFileContent>().WithOne().HasForeignKey<StoredFileContent>(c => c.FileId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class StoredFileContentConfiguration : IEntityTypeConfiguration<StoredFileContent>
{
    public void Configure(EntityTypeBuilder<StoredFileContent> b)
    {
        b.ToTable("StoredFileContents");
        b.HasKey(c => c.FileId);
        b.Property(c => c.Data).IsRequired();
    }
}

internal sealed class NotificationConfiguration : IEntityTypeConfiguration<Notification>
{
    public void Configure(EntityTypeBuilder<Notification> b)
    {
        b.ToTable("Notifications");
        b.Property(n => n.Title).HasMaxLength(200).IsRequired();
        b.Property(n => n.Body).HasMaxLength(1000);
        b.Property(n => n.Url).HasMaxLength(400);
        b.Property(n => n.DedupKey).HasMaxLength(120);
        b.HasIndex(n => new { n.UserId, n.ReadAt, n.CreatedAt });
        b.HasIndex(n => new { n.UserId, n.DedupKey });
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(n => n.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class EmailOutboxConfiguration : IEntityTypeConfiguration<EmailOutbox>
{
    public void Configure(EntityTypeBuilder<EmailOutbox> b)
    {
        b.ToTable("EmailOutbox");
        b.Property(e => e.To).HasMaxLength(320).IsRequired();
        b.Property(e => e.Subject).HasMaxLength(300).IsRequired();
        b.Property(e => e.HtmlBody).IsRequired();
        b.Property(e => e.LastError).HasMaxLength(2000);
        b.Property(e => e.DedupKey).HasMaxLength(120);
        b.HasIndex(e => new { e.Status, e.CreatedAt });
        b.HasIndex(e => e.DedupKey);
    }
}

internal sealed class PushSubscriptionConfiguration : IEntityTypeConfiguration<PushSubscription>
{
    public void Configure(EntityTypeBuilder<PushSubscription> b)
    {
        b.ToTable("PushSubscriptions");
        b.Property(p => p.Endpoint).HasMaxLength(800).IsRequired();
        b.Property(p => p.P256dh).HasMaxLength(200).IsRequired();
        b.Property(p => p.Auth).HasMaxLength(100).IsRequired();
        b.Property(p => p.UserAgent).HasMaxLength(400);
        b.HasIndex(p => p.Endpoint).IsUnique();
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(p => p.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class DistributionListConfiguration : IEntityTypeConfiguration<DistributionList>
{
    public void Configure(EntityTypeBuilder<DistributionList> b)
    {
        b.ToTable("DistributionLists");
        b.Property(l => l.Name).HasMaxLength(120).IsRequired();
        b.Property(l => l.Description).HasMaxLength(400);
        b.HasIndex(l => l.Name).IsUnique();
        b.HasMany(l => l.Members).WithOne().HasForeignKey(m => m.DistributionListId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class DistributionListMemberConfiguration : IEntityTypeConfiguration<DistributionListMember>
{
    public void Configure(EntityTypeBuilder<DistributionListMember> b)
    {
        b.ToTable("DistributionListMembers");
        b.HasKey(m => new { m.DistributionListId, m.UserId });
        b.HasOne(m => m.User).WithMany().HasForeignKey(m => m.UserId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class AuditLogConfiguration : IEntityTypeConfiguration<AuditLog>
{
    public void Configure(EntityTypeBuilder<AuditLog> b)
    {
        b.ToTable("AuditLogs");
        b.Property(a => a.UserId).HasMaxLength(450);
        b.Property(a => a.UserName).HasMaxLength(160);
        b.Property(a => a.Action).HasMaxLength(60).IsRequired();
        b.Property(a => a.EntityType).HasMaxLength(60);
        b.Property(a => a.EntityId).HasMaxLength(60);
        b.Property(a => a.Summary).HasMaxLength(1000).IsRequired();
        b.Property(a => a.IpAddress).HasMaxLength(64);
        b.Property(a => a.UserAgent).HasMaxLength(400);
        b.HasIndex(a => a.OccurredAt);
        b.HasIndex(a => new { a.UserId, a.OccurredAt });
        b.HasIndex(a => new { a.EntityType, a.EntityId });
        b.HasIndex(a => a.Action);
        // Pas de clé étrangère vers les utilisateurs : le journal survit à tout, même à un compte supprimé.
    }
}

internal sealed class AppSettingConfiguration : IEntityTypeConfiguration<AppSetting>
{
    public void Configure(EntityTypeBuilder<AppSetting> b)
    {
        b.ToTable("AppSettings");
        b.HasKey(s => s.Key);
        b.Property(s => s.Key).HasMaxLength(80);
        b.Property(s => s.Value).HasMaxLength(2000).IsRequired();
        b.Property(s => s.Description).HasMaxLength(400);
    }
}
