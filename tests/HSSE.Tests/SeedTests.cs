using HSSE.Data;
using HSSE.Data.Seed;
using HSSE.Domain;
using HSSE.Services;
using System.Security.Claims;
using HSSE.BackgroundJobs;
using HSSE.Services.Auth;
using HSSE.Services.Evidences;
using HSSE.Services.Reading;
using HSSE.Services.Reports;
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
        services.AddScoped<EvidenceService>();
        services.AddScoped<DashboardService>();
        services.AddScoped<ReportsService>();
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

    // ------------------------------------------------------------------ Évidences

    private static IFormFile FormFileOf(byte[] data, string name) =>
        new FormFile(new MemoryStream(data), 0, data.Length, "File", name) { Headers = new HeaderDictionary(), ContentType = "application/octet-stream" };

    private static readonly byte[] TinyPng =
        Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    private async Task<(IServiceScope Scope, AppDbContext Db, EvidenceService Evidence)> EvidenceAsAsync(string number)
    {
        var scope = _services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        _http.HttpContext = new DefaultHttpContext { User = await PrincipalAsync(db, number) };
        return (scope, db, scope.ServiceProvider.GetRequiredService<EvidenceService>());
    }

    [Fact]
    public async Task Evidence_upload_is_idempotent_and_geolocated()
    {
        await SeedAsync();
        var (scope, db, evidence) = await EvidenceAsAsync("DKR0031"); // Abdoulaye, arrimeur
        using var _ = scope;
        var documentId = await DocIdAsync(db, "Procédure d'arrimage des conteneurs");
        var clientId = Guid.NewGuid();
        EvidenceUpload Upload() => new()
        {
            ClientId = clientId, Type = EvidenceType.Photo, Title = "Twistlock fissuré — baie 12", DocumentId = documentId,
            Latitude = 14.6891, Longitude = -17.4281, Accuracy = 9, CapturedAt = DateTime.UtcNow.AddHours(-3),
            File = FormFileOf(TinyPng, "photo.jpg"),
        };

        var first = await evidence.CreateAsync(Upload());
        Assert.True(first.Ok, first.Error);
        Assert.False(first.Value!.Duplicate);

        // La file hors ligne rejoue le même envoi : aucun doublon.
        var replay = await evidence.CreateAsync(Upload());
        Assert.True(replay.Ok);
        Assert.True(replay.Value!.Duplicate);
        Assert.Equal(first.Value.Id, replay.Value.Id);
        Assert.Equal(1, await db.Evidences.CountAsync(e => e.ClientId == clientId));

        var saved = await db.Evidences.Include(e => e.File).FirstAsync(e => e.Id == first.Value.Id);
        Assert.Equal(14.6891, saved.Latitude);
        Assert.Equal("image/png", saved.File!.ContentType); // type réel, pas l'extension
        Assert.True(saved.CapturedAt < DateTime.UtcNow.AddHours(-2)); // heure de prise de vue conservée
        Assert.True(await db.AuditLogs.AnyAsync(a => a.Action == AuditActions.EvidenceAdded && a.UserId == saved.AuthorId));
    }

    [Fact]
    public async Task Evidence_files_are_checked_and_visibility_follows_the_document()
    {
        await SeedAsync();
        {
            var (scope, _, evidence) = await EvidenceAsAsync("DKR0031");
            using var __ = scope;
            var exe = await evidence.CreateAsync(new EvidenceUpload
            {
                Type = EvidenceType.SupportingDocument, Title = "Pièce jointe", File = FormFileOf([0x4D, 0x5A, 0x90, 0x00], "rapport.pdf"),
            });
            Assert.False(exe.Ok);

            var pdfAsPhoto = await evidence.CreateAsync(new EvidenceUpload
            {
                Type = EvidenceType.Photo, Title = "Photo", File = FormFileOf("%PDF-1.4 test"u8.ToArray(), "photo.jpg"),
            });
            Assert.False(pdfAsPhoto.Ok);
        }
        int confidentialEvidence;
        {
            var (scope, db, evidence) = await EvidenceAsAsync("DKR0014"); // Assane, propriétaire du document confidentiel
            using var __ = scope;
            var documentId = await DocIdAsync(db, "Contrôle d'accès des visiteurs et prestataires");
            var created = await evidence.CreateAsync(new EvidenceUpload
            {
                Type = EvidenceType.Photo, Title = "Portique d'accès principal", DocumentId = documentId, File = FormFileOf(TinyPng, "porte.png"),
            });
            Assert.True(created.Ok, created.Error);
            confidentialEvidence = created.Value!.Id;
        }
        {
            var (scope, _, evidence) = await EvidenceAsAsync("DKR0006"); // Aminata : pas d'accès au document confidentiel
            using var __ = scope;
            Assert.Null(await evidence.GetAsync(confidentialEvidence));
            var (items, _, _) = await evidence.SearchAsync(new EvidenceFilter());
            Assert.DoesNotContain(items, i => i.Id == confidentialEvidence);
            Assert.Contains(items, i => i.DocumentId == null); // évidences non rattachées : visibles par tous
        }
    }

    // ------------------------------------------------------------------ Pilotage, rapports, exports

    [Fact]
    public async Task Dashboard_shows_live_indicators()
    {
        await SeedAsync();
        using var scope = _services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        _http.HttpContext = new DefaultHttpContext { User = await PrincipalAsync(db, "DKR0002") };
        var data = await scope.ServiceProvider.GetRequiredService<DashboardService>().BuildAsync(null);

        Assert.Equal(5, data.Kpis.Count);
        Assert.True(data.Kpis.Single(k => k.Key == "late").Danger);
        Assert.True(data.Overdue.Count >= 3);
        Assert.Equal(12, data.PublicationsByMonth.Count);
        Assert.True(data.PublicationsByMonth.Sum(p => p.Value) > 0);
        Assert.NotEmpty(data.SignatureRateByDepartment);
        Assert.All(data.SignatureRateByDepartment, p => Assert.InRange(p.Value, 0, 100));
        Assert.Equal(3, data.StageDelays.Count);
    }

    [Fact]
    public async Task Reports_respect_rights_and_export_to_excel_and_pdf()
    {
        await SeedAsync();
        using var scope = _services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        _http.HttpContext = new DefaultHttpContext { User = await PrincipalAsync(db, "DKR0004") }; // Fatou : valideuse, pas auditrice
        var reports = scope.ServiceProvider.GetRequiredService<ReportsService>();
        var pdf = new QuestPdfExportService();

        foreach (var type in new[] { "registre", "signatures", "retards", "a-reviser" })
        {
            var table = await reports.BuildAsync(new ReportFilter { Type = type });
            Assert.NotNull(table);
            Assert.All(table.Rows, r => Assert.Equal(table.Columns.Count, r.Length));
            var xlsx = ExcelExporter.Export(table);
            Assert.Equal((byte)'P', xlsx[0]); // archive OOXML (PK)
            Assert.StartsWith("%PDF", System.Text.Encoding.ASCII.GetString(pdf.Report(table), 0, 4));
        }

        var register = await reports.BuildAsync(new ReportFilter { Type = "registre", Statut = "tous" });
        Assert.DoesNotContain(register!.Rows, r => r[1] == "Contrôle d'accès des visiteurs et prestataires"); // confidentiel, non visible
        var delays = await reports.BuildAsync(new ReportFilter { Type = "retards" });
        Assert.Equal(2, delays!.Rows.Count); // le retard IMDG porte sur un document Restreint HSSE, invisible pour elle
        Assert.Null(await reports.BuildAsync(new ReportFilter { Type = "audit" })); // réservé à l'audit
        var byDepartment = await reports.BuildAsync(new ReportFilter { Type = "signatures", Par = "departement" });
        Assert.NotEmpty(byDepartment!.Rows);

        _http.HttpContext = new DefaultHttpContext { User = await PrincipalAsync(db, "DKR0007") }; // Cheikh : auditeur
        using var auditorScope = _services.CreateScope();
        var auditorReports = auditorScope.ServiceProvider.GetRequiredService<ReportsService>();
        var audit = await auditorReports.BuildAsync(new ReportFilter { Type = "audit", Action = AuditActions.Signed });
        Assert.NotNull(audit);
        Assert.NotEmpty(audit.Rows);
        Assert.All(audit.Rows, r => Assert.Equal("Signature de lecture", r[2]));
    }

    [Fact]
    public void Document_pdf_renders_rich_content_with_watermark()
    {
        var pdf = new QuestPdfExportService();
        var bytes = pdf.Document(new DocumentPdfModel
        {
            Organization = "DP World Dakar", Code = "DPW-DKR-HSSE-PRO-099", Title = "Test", Type = "Procédure", Department = "HSSE",
            Version = 2, Status = "Publié", Classification = "Confidentiel", Author = "Awa Ndiaye", GeneratedFor = "Test",
            Watermark = "Awa Ndiaye · 02/12/2026 · Confidentiel",
            Sections =
            [
                ("Objet", "<p>Texte <strong>gras</strong>, <em>italique</em> et <a href=\"https://iso.org\">lien</a>.</p>"),
                ("Déroulement", "<ol><li><p>Étape un</p></li><li>Étape deux<ul><li>sous-point</li></ul></li></ol>"),
                ("Risques", "<div class=\"doc-callout doc-callout--danger\"><p><strong>Danger</strong> — charge suspendue</p></div>"
                    + "<table><tbody><tr><th>EPI</th><th>Zone</th></tr><tr><td colspan=\"2\">Casque partout</td></tr></tbody></table><hr><h3>Titre</h3>"),
            ],
            History = [(2, "1 décembre 2026", "Révision", "Awa Ndiaye"), (1, "1 janvier 2025", "Création", "Awa Ndiaye")],
            Hash = new string('a', 64),
        });
        Assert.StartsWith("%PDF", System.Text.Encoding.ASCII.GetString(bytes, 0, 4));
        Assert.True(bytes.Length > 2000);
    }
}

/// <summary>Accesseur de test à champ simple (l'accesseur standard repose sur AsyncLocal, perdu au retour d'une méthode async).</summary>
internal sealed class FixedHttpContextAccessor : IHttpContextAccessor
{
    public HttpContext? HttpContext { get; set; }
}
