using System.Linq.Expressions;
using HSSE.Domain;
using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace HSSE.Data;

/// <summary>
/// Contexte commun à tous les fournisseurs. Chaque fournisseur a son contexte dérivé
/// (<see cref="SqlServerAppDbContext"/>, <see cref="PostgresAppDbContext"/>, <see cref="SqliteAppDbContext"/>)
/// et son propre dossier de migrations ; le reste de l'application ne connaît que <see cref="AppDbContext"/>.
/// </summary>
public abstract class AppDbContext(DbContextOptions options)
    : IdentityDbContext<ApplicationUser, IdentityRole, string>(options), IDataProtectionKeyContext
{
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

    // Organisation
    public DbSet<Department> Departments => Set<Department>();
    public DbSet<JobFunction> JobFunctions => Set<JobFunction>();
    public DbSet<DistributionList> DistributionLists => Set<DistributionList>();
    public DbSet<DistributionListMember> DistributionListMembers => Set<DistributionListMember>();

    // Documents
    public DbSet<DocumentType> DocumentTypes => Set<DocumentType>();
    public DbSet<DocumentTemplate> DocumentTemplates => Set<DocumentTemplate>();
    public DbSet<TemplateSection> TemplateSections => Set<TemplateSection>();
    public DbSet<Document> Documents => Set<Document>();
    public DbSet<DocumentVersion> DocumentVersions => Set<DocumentVersion>();
    public DbSet<DocumentVersionSection> DocumentVersionSections => Set<DocumentVersionSection>();
    public DbSet<DocumentAudience> DocumentAudiences => Set<DocumentAudience>();
    public DbSet<DocumentLink> DocumentLinks => Set<DocumentLink>();
    public DbSet<CodeSequence> CodeSequences => Set<CodeSequence>();

    // Circuit de validation
    public DbSet<WorkflowStep> WorkflowSteps => Set<WorkflowStep>();
    public DbSet<ReviewComment> ReviewComments => Set<ReviewComment>();
    public DbSet<HsseChecklistItem> HsseChecklistItems => Set<HsseChecklistItem>();
    public DbSet<HsseChecklistResult> HsseChecklistResults => Set<HsseChecklistResult>();
    public DbSet<Delegation> Delegations => Set<Delegation>();

    // Lecture, évidences, fichiers
    public DbSet<ReadingCampaign> ReadingCampaigns => Set<ReadingCampaign>();
    public DbSet<ReadSignature> ReadSignatures => Set<ReadSignature>();
    public DbSet<Evidence> Evidences => Set<Evidence>();
    public DbSet<StoredFile> StoredFiles => Set<StoredFile>();
    public DbSet<StoredFileContent> StoredFileContents => Set<StoredFileContent>();

    // Communication, traçabilité, paramètres
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<EmailOutbox> EmailOutbox => Set<EmailOutbox>();
    public DbSet<PushSubscription> PushSubscriptions => Set<PushSubscription>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<AppSetting> AppSettings => Set<AppSetting>();

    /// <summary>Seed de démonstration : conserve les dates renseignées (pas d'horodatage automatique).</summary>
    internal bool PreserveTimestamps { get; set; }

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        // Les entités supprimées logiquement restent référencées par l'historique : comportement voulu.
        optionsBuilder.ConfigureWarnings(w =>
            w.Ignore(CoreEventId.PossibleIncorrectRequiredNavigationWithQueryFilterInteractionWarning));
    }

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);

        foreach (var entity in builder.Model.GetEntityTypes())
        {
            // Suppression logique : les entités marquées IsDeleted disparaissent des requêtes.
            if (typeof(ISoftDeletable).IsAssignableFrom(entity.ClrType) && entity.BaseType is null)
            {
                var parameter = Expression.Parameter(entity.ClrType, "e");
                var filter = Expression.Lambda(
                    Expression.Not(Expression.Property(parameter, nameof(ISoftDeletable.IsDeleted))), parameter);
                entity.SetQueryFilter(filter);
            }

            // Énumérations stockées en texte : lisibles dans la base et dans les exports, stables si l'ordre change.
            foreach (var property in entity.GetProperties())
            {
                var type = Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType;
                if (!type.IsEnum) continue;
                var converter = (ValueConverter)Activator.CreateInstance(
                    typeof(EnumToStringConverter<>).MakeGenericType(type), new ConverterMappingHints())!;
                property.SetValueConverter(converter);
                property.SetMaxLength(40);
            }
        }
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder configuration)
    {
        // Toutes les dates sont stockées et relues en UTC (Npgsql refuse les DateTime « Unspecified »).
        configuration.Properties<DateTime>().HaveConversion<UtcDateTimeConverter>();
        configuration.Properties<DateTime?>().HaveConversion<NullableUtcDateTimeConverter>();
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        BeforeSave();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        BeforeSave();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void BeforeSave()
    {
        var now = DateTime.UtcNow;
        foreach (var entry in ChangeTracker.Entries())
        {
            switch (entry.Entity)
            {
                // Journal d'audit : ajout uniquement.
                case AuditLog when entry.State is EntityState.Modified or EntityState.Deleted:
                    throw new InvalidOperationException("Le journal d'audit est immuable : modification ou suppression interdite.");

                case IHasTimestamps stamped when entry.State == EntityState.Added:
                    if (stamped.CreatedAt == default) stamped.CreatedAt = now;
                    break;

                case IHasTimestamps stamped when entry.State == EntityState.Modified && !PreserveTimestamps:
                    stamped.UpdatedAt = now;
                    break;
            }

            if (entry is { Entity: Document document, State: EntityState.Modified })
            {
                document.RowVersion = Guid.NewGuid();
            }

            // Suppression physique d'une entité métier → suppression logique.
            if (entry is { Entity: ISoftDeletable soft, State: EntityState.Deleted })
            {
                entry.State = EntityState.Modified;
                soft.IsDeleted = true;
            }
        }
    }

    private sealed class UtcDateTimeConverter() : ValueConverter<DateTime, DateTime>(
        v => v.Kind == DateTimeKind.Utc ? v : v.ToUniversalTime(),
        v => DateTime.SpecifyKind(v, DateTimeKind.Utc));

    private sealed class NullableUtcDateTimeConverter() : ValueConverter<DateTime?, DateTime?>(
        v => v.HasValue ? (v.Value.Kind == DateTimeKind.Utc ? v : v.Value.ToUniversalTime()) : v,
        v => v.HasValue ? DateTime.SpecifyKind(v.Value, DateTimeKind.Utc) : v);
}
