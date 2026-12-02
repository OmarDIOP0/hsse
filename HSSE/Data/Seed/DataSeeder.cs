using HSSE.Domain;
using HSSE.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace HSSE.Data.Seed;

/// <summary>
/// Seed idempotent.
/// Toujours : rôles, départements, fonctions, types documentaires, modèles, checklist HSSE, paramètres.
/// Si <c>Seed:DemoData = true</c> (Development / Demo) : comptes de démonstration et jeu de documents vivant.
/// Premier Super-admin de production via <c>Bootstrap:*</c>.
/// </summary>
public sealed class DataSeeder(
    AppDbContext db,
    UserManager<ApplicationUser> users,
    RoleManager<IdentityRole> roles,
    IConfiguration configuration,
    IServiceProvider services,
    ILogger<DataSeeder> logger)
{
    public const string DemoPassword = "Demo@2026!";

    public async Task SeedAsync(CancellationToken cancellationToken = default)
    {
        await SeedRolesAsync();
        await SeedDepartmentsAsync(cancellationToken);
        await SeedJobFunctionsAsync(cancellationToken);
        await SeedDocumentTypesAndTemplatesAsync(cancellationToken);
        await SeedChecklistAsync(cancellationToken);
        await SeedSettingsAsync(cancellationToken);

        if (configuration.GetValue<bool>("Seed:DemoData"))
        {
            await SeedDemoUsersAsync(cancellationToken);
            await ActivatorUtilities.CreateInstance<DemoDocumentsSeeder>(services).SeedAsync(cancellationToken);
        }

        await SeedBootstrapAdminAsync();
    }

    private async Task SeedRolesAsync()
    {
        foreach (var role in Roles.All)
        {
            if (!await roles.RoleExistsAsync(role))
            {
                await roles.CreateAsync(new IdentityRole(role));
            }
        }
    }

    private static readonly (string Code, string Name, string Color, string Icon)[] DefaultDepartments =
    [
        ("OPS", "Opérations", "#3e3c90", "container"),
        ("HSSE", "HSSE", "#16a34a", "hard-hat"),
        ("MNT", "Maintenance", "#d97706", "wrench"),
        ("QUA", "Qualité", "#0e7490", "award"),
        ("SUR", "Sûreté portuaire", "#b91c1c", "shield-check"),
        ("ING", "Ingénierie", "#7c3aed", "cpu"),
        ("RH", "Ressources humaines", "#db2777", "users"),
        ("IT", "Informatique", "#2563eb", "monitor"),
        ("FIN", "Finance", "#4d7c0f", "banknote"),
    ];

    private async Task SeedDepartmentsAsync(CancellationToken ct)
    {
        var existing = await db.Departments.IgnoreQueryFilters().Select(d => d.Code).ToListAsync(ct);
        var missing = DefaultDepartments.Where(d => !existing.Contains(d.Code)).ToList();
        if (missing.Count == 0) return;

        db.Departments.AddRange(missing.Select(d => new Department
        {
            Code = d.Code, Name = d.Name, Color = d.Color, Icon = d.Icon,
        }));
        await db.SaveChangesAsync(ct);
    }

    private static readonly string[] DefaultJobFunctions =
    [
        "Directeur du Terminal", "Chef de département", "Responsable HSSE", "Ingénieur HSSE",
        "Superviseur d'exploitation", "Planificateur", "Grutier portique (STS)", "Cariste / conducteur RTG",
        "Arrimeur", "Pointeur", "Superviseur maintenance", "Technicien de maintenance", "Électricien",
        "Ingénieur méthodes", "Agent de sûreté", "Responsable qualité", "Contrôleur documentaire", "Auditeur interne",
        "Chargé RH", "Administrateur IT", "Comptable",
    ];

    private async Task SeedJobFunctionsAsync(CancellationToken ct)
    {
        var existing = await db.JobFunctions.IgnoreQueryFilters().Select(f => f.Name).ToListAsync(ct);
        var missing = DefaultJobFunctions.Where(f => !existing.Contains(f)).ToList();
        if (missing.Count == 0) return;

        db.JobFunctions.AddRange(missing.Select(name => new JobFunction { Name = name }));
        await db.SaveChangesAsync(ct);
    }

    private async Task SeedDocumentTypesAndTemplatesAsync(CancellationToken ct)
    {
        var existing = await db.DocumentTypes.IgnoreQueryFilters().Select(t => t.Code).ToListAsync(ct);
        var order = 0;
        foreach (var definition in TemplateCatalog.Types)
        {
            order++;
            if (existing.Contains(definition.Code)) continue;

            var type = new DocumentType
            {
                Code = definition.Code,
                Name = definition.Name,
                Description = definition.Description,
                Icon = definition.Icon,
                DefaultValidityMonths = definition.ValidityMonths,
                SortOrder = order,
            };
            db.DocumentTypes.Add(type);

            var template = new DocumentTemplate
            {
                DocumentType = type,
                Name = $"{definition.Name} — modèle standard",
                Description = $"Modèle conforme à la procédure de maîtrise documentaire : {definition.Description.ToLowerInvariant()}",
            };
            var sectionOrder = 0;
            foreach (var section in TemplateCatalog.SectionsFor(definition))
            {
                template.Sections.Add(new TemplateSection
                {
                    Key = section.Key,
                    Title = section.Title,
                    Guidance = section.Guidance,
                    DefaultHtml = section.DefaultHtml,
                    IsRequired = section.Required,
                    SortOrder = ++sectionOrder,
                });
            }
            db.DocumentTemplates.Add(template);
        }
        await db.SaveChangesAsync(ct);
    }

    private async Task SeedChecklistAsync(CancellationToken ct)
    {
        if (await db.HsseChecklistItems.IgnoreQueryFilters().AnyAsync(ct)) return;
        var order = 0;
        db.HsseChecklistItems.AddRange(TemplateCatalog.ChecklistItems.Select(i => new HsseChecklistItem
        {
            Label = i.Label, Description = i.Description, SortOrder = ++order,
        }));
        await db.SaveChangesAsync(ct);
    }

    private async Task SeedSettingsAsync(CancellationToken ct)
    {
        var existing = await db.AppSettings.Select(s => s.Key).ToListAsync(ct);
        var missing = DefaultSettings.All.Where(s => !existing.Contains(s.Key)).ToList();
        if (missing.Count == 0) return;
        db.AppSettings.AddRange(missing.Select(s => new AppSetting { Key = s.Key, Value = s.Value, Description = s.Description }));
        await db.SaveChangesAsync(ct);
    }

    // ------------------------------------------------------------------ Comptes de démonstration

    private sealed record DemoUser(
        string Number, string First, string Last, string Department, string Function, string[] Roles,
        string? ManagerNumber = null);

    /// <summary>Comptes nommés du scénario, proposés sur l'écran de connexion en démonstration.</summary>
    internal static readonly IReadOnlyList<DemoUserInfo> DemoAccounts =
    [
        new("DKR0001", "Omar Diop", "Super-admin"),
        new("DKR0002", "Ibrahima Sow", "Approbateur · Directeur du Terminal"),
        new("DKR0003", "Awa Ndiaye", "Réviseur HSSE"),
        new("DKR0004", "Fatou Sarr", "Valideur · Cheffe Opérations"),
        new("DKR0005", "Moussa Fall", "Rédacteur · Opérations"),
        new("DKR0006", "Aminata Ba", "Employée · Maintenance"),
        new("DKR0007", "Cheikh Mbaye", "Auditeur"),
        new("DKR0008", "Mame Diarra Niang", "Gestionnaire documentaire"),
    ];

    private static readonly string[] Staff = [Roles.Employee];

    private static readonly DemoUser[] DemoUsers =
    [
        // Comptes nommés
        new("DKR0001", "Omar", "Diop", "IT", "Administrateur IT", [Roles.SuperAdmin, Roles.Employee]),
        new("DKR0002", "Ibrahima", "Sow", "OPS", "Directeur du Terminal", [Roles.Approver, Roles.LineValidator, Roles.Employee]),
        new("DKR0003", "Awa", "Ndiaye", "HSSE", "Responsable HSSE",
            [Roles.HsseReviewer, Roles.Author, Roles.LineValidator, Roles.Employee], "DKR0002"),
        new("DKR0004", "Fatou", "Sarr", "OPS", "Chef de département", [Roles.LineValidator, Roles.Employee], "DKR0002"),
        new("DKR0005", "Moussa", "Fall", "OPS", "Superviseur d'exploitation", [Roles.Author, Roles.Employee], "DKR0004"),
        new("DKR0006", "Aminata", "Ba", "MNT", "Technicien de maintenance", Staff, "DKR0010"),
        new("DKR0007", "Cheikh", "Mbaye", "QUA", "Auditeur interne", [Roles.Auditor, Roles.Employee], "DKR0013"),
        new("DKR0008", "Mame Diarra", "Niang", "QUA", "Contrôleur documentaire",
            [Roles.DocumentController, Roles.Employee], "DKR0013"),

        // Encadrement
        new("DKR0010", "Mamadou", "Diallo", "MNT", "Chef de département", [Roles.LineValidator, Roles.Employee], "DKR0002"),
        new("DKR0013", "Coumba", "Ndour", "QUA", "Responsable qualité",
            [Roles.LineValidator, Roles.Author, Roles.Employee], "DKR0002"),
        new("DKR0014", "Assane", "Gaye", "SUR", "Chef de département",
            [Roles.LineValidator, Roles.Author, Roles.Employee], "DKR0002"),
        new("DKR0015", "Rokhaya", "Fall", "ING", "Chef de département", [Roles.LineValidator, Roles.Employee], "DKR0002"),
        new("DKR0016", "Astou", "Diop", "RH", "Chargé RH", [Roles.LineValidator, Roles.Employee], "DKR0002"),
        new("DKR0017", "Aïssatou", "Sow", "FIN", "Comptable", [Roles.LineValidator, Roles.Employee], "DKR0002"),

        // HSSE
        new("DKR0020", "Ndeye Fatou", "Diagne", "HSSE", "Ingénieur HSSE",
            [Roles.HsseReviewer, Roles.Author, Roles.Employee], "DKR0003"),
        new("DKR0021", "Alioune Badara", "Kane", "HSSE", "Ingénieur HSSE", Staff, "DKR0003"),

        // Opérations
        new("DKR0030", "Ousmane", "Ndiaye", "OPS", "Grutier portique (STS)", Staff, "DKR0004"),
        new("DKR0031", "Abdoulaye", "Diouf", "OPS", "Arrimeur", Staff, "DKR0004"),
        new("DKR0032", "Seynabou", "Faye", "OPS", "Pointeur", Staff, "DKR0004"),
        new("DKR0033", "Babacar", "Sy", "OPS", "Cariste / conducteur RTG", Staff, "DKR0004"),
        new("DKR0034", "Khadija", "Mbengue", "OPS", "Planificateur", Staff, "DKR0004"),
        new("DKR0035", "Lamine", "Cissé", "OPS", "Arrimeur", Staff, "DKR0004"),
        new("DKR0036", "El Hadji", "Thiaw", "OPS", "Grutier portique (STS)", Staff, "DKR0004"),

        // Maintenance
        new("DKR0040", "Pape", "Gueye", "MNT", "Superviseur maintenance", [Roles.Author, Roles.Employee], "DKR0010"),
        new("DKR0041", "Modou", "Thiam", "MNT", "Électricien", Staff, "DKR0010"),
        new("DKR0042", "Ibou", "Seck", "MNT", "Technicien de maintenance", Staff, "DKR0010"),

        // Sûreté, ingénierie, IT, RH, finance
        new("DKR0050", "Yacine", "Sall", "SUR", "Agent de sûreté", Staff, "DKR0014"),
        new("DKR0051", "Daouda", "Sarr", "SUR", "Agent de sûreté", Staff, "DKR0014"),
        new("DKR0060", "Malick", "Ba", "ING", "Ingénieur méthodes", [Roles.Author, Roles.Employee], "DKR0015"),
        new("DKR0070", "Ismaïla", "Faye", "IT", "Administrateur IT", Staff, "DKR0001"),
        new("DKR0080", "Fatoumata", "Kane", "RH", "Chargé RH", Staff, "DKR0016"),
        new("DKR0090", "Adama", "Ndiaye", "FIN", "Comptable", Staff, "DKR0017"),
    ];

    private async Task SeedDemoUsersAsync(CancellationToken ct)
    {
        var departments = await db.Departments.ToDictionaryAsync(d => d.Code, d => d.Id, ct);
        var functions = await db.JobFunctions.ToDictionaryAsync(f => f.Name, f => f.Id, ct);
        var existing = await users.Users.Select(u => u.EmployeeNumber).ToListAsync(ct);

        foreach (var demo in DemoUsers.Where(d => !existing.Contains(d.Number)))
        {
            var user = new ApplicationUser
            {
                EmployeeNumber = demo.Number,
                UserName = demo.Number,
                Email = $"{Slug(demo.First)}.{Slug(demo.Last)}@docuflow.demo",
                EmailConfirmed = true,
                FirstName = demo.First,
                LastName = demo.Last,
                DepartmentId = departments[demo.Department],
                JobFunctionId = functions[demo.Function],
            };

            var created = await users.CreateAsync(user, DemoPassword);
            if (!created.Succeeded)
            {
                throw new InvalidOperationException(
                    $"Seed : création de {demo.Number} impossible : {string.Join(", ", created.Errors.Select(e => e.Description))}");
            }
            await users.AddToRolesAsync(user, demo.Roles);
        }

        // Rôles complétés sur les comptes déjà créés (mise à jour du jeu de démonstration).
        foreach (var demo in DemoUsers.Where(d => existing.Contains(d.Number)))
        {
            var user = await users.Users.FirstAsync(u => u.EmployeeNumber == demo.Number, ct);
            var current = await users.GetRolesAsync(user);
            var missing = demo.Roles.Except(current).ToList();
            if (missing.Count > 0) await users.AddToRolesAsync(user, missing);
        }

        // Hiérarchie (après création de tous les comptes).
        var byNumber = await users.Users.ToDictionaryAsync(u => u.EmployeeNumber, ct);
        foreach (var demo in DemoUsers.Where(d => d.ManagerNumber is not null))
        {
            var managerId = byNumber[demo.ManagerNumber!].Id;
            var user = byNumber[demo.Number];
            if (user.ManagerId != managerId) user.ManagerId = managerId;
        }
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Seed : {Count} comptes de démonstration prêts", DemoUsers.Length);
    }

    private async Task SeedBootstrapAdminAsync()
    {
        var email = configuration["Bootstrap:AdminEmail"];
        var password = configuration["Bootstrap:AdminPassword"];
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password)) return;
        if (await users.FindByEmailAsync(email) is not null) return;

        var admin = new ApplicationUser
        {
            EmployeeNumber = (configuration["Bootstrap:AdminEmployeeNumber"] ?? "ADMIN").ToUpperInvariant(),
            UserName = email,
            Email = email,
            EmailConfirmed = true,
            FirstName = configuration["Bootstrap:AdminFirstName"] ?? "Administrateur",
            LastName = configuration["Bootstrap:AdminLastName"] ?? "DocuFlow",
        };
        var created = await users.CreateAsync(admin, password);
        if (!created.Succeeded)
        {
            logger.LogError("Bootstrap : création du Super-admin impossible : {Errors}",
                string.Join(", ", created.Errors.Select(e => e.Description)));
            return;
        }
        await users.AddToRolesAsync(admin, [Roles.SuperAdmin, Roles.Employee]);
        logger.LogWarning("Bootstrap : Super-admin {Email} créé, changez son mot de passe", email);
    }

    internal static string Slug(string value)
    {
        var normalized = value.ToLowerInvariant().Normalize(System.Text.NormalizationForm.FormD);
        var chars = normalized
            .Where(c => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark)
            .Select(c => c == ' ' ? '-' : c);
        return new string(chars.ToArray());
    }
}

public sealed record DemoUserInfo(string EmployeeNumber, string Name, string Description);
