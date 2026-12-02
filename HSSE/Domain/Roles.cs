namespace HSSE.Domain;

/// <summary>
/// Rôles applicatifs. Les codes (anglais) sont stockés en base ; les libellés (français) servent à l'affichage.
/// Un utilisateur peut cumuler plusieurs rôles.
/// </summary>
public static class Roles
{
    public const string Employee = "Employee";
    public const string Author = "Author";
    public const string LineValidator = "LineValidator";
    public const string HsseReviewer = "HsseReviewer";
    public const string Approver = "Approver";
    public const string DocumentController = "DocumentController";
    public const string Auditor = "Auditor";
    public const string SuperAdmin = "SuperAdmin";

    /// <summary>Ordre d'affichage, du plus large au plus restreint.</summary>
    public static readonly IReadOnlyList<string> All =
    [
        SuperAdmin, DocumentController, Approver, HsseReviewer, LineValidator, Author, Auditor, Employee,
    ];

    private static readonly Dictionary<string, string> Labels = new(StringComparer.Ordinal)
    {
        [Employee] = "Employé",
        [Author] = "Rédacteur",
        [LineValidator] = "Valideur hiérarchique",
        [HsseReviewer] = "Réviseur HSSE",
        [Approver] = "Approbateur",
        [DocumentController] = "Gestionnaire documentaire",
        [Auditor] = "Auditeur",
        [SuperAdmin] = "Super-admin",
    };

    public static string Label(string role) => Labels.TryGetValue(role, out var label) ? label : role;

    /// <summary>Le rôle le plus élevé d'une liste, pour la carte utilisateur.</summary>
    public static string? Primary(IEnumerable<string> roles)
    {
        var set = roles.ToHashSet(StringComparer.Ordinal);
        return All.FirstOrDefault(set.Contains);
    }
}
