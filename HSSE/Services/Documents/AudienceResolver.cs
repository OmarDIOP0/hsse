using HSSE.Data;
using HSSE.Domain;
using Microsoft.EntityFrameworkCore;

namespace HSSE.Services.Documents;

/// <summary>Transforme la population ciblée d'un document (départements, fonctions, listes, personnes) en comptes actifs.</summary>
public sealed class AudienceResolver(AppDbContext db)
{
    public async Task<IReadOnlyList<string>> UserIdsAsync(int documentId, CancellationToken ct = default)
    {
        var audience = await db.DocumentAudiences.AsNoTracking().Where(a => a.DocumentId == documentId).ToListAsync(ct);
        if (audience.Count == 0)
        {
            // Population non précisée : le département propriétaire.
            var departmentId = await db.Documents.Where(d => d.Id == documentId).Select(d => d.DepartmentId).FirstAsync(ct);
            return await db.Users.Where(u => u.IsActive && u.DepartmentId == departmentId).Select(u => u.Id).ToListAsync(ct);
        }

        var departments = audience.Where(a => a.Type == AudienceType.Department && a.DepartmentId != null).Select(a => a.DepartmentId!.Value).ToList();
        var functions = audience.Where(a => a.Type == AudienceType.JobFunction && a.JobFunctionId != null).Select(a => a.JobFunctionId!.Value).ToList();
        var lists = audience.Where(a => a.Type == AudienceType.DistributionList && a.DistributionListId != null).Select(a => a.DistributionListId!.Value).ToList();
        var people = audience.Where(a => a.Type == AudienceType.User && a.UserId != null).Select(a => a.UserId!).ToList();

        var ids = await db.Users.AsNoTracking()
            .Where(u => u.IsActive && (
                (u.DepartmentId != null && departments.Contains(u.DepartmentId.Value))
                || (u.JobFunctionId != null && functions.Contains(u.JobFunctionId.Value))
                || people.Contains(u.Id)))
            .Select(u => u.Id)
            .ToListAsync(ct);
        if (lists.Count > 0)
        {
            ids.AddRange(await db.DistributionListMembers.AsNoTracking()
                .Where(m => lists.Contains(m.DistributionListId) && m.User!.IsActive)
                .Select(m => m.UserId).ToListAsync(ct));
        }
        return ids.Distinct().ToList();
    }
}
