using System.Security.Claims;
using HSSE.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;

namespace HSSE.Navigation;

public enum NavArea
{
    /// <summary>Navigation principale de la barre latérale.</summary>
    Main,

    /// <summary>Bloc bas de la barre latérale (paramètres…).</summary>
    Footer,
}

/// <summary>
/// Une entrée de navigation. Source unique pour la barre latérale, la barre basse mobile et la palette Ctrl K :
/// une page n'apparaît dans la navigation que lorsqu'elle existe et que l'utilisateur y a droit.
/// </summary>
public sealed record NavItem(
    string Key,
    string Label,
    string Icon,
    string Controller,
    string Action,
    NavArea Area = NavArea.Main,
    string? Policy = null,
    string? BottomNavLabel = null,
    string Keywords = "",
    string? RouteArea = null,
    string Group = NavGroups.Work)
{
    /// <summary>Valeurs de route du lien (la zone est toujours explicite pour ne pas hériter de celle de la page).</summary>
    public object RouteValues => new { area = RouteArea ?? string.Empty };
}

/// <summary>Groupes de la barre latérale, dans leur ordre d'affichage.</summary>
public static class NavGroups
{
    public const string Work = "Mon travail";
    public const string Library = "Bibliothèque";
    public const string Steering = "Suivi";
    public const string Admin = "Administration";

    public static readonly IReadOnlyList<string> Order = [Work, Library, Steering, Admin];
}

public static class NavigationCatalog
{
    public static readonly IReadOnlyList<NavItem> Items =
    [
        new("home", "Accueil", "house", "Home", "Index", BottomNavLabel: "Accueil",
            Keywords: "tableau de bord bonjour tâches"),
        new("documents", "Documents", "files", "Documents", "Index", BottomNavLabel: "Documents",
            Keywords: "bibliothèque procédures instructions recherche", Group: NavGroups.Library),
        new("to-sign", "À signer", "signature", "Reading", "Index", BottomNavLabel: "À signer",
            Keywords: "lecture signature lire signer échéance"),
        new("evidences", "Évidences", "camera", "Evidences", "Index",
            Keywords: "photos terrain preuves rapports comptes-rendus géolocalisation", Group: NavGroups.Library),
        new("steering", "Pilotage", "chart-column", "Steering", "Index", Policy: Policies.Steering,
            Keywords: "tableau de bord indicateurs kpi retards taux", Group: NavGroups.Steering),
        new("reports", "Rapports", "file-down", "Reports", "Index", Policy: Policies.Steering,
            Keywords: "exports pdf excel registre liste maîtresse", Group: NavGroups.Steering),
        new("audit", "Journal d'audit", "scroll-text", "Audit", "Index", Policy: Policies.Audit,
            Keywords: "traçabilité historique actions connexions", Group: NavGroups.Admin),
        new("admin", "Administration", "user-round-cog", "Administration", "Index", Policy: Policies.AdminArea,
            Keywords: "utilisateurs rôles droits comptes matrice gestion", RouteArea: "Admin", Group: NavGroups.Admin),
        new("notifications", "Notifications", "bell", "Notifications", "Index",
            Keywords: "alertes rappels cloche messages"),
        new("design-system", "Design system", "layers", "DesignSystem", "Index", Policy: Policies.DesignSystem,
            Keywords: "composants boutons couleurs", Group: NavGroups.Admin),
        new("profile", "Paramètres", "settings", "Profile", "Index", NavArea.Footer, BottomNavLabel: "Profil",
            Keywords: "profil préférences thème sombre clair compte"),
    ];
}

/// <summary>Filtre le catalogue selon les droits de l'utilisateur (une fois par requête).</summary>
public sealed class NavigationService(IAuthorizationService authorization, IHttpContextAccessor http)
{
    private IReadOnlyList<NavItem>? _visible;

    public async Task<IReadOnlyList<NavItem>> VisibleAsync()
    {
        if (_visible is not null) return _visible;

        var user = http.HttpContext?.User ?? new ClaimsPrincipal();
        var list = new List<NavItem>();
        foreach (var item in NavigationCatalog.Items)
        {
            if (item.Policy is null || (await authorization.AuthorizeAsync(user, item.Policy)).Succeeded)
            {
                list.Add(item);
            }
        }
        return _visible = list;
    }

    /// <summary>Pages absentes de la barre basse mobile (Pilotage, Administration…) : proposées dans le menu du compte et le Profil.</summary>
    public async Task<IReadOnlyList<NavItem>> MoreAsync() =>
        (await VisibleAsync()).Where(i => i.Area == NavArea.Main && i.BottomNavLabel is null).ToList();

    public static bool IsActive(NavItem item, RouteValueDictionary route)
    {
        var area = route["area"] as string;
        // Une entrée de zone (Administration) est active sur toutes les pages de la zone.
        if (item.RouteArea is not null) return string.Equals(item.RouteArea, area, StringComparison.OrdinalIgnoreCase);
        return string.IsNullOrEmpty(area)
               && string.Equals(item.Controller, route["controller"] as string, StringComparison.OrdinalIgnoreCase);
    }
}
