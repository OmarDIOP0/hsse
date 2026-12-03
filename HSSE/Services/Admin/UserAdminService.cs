using System.Security.Cryptography;
using HSSE.Data;
using HSSE.Domain;
using HSSE.Services.Documents;
using HSSE.ViewModels;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace HSSE.Services.Admin;

/// <summary>
/// Gestion des comptes par le Super-admin : identité, rattachement (département, fonction, supérieur),
/// rôles cumulables, activation, déverrouillage et mot de passe provisoire. Chaque changement est audité.
/// </summary>
public sealed class UserAdminService(
    AppDbContext db,
    UserManager<ApplicationUser> users,
    CurrentUser me,
    AuditService audit)
{
    // ---------- Lecture ----------

    public async Task<(IReadOnlyList<UserRow> Items, int Total)> ListAsync(UserAdminQuery query, int page, int pageSize,
        CancellationToken ct = default)
    {
        var now = DateTimeOffset.UtcNow;
        var locked = query.Statut == "verrouilles" ? await LockedIdsAsync(ct) : [];
        var q = db.Users.AsNoTracking().AsQueryable();

        if (!string.IsNullOrWhiteSpace(query.Q))
        {
            var text = query.Q.Trim().ToLower();
            q = q.Where(u => u.FirstName.ToLower().Contains(text) || u.LastName.ToLower().Contains(text)
                             || (u.FirstName + " " + u.LastName).ToLower().Contains(text)
                             || u.EmployeeNumber.ToLower().Contains(text)
                             || (u.Email != null && u.Email.ToLower().Contains(text)));
        }
        if (int.TryParse(query.Dept, out var dept)) q = q.Where(u => u.DepartmentId == dept);
        if (!string.IsNullOrEmpty(query.Role) && Roles.IsKnown(query.Role))
        {
            var roleId = db.Roles.Where(r => r.Name == query.Role).Select(r => r.Id);
            q = q.Where(u => db.UserRoles.Any(ur => ur.UserId == u.Id && roleId.Contains(ur.RoleId)));
        }
        q = query.Statut switch
        {
            "inactifs" => q.Where(u => !u.IsActive),
            "verrouilles" => q.Where(u => locked.Contains(u.Id)),
            "tous" => q,
            _ => q.Where(u => u.IsActive),
        };

        var total = await q.CountAsync(ct);
        var signIn = AuditActions.SignIn;
        var rows = await q
            .OrderBy(u => u.LastName).ThenBy(u => u.FirstName)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(u => new
            {
                u.Id, u.FirstName, u.LastName, u.EmployeeNumber, u.Email, u.IsActive, u.LockoutEnd,
                Department = u.Department != null ? u.Department.Name : null,
                JobFunction = u.JobFunction != null ? u.JobFunction.Name : null,
                LastSignIn = db.AuditLogs.Where(a => a.UserId == u.Id && a.Action == signIn).Max(a => (DateTime?)a.OccurredAt),
            })
            .ToListAsync(ct);

        var roles = await RolesOfAsync(rows.Select(r => r.Id).ToList(), ct);
        var items = rows.Select(r => new UserRow(
            r.Id, $"{r.FirstName} {r.LastName}", r.EmployeeNumber, r.Email, r.Department, r.JobFunction,
            roles.TryGetValue(r.Id, out var list) ? list : [],
            r.IsActive, r.LockoutEnd > now, r.LastSignIn)).ToList();
        return (items, total);
    }

    public async Task<UserCounts> CountsAsync(CancellationToken ct = default)
    {
        var active = await db.Users.CountAsync(u => u.IsActive, ct);
        var inactive = await db.Users.CountAsync(u => !u.IsActive, ct);
        return new UserCounts(active, inactive, (await LockedIdsAsync(ct)).Count);
    }

    /// <summary>
    /// Comptes verrouillés en ce moment. Comparaison en mémoire : SQLite ne compare pas les DateTimeOffset,
    /// et seuls les rares comptes ayant déjà été verrouillés portent une date.
    /// </summary>
    private async Task<List<string>> LockedIdsAsync(CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var candidates = await db.Users.AsNoTracking().Where(u => u.LockoutEnd != null)
            .Select(u => new { u.Id, u.LockoutEnd }).ToListAsync(ct);
        return candidates.Where(c => c.LockoutEnd > now).Select(c => c.Id).ToList();
    }

    /// <summary>Nombre de comptes actifs par rôle.</summary>
    public async Task<IReadOnlyDictionary<string, int>> RoleMembersAsync(CancellationToken ct = default)
    {
        var counts = await (from ur in db.UserRoles
                            join r in db.Roles on ur.RoleId equals r.Id
                            join u in db.Users on ur.UserId equals u.Id
                            where u.IsActive
                            group ur by r.Name into g
                            select new { Role = g.Key!, Count = g.Count() }).ToListAsync(ct);
        return counts.ToDictionary(c => c.Role, c => c.Count, StringComparer.Ordinal);
    }

    public async Task<UserFormViewModel?> GetAsync(string id, CancellationToken ct = default)
    {
        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == id, ct);
        if (user is null) return null;
        var roles = await RolesOfAsync([id], ct);
        return await BuildAsync(ToForm(user, roles.TryGetValue(id, out var r) ? r : []), user, ct);
    }

    public Task<UserFormViewModel> NewAsync(CancellationToken ct = default) => BuildAsync(new UserForm(), null, ct);

    /// <summary>Recharge l'écran avec la saisie (après une erreur de validation).</summary>
    public async Task<UserFormViewModel> RebuildAsync(string? id, UserForm form, CancellationToken ct = default)
    {
        var user = id is null ? null : await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == id, ct);
        return await BuildAsync(form, user, ct);
    }

    private async Task<UserFormViewModel> BuildAsync(UserForm form, ApplicationUser? user, CancellationToken ct)
    {
        var id = user?.Id;
        var departments = await db.Departments.AsNoTracking().OrderBy(d => d.Name)
            .Select(d => new FilterOption(d.Id.ToString(), d.Name)).ToListAsync(ct);
        var functions = await db.JobFunctions.AsNoTracking().OrderBy(f => f.Name)
            .Select(f => new FilterOption(f.Id.ToString(), f.Name)).ToListAsync(ct);
        var managers = await db.Users.AsNoTracking()
            .Where(u => u.IsActive && u.Id != id)
            .OrderBy(u => u.LastName).ThenBy(u => u.FirstName)
            .Select(u => new FilterOption(u.Id, u.FirstName + " " + u.LastName + " · " + u.EmployeeNumber))
            .ToListAsync(ct);

        if (user is null)
        {
            return new UserFormViewModel { Form = form, Departments = departments, Functions = functions, Managers = managers };
        }

        var signIn = AuditActions.SignIn;
        return new UserFormViewModel
        {
            Form = form,
            Id = user.Id,
            IsSelf = user.Id == me.Id,
            IsLocked = user.LockoutEnd > DateTimeOffset.UtcNow,
            LockoutEnd = user.LockoutEnd,
            HasPin = user.SignaturePinHash is not null,
            CreatedAt = user.CreatedAt,
            LastSignIn = await db.AuditLogs.Where(a => a.UserId == user.Id && a.Action == signIn)
                .MaxAsync(a => (DateTime?)a.OccurredAt, ct),
            PendingSteps = await db.WorkflowSteps.CountAsync(s => s.AssigneeId == user.Id && s.CompletedAt == null, ct),
            DirectReports = await db.Users.CountAsync(u => u.ManagerId == user.Id && u.IsActive, ct),
            Departments = departments,
            Functions = functions,
            Managers = managers,
            RecentActivity = await db.AuditLogs.AsNoTracking()
                .Where(a => a.UserId == user.Id || (a.EntityType == nameof(ApplicationUser) && a.EntityId == user.Id))
                .OrderByDescending(a => a.OccurredAt).Take(6).ToListAsync(ct),
        };
    }

    // ---------- Écriture ----------

    public async Task<OperationResult<(string Id, string Password)>> CreateAsync(UserForm form, CancellationToken ct = default)
    {
        var roles = NormalizeRoles(form.Roles);
        var error = await CheckAsync(null, form, ct);
        if (error is not null) return OperationResult<(string, string)>.Fail(error);

        var user = new ApplicationUser
        {
            EmployeeNumber = form.EmployeeNumber.Trim().ToUpperInvariant(),
            FirstName = form.FirstName.Trim(),
            LastName = form.LastName.Trim(),
            Email = form.Email.Trim(),
            EmailConfirmed = true,
            PhoneNumber = Clean(form.PhoneNumber),
            DepartmentId = form.DepartmentId,
            JobFunctionId = form.JobFunctionId,
            ManagerId = Clean(form.ManagerId),
            IsActive = form.IsActive,
        };
        user.UserName = user.EmployeeNumber;

        var password = GeneratePassword();
        var created = await users.CreateAsync(user, password);
        if (!created.Succeeded) return OperationResult<(string, string)>.Fail(Describe(created));
        var added = await users.AddToRolesAsync(user, roles);
        if (!added.Succeeded) return OperationResult<(string, string)>.Fail(Describe(added));

        await audit.LogAsync(AuditActions.RightsChanged,
            $"Création du compte {user.FullName} ({user.EmployeeNumber}) · rôles : {string.Join(", ", roles.Select(Roles.Label))}",
            nameof(ApplicationUser), user.Id, new { created = true, roles }, ct);
        return OperationResult<(string, string)>.Success((user.Id, password));
    }

    public async Task<OperationResult<ApplicationUser>> UpdateAsync(string id, UserForm form, CancellationToken ct = default)
    {
        var user = await users.FindByIdAsync(id);
        if (user is null) return OperationResult<ApplicationUser>.Fail("Compte introuvable.");

        var roles = NormalizeRoles(form.Roles);
        var current = (await users.GetRolesAsync(user)).ToList();
        var error = await CheckAsync(user, form, ct)
                    ?? await CheckSuperAdminAsync(user, roles.Contains(Roles.SuperAdmin), form.IsActive, ct);
        if (error is not null) return OperationResult<ApplicationUser>.Fail(error);

        var changes = new List<string>();
        void Track(string label, object? before, object? after)
        {
            if (!Equals(before, after)) changes.Add(label);
        }

        var number = form.EmployeeNumber.Trim().ToUpperInvariant();
        Track("matricule", user.EmployeeNumber, number);
        Track("prénom", user.FirstName, form.FirstName.Trim());
        Track("nom", user.LastName, form.LastName.Trim());
        Track("e-mail", user.Email, form.Email.Trim());
        Track("téléphone", user.PhoneNumber, Clean(form.PhoneNumber));
        Track("département", user.DepartmentId, form.DepartmentId);
        Track("fonction", user.JobFunctionId, form.JobFunctionId);
        Track("supérieur hiérarchique", user.ManagerId, Clean(form.ManagerId));

        var deactivated = user.IsActive && !form.IsActive;
        Track(form.IsActive ? "réactivation" : "désactivation", user.IsActive, form.IsActive);

        // Le matricule sert d'identifiant de connexion : le nom d'utilisateur Identity le suit
        // (sauf pour un compte d'amorçage connecté par e-mail).
        if (user.EmployeeNumber != number && user.UserName == user.EmployeeNumber) user.UserName = number;
        user.EmployeeNumber = number;
        user.FirstName = form.FirstName.Trim();
        user.LastName = form.LastName.Trim();
        user.Email = form.Email.Trim();
        user.PhoneNumber = Clean(form.PhoneNumber);
        user.DepartmentId = form.DepartmentId;
        user.JobFunctionId = form.JobFunctionId;
        user.ManagerId = Clean(form.ManagerId);
        user.IsActive = form.IsActive;

        var updated = await users.UpdateAsync(user);
        if (!updated.Succeeded) return OperationResult<ApplicationUser>.Fail(Describe(updated));

        var added = roles.Except(current).ToList();
        var removed = current.Where(Roles.IsKnown).Except(roles).ToList();
        if (added.Count > 0)
        {
            var r = await users.AddToRolesAsync(user, added);
            if (!r.Succeeded) return OperationResult<ApplicationUser>.Fail(Describe(r));
        }
        if (removed.Count > 0)
        {
            var r = await users.RemoveFromRolesAsync(user, removed);
            if (!r.Succeeded) return OperationResult<ApplicationUser>.Fail(Describe(r));
        }

        // Désactivation : le changement d'empreinte de sécurité ferme ses sessions ouvertes.
        if (deactivated) await users.UpdateSecurityStampAsync(user);

        if (changes.Count > 0 || added.Count > 0 || removed.Count > 0)
        {
            var parts = new List<string>();
            if (added.Count > 0) parts.Add("+ " + string.Join(", ", added.Select(Roles.Label)));
            if (removed.Count > 0) parts.Add("− " + string.Join(", ", removed.Select(Roles.Label)));
            if (changes.Count > 0) parts.Add(string.Join(", ", changes));
            await audit.LogAsync(AuditActions.RightsChanged,
                $"Compte {user.FullName} ({user.EmployeeNumber}) · {string.Join(" · ", parts)}",
                nameof(ApplicationUser), user.Id, new { added, removed, changes }, ct);
        }
        return OperationResult<ApplicationUser>.Success(user);
    }

    public async Task<OperationResult<ApplicationUser>> UnlockAsync(string id, CancellationToken ct = default)
    {
        var user = await users.FindByIdAsync(id);
        if (user is null) return OperationResult<ApplicationUser>.Fail("Compte introuvable.");
        await users.SetLockoutEndDateAsync(user, null);
        await users.ResetAccessFailedCountAsync(user);
        await audit.LogAsync(AuditActions.RightsChanged, $"Déverrouillage du compte {user.FullName} ({user.EmployeeNumber})",
            nameof(ApplicationUser), user.Id, ct: ct);
        return OperationResult<ApplicationUser>.Success(user);
    }

    /// <summary>Remplace le mot de passe par un mot de passe provisoire et ferme les sessions ouvertes.</summary>
    public async Task<OperationResult<string>> ResetPasswordAsync(string id, CancellationToken ct = default)
    {
        var user = await users.FindByIdAsync(id);
        if (user is null) return OperationResult<string>.Fail("Compte introuvable.");
        if (user.Id == me.Id) return OperationResult<string>.Fail("Changez votre propre mot de passe depuis votre profil.");

        var password = GeneratePassword();
        var token = await users.GeneratePasswordResetTokenAsync(user);
        var result = await users.ResetPasswordAsync(user, token, password);
        if (!result.Succeeded) return OperationResult<string>.Fail(Describe(result));
        await users.SetLockoutEndDateAsync(user, null);
        await users.ResetAccessFailedCountAsync(user);

        await audit.LogAsync(AuditActions.RightsChanged,
            $"Réinitialisation du mot de passe de {user.FullName} ({user.EmployeeNumber})",
            nameof(ApplicationUser), user.Id, ct: ct);
        return OperationResult<string>.Success(password);
    }

    // ---------- Règles ----------

    private async Task<string?> CheckAsync(ApplicationUser? user, UserForm form, CancellationToken ct)
    {
        var id = user?.Id;
        var number = form.EmployeeNumber.Trim().ToUpperInvariant();
        if (await db.Users.AnyAsync(u => u.Id != id && u.EmployeeNumber == number, ct))
            return $"Le matricule {number} est déjà attribué.";

        var email = form.Email.Trim().ToUpperInvariant();
        if (await db.Users.AnyAsync(u => u.Id != id && u.NormalizedEmail == email, ct))
            return "Cette adresse e-mail est déjà utilisée par un autre compte.";

        if (form.DepartmentId is { } dept && !await db.Departments.AnyAsync(d => d.Id == dept, ct))
            return "Département inconnu.";
        if (form.JobFunctionId is { } fn && !await db.JobFunctions.AnyAsync(f => f.Id == fn, ct))
            return "Fonction inconnue.";

        if (Clean(form.ManagerId) is { } managerId)
        {
            if (managerId == id) return "Une personne ne peut pas être son propre supérieur hiérarchique.";
            if (!await db.Users.AnyAsync(u => u.Id == managerId && u.IsActive, ct))
                return "Le supérieur hiérarchique choisi n'existe pas ou n'est plus actif.";
            if (id is not null)
            {
                var chain = await db.Users.AsNoTracking().Select(u => new { u.Id, u.ManagerId }).ToDictionaryAsync(u => u.Id, u => u.ManagerId, ct);
                if (WouldCreateCycle(id, managerId, chain))
                    return "Ce choix crée une boucle hiérarchique : la personne choisie dépend déjà de ce compte.";
            }
        }

        if (user is not null && user.Id == me.Id)
        {
            if (!form.IsActive) return "Vous ne pouvez pas désactiver votre propre compte.";
            if (me.Is(Roles.SuperAdmin) && !form.Roles.Contains(Roles.SuperAdmin))
                return "Vous ne pouvez pas retirer votre propre rôle Super-admin : demandez-le à un autre administrateur.";
        }
        return null;
    }

    /// <summary>Il reste toujours au moins un Super-admin actif.</summary>
    private async Task<string?> CheckSuperAdminAsync(ApplicationUser user, bool keepsRole, bool staysActive, CancellationToken ct)
    {
        if (keepsRole && staysActive) return null;
        if (!user.IsActive || !await users.IsInRoleAsync(user, Roles.SuperAdmin)) return null;

        var others = (await users.GetUsersInRoleAsync(Roles.SuperAdmin)).Count(u => u.Id != user.Id && u.IsActive);
        return others == 0 ? "C'est le dernier Super-admin actif : nommez-en un autre avant de modifier ce compte." : null;
    }

    /// <summary>Vrai si rattacher <paramref name="userId"/> à <paramref name="managerId"/> crée une boucle.</summary>
    public static bool WouldCreateCycle(string userId, string managerId, IReadOnlyDictionary<string, string?> managers)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (string? current = managerId; current is not null; managers.TryGetValue(current, out current))
        {
            if (current == userId) return true;
            if (!seen.Add(current)) return false; // boucle préexistante qui n'implique pas ce compte
        }
        return false;
    }

    /// <summary>Rôles connus uniquement, « Employé » toujours présent (rôle de base de tout le personnel).</summary>
    public static List<string> NormalizeRoles(IEnumerable<string>? roles) =>
        Roles.All.Where(r => r == Roles.Employee || (roles ?? []).Contains(r, StringComparer.Ordinal)).ToList();

    /// <summary>Mot de passe provisoire conforme à la politique (14 caractères, 4 familles).</summary>
    public static string GeneratePassword()
    {
        const string upper = "ABCDEFGHJKLMNPQRSTUVWXYZ";
        const string lower = "abcdefghijkmnopqrstuvwxyz";
        const string digits = "23456789";
        const string special = "!@#$%*?-";
        const string all = upper + lower + digits + special;

        var chars = new List<char>
        {
            upper[RandomNumberGenerator.GetInt32(upper.Length)],
            lower[RandomNumberGenerator.GetInt32(lower.Length)],
            digits[RandomNumberGenerator.GetInt32(digits.Length)],
            special[RandomNumberGenerator.GetInt32(special.Length)],
        };
        while (chars.Count < 14) chars.Add(all[RandomNumberGenerator.GetInt32(all.Length)]);
        return new string(chars.OrderBy(_ => RandomNumberGenerator.GetInt32(int.MaxValue)).ToArray());
    }

    private async Task<Dictionary<string, List<string>>> RolesOfAsync(List<string> ids, CancellationToken ct)
    {
        var pairs = await (from ur in db.UserRoles
                           join r in db.Roles on ur.RoleId equals r.Id
                           where ids.Contains(ur.UserId)
                           select new { ur.UserId, Role = r.Name! }).ToListAsync(ct);
        return pairs.GroupBy(p => p.UserId)
            .ToDictionary(g => g.Key, g => Roles.All.Where(r => g.Any(p => p.Role == r)).ToList());
    }

    private static UserForm ToForm(ApplicationUser user, List<string> roles) => new()
    {
        EmployeeNumber = user.EmployeeNumber,
        FirstName = user.FirstName,
        LastName = user.LastName,
        Email = user.Email ?? string.Empty,
        PhoneNumber = user.PhoneNumber,
        DepartmentId = user.DepartmentId,
        JobFunctionId = user.JobFunctionId,
        ManagerId = user.ManagerId,
        Roles = roles,
        IsActive = user.IsActive,
    };

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string Describe(IdentityResult result) =>
        string.Join(" ", result.Errors.Select(e => e.Code switch
        {
            "DuplicateEmail" => "Cette adresse e-mail est déjà utilisée.",
            "DuplicateUserName" => "Cet identifiant de connexion est déjà utilisé.",
            "InvalidEmail" => "Adresse e-mail invalide.",
            _ => e.Description,
        }));
}
