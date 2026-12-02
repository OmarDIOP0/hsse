using Microsoft.AspNetCore.Identity;

namespace HSSE.Domain;

/// <summary>Entité métier supprimable logiquement (jamais effacée physiquement).</summary>
public interface ISoftDeletable
{
    bool IsDeleted { get; set; }
}

public sealed class Department : ISoftDeletable
{
    public int Id { get; set; }

    /// <summary>Code court utilisé dans la codification (ex. HSSE, OPS).</summary>
    public required string Code { get; set; }

    public required string Name { get; set; }

    /// <summary>Couleur d'accent (#RRGGBB) des cartes « dossier ».</summary>
    public string Color { get; set; } = "#3e3c90";

    /// <summary>Nom d'icône Lucide (voir wwwroot/icons/icons.json).</summary>
    public string Icon { get; set; } = "folder-open";

    public bool IsDeleted { get; set; }

    public ICollection<ApplicationUser> Members { get; } = [];
}

public sealed class JobFunction : ISoftDeletable
{
    public int Id { get; set; }
    public required string Name { get; set; }
    public bool IsDeleted { get; set; }
}

public sealed class ApplicationUser : IdentityUser
{
    /// <summary>Matricule DP World, utilisable comme identifiant de connexion.</summary>
    public required string EmployeeNumber { get; set; }

    public required string FirstName { get; set; }
    public required string LastName { get; set; }

    public int? DepartmentId { get; set; }
    public Department? Department { get; set; }

    public int? JobFunctionId { get; set; }
    public JobFunction? JobFunction { get; set; }

    /// <summary>Supérieur hiérarchique : reçoit les documents soumis pour validation.</summary>
    public string? ManagerId { get; set; }
    public ApplicationUser? Manager { get; set; }

    public string? AvatarUrl { get; set; }

    public bool IsActive { get; set; } = true;

    /// <summary>Code PIN de signature, haché (jamais en clair).</summary>
    public string? SignaturePinHash { get; set; }

    /// <summary>Thème préféré : light, dark ou auto.</summary>
    public string ThemePreference { get; set; } = "auto";

    /// <summary>Préférences de notification (la cloche in-app est toujours active).</summary>
    public bool NotifyByEmail { get; set; } = true;
    public bool NotifyByPush { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public string FullName => $"{FirstName} {LastName}";
}
