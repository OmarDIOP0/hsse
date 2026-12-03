using HSSE.Domain;
using Microsoft.AspNetCore.Authorization;

namespace HSSE.Infrastructure;

/// <summary>
/// Autorisations par policies (jamais de tests de rôle dispersés dans les vues).
/// Le Super-admin passe partout.
/// </summary>
public static class Policies
{
    public const string Author = nameof(Author);
    public const string LineValidation = nameof(LineValidation);
    public const string HsseReview = nameof(HsseReview);
    public const string Approval = nameof(Approval);
    public const string DocumentControl = nameof(DocumentControl);
    public const string Audit = nameof(Audit);
    public const string Administration = nameof(Administration);

    /// <summary>Accès à l'espace d'administration (gestion documentaire + super-admin).</summary>
    public const string AdminArea = nameof(AdminArea);
    public const string Steering = nameof(Steering);
    public const string DesignSystem = nameof(DesignSystem);

    public static void AddDocuFlowPolicies(this AuthorizationBuilder builder, bool isDevelopment)
    {
        builder
            .AddPolicy(Author, p => p.RequireRole(Roles.Author, Roles.DocumentController, Roles.SuperAdmin))
            .AddPolicy(LineValidation, p => p.RequireRole(Roles.LineValidator, Roles.SuperAdmin))
            .AddPolicy(HsseReview, p => p.RequireRole(Roles.HsseReviewer, Roles.SuperAdmin))
            .AddPolicy(Approval, p => p.RequireRole(Roles.Approver, Roles.SuperAdmin))
            .AddPolicy(DocumentControl, p => p.RequireRole(Roles.DocumentController, Roles.SuperAdmin))
            .AddPolicy(Audit, p => p.RequireRole(Roles.Auditor, Roles.DocumentController, Roles.SuperAdmin))
            .AddPolicy(Administration, p => p.RequireRole(Roles.SuperAdmin))
            .AddPolicy(AdminArea, p => p.RequireRole(Roles.DocumentController, Roles.SuperAdmin))
            // Tableau de bord de pilotage : managers, HSSE, contrôle documentaire, audit, direction.
            .AddPolicy(Steering, p => p.RequireRole(
                Roles.LineValidator, Roles.HsseReviewer, Roles.Approver,
                Roles.DocumentController, Roles.Auditor, Roles.SuperAdmin))
            // Catalogue interne des composants : ouvert à tous en développement, Super-admin ailleurs.
            .AddPolicy(DesignSystem, p =>
            {
                p.RequireAuthenticatedUser();
                if (!isDevelopment) p.RequireRole(Roles.SuperAdmin);
            });
    }
}
