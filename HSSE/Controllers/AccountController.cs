using HSSE.Data.Seed;
using HSSE.Services.Auth;
using HSSE.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HSSE.Controllers;

[AllowAnonymous]
public sealed class AccountController(ISignInService signIn, IWebHostEnvironment environment, IConfiguration configuration,
    HSSE.Services.AuditService audit) : Controller
{
    private bool ShowDemoAccounts =>
        (environment.IsDevelopment() || environment.IsEnvironment("Demo")) && configuration.GetValue<bool>("Seed:DemoData");

    [HttpGet("/connexion")]
    public IActionResult Login(string? returnUrl = null)
    {
        if (User.Identity?.IsAuthenticated == true)
        {
            return LocalRedirect(SafeReturnUrl(returnUrl));
        }

        return View(Prepare(new LoginViewModel { ReturnUrl = returnUrl }));
    }

    [HttpPost("/connexion")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Login(LoginViewModel model)
    {
        if (!ModelState.IsValid)
        {
            return View(Prepare(model));
        }

        var outcome = await signIn.PasswordSignInAsync(model.Login, model.Password, model.RememberMe);
        if (outcome != SignInOutcome.Succeeded)
        {
            var login = model.Login.Trim();
            var reason = outcome switch
            {
                SignInOutcome.LockedOut => "compte bloqué",
                SignInOutcome.Inactive => "compte désactivé",
                _ => "identifiants invalides",
            };
            await audit.LogAsync(HSSE.Domain.AuditActions.SignInFailed,
                $"Connexion refusée pour « {(login.Length > 60 ? login[..60] : login)} » ({reason})");
        }
        switch (outcome)
        {
            case SignInOutcome.Succeeded:
                return RedirectToAction(nameof(SignedIn), new { returnUrl = SafeReturnUrl(model.ReturnUrl) });
            case SignInOutcome.LockedOut:
                ModelState.AddModelError(string.Empty,
                    "Trop de tentatives. Par sécurité, votre compte est bloqué 15 minutes.");
                break;
            default:
                // Même message pour un identifiant inconnu, un compte désactivé ou un mauvais mot de passe.
                ModelState.AddModelError(string.Empty, "Identifiant ou mot de passe incorrect.");
                break;
        }

        model.Password = string.Empty;
        return View(Prepare(model));
    }

    /// <summary>Première requête authentifiée après connexion : journalisée avec l'identité (le cookie vient d'être émis).</summary>
    [HttpGet("/connexion/ok")]
    public async Task<IActionResult> SignedIn(string? returnUrl)
    {
        if (User.Identity?.IsAuthenticated != true) return RedirectToAction(nameof(Login), new { returnUrl });
        await audit.LogAsync(HSSE.Domain.AuditActions.SignIn, "Connexion");
        return LocalRedirect(SafeReturnUrl(returnUrl));
    }

    [HttpPost("/deconnexion")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Logout()
    {
        if (User.Identity?.IsAuthenticated == true) await audit.LogAsync(HSSE.Domain.AuditActions.SignOut, "Déconnexion");
        await signIn.SignOutAsync();
        TempData["Toast"] = "Vous êtes déconnecté.";
        return RedirectToAction(nameof(Login));
    }

    private LoginViewModel Prepare(LoginViewModel model)
    {
        if (ShowDemoAccounts)
        {
            model.DemoAccounts = DataSeeder.DemoAccounts;
            model.DemoPassword = DataSeeder.DemoPassword;
        }
        return model;
    }

    private string SafeReturnUrl(string? returnUrl) =>
        !string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl) ? returnUrl : "/";
}
