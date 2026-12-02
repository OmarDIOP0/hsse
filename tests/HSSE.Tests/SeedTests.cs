using HSSE.Data;
using HSSE.Data.Seed;
using HSSE.Domain;
using HSSE.Services;
using System.Security.Claims;
using HSSE.BackgroundJobs;
using HSSE.Services.Auth;
using HSSE.Services.Reading;
using HSSE.Services.Workflow;
using HSSE.Services.Documents;
using HSSE.Services.Files;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace HSSE.Tests;

/// <summary>Migrations SQLite + seed complet de démonstration sur une base en mémoire.</summary>
public sealed class SeedTests : IAsyncLifetime
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private ServiceProvider _services = null!;
    private readonly FixedHttpContextAccessor _http = new();

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Seed:DemoData"] = "true" })
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddDbContext<SqliteAppDbContext>(o => o.UseSqlite(_connection));
        services.AddScoped<AppDbContext>(sp => sp.GetRequiredService<SqliteAppDbContext>());
        services.AddDataProtection();
        services.AddIdentityCore<ApplicationUser>(o =>
            {
                o.Password.RequiredLength = 10;
                o.User.RequireUniqueEmail = true;
            })
            .AddRoles<IdentityRole>()
            .AddEntityFrameworkStores<AppDbContext>();
        services.AddScoped<IFileStorage, DatabaseFileStorage>();
        services.AddScoped<ISettingsService, SettingsService>();
        services.AddScoped<DataSeeder>();
        services.AddSingleton<IHttpContextAccessor>(_http);
        services.AddScoped<CurrentUser>();
        services.AddScoped<DocumentAccess>();
        services.AddScoped<AuditService>();
        services.AddScoped<NotificationService>();
        services.AddScoped<AudienceResolver>();
        services.AddScoped<WorkflowService>();
        services.AddScoped<WorkflowAlerts>();
        services.AddScoped<ReadingService>();
        services.AddSingleton<ISignatureSealer, DataProtectionSignatureSealer>();
        services.AddScoped<ReadingReminders>();
        _services = services.BuildServiceProvider();

        using var scope = _services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.MigrateAsync();
    }

    public async Task DisposeAsync()
    {
        await _services.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private async Task SeedAsync()
    {
        using var scope = _services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<DataSeeder>().SeedAsync();
    }

    [Fact]
    public async Task Demo_seed_is_complete_coherent_and_idempotent()
    {
        await SeedAsync();
        await SeedAsync(); // deuxième passage : rien ne doit être dupliqué

        using var scope = _services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        Assert.Equal(16, await db.Documents.CountAsync());
        Assert.Equal(7, await db.DocumentTypes.CountAsync());
        Assert.Equal(7, await db.DocumentTemplates.CountAsync());
        Assert.True(await db.Users.CountAsync() >= 30);

        // Tous les états du circuit sont représentés.
        var statuses = await db.Documents.Select(d => d.Status).Distinct().ToListAsync();
        foreach (var expected in new[]
                 {
                     DocumentStatus.Draft, DocumentStatus.LineValidation, DocumentStatus.HsseReview, DocumentStatus.FinalApproval,
                     DocumentStatus.ChangesRequested, DocumentStatus.Rejected, DocumentStatus.Published, DocumentStatus.Archived,
                 })
        {
            Assert.Contains(expected, statuses);
        }

        // Chaque document publié pointe vers une version publiée, et une seule version publiée existe par document.
        var published = await db.Documents.Include(d => d.CurrentVersion)
            .Where(d => d.Status == DocumentStatus.Published).ToListAsync();
        Assert.All(published, d => Assert.Equal(DocumentStatus.Published, d.CurrentVersion!.Status));
        var publishedPerDocument = await db.DocumentVersions.Where(v => v.Status == DocumentStatus.Published)
            .GroupBy(v => v.DocumentId).Select(g => g.Count()).ToListAsync();
        Assert.All(publishedPerDocument, count => Assert.Equal(1, count));

        // Les signatures portent l'empreinte de la version signée.
        var signatures = await db.ReadSignatures.Include(s => s.Campaign).ThenInclude(c => c!.Version)
            .Where(s => s.Status == SignatureStatus.Signed).ToListAsync();
        Assert.NotEmpty(signatures);
        Assert.All(signatures, s => Assert.Equal(s.Campaign!.Version!.ContentHash, s.VersionHash));

        // Retards SLA présents pour les tableaux de bord.
        var now = DateTime.UtcNow;
        Assert.True(await db.WorkflowSteps.CountAsync(s => s.CompletedAt == null && s.DueAt < now) >= 2);

        // Codification unique et compteurs alignés.
        var codes = await db.Documents.Select(d => d.Code).ToListAsync();
        Assert.Equal(codes.Count, codes.Distinct().Count());
        Assert.All(codes, c => Assert.Matches(@"^DPW-DKR-[A-Z]+-[A-Z]{3}-\d{3}$", c));
        Assert.Equal(16, await db.CodeSequences.SumAsync(s => s.LastNumber));

        // Fichiers d'évidence réellement stockés.
        Assert.Equal(await db.StoredFiles.CountAsync(), await db.StoredFileContents.CountAsync());
        Assert.True(await db.Evidences.CountAsync(e => e.Latitude != null) >= 5);
    }

    [Fact]
    public async Task Audit_log_is_append_only()
    {
        await SeedAsync();
        using var scope = _services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var entry = await db.AuditLogs.FirstAsync();
        entry.Summary = "falsifié";
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task Deleting_a_document_is_a_soft_delete()
    {
        await SeedAsync();
        using (var scope = _services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var draft = await db.Documents.FirstAsync(d => d.Status == DocumentStatus.Draft);
            db.Documents.Remove(draft);
            await db.SaveChangesAsync();
        }

        using (var scope = _services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            Assert.Equal(15, await db.Documents.CountAsync());
            Assert.Equal(16, await db.Documents.IgnoreQueryFilters().CountAsync());
        }
    }

    /// <summary>Claims de l'utilisateur comme à la connexion. L'appelant les pose lui-même sur HttpContext :
    /// une valeur AsyncLocal posée dans une méthode async ne remonte pas à l'appelant.</summary>
    private static async Task<ClaimsPrincipal> PrincipalAsync(AppDbContext db, string number)
    {
        var user = await db.Users.FirstAsync(u => u.EmployeeNumber == number);
        var roles = await (from ur in db.UserRoles join r in db.Roles on ur.RoleId equals r.Id where ur.UserId == user.Id select r.Name).ToListAsync();
        var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, user.Id), new(AppClaims.FullName, user.FullName) };
        if (user.DepartmentId is { } department) claims.Add(new Claim(AppClaims.DepartmentId, department.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        claims.AddRange(roles.Select(r => new Claim(ClaimTypes.Role, r!)));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, "test"));
    }

    private async Task<List<string>> VisibleTitlesAsync(string number)
    {
        using var scope = _services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        _http.HttpContext = new DefaultHttpContext { User = await PrincipalAsync(db, number) };
        var access = scope.ServiceProvider.GetRequiredService<DocumentAccess>();
        return await (await access.VisibleAsync(db.Documents)).Select(d => d.Title).ToListAsync();
    }

    [Fact]
    public async Task Access_follows_role_classification_and_department()
    {
        await SeedAsync();

        const string loto = "Procédure de consignation / LOTO";          // Restreint, Maintenance
        const string access = "Contrôle d'accès des visiteurs et prestataires"; // Confidentiel, rejeté (jamais publié)
        const string draft = "Travaux en hauteur sur portiques";          // Brouillon de Pape Gueye
        const string ppe = "Port des EPI obligatoires";                   // Public interne, publié

        var aminata = await VisibleTitlesAsync("DKR0006"); // employée Maintenance
        Assert.Contains(ppe, aminata);
        Assert.Contains(loto, aminata);
        Assert.DoesNotContain(access, aminata);
        Assert.DoesNotContain(draft, aminata);

        var moussa = await VisibleTitlesAsync("DKR0005"); // Opérations : hors population du LOTO restreint
        Assert.DoesNotContain(loto, moussa);

        var pape = await VisibleTitlesAsync("DKR0040"); // rédacteur du brouillon
        Assert.Contains(draft, pape);

        var assane = await VisibleTitlesAsync("DKR0014"); // propriétaire du document confidentiel
        Assert.Contains(access, assane);

        var auditor = await VisibleTitlesAsync("DKR0007"); // auditeur : tout en lecture
        Assert.Equal(16, auditor.Count);
    }

    // ------------------------------------------------------------------ Circuit de validation

    private async Task<(IServiceScope Scope, AppDbContext Db, WorkflowService Workflow)> AsAsync(string number)
    {
        var scope = _services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        _http.HttpContext = new DefaultHttpContext { User = await PrincipalAsync(db, number) };
        return (scope, db, scope.ServiceProvider.GetRequiredService<WorkflowService>());
    }

    private static Task<int> DocIdAsync(AppDbContext db, string title) => db.Documents.Where(d => d.Title == title).Select(d => d.Id).FirstAsync();

    [Fact]
    public async Task Hsse_review_requires_checklist_then_final_approval_publishes()
    {
        await SeedAsync();
        int id;
        {
            var (scope, db, workflow) = await AsAsync("DKR0003"); // Awa, réviseur HSSE désigné
            using var _ = scope;
            id = await DocIdAsync(db, "Instruction de travail à quai");

            var incomplete = await workflow.DecideAsync(id, new() { Action = WorkflowAction.Approve });
            Assert.False(incomplete.Ok);
            Assert.Contains("Checklist HSSE incomplète", incomplete.Error, StringComparison.Ordinal);

            var items = await db.HsseChecklistItems.Select(i => i.Id).ToListAsync();
            var approved = await workflow.DecideAsync(id, new() { Action = WorkflowAction.Approve, Checked = items });
            Assert.True(approved.Ok, approved.Error);
            Assert.Equal(DocumentStatus.FinalApproval, approved.Value!.Status);
        }
        {
            var (scope, db, workflow) = await AsAsync("DKR0002"); // Ibrahima, approbateur
            using var _ = scope;
            var emailsBefore = await db.EmailOutbox.CountAsync();
            var published = await workflow.DecideAsync(id, new() { Action = WorkflowAction.Approve });
            Assert.True(published.Ok, published.Error);

            var document = await db.Documents.Include(d => d.Versions).FirstAsync(d => d.Id == id);
            Assert.Equal(DocumentStatus.Published, document.Status);
            var v2 = document.Versions.Single(v => v.Number == 2);
            Assert.Equal(v2.Id, document.CurrentVersionId);
            Assert.NotNull(v2.PublishedAt);
            Assert.Equal(DocumentStatus.Obsolete, document.Versions.Single(v => v.Number == 1).Status);
            Assert.True(document.ExpiresAt > DateTime.UtcNow.AddMonths(23));

            var key = $"sign-request:{v2.Id}";
            Assert.True(await db.Notifications.CountAsync(n => n.DedupKey == key) > 3);
            Assert.True(await db.EmailOutbox.CountAsync() > emailsBefore);
            Assert.True(await db.WorkflowSteps.AnyAsync(s => s.DocumentId == id && s.Stage == WorkflowStage.Publication && s.VersionId == v2.Id));
        }
    }

    [Fact]
    public async Task Refusals_need_a_comment_and_return_to_the_author()
    {
        await SeedAsync();
        var (scope, db, workflow) = await AsAsync("DKR0004"); // Fatou, supérieure de Moussa
        using var _ = scope;
        var id = await DocIdAsync(db, "Circulation des engins sur le terminal");

        var silent = await workflow.DecideAsync(id, new() { Action = WorkflowAction.RequestChanges, Comment = "non" });
        Assert.False(silent.Ok);

        var result = await workflow.DecideAsync(id, new()
        {
            Action = WorkflowAction.RequestChanges, Comment = "Ajouter la vitesse maximale sous les portiques.", SectionKey = "deroulement",
        });
        Assert.True(result.Ok, result.Error);
        Assert.Equal(DocumentStatus.ChangesRequested, result.Value!.Status);

        var moussa = await db.Users.Where(u => u.EmployeeNumber == "DKR0005").Select(u => u.Id).FirstAsync();
        Assert.True(await db.Notifications.AnyAsync(n => n.UserId == moussa && n.Type == NotificationType.WorkflowDecision
                                                          && n.Title.Contains("Modifications demandées")));
        Assert.True(await db.ReviewComments.AnyAsync(c => c.DocumentId == id && c.Kind == CommentKind.Review && c.SectionKey == "deroulement"));

        // Plus aucune étape ouverte : une nouvelle décision est refusée proprement.
        var again = await workflow.DecideAsync(id, new() { Action = WorkflowAction.Approve });
        Assert.False(again.Ok);
    }

    [Fact]
    public async Task A_delegate_can_decide_on_behalf_and_an_author_never_validates_himself()
    {
        await SeedAsync();
        int id;
        {
            using var scope = _services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            id = await DocIdAsync(db, "Circulation des engins sur le terminal");
            var fatou = await db.Users.Where(u => u.EmployeeNumber == "DKR0004").Select(u => u.Id).FirstAsync();
            var mamadou = await db.Users.Where(u => u.EmployeeNumber == "DKR0010").Select(u => u.Id).FirstAsync();
            db.Delegations.Add(new Delegation
            {
                FromUserId = fatou, ToUserId = mamadou, Stage = WorkflowStage.LineValidation,
                StartsAt = DateTime.UtcNow.AddDays(-1), EndsAt = DateTime.UtcNow.AddDays(3),
            });
            await db.SaveChangesAsync();
        }
        {
            var (scope, _, workflow) = await AsAsync("DKR0005"); // Moussa, rédacteur
            using var __ = scope;
            var self = await workflow.DecideAsync(id, new() { Action = WorkflowAction.Approve });
            Assert.True(self.Forbidden);
        }
        {
            var (scope, db, workflow) = await AsAsync("DKR0010"); // Mamadou, délégué de Fatou
            using var __ = scope;
            var result = await workflow.DecideAsync(id, new() { Action = WorkflowAction.Approve });
            Assert.True(result.Ok, result.Error);
            var step = await db.WorkflowSteps.Where(s => s.DocumentId == id && s.Stage == WorkflowStage.LineValidation).FirstAsync();
            Assert.NotNull(step.OnBehalfOfId);
            Assert.Equal(DocumentStatus.HsseReview, result.Value!.Status);
        }
    }

    [Fact]
    public async Task Alerts_are_created_once_even_if_the_job_runs_again()
    {
        await SeedAsync();
        using var scope = _services.CreateScope();
        _http.HttpContext = null;
        var alerts = scope.ServiceProvider.GetRequiredService<WorkflowAlerts>();
        var first = await alerts.RunAsync(DateTime.UtcNow);
        var second = await alerts.RunAsync(DateTime.UtcNow);
        Assert.True(first > 0);
        Assert.Equal(0, second);
    }

    // ------------------------------------------------------------------ Lecture et signature

    private async Task<(IServiceScope Scope, AppDbContext Db, ReadingService Reading)> ReaderAsync(string number)
    {
        var scope = _services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        _http.HttpContext = new DefaultHttpContext { User = await PrincipalAsync(db, number) };
        return (scope, db, scope.ServiceProvider.GetRequiredService<ReadingService>());
    }

    [Fact]
    public async Task Publication_launches_a_reading_campaign_for_the_audience()
    {
        await Hsse_review_requires_checklist_then_final_approval_publishes();
        using var scope = _services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var document = await db.Documents.FirstAsync(d => d.Title == "Instruction de travail à quai");
        var campaign = await db.ReadingCampaigns.Include(c => c.Signatures)
            .FirstAsync(c => c.DocumentId == document.Id && c.VersionId == document.CurrentVersionId);
        Assert.Equal(CampaignStatus.Active, campaign.Status);
        Assert.True(campaign.Signatures.Count > 3);
        Assert.All(campaign.Signatures, s => Assert.Equal(SignatureStatus.Pending, s.Status));
        Assert.True(campaign.DueAt > DateTime.UtcNow.AddDays(9));
        Assert.True(await db.Notifications.CountAsync(n => n.Type == NotificationType.SignatureRequest
                                                            && n.Url == $"/documents/{document.Id}/lire") > 3);
    }

    [Fact]
    public async Task Signing_requires_reading_time_identity_and_produces_a_sealed_proof()
    {
        await SeedAsync();
        var (scope, db, reading) = await ReaderAsync("DKR0006"); // Aminata : Port des EPI non signé
        using var _ = scope;
        var id = await DocIdAsync(db, "Port des EPI obligatoires");

        var context = await reading.OpenAsync(id);
        Assert.NotNull(context);
        Assert.NotNull(context.Signature.OpenedAt);

        var tooFast = await reading.SignAsync(id, new SignRequest { Acknowledged = true, ScrolledToEnd = true, Secret = DataSeeder.DemoPassword });
        Assert.False(tooFast.Ok);
        Assert.Contains("Prenez le temps de lire", tooFast.Error, StringComparison.Ordinal);

        context.Signature.OpenedAt = DateTime.UtcNow.AddMinutes(-2);
        await db.SaveChangesAsync();

        var notScrolled = await reading.SignAsync(id, new SignRequest { Acknowledged = true, Secret = DataSeeder.DemoPassword });
        Assert.False(notScrolled.Ok);

        var wrong = await reading.SignAsync(id, new SignRequest { Acknowledged = true, ScrolledToEnd = true, Secret = "mauvais" });
        Assert.False(wrong.Ok);
        Assert.Equal("Mot de passe incorrect.", wrong.Error);

        var signed = await reading.SignAsync(id, new SignRequest { Acknowledged = true, ScrolledToEnd = true, Secret = DataSeeder.DemoPassword });
        Assert.True(signed.Ok, signed.Error);
        var signature = signed.Value!;
        var version = await db.DocumentVersions.FirstAsync(v => v.Id == signature.Campaign!.VersionId);
        Assert.Equal(SignatureStatus.Signed, signature.Status);
        Assert.Equal(version.ContentHash, signature.VersionHash);
        Assert.True(signature.ReadSeconds >= 60);
        Assert.True(reading.VerifySeal(signature, version.Id));
        Assert.True(await db.AuditLogs.AnyAsync(a => a.Action == AuditActions.Signed && a.UserId == signature.UserId && a.EntityId == id.ToString()));

        // Une preuve modifiée après coup ne correspond plus à son sceau.
        signature.VersionHash = new string('0', 64);
        Assert.False(reading.VerifySeal(signature, version.Id));

        var twice = await reading.SignAsync(id, new SignRequest { Acknowledged = true, ScrolledToEnd = true, Secret = DataSeeder.DemoPassword });
        Assert.False(twice.Ok);
    }

    [Fact]
    public async Task A_signature_pin_can_be_set_and_used()
    {
        await SeedAsync();
        var (scope, db, reading) = await ReaderAsync("DKR0006");
        using var _ = scope;
        Assert.False((await reading.SetPinAsync(DataSeeder.DemoPassword, "1234", "1234")).Ok);
        Assert.False((await reading.SetPinAsync("mauvais", "4826", "4826")).Ok);
        Assert.True((await reading.SetPinAsync(DataSeeder.DemoPassword, "4826", "4826")).Ok);

        var id = await DocIdAsync(db, "Port des EPI obligatoires");
        var context = await reading.OpenAsync(id);
        Assert.True(context!.HasPin);
        context.Signature.OpenedAt = DateTime.UtcNow.AddMinutes(-2);
        await db.SaveChangesAsync();

        var signed = await reading.SignAsync(id, new SignRequest { Method = "pin", Secret = "4826", Acknowledged = true, ScrolledToEnd = true });
        Assert.True(signed.Ok, signed.Error);
        Assert.Equal(SignatureMethod.Pin, signed.Value!.Method);
    }

    [Fact]
    public async Task Reading_reminders_are_sent_once_and_escalate_late_readers()
    {
        await SeedAsync();
        using var scope = _services.CreateScope();
        _http.HttpContext = null;
        var reminders = scope.ServiceProvider.GetRequiredService<ReadingReminders>();
        var first = await reminders.RunAsync(DateTime.UtcNow);
        var second = await reminders.RunAsync(DateTime.UtcNow);
        Assert.True(first > 0);
        Assert.Equal(0, second);

        // Une semaine plus tard, un nouveau rappel hebdomadaire part pour les retardataires.
        var nextWeek = await reminders.RunAsync(DateTime.UtcNow.AddDays(8));
        Assert.True(nextWeek > 0);
    }
}

/// <summary>Accesseur de test à champ simple (l'accesseur standard repose sur AsyncLocal, perdu au retour d'une méthode async).</summary>
internal sealed class FixedHttpContextAccessor : IHttpContextAccessor
{
    public HttpContext? HttpContext { get; set; }
}
