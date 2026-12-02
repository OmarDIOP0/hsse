using HSSE.Data;
using HSSE.Domain;
using HSSE.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace HSSE.Services.Documents;

/// <summary>Bibliothèque documentaire : recherche plein texte, filtres, tri, pagination côté serveur.</summary>
public sealed class LibraryService(AppDbContext db, DocumentAccess access)
{
    public const int PageSize = 20;

    private static readonly Dictionary<string, string> Tones = new(StringComparer.OrdinalIgnoreCase)
    {
        ["#3e3c90"] = "tone-indigo", ["#16a34a"] = "tone-green", ["#d97706"] = "tone-amber",
        ["#0e7490"] = "tone-cyan", ["#b91c1c"] = "tone-red", ["#7c3aed"] = "tone-violet",
        ["#db2777"] = "tone-pink", ["#2563eb"] = "tone-blue", ["#4d7c0f"] = "tone-olive",
    };

    public static string ToneOf(string color) => Tones.GetValueOrDefault(color, "tone-indigo");

    public static readonly (string Key, string Label)[] StatusFilters =
    [
        ("tous", "Tous"),
        ("en-vigueur", "En vigueur"),
        ("en-validation", "En validation"),
        ("brouillons", "Brouillons"),
        ("a-reviser", "À réviser"),
        ("rejetes", "Rejetés"),
        ("archives", "Archivés"),
    ];

    public async Task<LibraryViewModel> SearchAsync(LibraryQuery query, bool canCreate, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var visible = await access.VisibleAsync(db.Documents.AsNoTracking(), ct);
        var filtered = ApplyFilters(visible, query);

        // Compteurs des chips de statut (sur les autres filtres, sans le filtre de statut lui-même).
        var chips = new List<FilterChip>();
        foreach (var (key, label) in StatusFilters)
        {
            chips.Add(new FilterChip(key, label, await ApplyStatus(filtered, key, now).CountAsync(ct)));
        }

        var statusFiltered = ApplyStatus(filtered, query.Statut ?? "tous", now);
        var total = await statusFiltered.CountAsync(ct);
        var page = Math.Clamp(query.Page, 1, Math.Max(1, (int)Math.Ceiling(total / (double)PageSize)));

        var ordered = query.Tri switch
        {
            "titre" => statusFiltered.OrderBy(d => d.Title),
            "code" => statusFiltered.OrderBy(d => d.Code),
            "expiration" => statusFiltered.OrderBy(d => d.ExpiresAt == null).ThenBy(d => d.ExpiresAt),
            _ => statusFiltered.OrderByDescending(d => d.UpdatedAt ?? d.CreatedAt),
        };

        var rows = await ordered
            .Skip((page - 1) * PageSize)
            .Take(PageSize)
            .Select(d => new
            {
                d.Id, d.Code, d.Title, TypeCode = d.DocumentType!.Code, TypeName = d.DocumentType.Name, TypeIcon = d.DocumentType.Icon,
                DepartmentName = d.Department!.Name, DepartmentColor = d.Department.Color, d.Classification, d.Status,
                CurrentNumber = d.CurrentVersion != null ? (int?)d.CurrentVersion.Number : null,
                Latest = d.Versions.OrderByDescending(v => v.Number).Select(v => new { v.Number, v.Status }).FirstOrDefault(),
                Updated = d.UpdatedAt ?? d.CreatedAt, d.ExpiresAt,
                OwnerName = d.Owner!.FirstName + " " + d.Owner.LastName,
            })
            .ToListAsync(ct);

        var items = rows.Select(r => new DocumentListItem(
            r.Id, r.Code, r.Title, r.TypeCode, r.TypeName, r.TypeIcon, r.DepartmentName, ToneOf(r.DepartmentColor),
            r.Classification, r.Status, r.CurrentNumber, r.Latest?.Number ?? 1, r.Latest?.Status ?? r.Status,
            r.Updated, r.ExpiresAt, r.OwnerName)).ToList();

        var types = await db.DocumentTypes.AsNoTracking().OrderBy(t => t.SortOrder)
            .Select(t => new FilterOption(t.Code, t.Name)).ToListAsync(ct);
        var departments = await db.Departments.AsNoTracking().OrderBy(d => d.Name)
            .Select(d => new FilterOption(d.Code, d.Name)).ToListAsync(ct);

        query.Page = page;
        return new LibraryViewModel
        {
            Query = query,
            Items = items,
            Paging = new PageInfo(page, PageSize, total),
            StatusChips = chips,
            Types = types,
            Departments = departments,
            CanCreate = canCreate,
            Now = now,
        };
    }

    private static IQueryable<Document> ApplyFilters(IQueryable<Document> query, LibraryQuery filter)
    {
        if (!string.IsNullOrWhiteSpace(filter.Q))
        {
            var q = filter.Q.Trim().ToLower();
            // Titre, code, mots-clés et texte de la version en vigueur.
            query = query.Where(d =>
                d.Title.ToLower().Contains(q) || d.Code.ToLower().Contains(q) || d.Keywords.ToLower().Contains(q)
                || (d.CurrentVersion != null && d.CurrentVersion.Sections.Any(s => s.Html.ToLower().Contains(q))));
        }
        if (!string.IsNullOrEmpty(filter.Type)) query = query.Where(d => d.DocumentType!.Code == filter.Type);
        if (!string.IsNullOrEmpty(filter.Dept)) query = query.Where(d => d.Department!.Code == filter.Dept);
        if (Enum.TryParse<Classification>(filter.Classif, true, out var classification))
            query = query.Where(d => d.Classification == classification);
        return query;
    }

    private static IQueryable<Document> ApplyStatus(IQueryable<Document> query, string status, DateTime now) => status switch
    {
        "en-vigueur" => query.Where(d => d.CurrentVersionId != null && d.Status != DocumentStatus.Archived),
        "en-validation" => query.Where(d => d.Status == DocumentStatus.Submitted || d.Status == DocumentStatus.LineValidation
                                            || d.Status == DocumentStatus.HsseReview || d.Status == DocumentStatus.FinalApproval),
        "brouillons" => query.Where(d => d.Status == DocumentStatus.Draft || d.Status == DocumentStatus.ChangesRequested),
        "a-reviser" => query.Where(d => d.CurrentVersionId != null && d.Status != DocumentStatus.Archived
                                        && d.ExpiresAt != null && d.ExpiresAt < now.AddDays(30)),
        "rejetes" => query.Where(d => d.Status == DocumentStatus.Rejected),
        "archives" => query.Where(d => d.Status == DocumentStatus.Archived),
        _ => query.Where(d => d.Status != DocumentStatus.Archived),
    };
}
