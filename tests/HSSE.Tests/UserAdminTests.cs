using HSSE.Domain;
using HSSE.Services.Admin;

namespace HSSE.Tests;

public sealed class UserAdminTests
{
    [Fact]
    public void Employee_role_is_always_kept_and_unknown_roles_are_dropped()
    {
        var roles = UserAdminService.NormalizeRoles(["Approver", "Hacker", "Approver"]);
        Assert.Equal([Roles.Approver, Roles.Employee], roles);
        Assert.Equal([Roles.Employee], UserAdminService.NormalizeRoles(null));
    }

    [Fact]
    public void Manager_cycles_are_detected()
    {
        // awa → fatou → ibrahima
        var managers = new Dictionary<string, string?> { ["awa"] = "fatou", ["fatou"] = "ibrahima", ["ibrahima"] = null };
        Assert.True(UserAdminService.WouldCreateCycle("ibrahima", "awa", managers));
        Assert.True(UserAdminService.WouldCreateCycle("fatou", "awa", managers));
        Assert.False(UserAdminService.WouldCreateCycle("awa", "ibrahima", managers));
        Assert.False(UserAdminService.WouldCreateCycle("moussa", "awa", managers));
    }

    [Fact]
    public void Existing_unrelated_loop_does_not_hang()
    {
        var managers = new Dictionary<string, string?> { ["a"] = "b", ["b"] = "a" };
        Assert.False(UserAdminService.WouldCreateCycle("c", "a", managers));
    }

    [Fact]
    public void Temporary_password_meets_the_policy()
    {
        for (var i = 0; i < 50; i++)
        {
            var password = UserAdminService.GeneratePassword();
            Assert.Equal(14, password.Length);
            Assert.Contains(password, char.IsUpper);
            Assert.Contains(password, char.IsLower);
            Assert.Contains(password, char.IsDigit);
            Assert.Contains(password, c => !char.IsLetterOrDigit(c));
        }
    }

    [Fact]
    public void Every_capability_uses_known_roles_and_super_admin_has_them_all()
    {
        foreach (var capability in Roles.Capabilities)
        {
            Assert.All(capability.Roles, r => Assert.True(Roles.IsKnown(r), r));
            Assert.Contains(Roles.SuperAdmin, capability.Roles);
        }
        Assert.All(Roles.All, r => Assert.False(string.IsNullOrEmpty(Roles.Description(r))));
    }
}
