using HSSE.Domain;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace HSSE.Services.Auth;

public enum SignInOutcome
{
    Succeeded,
    Failed,
    LockedOut,
    Inactive,
}

/// <summary>
/// Point d'entrée unique de la connexion. Aujourd'hui : comptes locaux Identity (matricule ou e-mail + mot de passe).
/// Demain : une implémentation Microsoft Entra ID (OpenID Connect) pourra être enregistrée à la place
/// (<c>Auth:Provider = EntraId</c>) sans toucher aux contrôleurs ni aux vues.
/// </summary>
public interface ISignInService
{
    /// <summary>Vrai si l'écran de connexion doit afficher le formulaire matricule / mot de passe.</summary>
    bool SupportsPasswordSignIn { get; }

    Task<SignInOutcome> PasswordSignInAsync(string login, string password, bool rememberMe);

    /// <summary>Revérifie le mot de passe de l'utilisateur connecté (confirmation d'identité avant signature).</summary>
    Task<bool> CheckPasswordAsync(ApplicationUser user, string password);

    Task SignOutAsync();
}

public sealed class LocalSignInService(
    UserManager<ApplicationUser> users,
    SignInManager<ApplicationUser> signIn,
    ILogger<LocalSignInService> logger) : ISignInService
{
    public bool SupportsPasswordSignIn => true;

    public async Task<SignInOutcome> PasswordSignInAsync(string login, string password, bool rememberMe)
    {
        var normalized = login.Trim();
        var user = normalized.Contains('@')
            ? await users.FindByEmailAsync(normalized)
            : await users.Users.FirstOrDefaultAsync(u => u.EmployeeNumber == normalized.ToUpperInvariant());

        if (user is null)
        {
            logger.LogInformation("Connexion refusée : identifiant inconnu");
            return SignInOutcome.Failed;
        }

        if (!user.IsActive)
        {
            logger.LogInformation("Connexion refusée : compte {UserId} désactivé", user.Id);
            return SignInOutcome.Inactive;
        }

        // lockoutOnFailure : verrouillage après 5 échecs (réglé dans Program.cs).
        var result = await signIn.PasswordSignInAsync(user, password, rememberMe, lockoutOnFailure: true);
        if (result.Succeeded)
        {
            logger.LogInformation("Connexion de {UserId}", user.Id);
            return SignInOutcome.Succeeded;
        }

        return result.IsLockedOut ? SignInOutcome.LockedOut : SignInOutcome.Failed;
    }

    public Task<bool> CheckPasswordAsync(ApplicationUser user, string password) =>
        users.CheckPasswordAsync(user, password);

    public Task SignOutAsync() => signIn.SignOutAsync();
}
