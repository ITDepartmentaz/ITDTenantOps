using ITD.TenantOps.Core.Export;
using ITD.TenantOps.Core.Graph;
using ITD.TenantOps.Core.Localization;

namespace ITD.TenantOps.Core.Entra;

public enum UserTypeFilter { Any, Members, Guests }
public enum SignInFilter { Any, Allowed, Blocked }
public enum LicenseFilterKind { Any, None, AnyPaid, FreeOnly, Specific }

/// <summary>User list filters of the Users page.</summary>
public sealed class UserFilter
{
    public string? TenantId { get; set; }
    public string Query { get; set; } = "";
    public UserTypeFilter Type { get; set; }
    public SignInFilter SignIn { get; set; }
    public LicenseFilterKind License { get; set; }
    /// <summary>License display name when <see cref="License"/> is Specific.</summary>
    public string? LicenseName { get; set; }
    /// <summary>Mail domain, or null for any.</summary>
    public string? Domain { get; set; }
    /// <summary>Department; "" means "not set"; null means any.</summary>
    public string? Department { get; set; }

    public bool Matches(TenantData t, GraphUser u)
    {
        if (TenantId is not null && t.TenantId != TenantId) return false;
        if (Type == UserTypeFilter.Members && u.IsGuest) return false;
        if (Type == UserTypeFilter.Guests && !u.IsGuest) return false;
        if (SignIn == SignInFilter.Allowed && !u.Enabled) return false;
        if (SignIn == SignInFilter.Blocked && u.Enabled) return false;
        if (License != LicenseFilterKind.Any)
        {
            var ids = u.SkuIds.ToList();
            var paid = ids.Count(t.IsPaid);
            var ok = License switch
            {
                LicenseFilterKind.None => ids.Count == 0,
                LicenseFilterKind.AnyPaid => paid > 0,
                LicenseFilterKind.FreeOnly => ids.Count > 0 && paid == 0,
                _ => t.LicenseNames(u).Contains(LicenseName),
            };
            if (!ok) return false;
        }
        if (Domain is not null && UserInfo.Domain(u) != Domain) return false;
        if (Department is not null)
        {
            if (Department.Length == 0 ? !string.IsNullOrEmpty(u.Department) : u.Department != Department) return false;
        }
        var q = Query.Trim();
        if (q.Length > 0)
        {
            var hay = $"{u.DisplayName} {u.UserPrincipalName} {u.Mail} {u.JobTitle}";
            if (!hay.Contains(q, StringComparison.CurrentCultureIgnoreCase)) return false;
        }
        return true;
    }

    public static IEnumerable<(TenantData Tenant, GraphUser User)> Apply(IEnumerable<TenantData> tenants, UserFilter f) =>
        from t in tenants
        from u in t.Users
        where f.Matches(t, u)
        orderby t.Name, u.DisplayName
        select (t, u);

    /// <summary>Distinct licenses, domains and departments for the filter drop-downs.</summary>
    public static (List<string> Licenses, List<string> Domains, List<string> Departments) Values(IEnumerable<TenantData> tenants, string? tenantId)
    {
        var lic = new SortedSet<string>(StringComparer.CurrentCultureIgnoreCase);
        var dom = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var dep = new SortedSet<string>(StringComparer.CurrentCultureIgnoreCase);
        foreach (var t in tenants.Where(t => tenantId is null || t.TenantId == tenantId))
        {
            foreach (var u in t.Users)
            {
                foreach (var n in t.LicenseNames(u)) lic.Add(n);
                dom.Add(UserInfo.Domain(u));
                if (!string.IsNullOrEmpty(u.Department)) dep.Add(u.Department);
            }
        }
        return (lic.ToList(), dom.ToList(), dep.ToList());
    }
}

/// <summary>CSV export of the filtered user list: one file, or one file per mail domain.</summary>
public static class UserExport
{
    private static readonly string[] HeaderKeys =
        ["Col_Tenant", "Col_Name", "Col_Upn", "Col_Mail", "Col_Domain", "Col_Type", "Col_SignIn", "Col_Licenses", "Col_JobTitle", "Col_Department", "Col_Created"];

    private static IReadOnlyList<string?> Row(TenantData t, GraphUser u) =>
    [
        t.Name, u.DisplayName, u.UserPrincipalName, u.Mail, UserInfo.Domain(u), UserInfo.TypeText(u),
        UserInfo.StateText(u), t.LicensesText(u), u.JobTitle, u.Department, u.CreatedDateTime?.ToString("yyyy-MM-dd"),
    ];

    public static void ToFile(IEnumerable<(TenantData Tenant, GraphUser User)> rows, string path) =>
        CsvWriter.Write(path, HeaderKeys.Select(Loc.T).ToList(), rows.Select(r => Row(r.Tenant, r.User)));

    /// <summary>Returns "domain: count" lines for the written files.</summary>
    public static List<string> ByDomain(IEnumerable<(TenantData Tenant, GraphUser User)> rows, string folder)
    {
        var stamp = DateTime.Now.ToString("yyyy-MM-dd");
        var result = new List<string>();
        foreach (var g in rows.GroupBy(r => UserInfo.Domain(r.User)).OrderBy(g => g.Key))
        {
            var list = g.ToList();
            ToFile(list, Path.Combine(folder, $"users_{CsvWriter.SafeFileName(g.Key)}_{stamp}.csv"));
            result.Add($"{g.Key}: {list.Count}");
        }
        return result;
    }
}
