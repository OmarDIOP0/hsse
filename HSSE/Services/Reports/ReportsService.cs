using System.Globalization;
using HSSE.Data;
using HSSE.Domain;
using HSSE.Infrastructure;
using HSSE.Services.Documents;
using Microsoft.EntityFrameworkCore;

namespace HSSE.Services.Reports;

public sealed record ReportColumn(string Title, bool Numeric = false, double Width = 1);

/// <summary>Tableau de rapport neutre : alimente l'aperçu HTML, l'export Excel et l'export PDF.</summary>
public sealed class ReportTable
{
    public required string Key { get; init; }
    public required string Title { get; init; }
    public required string Description { get; init; }
    public required IReadOnlyList<ReportColumn> Columns { get; init; }
    public required IReadOnlyList<string[]> Rows { get; init; }

    /// <summary>Lignes à signaler (retard, expiration) : rendues en rouge, avec le libellé dans une colonne.</summary>
    public IReadOnlySet<int> AlertRows { get; init; } = new HashSet<int>();

    public required IReadOnlyList<string> Filters { get; init; }
    public required DateTime GeneratedAt { get; init; }
    public required string GeneratedBy { get; init; }
    public string Organization { get; init; } = "DP World Dakar — Terminal à conteneurs";
}

public sealed class ReportFilter
{
    public string Type { get; set; } = "registre";
    public string? Dept { get; set; }
    public string? DocType { get; set; }
    public string? Statut { get; set; }
    public string? Par { get; set; }
    public int Horizon { get; set; } = 30;
    public string? Du { get; set; }
    public string? Au { get; set; }
    public string? Action { get; set; }
    public string? Utilisateur { get; set; }
    public string? Q { get; set; }
}

public sealed record ReportDefinition(string Key, string Title, string Description, string Icon, bool RequiresAudit = false);

/// <summary>
/// Rapports d'audit et de pilotage. Les rapports sur les documents respectent les droits de lecture de l'utilisateur ;
/// le journal d'audit est réservé aux rôles d'audit.
/// </summary>
public sealed class ReportsService(AppDbContext db, DocumentAccess access, CurrentUser user, ISettingsService settings)
{
    public static readonly IReadOnlyList<ReportDefinition> Definitions =
    [
        new("registre", "Registre documentaire", "Liste maîtresse : codification, versions en vigueur, validités, propriétaires.", "book-open"),
        new("signatures", "État des signatures", "Taux de lecture signée par document ou par département, retardataires.", "signature"),
        new("retards", "Retards de validation", "Étapes du circuit dont le délai (SLA) est dépassé.", "hourglass"),
        new("a-reviser", "Documents expirés ou à réviser", "Échéances de validité dépassées ou proches.", "calendar-clock"),
        new("audit", "Journal d'audit", "Actions tracées : connexions, consultations, validations, signatures, exports.", "scroll-text", RequiresAudit: true),
    ];

    public bool CanAudit => user.Is(Roles.Auditor) || user.Is(Roles.DocumentController) || user.Is(Roles.SuperAdmin);

    public async Task<ReportTable?> BuildAsync(ReportFilter filter, int? limit = null, CancellationToken ct = default)
    {
        var definition = Definitions.FirstOrDefault(d => d.Key == filter.Type);
        if (definition is null || (definition.RequiresAudit && !CanAudit)) return null;

        var (columns, rows, alerts, filters) = filter.Type switch
        {
            "signatures" => await SignaturesAsync(filter, ct),
            "retards" => await DelaysAsync(filter, ct),
            "a-reviser" => await ExpiringAsync(filter, ct),
            "audit" => await AuditAsync(filter, limit, ct),
            _ => await RegisterAsync(filter, ct),
        };

        return new ReportTable
        {
            Key = definition.Key,
            Title = definition.Title,
            Description = definition.Description,
            Columns = columns,
            Rows = limit is { } max ? rows.Take(max).ToList() : rows,
            AlertRows = alerts,
            Filters = filters,
            GeneratedAt = DateTime.UtcNow,
            GeneratedBy = user.Name,
            Organization = await settings.GetStringAsync(SettingKeys.OrganizationName, "DP World Dakar — Terminal à conteneurs", ct),
        };
    }

    public async Task<int> CountAsync(ReportFilter filter, CancellationToken ct = default) =>
        filter.Type == "audit" && CanAudit ? await AuditQuery(filter).CountAsync(ct) : (await BuildAsync(filter, null, ct))?.Rows.Count ?? 0;

    // ------------------------------------------------------------------ Requêtes

