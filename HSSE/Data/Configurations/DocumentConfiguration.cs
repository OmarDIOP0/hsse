using HSSE.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace HSSE.Data.Configurations;

// Règle générale : suppression en cascade seulement pour les enfants « possédés » ; tout le reste en Restrict
// (les entités métier sont supprimées logiquement, et SQL Server refuse les chemins de cascade multiples).

internal sealed class DocumentTypeConfiguration : IEntityTypeConfiguration<DocumentType>
{
    public void Configure(EntityTypeBuilder<DocumentType> b)
    {
        b.ToTable("DocumentTypes");
        b.Property(t => t.Code).HasMaxLength(3).IsRequired();
        b.Property(t => t.Name).HasMaxLength(80).IsRequired();
        b.Property(t => t.Description).HasMaxLength(400);
        b.Property(t => t.Icon).HasMaxLength(40).IsRequired();
        b.HasIndex(t => t.Code).IsUnique();
    }
}

internal sealed class DocumentTemplateConfiguration : IEntityTypeConfiguration<DocumentTemplate>
{
    public void Configure(EntityTypeBuilder<DocumentTemplate> b)
    {
        b.ToTable("DocumentTemplates");
        b.Property(t => t.Name).HasMaxLength(160).IsRequired();
        b.Property(t => t.Description).HasMaxLength(600);
        b.HasOne(t => t.DocumentType).WithMany().HasForeignKey(t => t.DocumentTypeId).OnDelete(DeleteBehavior.Restrict);
        b.HasMany(t => t.Sections).WithOne().HasForeignKey(s => s.TemplateId).OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(t => t.DocumentTypeId);
    }
}

internal sealed class TemplateSectionConfiguration : IEntityTypeConfiguration<TemplateSection>
{
    public void Configure(EntityTypeBuilder<TemplateSection> b)
    {
        b.ToTable("TemplateSections");
        b.Property(s => s.Key).HasMaxLength(40).IsRequired();
        b.Property(s => s.Title).HasMaxLength(160).IsRequired();
        b.Property(s => s.Guidance).HasMaxLength(1000);
        b.HasIndex(s => new { s.TemplateId, s.Key }).IsUnique();
    }
}

internal sealed class DocumentEntityConfiguration : IEntityTypeConfiguration<Document>
{
    public void Configure(EntityTypeBuilder<Document> b)
    {
        b.ToTable("Documents");
        b.Property(d => d.Code).HasMaxLength(40).IsRequired();
        b.Property(d => d.Title).HasMaxLength(200).IsRequired();
        b.Property(d => d.Keywords).HasMaxLength(500).IsRequired();
        b.Property(d => d.RowVersion).IsConcurrencyToken();

        b.HasIndex(d => d.Code).IsUnique();
        b.HasIndex(d => d.Status);
        b.HasIndex(d => d.DepartmentId);
        b.HasIndex(d => d.DocumentTypeId);
        b.HasIndex(d => d.ExpiresAt);
        b.HasIndex(d => d.Classification);

        b.HasOne(d => d.DocumentType).WithMany().HasForeignKey(d => d.DocumentTypeId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(d => d.Department).WithMany().HasForeignKey(d => d.DepartmentId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(d => d.Template).WithMany().HasForeignKey(d => d.TemplateId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(d => d.Owner).WithMany().HasForeignKey(d => d.OwnerId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(d => d.Approver).WithMany().HasForeignKey(d => d.ApproverId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(d => d.HsseReviewer).WithMany().HasForeignKey(d => d.HsseReviewerId).OnDelete(DeleteBehavior.Restrict);

        // Lien circulaire Document ↔ version courante : clé optionnelle, renseignée après l'insertion de la version.
        b.HasOne(d => d.CurrentVersion).WithMany().HasForeignKey(d => d.CurrentVersionId).OnDelete(DeleteBehavior.Restrict);
        b.HasMany(d => d.Versions).WithOne(v => v.Document).HasForeignKey(v => v.DocumentId).OnDelete(DeleteBehavior.Restrict);

        b.HasMany(d => d.Audiences).WithOne().HasForeignKey(a => a.DocumentId).OnDelete(DeleteBehavior.Cascade);
        b.HasMany(d => d.Links).WithOne().HasForeignKey(l => l.DocumentId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class DocumentVersionConfiguration : IEntityTypeConfiguration<DocumentVersion>
{
    public void Configure(EntityTypeBuilder<DocumentVersion> b)
    {
        b.ToTable("DocumentVersions");
        b.Property(v => v.ChangeSummary).HasMaxLength(2000).IsRequired();
        b.Property(v => v.ContentHash).HasMaxLength(64);
        b.HasIndex(v => new { v.DocumentId, v.Number }).IsUnique();
        b.HasIndex(v => v.Status);
        b.HasIndex(v => v.PublishedAt);

        b.HasOne(v => v.SourceFile).WithMany().HasForeignKey(v => v.SourceFileId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(v => v.Author).WithMany().HasForeignKey(v => v.AuthorId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(v => v.VerifiedBy).WithMany().HasForeignKey(v => v.VerifiedById).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(v => v.ApprovedBy).WithMany().HasForeignKey(v => v.ApprovedById).OnDelete(DeleteBehavior.Restrict);
        b.HasMany(v => v.Sections).WithOne().HasForeignKey(s => s.VersionId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class DocumentVersionSectionConfiguration : IEntityTypeConfiguration<DocumentVersionSection>
{
    public void Configure(EntityTypeBuilder<DocumentVersionSection> b)
    {
        b.ToTable("DocumentVersionSections");
        b.Property(s => s.Key).HasMaxLength(40).IsRequired();
        b.Property(s => s.Title).HasMaxLength(160).IsRequired();
        b.Property(s => s.Html).IsRequired();
        b.HasIndex(s => new { s.VersionId, s.Key }).IsUnique();
    }
}

internal sealed class DocumentAudienceConfiguration : IEntityTypeConfiguration<DocumentAudience>
{
    public void Configure(EntityTypeBuilder<DocumentAudience> b)
    {
        b.ToTable("DocumentAudiences");
        b.HasIndex(a => a.DocumentId);
        b.HasOne(a => a.Department).WithMany().HasForeignKey(a => a.DepartmentId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(a => a.JobFunction).WithMany().HasForeignKey(a => a.JobFunctionId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(a => a.User).WithMany().HasForeignKey(a => a.UserId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne(a => a.DistributionList).WithMany().HasForeignKey(a => a.DistributionListId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class DocumentLinkConfiguration : IEntityTypeConfiguration<DocumentLink>
{
    public void Configure(EntityTypeBuilder<DocumentLink> b)
    {
        b.ToTable("DocumentLinks");
        b.HasIndex(l => new { l.DocumentId, l.LinkedDocumentId }).IsUnique();
        b.HasOne(l => l.LinkedDocument).WithMany().HasForeignKey(l => l.LinkedDocumentId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class CodeSequenceConfiguration : IEntityTypeConfiguration<CodeSequence>
{
    public void Configure(EntityTypeBuilder<CodeSequence> b)
    {
        b.ToTable("CodeSequences");
        b.HasIndex(s => new { s.DepartmentId, s.DocumentTypeId }).IsUnique();
        b.Property(s => s.LastNumber).IsConcurrencyToken();
        b.HasOne<Department>().WithMany().HasForeignKey(s => s.DepartmentId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<DocumentType>().WithMany().HasForeignKey(s => s.DocumentTypeId).OnDelete(DeleteBehavior.Restrict);
    }
}
