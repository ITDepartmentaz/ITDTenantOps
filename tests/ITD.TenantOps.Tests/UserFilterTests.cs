using ITD.TenantOps.Core.Config;
using ITD.TenantOps.Core.Entra;
using ITD.TenantOps.Core.Graph;

namespace ITD.TenantOps.Tests;

public class UserFilterTests
{
    private static readonly Guid E3 = Guid.Parse("6fd2c87f-b296-42f0-b197-1e91e994b900");
    private static readonly Guid Free = Guid.Parse("a403ebcc-fae0-4ca2-8c8c-7a907fd6c235");

    private static TenantData Tenant() => new()
    {
        Tenant = new TenantConfig { TenantId = "t1", Name = "Contoso" },
        Skus =
        [
            new SkuInfo { SkuId = E3, Part = "ENTERPRISEPACK", Name = "Office 365 E3", Paid = true },
            new SkuInfo { SkuId = Free, Part = "POWER_BI_STANDARD", Name = "Power BI (free)", Paid = false },
        ],
        SkuParts = new() { [E3] = "ENTERPRISEPACK", [Free] = "POWER_BI_STANDARD" },
        Users =
        [
            new GraphUser { Id = "1", DisplayName = "Anna", UserPrincipalName = "anna@contoso.com", UserType = "Member", AccountEnabled = true, AssignedLicenses = [new() { SkuId = E3 }], Department = "Finance" },
            new GraphUser { Id = "2", DisplayName = "Boris", UserPrincipalName = "boris@contoso.com", UserType = "Member", AccountEnabled = false, AssignedLicenses = [new() { SkuId = Free }] },
            new GraphUser { Id = "3", DisplayName = "Guest", UserPrincipalName = "g_fabrikam.com#EXT#@contoso.onmicrosoft.com", UserType = "Guest", AccountEnabled = true },
        ],
    };

    private static List<string> Ids(UserFilter f) => UserFilter.Apply([Tenant()], f).Select(x => x.User.Id).ToList();

    [Fact]
    public void Type_and_sign_in()
    {
        Assert.Equal(["3"], Ids(new UserFilter { Type = UserTypeFilter.Guests }));
        Assert.Equal(["1", "2"], Ids(new UserFilter { Type = UserTypeFilter.Members }));
        Assert.Equal(["2"], Ids(new UserFilter { SignIn = SignInFilter.Blocked }));
    }

    [Fact]
    public void Licenses()
    {
        Assert.Equal(["3"], Ids(new UserFilter { License = LicenseFilterKind.None }));
        Assert.Equal(["1"], Ids(new UserFilter { License = LicenseFilterKind.AnyPaid }));
        Assert.Equal(["2"], Ids(new UserFilter { License = LicenseFilterKind.FreeOnly }));
    }

    [Fact]
    public void Domain_department_and_query()
    {
        Assert.Equal(["3"], Ids(new UserFilter { Domain = "fabrikam.com" }));
        Assert.Equal(["1"], Ids(new UserFilter { Department = "Finance" }));
        Assert.Equal(["2", "3"], Ids(new UserFilter { Department = "" }));
        Assert.Equal(["2"], Ids(new UserFilter { Query = "bor" }));
        Assert.Empty(Ids(new UserFilter { TenantId = "other" }));
    }
}
