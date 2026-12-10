using ITD.TenantOps.Core.Config;
using ITD.TenantOps.Core.SharePoint;

namespace ITD.TenantOps.Tests;

public class AccessPlannerTests
{
    private static FolderInfo Managed(string path, string key, int id) => new()
    {
        ItemId = id, Path = path, Unique = true, Key = key,
        Groups = AccessLevels.All.ToDictionary(l => l, l => new FolderGroup { Id = $"{key}-{l}", Name = $"SP-Site-{key}-{l}" }),
    };

    private static AccessPlanner Planner()
    {
        var p = new AccessPlanner(new SharePointConfig { SiteUrl = "https://contoso.sharepoint.com/sites/x", FolderGroupPrefix = "SP-Site" });
        foreach (var f in new[]
                 {
                     Managed("Finance", "Finance", 1),
                     new FolderInfo { ItemId = 2, Path = "Finance/2024" },
                     Managed("Finance/2024/Audit", "Audit", 3),
                     new FolderInfo { ItemId = 4, Path = "Public" },
                     new FolderInfo { ItemId = 5, Path = "Custom", Unique = true },
                     new FolderInfo { ItemId = 6, Path = "HR/Reports" },
                     new FolderInfo { ItemId = 7, Path = "Sales/Reports" },
                 })
            p.Folders[f.Path] = f;
        return p;
    }

    [Fact]
    public void Group_names_and_regex()
    {
        var p = Planner();
        Assert.Equal("SP-Site-Audit-NoDelete", p.GroupName("Audit", AccessLevel.NoDelete));
        Assert.True(p.IsFolderGroupName("SP-Site-Audit-Read"));
        Assert.True(p.IsFolderGroupName("sp-site-Multi-Part-Key-Contribute"));
        Assert.False(p.IsFolderGroupName("SP-Site-PartnerA"));
        Assert.False(p.IsFolderGroupName("Other-Audit-Read"));
    }

    [Fact]
    public void States()
    {
        var p = Planner();
        Assert.Equal(FolderState.Managed, p.State(p.Folders["Finance"]));
        Assert.Equal(FolderState.Inherits, p.State(p.Folders["Finance/2024"]));
        Assert.Equal(FolderState.Open, p.State(p.Folders["Public"]));
        Assert.Equal(FolderState.Custom, p.State(p.Folders["Custom"]));
        Assert.Equal("Finance", p.Governing("Finance/2024")!.Path);
        Assert.Equal(["Finance"], p.ManagedAncestors("Finance/2024/Audit").Select(f => f.Path));
    }

    [Fact]
    public void Keys()
    {
        Assert.Equal("Q1Report", AccessPlanner.SuggestedKey("Finance/Q1 Report"));
        Assert.True(AccessPlanner.IsValidKey("Audit2024"));
        Assert.False(AccessPlanner.IsValidKey("Audit-2024"));
        Assert.True(AccessPlanner.IsValidPrefix("SP-Site"));
        Assert.False(AccessPlanner.IsValidPrefix("-bad"));
    }

    [Fact]
    public void BatchKeys_resolve_duplicates_with_parent_names()
    {
        var keys = Planner().BatchKeys(["HR/Reports", "Sales/Reports", "Public", "Finance/2024"]);
        Assert.Equal("HRReports", keys["HR/Reports"]);
        Assert.Equal("SalesReports", keys["Sales/Reports"]);
        Assert.Equal("Public", keys["Public"]);
        Assert.Equal("2024", keys["Finance/2024"]);
    }

    [Fact]
    public void BatchKeys_avoid_existing_keys()
    {
        var p = Planner();
        p.Folders["Other/Audit"] = new FolderInfo { ItemId = 9, Path = "Other/Audit" };
        Assert.Equal("OtherAudit", p.BatchKeys(["Other/Audit"])["Other/Audit"]);
    }

    [Fact]
    public void GrantPlan_internal_user_adds_level_parent_read_and_visitor()
    {
        var p = Planner();
        var user = new PlanUser { Id = "u1", Upn = "anna@contoso.com", Internal = true };
        var steps = p.MultiGrantPlan(user, ["Finance/2024/Audit"], AccessLevel.NoDelete, null, [], new Dictionary<string, string>(), () => false);
        var adds = steps.Where(s => s.Op == PlanOp.AddGroup).Select(s => s.GroupId).ToList();
        Assert.Equal(["Audit-NoDelete", "Finance-Read"], adds);
        Assert.Contains(steps, s => s.Op == PlanOp.AddVisitor);
    }

    [Fact]
    public void GrantPlan_change_level_removes_old_group_and_skips_parent_when_already_member()
    {
        var p = Planner();
        var user = new PlanUser { Id = "u1", Internal = true };
        HashSet<string> mine = ["Audit-Read", "Finance-Contribute"];
        var steps = p.MultiGrantPlan(user, ["Finance/2024/Audit"], AccessLevel.Contribute, null, mine, new Dictionary<string, string>(), () => true);
        Assert.Contains(steps, s => s.Op == PlanOp.RemoveGroup && s.GroupId == "Audit-Read");
        Assert.Contains(steps, s => s.Op == PlanOp.AddGroup && s.GroupId == "Audit-Contribute");
        Assert.DoesNotContain(steps, s => s.GroupId == "Finance-Read");
        Assert.DoesNotContain(steps, s => s.Op == PlanOp.AddVisitor);
    }

    [Fact]
    public void GrantPlan_guest_gets_company_group_once_for_many_folders()
    {
        var p = Planner();
        var user = new PlanUser { Id = "g1", Internal = false };
        var companies = new Dictionary<string, string> { ["SP-Site-PartnerA"] = "cg1" };
        var steps = p.MultiGrantPlan(user, ["Finance", "Finance/2024/Audit"], AccessLevel.Read, "cg1", [], companies, () => false);
        Assert.Single(steps, s => s.GroupId == "cg1");
        Assert.Contains(steps, s => s.GroupId == "Finance-Read");
        Assert.Contains(steps, s => s.GroupId == "Audit-Read");
    }

    [Fact]
    public void GrantPlan_guest_without_company_warns()
    {
        var p = Planner();
        var steps = p.MultiGrantPlan(new PlanUser { Id = "g1" }, ["Finance"], AccessLevel.Read, null, [], new Dictionary<string, string>(), () => false);
        Assert.Contains(steps, s => s.IsWarning);
    }

    [Fact]
    public void RevokePlan_and_managed_subfolders()
    {
        var p = Planner();
        var steps = AccessPlanner.RevokePlan("u1", p.Folders["Finance"], ["Finance-Read", "Audit-Read"]);
        Assert.Equal(["Finance-Read"], steps.Select(s => s.GroupId));
        Assert.Equal(["Finance/2024/Audit"], p.ManagedSubfolders("Finance"));
    }
}
