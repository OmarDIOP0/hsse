using HSSE.Domain;
using HSSE.Infrastructure;
using HSSE.Services;
using HSSE.Services.Admin;
using HSSE.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HSSE.Areas.Admin.Controllers;

/// <summary>Accueil de l'administration (grille de cartes) et matrice des rôles.</summary>
[Area("Admin")]
[Authorize(Policy = Policies.AdminArea)]
public sealed class AdministrationController(UserAdminService accounts, CurrentUser me, IAuthorizationService authorization) : Controller
{
    [HttpGet("/admin")]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var cards = new List<AdminCard>();
        if ((await authorization.AuthorizeAsync(User, Policies.Administration)).Succeeded)
        {
            var counts = await accounts.CountsAsync(ct);
            var meta = counts.Locked > 0 ? $"{counts.Active} actifs · {counts.Locked} verrouillé(s)" : $"{counts.Active} comptes actifs";
            cards.Add(new AdminCard("Utilisateurs", "Comptes, rattachement hiérarchique, rôles, déverrouillage et mots de passe.",
                "users", "/admin/utilisateurs", "indigo", meta));
        }
        cards.Add(new AdminCard("Rôles et droits", "Ce que chaque rôle permet de faire, et combien de personnes l'ont.",
            "shield-check", "/admin/roles", "violet", $"{HSSE.Domain.Roles.All.Count} rôles"));
        if (me.SeesEverything)
        {
            cards.Add(new AdminCard("Journal d'audit", "Connexions, validations, signatures, exports et changements de droits.",
                "scroll-text", "/audit", "cyan"));
        }
        return View(new AdminHubViewModel { Cards = cards });
    }

    [HttpGet("/admin/roles")]
    public async Task<IActionResult> Roles(CancellationToken ct) => View(new RolesMatrixViewModel
    {
        Capabilities = HSSE.Domain.Roles.Capabilities,
        Members = await accounts.RoleMembersAsync(ct),
        CanManageUsers = (await authorization.AuthorizeAsync(User, Policies.Administration)).Succeeded,
    });
}