    private async Task<IQueryable<Document>> DocumentsAsync(ReportFilter filter, List<string> filters, CancellationToken ct)
    {
        var query = await access.VisibleAsync(db.Documents.AsNoTracking(), ct);
        if (!string.IsNullOrEmpty(filter.Dept))
        {
            query = query.Where(d => d.Department!.Code == filter.Dept);
            filters.Add($"Département : {await db.Departments.Where(d => d.Code == filter.Dept).Select(d => d.Name).FirstOrDefaultAsync(ct) ?? filter.Dept}");
        }
        if (!string.IsNullOrEmpty(filter.DocType))
        {
            query = query.Where(d => d.DocumentType!.Code == filter.DocType);
            filters.Add($"Type : {await db.DocumentTypes.Where(t => t.Code == filter.DocType).Select(t => t.Name).FirstOrDefaultAsync(ct) ?? filter.DocType}");
        }
        return query;
    }

    private async Task<(List<ReportColumn>, List<string[]>, HashSet<int>, List<string>)> RegisterAsync(ReportFilter filter, CancellationToken ct)
    {
        var filters = new List<string>();
        var query = await DocumentsAsync(filter, filters, ct);
        if (filter.Statut == "en-vigueur")
        {
            query = query.Where(d => d.CurrentVersionId != null && d.Status != DocumentStatus.Archived);
            filters.Add("Documents en vigueur uniquement");
        }
        else if (filter.Statut != "tous")
        {
            query = query.Where(d => d.Status != DocumentStatus.Archived);
            filters.Add("Hors documents archivés");
        }

        var now = DateTime.UtcNow;
        var data = await query.OrderBy(d => d.Code)
            .Select(d => new
            {
                d.Code, d.Title, Type = d.DocumentType!.Name, Department = d.Department!.Name, d.Status, d.Classification,
                Current = d.CurrentVersion != null ? (int?)d.CurrentVersion.Number : null,
                Effective = d.CurrentVersion != null ? d.CurrentVersion.EffectiveDate : null,
                d.ExpiresAt, Owner = d.Owner!.FirstName + " " + d.Owner.LastName,
            })
            .ToListAsync(ct);

        var alerts = new HashSet<int>();
        var rows = data.Select((d, i) =>
        {
            if (d.Current is not null && d.ExpiresAt < now && d.Status != DocumentStatus.Archived) alerts.Add(i);
            return new[]
            {
                d.Code, d.Title, d.Type, d.Department, d.Current is { } n ? $"v{n}" : "—", Labels.Status(d.Status),
                Labels.Classification(d.Classification), Date(d.Effective), Date(d.ExpiresAt), d.Owner,
            };
        }).ToList();

        return ([new("Codification", Width: 2), new("Titre", Width: 3), new("Type", Width: 1.3), new("Département", Width: 1.3),
            new("Version", Width: .7), new("Statut", Width: 1.3), new("Classification", Width: 1.1), new("Applicable depuis", Width: 1.1),
            new("Expire le", Width: 1), new("Propriétaire", Width: 1.4)], rows, alerts, filters);
    }

    private async Task<(List<ReportColumn>, List<string[]>, HashSet<int>, List<string>)> SignaturesAsync(ReportFilter filter, CancellationToken ct)
    {
        var filters = new List<string>();
        var documents = (await DocumentsAsync(filter, filters, ct))
            .Where(d => d.CurrentVersionId != null && d.Status != DocumentStatus.Archived).Select(d => d.Id);
        var now = DateTime.UtcNow;
        var signatures = await db.ReadSignatures.AsNoTracking()
            .Where(s => documents.Contains(s.Campaign!.DocumentId) && s.Campaign.VersionId == s.Campaign.Document!.CurrentVersionId)
            .Select(s => new
            {
                s.Campaign!.DocumentId, s.Campaign.Document!.Code, s.Campaign.Document.Title, Department = s.Campaign.Document.Department!.Name,
                Version = s.Campaign.Version!.Number, s.Campaign.DueAt, s.Status, Name = s.User!.FirstName + " " + s.User.LastName,
            })
            .ToListAsync(ct);

        var alerts = new HashSet<int>();
        if (filter.Par == "departement")
        {
            filters.Add("Regroupement : par département");
            var rows = signatures.GroupBy(s => s.Department).OrderBy(g => g.Key).Select((g, i) =>
            {
                var signed = g.Count(s => s.Status == SignatureStatus.Signed);
                var late = g.Count(s => s.Status == SignatureStatus.Pending && s.DueAt < now);
                if (late > 0) alerts.Add(i);
                return new[] { g.Key, N(g.Select(s => s.DocumentId).Distinct().Count()), N(g.Count()), N(signed), Percent(signed, g.Count()), N(late) };
            }).ToList();
            return ([new("Département", Width: 2), new("Documents", true), new("Lectures attendues", true), new("Signées", true),
                new("Taux", true), new("En retard", true)], rows, alerts, filters);
        }

        filters.Add("Regroupement : par document");
        var byDocument = signatures.GroupBy(s => new { s.DocumentId, s.Code, s.Title, s.Department, s.Version, s.DueAt })
            .OrderBy(g => g.Key.Code).Select((g, i) =>
            {
                var signed = g.Count(s => s.Status == SignatureStatus.Signed);
                var lateNames = g.Where(s => s.Status == SignatureStatus.Pending && g.Key.DueAt < now).Select(s => s.Name).OrderBy(n => n).ToList();
                if (lateNames.Count > 0) alerts.Add(i);
                return new[]
                {
                    g.Key.Code, g.Key.Title, g.Key.Department, $"v{g.Key.Version}", Date(g.Key.DueAt), N(signed), N(g.Count()),
                    Percent(signed, g.Count()), lateNames.Count == 0 ? "—" : string.Join(", ", lateNames),
                };
            }).ToList();
        return ([new("Codification", Width: 1.6), new("Titre", Width: 2.6), new("Département", Width: 1.3), new("Version", Width: .7),
            new("Échéance", Width: 1), new("Signées", true, .8), new("Attendues", true, .8), new("Taux", true, .7),
            new("Retardataires", Width: 3)], byDocument, alerts, filters);
    }

