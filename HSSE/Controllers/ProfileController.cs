using HSSE.Data;
using HSSE.Domain;
using HSSE.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace HSSE.Controllers;

[Authorize]
[Route("profil")]
public sealed class ProfileController(
    AppDbContext db,
    UserManager<ApplicationUser> users,
    SignInManager<ApplicationUser> signIn,
    HSSE.Services.Workflow.DelegationService delegations,
    HSSE.Services.Reading.ReadingService reading) : Controller
{
    private static readonly string[] Themes = ["light", "dark", "auto"];

    [HttpGet("")]
    public async Task<IActionResult> Index(CancellationToken ct) => View(await BuildAsync(new ChangePasswordViewModel(), ct));

    /// <summary>Thème enregistré sur le compte (appelé par htmx au changement de vignette).</summary>
    [HttpPost("theme")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Theme([FromForm] string theme)
    {
        if (!Themes.Contains(theme)) return BadRequest();

        var user = await users.GetUserAsync(User);
        if (user is null) return Challenge();

        user.ThemePreference = theme;
        await users.UpdateAsync(user);
        await signIn.RefreshSignInAsync(user); // le claim de thème suit
        return Request.Headers.ContainsKey("HX-Request") ? NoContent() : RedirectToAction(nameof(Index));
    }

    /// <summary>Préférences de notification (enregistrées au changement, via htmx).</summary>
    [HttpPost("notifications")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Notifications([FromForm] bool email, [FromForm] bool push)
    {
        var user = await users.GetUserAsync(User);
        if (user is null) return Challenge();
        user.NotifyByEmail = email;
        user.NotifyByPush = push;
        await users.UpdateAsync(user);
        if (Request.Headers.ContainsKey("HX-Request")) return NoContent();
        TempData["Toast"] = "Préférences enregistrées.";
        return RedirectToAction(nameof(Index));
    }

    /// <summary>Code PIN de signature (4 à 6 chiffres), confirmé par le mot de passe.</summary>
    [HttpPost("pin")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Pin([FromForm] string? currentPassword, [FromForm] string? pin, [FromForm] string? confirmPin,
        CancellationToken ct)
    {
        var result = await reading.SetPinAsync(currentPassword, pin, confirmPin, ct);
        if (result.Ok) TempData["Toast"] = "Code PIN enregistré : utilisez-le pour signer vos lectures.";
        else TempData["ToastError"] = result.Error;
        return Redirect("/profil#pin");
    }

    [HttpPost("delegations")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateDelegation([FromForm] string? toUserId, [FromForm] WorkflowStage? stage,
        [FromForm] DateOnly? start, [FromForm] DateOnly? end, [FromForm] string? reason, CancellationToken ct)
    {
        var result = await delegations.CreateAsync(toUserId, stage, start, end, reason, ct);
        if (result.Ok) TempData["Toast"] = "Délégation enregistrée : la personne est prévenue.";
        else TempData["ToastError"] = result.Error;
        return Redirect("/profil#delegations");
    }

    [HttpPost("delegations/{id:int}/revoquer")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RevokeDelegation(int id, CancellationToken ct)
    {
        var result = await delegations.RevokeAsync(id, ct);
        if (result.Ok) TempData["Toast"] = "Délégation terminée.";
        else TempData["ToastError"] = result.Error;
        return Redirect("/profil#delegations");
    }

    [HttpPost("mot-de-passe")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ChangePassword([Bind(Prefix = "ChangePassword")] ChangePasswordViewModel model, CancellationToken ct)
    {
        var user = await users.GetUserAsync(User);
        if (user is null) return Challenge();

        if (ModelState.IsValid)
        {
            var result = await users.ChangePasswordAsync(user, model.CurrentPassword, model.NewPassword);
            if (result.Succeeded)
            {
                await signIn.RefreshSignInAsync(user);
                TempData["Toast"] = "Mot de passe modifié.";
                return RedirectToAction(nameof(Index));
            }

            foreach (var error in result.Errors)
            {
                var key = error.Code == "PasswordMismatch" ? "ChangePassword.CurrentPassword" : "ChangePassword.NewPassword";
                ModelState.AddModelError(key, Translate(error));
            }
        }

        return View(nameof(Index), await BuildAsync(new ChangePasswordViewModel(), ct));
    }

    private async Task<ProfileViewModel> BuildAsync(ChangePasswordViewModel changePassword, CancellationToken ct)
    {
        var userId = users.GetUserId(User)!;
        var profile = await db.Users.AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new
            {
                u.FirstName, u.LastName, u.EmployeeNumber, u.Email, u.ThemePreference, u.NotifyByEmail, u.NotifyByPush, HasPin = u.SignaturePinHash != null,
                Department = u.Department != null ? u.Department.Name : null,
                JobFunction = u.JobFunction != null ? u.JobFunction.Name : null,
                Manager = u.Manager != null ? u.Manager.FirstName + " " + u.Manager.LastName : null,
            })
            .FirstAsync(ct);

        var roles = await (from ur in db.UserRoles
                           join r in db.Roles on ur.RoleId equals r.Id
                           where ur.UserId == userId
                           select r.Name!).ToListAsync(ct);

        return new ProfileViewModel
        {
            FullName = $"{profile.FirstName} {profile.LastName}",
            EmployeeNumber = profile.EmployeeNumber,
            Email = profile.Email,
            Department = profile.Department,
            JobFunction = profile.JobFunction,
            Manager = profile.Manager,
            Roles = Roles.All.Where(roles.Contains).Select(Roles.Label).ToList(),
            Theme = profile.ThemePreference,
            ChangePassword = changePassword,
            NotifyByEmail = profile.NotifyByEmail,
            NotifyByPush = profile.NotifyByPush,
            HasPin = profile.HasPin,
            DelegableStages = delegations.MyStages(),
            DelegationCandidates = await delegations.CandidatesAsync(ct),
            Delegations = await delegations.MineAsync(ct),
        };
    }

    private static string Translate(IdentityError error) => error.Code switch
    {
        "PasswordMismatch" => "Mot de passe actuel incorrect.",
        "PasswordTooShort" => "Au moins 10 caractères.",
        "PasswordRequiresDigit" => "Ajoutez au moins un chiffre.",
        "PasswordRequiresLower" => "Ajoutez au moins une minuscule.",
        "PasswordRequiresUpper" => "Ajoutez au moins une majuscule.",
        "PasswordRequiresNonAlphanumeric" => "Ajoutez au moins un caractère spécial (ex. ! @ #).",
        _ => error.Description,
    };
}
