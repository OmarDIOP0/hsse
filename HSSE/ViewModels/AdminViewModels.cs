using System.ComponentModel.DataAnnotations;
using HSSE.Domain;

namespace HSSE.ViewModels;

/// <summary>Une carte de la page d'accueil de l'administration.</summary>
public sealed record AdminCard(string Title, string Text, string Icon, string Url, string Tone, string? Meta = null);

public sealed class AdminHubViewModel
{
    public required IReadOnlyList<AdminCard> Cards { get; init; }
}

public sealed class UserAdminQuery
{
    public string? Q { get; set; }
    public string? Dept { get; set; }
    public string? Role { get; set; }

    /// <summary>actifs (défaut), inactifs, verrouilles, tous.</summary>
    public string? Statut { get; set; }

    public string Query(int? page = null)
    {
        var parts = new List<string>();
        void Add(string key, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value)) parts.Add($"{key}={Uri.EscapeDataString(value)}");
        }
        Add("q", Q);
        Add("dept", Dept);
        Add("role", Role);
        Add("statut", Statut);
        if (page is > 1) parts.Add($"page={page}");
        return string.Join('&', parts);
    }
}

public sealed record UserRow(
    string Id,
    string FullName,
    string EmployeeNumber,
    string? Email,
    string? Department,
    string? JobFunction,
    IReadOnlyList<string> Roles,
    bool IsActive,
    bool IsLocked,
    DateTime? LastSignIn);

public sealed record UserCounts(int Active, int Inactive, int Locked)
{
    public int All => Active + Inactive;
}

public sealed class UsersViewModel
{
    public required UserAdminQuery Query { get; init; }
    public required IReadOnlyList<UserRow> Items { get; init; }
    public required PageInfo Paging { get; init; }
    public required UserCounts Counts { get; init; }
    public required IReadOnlyList<FilterOption> Departments { get; init; }

    public string Url(int page) => "/admin/utilisateurs?" + Query.Query(page);

    public string StatusUrl(string? statut)
    {
        var q = new UserAdminQuery { Q = Query.Q, Dept = Query.Dept, Role = Query.Role, Statut = statut };
        return "/admin/utilisateurs?" + q.Query();
    }
}

public sealed class UserForm
{
    [Required(ErrorMessage = "Le matricule est obligatoire.")]
    [RegularExpression("^[A-Za-z0-9-]{3,20}$", ErrorMessage = "3 à 20 caractères : lettres, chiffres ou tiret.")]
    [Display(Name = "Matricule")]
    public string EmployeeNumber { get; set; } = string.Empty;

    [Required(ErrorMessage = "Le prénom est obligatoire.")]
    [StringLength(80)]
    [Display(Name = "Prénom")]
    public string FirstName { get; set; } = string.Empty;

    [Required(ErrorMessage = "Le nom est obligatoire.")]
    [StringLength(80)]
    [Display(Name = "Nom")]
    public string LastName { get; set; } = string.Empty;

    [Required(ErrorMessage = "L'adresse e-mail est obligatoire.")]
    [EmailAddress(ErrorMessage = "Adresse e-mail invalide.")]
    [StringLength(200)]
    [Display(Name = "E-mail professionnel")]
    public string Email { get; set; } = string.Empty;

    [Phone(ErrorMessage = "Numéro de téléphone invalide.")]
    [StringLength(30)]
    [Display(Name = "Téléphone")]
    public string? PhoneNumber { get; set; }

    [Display(Name = "Département")]
    public int? DepartmentId { get; set; }

    [Display(Name = "Fonction")]
    public int? JobFunctionId { get; set; }

    [Display(Name = "Supérieur hiérarchique")]
    public string? ManagerId { get; set; }

    public List<string> Roles { get; set; } = [HSSE.Domain.Roles.Employee];

    public bool IsActive { get; set; } = true;
}

public sealed class UserFormViewModel
{
    public required UserForm Form { get; init; }

    /// <summary>Null à la création.</summary>
    public string? Id { get; init; }

    public bool IsNew => Id is null;
    public bool IsSelf { get; init; }
    public bool IsLocked { get; init; }
    public DateTimeOffset? LockoutEnd { get; init; }
    public bool HasPin { get; init; }
    public DateTime? CreatedAt { get; init; }
    public DateTime? LastSignIn { get; init; }

    /// <summary>Validations en attente assignées à la personne (à déléguer avant une désactivation).</summary>
    public int PendingSteps { get; init; }

    public int DirectReports { get; init; }

    public string FullName => $"{Form.FirstName} {Form.LastName}".Trim();

    public required IReadOnlyList<FilterOption> Departments { get; init; }
    public required IReadOnlyList<FilterOption> Functions { get; init; }
    public required IReadOnlyList<FilterOption> Managers { get; init; }
    public IReadOnlyList<AuditLog> RecentActivity { get; init; } = [];

    /// <summary>Mot de passe provisoire à afficher une seule fois (création, réinitialisation).</summary>
    public string? TemporaryPassword { get; set; }
}

public sealed class RolesMatrixViewModel
{
    public required IReadOnlyList<RoleCapability> Capabilities { get; init; }
    public required IReadOnlyDictionary<string, int> Members { get; init; }
    public bool CanManageUsers { get; init; }
}
