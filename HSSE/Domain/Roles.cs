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

    private static readonly Dictionary<string, string> Descriptions = new(StringComparer.Ordinal)
    {
        [Employee] = "Consulte les documents publiés autorisés, signe ses lectures, ajoute des évidences et commente.",
        [Author] = "Crée et modifie ses brouillons, les soumet au circuit de validation, ouvre les révisions.",
        [LineValidator] = "Valide, renvoie ou rejette les documents soumis par son équipe.",
        [HsseReviewer] = "Vérifie la conformité HSSE (checklist) avant l'approbation finale.",
        [Approver] = "Donne l'approbation finale qui déclenche la publication.",
        [DocumentController] = "Gère modèles, codification, listes de diffusion, campagnes de lecture et archivage.",
        [Auditor] = "Lecture seule de tout le fonds documentaire, des rapports et du journal d'audit.",
        [SuperAdmin] = "Tous les droits, y compris utilisateurs, départements et paramètres.",
    };

    public static string Label(string role) => Labels.TryGetValue(role, out var label) ? label : role;

    public static string Description(string role) => Descriptions.TryGetValue(role, out var text) ? text : string.Empty;

    public static bool IsKnown(string role) => Labels.ContainsKey(role);

    /// <summary>
    /// Matrice des droits affichée dans l'administration. Elle décrit les règles appliquées par
    /// <c>Policies</c>, <c>CurrentUser</c> et <c>DocumentAccess</c> : la tenir à jour avec elles.
    /// </summary>
    public static readonly IReadOnlyList<RoleCapability> Capabilities =
    [
        new("Consulter les documents publiés autorisés", "Selon la classification et le département", [Employee, Author, LineValidator, HsseReviewer, Approver, DocumentController, Auditor, SuperAdmin]),
        new("Signer la lecture, ajouter des évidences, commenter", null, [Employee, Author, LineValidator, HsseReviewer, Approver, DocumentController, Auditor, SuperAdmin]),
        new("Créer, rédiger et soumettre un document", null, [Author, DocumentController, SuperAdmin]),
        new("Ouvrir une révision", "Rédacteur : documents de son département", [Author, DocumentController, SuperAdmin]),
        new("Validation hiérarchique", "Documents de son équipe ou délégués", [LineValidator, SuperAdmin]),
        new("Revue de conformité HSSE", null, [HsseReviewer, SuperAdmin]),
        new("Approbation finale et publication", null, [Approver, SuperAdmin]),
        new("Tableau de bord de pilotage et rapports", null, [LineValidator, HsseReviewer, Approver, DocumentController, Auditor, SuperAdmin]),
        new("Lire tout le fonds documentaire", "Y compris Restreint et Confidentiel", [DocumentController, Auditor, SuperAdmin]),
        new("Journal d'audit", null, [DocumentController, Auditor, SuperAdmin]),
        new("Archiver un document", null, [DocumentController, SuperAdmin]),
        new("Administration documentaire", "Modèles, codification, listes de diffusion", [DocumentController, SuperAdmin]),
        new("Utilisateurs, rôles et paramètres", null, [SuperAdmin]),
    ];

    /// <summary>Le rôle le plus élevé d'une liste, pour la carte utilisateur.</summary>
    public static string? Primary(IEnumerable<string> roles)
    {
        var set = roles.ToHashSet(StringComparer.Ordinal);
        return All.FirstOrDefault(set.Contains);
    }
}

/// <summary>Un droit de la matrice d'administration et les rôles qui le donnent.</summary>
public sealed record RoleCapability(string Label, string? Note, IReadOnlyList<string> Roles);
