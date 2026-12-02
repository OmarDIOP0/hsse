using System.Globalization;
using System.Security.Claims;
using HSSE.Data;
using HSSE.Domain;
using HSSE.Services.Auth;
using Microsoft.EntityFrameworkCore;

namespace HSSE.Services;

/// <summary>Utilisateur de la requête courante (claims + appartenances chargées une fois).</summary>
public sealed class CurrentUser(IHttpContextAccessor http, AppDbContext db)
{
    private IReadOnlyList<int>? _lists;
    private int? _jobFunctionId;
    private bool _jobLoaded;

    public ClaimsPrincipal Principal => http.HttpContext?.User ?? new ClaimsPrincipal();

    public string Id => Principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
    public string Name => Principal.Get(AppClaims.FullName);
    public bool IsAuthenticated => Principal.Identity?.IsAuthenticated == true;

    public int? DepartmentId =>
        int.TryParse(Principal.Get(AppClaims.DepartmentId), NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) ? id : null;

    public bool Is(string role) => Principal.IsInRole(role);

    /// <summary>Lecture de tout le fonds documentaire (contrôle documentaire, audit, super-admin).</summary>
    public bool SeesEverything => Is(Roles.SuperAdmin) || Is(Roles.DocumentController) || Is(Roles.Auditor);

    public bool CanAuthor => Is(Roles.Author) || Is(Roles.DocumentController) || Is(Roles.SuperAdmin);

    public bool IsSteering =>
        Is(Roles.LineValidator) || Is(Roles.HsseReviewer) || Is(Roles.Approver) || SeesEverything;

    public async Task<IReadOnlyList<int>> DistributionListIdsAsync(CancellationToken ct = default) =>
        _lists ??= await db.DistributionListMembers.Where(m => m.UserId == Id).Select(m => m.DistributionListId).ToListAsync(ct);

    public async Task<int?> JobFunctionIdAsync(CancellationToken ct = default)
    {
        if (_jobLoaded) return _jobFunctionId;
        _jobFunctionId = await db.Users.Where(u => u.Id == Id).Select(u => u.JobFunctionId).FirstOrDefaultAsync(ct);
        _jobLoaded = true;
        return _jobFunctionId;
    }
}