    private async Task<(List<ReportColumn>, List<string[]>, HashSet<int>, List<string>)> DelaysAsync(ReportFilter filter, CancellationToken ct)
    {
        var filters = new List<string>();
        var documents = (await DocumentsAsync(filter, filters, ct)).Select(d => d.Id);
        var now = DateTime.UtcNow;
        var steps = await db.WorkflowSteps.AsNoTracking()
            .Where(s => s.CompletedAt == null && s.DueAt != null && s.DueAt < now && documents.Contains(s.DocumentId))
            .Select(s => new
            {
                s.Document!.Code, s.Document.Title, Department = s.Document.Department!.Name, s.Stage, Version = s.Version!.Number,
                Assignee = s.Assignee != null ? s.Assignee.FirstName + " " + s.Assignee.LastName : "Porteur du rôle",
                s.StartedAt, DueAt = s.DueAt!.Value,
            })
            .ToListAsync(ct);
        var rows = steps.OrderByDescending(s => now - s.DueAt).Select(s => new[]
        {
            s.Code, s.Title, s.Department, Labels.Stage(s.Stage), $"v{s.Version}", s.Assignee, Date(s.StartedAt), Date(s.DueAt),
            (now - s.DueAt).TotalDays.ToString("0.0", DakarTime.French) + " j",
        }).ToList();
        return ([new("Codification", Width: 1.6), new("Titre", Width: 2.6), new("Département", Width: 1.2), new("Étape", Width: 1.4),
            new("Version", Width: .7), new("Attendu", Width: 1.5), new("Ouverte le", Width: 1), new("Échéance", Width: 1),
            new("Retard", true, .8)], rows, Enumerable.Range(0, rows.Count).ToHashSet(), filters);
    }

    private async Task<(List<ReportColumn>, List<string[]>, HashSet<int>, List<string>)> ExpiringAsync(ReportFilter filter, CancellationToken ct)
    {
        var filters = new List<string>();
        var horizon = Math.Clamp(filter.Horizon, 7, 365);
        filters.Add($"Horizon : {horizon} jours");
        var now = DateTime.UtcNow;
        var limit = now.AddDays(horizon);
        var data = await (await DocumentsAsync(filter, filters, ct))
            .Where(d => d.Status == DocumentStatus.Published && d.ExpiresAt != null && d.ExpiresAt < limit)
            .OrderBy(d => d.ExpiresAt)
            .Select(d => new
            {
                d.Code, d.Title, Department = d.Department!.Name, Owner = d.Owner!.FirstName + " " + d.Owner.LastName,
                Version = d.CurrentVersion!.Number, ExpiresAt = d.ExpiresAt!.Value, d.NextReviewAt,
                Revision = d.Versions.Any(v => v.Number > d.CurrentVersion.Number && (v.Status == DocumentStatus.Draft
                    || v.Status == DocumentStatus.Submitted || v.Status == DocumentStatus.LineValidation || v.Status == DocumentStatus.HsseReview
                    || v.Status == DocumentStatus.FinalApproval || v.Status == DocumentStatus.ChangesRequested)),
            })
            .ToListAsync(ct);
        var alerts = new HashSet<int>();
        var rows = data.Select((d, i) =>
        {
            var expired = d.ExpiresAt < now;
            if (expired) alerts.Add(i);
            var days = (int)Math.Ceiling((d.ExpiresAt - now).TotalDays);
            return new[]
            {
                d.Code, d.Title, d.Department, d.Owner, $"v{d.Version}", Date(d.ExpiresAt),
                expired ? $"Expiré depuis {-days} j" : $"Expire dans {days} j", d.Revision ? "Révision en cours" : "À lancer",
            };
        }).ToList();
        return ([new("Codification", Width: 1.6), new("Titre", Width: 2.8), new("Département", Width: 1.3), new("Propriétaire", Width: 1.5),
            new("Version", Width: .7), new("Expire le", Width: 1), new("État", Width: 1.3), new("Révision", Width: 1.2)], rows, alerts, filters);
    }

