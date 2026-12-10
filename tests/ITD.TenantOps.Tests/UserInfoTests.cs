using ITD.TenantOps.Core.Entra;
using ITD.TenantOps.Core.Graph;

namespace ITD.TenantOps.Tests;

public class UserInfoTests
{
    [Theory]
    [InlineData(null, "anna_fabrikam.com#EXT#@contoso.onmicrosoft.com", "anna@fabrikam.com")]
    [InlineData(null, "j_smith_fabrikam.com#EXT#@contoso.onmicrosoft.com", "j_smith@fabrikam.com")]
    [InlineData("real@fabrikam.com", "x_y.com#EXT#@contoso.onmicrosoft.com", "real@fabrikam.com")]
    [InlineData(null, "user@contoso.com", "user@contoso.com")]
    public void Email_decodes_guest_upn(string? mail, string upn, string expected) =>
        Assert.Equal(expected, UserInfo.Email(mail, upn));

    [Fact]
    public void Domain_is_lower_case_home_domain() =>
        Assert.Equal("fabrikam.com", UserInfo.Domain(null, "Anna_Fabrikam.COM#EXT#@contoso.onmicrosoft.com"));

    [Theory]
    [InlineData("user@contoso.com", true)]
    [InlineData("USER@Contoso.com", true)]
    [InlineData("user@fabrikam.com", false)]
    [InlineData("user_contoso.com#EXT#@fabrikam.onmicrosoft.com", false)]
    [InlineData(null, false)]
    public void IsInternal(string? upn, bool expected) =>
        Assert.Equal(expected, UserInfo.IsInternal(upn, ["contoso.com"]));

    [Fact]
    public void GuestUpnFor_matches_b2b_format() =>
        Assert.Equal("anna_fabrikam.com#EXT#@contoso.onmicrosoft.com", UserInfo.GuestUpnFor(" Anna@Fabrikam.com ", "contoso.onmicrosoft.com"));

    [Fact]
    public void IsSelf_by_object_id_upn_mail_and_guest_form()
    {
        const string op = "admin@contoso.com";
        Assert.True(UserInfo.IsSelf(new GraphUser { Id = "1" }, "1", null));
        Assert.True(UserInfo.IsSelf(new GraphUser { Id = "2", UserPrincipalName = "Admin@Contoso.com" }, "1", op));
        Assert.True(UserInfo.IsSelf(new GraphUser { Id = "3", Mail = "admin@contoso.com" }, null, op));
        Assert.True(UserInfo.IsSelf(new GraphUser { Id = "4", UserPrincipalName = "admin_contoso.com#EXT#@fabrikam.onmicrosoft.com" }, null, op));
        Assert.False(UserInfo.IsSelf(new GraphUser { Id = "5", UserPrincipalName = "other@contoso.com" }, "1", op));
        Assert.False(UserInfo.IsSelf(new GraphUser { Id = "6", UserPrincipalName = "xadmin_contoso.com#EXT#@fabrikam.onmicrosoft.com" }, null, op));
    }

    [Theory]
    [InlineData("Anna Petrova", "AP")]
    [InlineData("anna", "AN")]
    [InlineData("anna.petrova", "AP")]
    [InlineData("", "?")]
    [InlineData(null, "?")]
    public void Initials(string? name, string expected) => Assert.Equal(expected, UserInfo.Initials(name));

    [Theory]
    [InlineData("Anna", "Petrova", "a.petrova")]
    [InlineData("Анна", "Petrova", "petrova")]
    [InlineData("", "Smith", "smith")]
    public void SuggestLogin(string first, string last, string expected) => Assert.Equal(expected, UserInfo.SuggestLogin(first, last));

    [Fact]
    public void MailNickname_keeps_latin_and_digits()
    {
        Assert.Equal("Finance2024", UserInfo.MailNickname("Finance 2024 - Отдел"));
        Assert.StartsWith("group", UserInfo.MailNickname("Отдел"));
    }

    [Fact]
    public void Group_kind()
    {
        Assert.Equal(GroupKind.Microsoft365, UserInfo.Kind(new GraphGroup { GroupTypes = ["Unified"], MailEnabled = true, SecurityEnabled = false }));
        Assert.Equal(GroupKind.Security, UserInfo.Kind(new GraphGroup { MailEnabled = false, SecurityEnabled = true }));
        Assert.Equal(GroupKind.MailSecurity, UserInfo.Kind(new GraphGroup { MailEnabled = true, SecurityEnabled = true }));
        Assert.Equal(GroupKind.Distribution, UserInfo.Kind(new GraphGroup { MailEnabled = true, SecurityEnabled = false }));
    }
}
