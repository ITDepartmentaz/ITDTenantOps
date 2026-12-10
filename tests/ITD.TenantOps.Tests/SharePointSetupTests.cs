using ITD.TenantOps.Core.SharePoint;

namespace ITD.TenantOps.Tests;

public class SharePointSetupTests
{
    private static SpList Lib(string title, string root) => new() { Id = Guid.NewGuid(), Title = title, RootFolder = new SpFolder { ServerRelativeUrl = root } };

    [Fact]
    public void Default_library_is_found_by_root_folder_among_several()
    {
        var libs = new[]
        {
            Lib("Form Templates", "/sites/x/FormServerTemplates"),
            Lib("Documents", "/sites/x/Shared Documents"),
            Lib("Site Assets", "/sites/x/SiteAssets"),
        };
        Assert.Same(libs[1], AccessPlanner.DefaultLibrary(libs));
    }

    [Fact]
    public void Default_library_is_found_by_root_folder_when_the_title_is_localized_or_renamed()
    {
        var libs = new[] { Lib("Archive", "/sites/x/Archive"), Lib("Company files", "/sites/x/Shared Documents/") };
        Assert.Same(libs[1], AccessPlanner.DefaultLibrary(libs));
    }

    [Fact]
    public void Default_library_falls_back_to_the_title_then_to_a_single_library()
    {
        var byTitle = new[] { Lib("Archive", "/sites/x/Archive"), Lib("Documents", "/sites/x/Docs") };
        Assert.Same(byTitle[1], AccessPlanner.DefaultLibrary(byTitle));

        var single = new[] { Lib("Projects", "/sites/x/Projects") };
        Assert.Same(single[0], AccessPlanner.DefaultLibrary(single));

        Assert.Null(AccessPlanner.DefaultLibrary([Lib("A", "/sites/x/A"), Lib("B", "/sites/x/B")]));
    }

    [Theory]
    [InlineData("https://contoso.sharepoint.com/sites/Finance", "SP-Finance")]
    [InlineData("https://contoso.sharepoint.com/teams/Project%20X/", "SP-ProjectX")]
    [InlineData("https://contoso.sharepoint.com/", null)]
    [InlineData("https://contoso.sharepoint.com/sites/%D0%9E%D1%82%D0%B4%D0%B5%D0%BB", null)]
    [InlineData("not a url", null)]
    public void Prefix_is_suggested_from_the_site_name(string url, string? expected) =>
        Assert.Equal(expected, AccessPlanner.SuggestPrefix(url));
}