    // ------------------------------------------------------------------ Audit

    public IQueryable<AuditLog> AuditQuery(ReportFilter filter)
    {
        var query = db.AuditLogs.AsNoTracking();
        if (DateOnly.TryParse(filter.Du, CultureInfo.InvariantCulture, out var from))
            query = query.Where(a => a.OccurredAt >= from.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
        if (DateOnly.TryParse(filter.Au, CultureInfo.InvariantCulture, out var to))
            query = query.Where(a => a.OccurredAt < to.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
        if (!string.IsNullOrEmpty(filter.Action)) query = query.Where(a => a.Action == filter.Action);
        if (!string.IsNullOrWhiteSpace(filter.Utilisateur))
        {
            var who = filter.Utilisateur.Trim().ToLower();
            query = query.Where(a => a.UserName != null && a.UserName.ToLower().Contains(who));
        }
        if (!string.IsNullOrWhiteSpace(filter.Q))
        {
            var q = filter.Q.Trim().ToLower();
            query = query.Where(a => a.Summary.ToLower().Contains(q) || (a.IpAddress != null && a.IpAddress.Contains(q)));
        }
        return query.OrderByDescending(a => a.OccurredAt).ThenByDescending(a => a.Id);
    }

    private async Task<(List<ReportColumn>, List<string[]>, HashSet<int>, List<string>)> AuditAsync(ReportFilter filter, int? limit,
        CancellationToken ct)
    {
        var filters = new List<string>();
        if (!string.IsNullOrEmpty(filter.Du)) filters.Add($"Du {filter.Du}");
        if (!string.IsNullOrEmpty(filter.Au)) filters.Add($"Au {filter.Au}");
        if (!string.IsNullOrEmpty(filter.Action)) filters.Add($"Action : {AuditLabels.Action(filter.Action)}");
        if (!string.IsNullOrWhiteSpace(filter.Utilisateur)) filters.Add($"Utilisateur : {filter.Utilisateur}");
        if (!string.IsNullOrWhiteSpace(filter.Q)) filters.Add($"Texte : {filter.Q}");

        // Export limité à 20 000 lignes (au-delà : affiner les filtres).
        var data = await AuditQuery(filter).Take(limit ?? 20_000).ToListAsync(ct);
        var rows = data.Select(a => new[]
        {
            DakarTime.DateTimeText(a.OccurredAt), a.UserName ?? "Système", AuditLabels.Action(a.Action), a.Summary,
            a.EntityType is null ? "—" : $"{a.EntityType} {a.EntityId}", a.IpAddress ?? "—",
        }).ToList();
        return ([new("Date", Width: 1.3), new("Utilisateur", Width: 1.4), new("Action", Width: 1.4), new("Détail", Width: 4),
            new("Objet", Width: 1.1), new("Adresse IP", Width: 1)], rows, new HashSet<int>(), filters);
    }

    private static string Date(DateTime? utc) => utc is { } d ? DakarTime.ToDakar(d).ToString("dd/MM/yyyy", DakarTime.French) : "—";
    private static string N(int value) => value.ToString("N0", DakarTime.French);
    private static string Percent(int part, int total) => total == 0 ? "—" : $"{Math.Round(100.0 * part / total)} %";
}

/// <summary>Libellés français des actions du journal d'audit.</summary>
public static class AuditLabels
{
    public static readonly IReadOnlyList<(string Code, string Label)> All =
    [
        (AuditActions.SignIn, "Connexion"),
        (AuditActions.SignInFailed, "Connexion refusée"),
        (AuditActions.SignOut, "Déconnexion"),
        (AuditActions.DocumentViewed, "Consultation"),
        (AuditActions.DocumentCreated, "Création de document"),
        (AuditActions.DocumentUpdated, "Modification"),
        (AuditActions.VersionCreated, "Nouvelle révision"),
        (AuditActions.WorkflowTransition, "Circuit de validation"),
        (AuditActions.Published, "Publication"),
        (AuditActions.Signed, "Signature de lecture"),
        (AuditActions.FileDownloaded, "Téléchargement"),
        (AuditActions.ReportExported, "Export de rapport"),
        (AuditActions.EvidenceAdded, "Ajout d'évidence"),
        (AuditActions.EvidenceRemoved, "Retrait d'évidence"),
        (AuditActions.RightsChanged, "Droits et délégations"),
        (AuditActions.SettingsChanged, "Paramètres"),
    ];

    public static string Action(string code) => All.FirstOrDefault(a => a.Code == code).Label ?? code;
}
