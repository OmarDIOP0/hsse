using HSSE.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace HSSE.Data.Configurations;

internal sealed class WorkflowStepConfiguration : IEntityTypeConfiguration<WorkflowStep>
{
    public void Configure(EntityTypeBuilder<WorkflowStep> b)
    {
        b.ToTable("WorkflowSteps");
        b.Property(s => s.Comment).HasMaxLength(4000);
        b.Ignore(s => s.IsOpen);
        b.Ignore(s => s.Duration);
        b.HasIndex(s => s.DocumentId);
        b.HasIndex(s => new { s.AssigneeId, s.CompletedAt });
        b.HasIndex(s => new { s.Stage, s.CompletedAt });

        b.HasOne(s => s.Document).WithMany().HasForeignKey(s => s.DocumentId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(s => s.Version).WithMany().HasForeignKey(s => s.VersionId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(s => s.Assignee).WithMany().HasForeignKey(s => s.AssigneeId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(s => s.Actor).WithMany().HasForeignKey(s => s.ActorId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(s => s.OnBehalfOf).WithMany().HasForeignKey(s => s.OnBehalfOfId).OnDelete(DeleteBehavior.Restrict);
        b.HasMany(s => s.ChecklistResults).WithOne().HasForeignKey(r => r.WorkflowStepId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class ReviewCommentConfiguration : IEntityTypeConfiguration<ReviewComment>
{
    public void Configure(EntityTypeBuilder<ReviewComment> b)
    {
        b.ToTable("ReviewComments");
        b.Property(c => c.Body).HasMaxLength(4000).IsRequired();
        b.Property(c => c.SectionKey).HasMaxLength(40);
        b.HasIndex(c => new { c.DocumentId, c.CreatedAt });
        b.HasOne(c => c.Document).WithMany().HasForeignKey(c => c.DocumentId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(c => c.Version).WithMany().HasForeignKey(c => c.VersionId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ReviewComment>().WithMany().HasForeignKey(c => c.ParentId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(c => c.Author).WithMany().HasForeignKey(c => c.AuthorId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class HsseChecklistItemConfiguration : IEntityTypeConfiguration<HsseChecklistItem>
{
    public void Configure(EntityTypeBuilder<HsseChecklistItem> b)
    {
        b.ToTable("HsseChecklistItems");
        b.Property(i => i.Label).HasMaxLength(200).IsRequired();
        b.Property(i => i.Description).HasMaxLength(600);
        b.HasOne<DocumentType>().WithMany().HasForeignKey(i => i.DocumentTypeId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class HsseChecklistResultConfiguration : IEntityTypeConfiguration<HsseChecklistResult>
{
    public void Configure(EntityTypeBuilder<HsseChecklistResult> b)
    {
        b.ToTable("HsseChecklistResults");
        b.Property(r => r.Note).HasMaxLength(600);
        b.HasIndex(r => new { r.WorkflowStepId, r.ItemId }).IsUnique();
        b.HasOne(r => r.Item).WithMany().HasForeignKey(r => r.ItemId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class DelegationConfiguration : IEntityTypeConfiguration<Delegation>
{
    public void Configure(EntityTypeBuilder<Delegation> b)
    {
        b.ToTable("Delegations");
        b.Property(d => d.Reason).HasMaxLength(400);
        b.HasIndex(d => new { d.FromUserId, d.EndsAt });
        b.HasOne(d => d.FromUser).WithMany().HasForeignKey(d => d.FromUserId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(d => d.ToUser).WithMany().HasForeignKey(d => d.ToUserId).OnDelete(DeleteBehavior.Restrict);
    }
}
