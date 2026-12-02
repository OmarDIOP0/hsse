using HSSE.Data.Seed;
using HSSE.Services.Auth;
using HSSE.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HSSE.Controllers;

[AllowAnonymous]
public sealed class AccountController(ISignInService signIn, IWebHostEnvironment environment, IConfiguration configuration)
    : Controller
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
        switch (outcome)
        {
            case SignInOutcome.Succeeded:
                return LocalRedirect(SafeReturnUrl(model.ReturnUrl));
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

    [HttpPost("/deconnexion")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Logout()
    {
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
