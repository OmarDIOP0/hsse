using System.Security.Claims;
using HSSE.Data;
using HSSE.Domain;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace HSSE.Services.Auth;

/// <summary>Claims affichés dans le layout (nom, département, thème) sans requête à chaque page.</summary>
public static class AppClaims
{
    public const string FirstName = "df:first_name";
    public const string FullName = "df:full_name";
    public const string Department = "df:department";
    public const string DepartmentCode = "df:department_code";
    public const string DepartmentId = "df:department_id";
    public const string Theme = "df:theme";

    public static string Get(this ClaimsPrincipal user, string type) => user.FindFirstValue(type) ?? string.Empty;

    public static string Initials(string fullName)
    {
        var parts = fullName.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length switch
        {
            0 => "?",
            1 => parts[0][..1].ToUpperInvariant(),
            _ => string.Concat(parts[0][..1], parts[^1][..1]).ToUpperInvariant(),
        };
    }
}

public sealed class AppClaimsPrincipalFactory(
    UserManager<ApplicationUser> users,
    RoleManager<IdentityRole> roles,
    IOptions<IdentityOptions> options,
    AppDbContext db) : UserClaimsPrincipalFactory<ApplicationUser, IdentityRole>(users, roles, options)
{
    protected override async Task<ClaimsIdentity> GenerateClaimsAsync(ApplicationUser user)
    {
        var identity = await base.GenerateClaimsAsync(user);
        identity.AddClaim(new Claim(AppClaims.FirstName, user.FirstName));
        identity.AddClaim(new Claim(AppClaims.FullName, user.FullName));
        identity.AddClaim(new Claim(AppClaims.Theme, user.ThemePreference));

        if (user.DepartmentId is { } departmentId)
        {
            var department = await db.Departments.AsNoTracking()
                .Where(d => d.Id == departmentId)
                .Select(d => new { d.Name, d.Code })
                .FirstOrDefaultAsync();
            if (department is not null)
            {
                identity.AddClaim(new Claim(AppClaims.Department, department.Name));
                identity.AddClaim(new Claim(AppClaims.DepartmentCode, department.Code));
                identity.AddClaim(new Claim(AppClaims.DepartmentId,
                    departmentId.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            }
        }

        return identity;
    }
}
