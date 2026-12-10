using System.Text.RegularExpressions;
using ITD.TenantOps.Core.Config;
using ITD.TenantOps.Core.Localization;

namespace ITD.TenantOps.Core.SharePoint;

/// <summary>
/// Pure folder-permission logic (no network): folder tree state, group naming, keys and change plans.
/// Grant = put the user into the level group of each folder, the Read group of closed parent folders
/// (so the path is visible) and, once, into the site entry group.
/// </summary>
public sealed class AccessPlanner
{
    public AccessPlanner(SharePointConfig sp)
    {
        Config = sp;
        GroupRegex = new Regex("^" + Regex.Escape(sp.FolderGroupPrefix) + "-(?<key>.+)-(?<lvl>RestrictedView|Read|NoDelete|Contribute)$",
            RegexOptions.IgnoreCase);
    }

    public SharePointConfig Config { get; }
    public Regex GroupRegex { get; }
    public Dictionary<string, FolderInfo> Folders { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public string GroupName(string key, AccessLevel level) => $"{Config.FolderGroupPrefix}-{key}-{level}";

    public bool IsFolderGroupName(string name) => GroupRegex.IsMatch(name);

    public FolderInfo? Get(string path) => Folders.GetValueOrDefault(path);

    /// <summary>Nearest folder (itself or a parent) with own permissions; null = inherits from the site.</summary>
    public FolderInfo? Governing(string path)
    {
        for (var p = path; p.Length > 0; p = FolderInfo.Parent(p))
            if (Folders.TryGetValue(p, out var f) && f.Unique) return f;
        return null;
    }

    /// <summary>Managed parent folders, outermost first.</summary>
    public List<FolderInfo> ManagedAncestors(string path)
    {
        var list = new List<FolderInfo>();
        for (var p = FolderInfo.Parent(path); p.Length > 0; p = FolderInfo.Parent(p))
            if (Folders.TryGetValue(p, out var f) && f.Managed) list.Insert(0, f);
        return list;
    }

    public FolderState State(FolderInfo f) =>
        f.Managed ? FolderState.Managed : f.Unique ? FolderState.Custom : Governing(f.Path) is null ? FolderState.Open : FolderState.Inherits;

    public static string SuggestedKey(string path) => Regex.Replace(path[(path.LastIndexOf('/') + 1)..], "[^A-Za-z0-9]", "");

    public static bool IsValidKey(string key) => Regex.IsMatch(key, "^[A-Za-z0-9]+$");

    /// <summary>Group name prefix: letters, digits, hyphen and underscore, starting with a letter or digit.</summary>
    public static bool IsValidPrefix(string prefix) => Regex.IsMatch(prefix, "^[A-Za-z0-9][A-Za-z0-9_-]{0,39}$");

    /// <summary>
    /// The site's default document library: root folder ".../Shared Documents", else the title "Documents" or
    /// "Shared Documents", else the only library. Null when it can't be told apart.
    /// </summary>
    public static SpList? DefaultLibrary(IReadOnlyList<SpList> libraries) =>
        libraries.FirstOrDefault(l => (l.RootFolder?.ServerRelativeUrl ?? "").TrimEnd('/').EndsWith("/Shared Documents", StringComparison.OrdinalIgnoreCase))
        ?? libraries.FirstOrDefault(l => string.Equals(l.Title, "Documents", StringComparison.OrdinalIgnoreCase) || string.Equals(l.Title, "Shared Documents", StringComparison.OrdinalIgnoreCase))
        ?? (libraries.Count == 1 ? libraries[0] : null);
    /// <summary>
    /// Group prefix suggested for a site: "SP-" plus the site's name from /sites/&lt;name&gt; or /teams/&lt;name&gt;,
    /// keeping only letters, digits, hyphens and underscores. Null when no usable name is found.
    /// </summary>
    public static string? SuggestPrefix(string siteUrl)
    {
        if (!Uri.TryCreate(siteUrl.Trim(), UriKind.Absolute, out var u)) return null;
        var parts = u.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || !(parts[0].Equals("sites", StringComparison.OrdinalIgnoreCase) || parts[0].Equals("teams", StringComparison.OrdinalIgnoreCase)))
            return null;
        var name = Regex.Replace(Uri.UnescapeDataString(parts[1]), "[^A-Za-z0-9_-]", "");
        if (name.Length == 0) return null;
        var prefix = "SP-" + name;
        if (prefix.Length > 40) prefix = prefix[..40].TrimEnd('-', '_');
        return IsValidPrefix(prefix) ? prefix : null;
    }

    /// <summary>
    /// Keys for several folders: the folder name; duplicates in the batch or with existing keys get parent names prepended.
    /// </summary>
    public Dictionary<string, string> BatchKeys(IEnumerable<string> paths)
    {
        var used = new HashSet<string>(Folders.Values.Where(f => f.Key is not null).Select(f => f.Key!), StringComparer.OrdinalIgnoreCase);
        var sorted = paths.Order(StringComparer.OrdinalIgnoreCase).ToList();
        var count = sorted.GroupBy(p => SuggestedKey(p).ToLowerInvariant()).ToDictionary(g => g.Key, g => g.Count());
        var keys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in sorted)
        {
            var parts = p.Split('/');
            var k = SuggestedKey(p);
            var i = parts.Length - 2;
            string Clean(string s) => Regex.Replace(s, "[^A-Za-z0-9]", "");
            if (count[k.ToLowerInvariant()] > 1 && i >= 0) { k = Clean(parts[i]) + k; i--; }
            while ((used.Contains(k) || k.Length == 0) && i >= 0) { k = Clean(parts[i]) + k; i--; }
            if (k.Length == 0) k = "Folder";
            var b = k;
            for (var n = 2; used.Contains(k); n++) k = b + n;
            used.Add(k);
            keys[p] = k;
        }
        return keys;
    }

    /// <summary>Plan to give <paramref name="level"/> on one folder. <paramref name="mine"/> and <paramref name="planned"/> are shared across folders.</summary>
    public List<PlanStep> GrantPlan(PlanUser user, FolderInfo folder, AccessLevel level, string? companyGroupId,
        HashSet<string> mine, HashSet<string> planned, IReadOnlyDictionary<string, string> companyGroups, Func<bool> isInSite)
    {
        var steps = new List<PlanStep>();
        foreach (var (lvl, g) in folder.Groups)
        {
            if (lvl != level && mine.Contains(g.Id))
            {
                steps.Add(new PlanStep { Text = Loc.F("Plan_RemoveOldLevel", g.Name), Op = PlanOp.RemoveGroup, GroupId = g.Id, UserId = user.Id });
                mine.Remove(g.Id);
                planned.Remove(g.Id);
            }
        }
        if (!folder.Groups.TryGetValue(level, out var target))
            throw new InvalidOperationException(Loc.F("Err_NoLevelGroup", folder.Path, AccessLevels.Text(level)));
        if (planned.Contains(target.Id))
        {
            // already planned for another folder
        }
        else if (mine.Contains(target.Id))
        {
            steps.Add(new PlanStep { Text = Loc.F("Plan_AlreadyIn", target.Name) });
        }
        else
        {
            steps.Add(new PlanStep { Text = Loc.F("Plan_AddTo", target.Name), Op = PlanOp.AddGroup, GroupId = target.Id, UserId = user.Id });
            mine.Add(target.Id);
            planned.Add(target.Id);
        }

        foreach (var anc in ManagedAncestors(folder.Path))
        {
            if (anc.Groups.Values.Any(g => mine.Contains(g.Id))) continue;
            if (!anc.Groups.TryGetValue(AccessLevel.Read, out var read)) continue;
            steps.Add(new PlanStep { Text = Loc.F("Plan_AddParentRead", read.Name, anc.Path), Op = PlanOp.AddGroup, GroupId = read.Id, UserId = user.Id });
            mine.Add(read.Id);
            planned.Add(read.Id);
        }

        if (!planned.Add("#site")) return steps;
        if (user.Internal)
        {
            if (!isInSite())
                steps.Add(new PlanStep { Text = Loc.T("Plan_AddVisitor"), Op = PlanOp.AddVisitor, UserId = user.Id, Upn = user.Upn });
        }
        else if (companyGroupId is not null)
        {
            if (!mine.Contains(companyGroupId))
            {
                var name = companyGroups.FirstOrDefault(kv => kv.Value == companyGroupId).Key ?? companyGroupId;
                steps.Add(new PlanStep { Text = Loc.F("Plan_AddCompany", name), Op = PlanOp.AddGroup, GroupId = companyGroupId, UserId = user.Id });
                mine.Add(companyGroupId);
            }
        }
        else if (!companyGroups.Values.Any(mine.Contains))
        {
            steps.Add(new PlanStep { Text = Loc.T("Plan_WarnNoCompany"), IsWarning = true });
        }
        return steps;
    }

    public List<PlanStep> MultiGrantPlan(PlanUser user, IEnumerable<string> paths, AccessLevel level, string? companyGroupId,
        HashSet<string> mine, IReadOnlyDictionary<string, string> companyGroups, Func<bool> isInSite)
    {
        var planned = new HashSet<string>();
        var all = new List<PlanStep>();
        foreach (var p in paths.Order(StringComparer.OrdinalIgnoreCase))
        {
            foreach (var s in GrantPlan(user, Folders[p], level, companyGroupId, mine, planned, companyGroups, isInSite))
            {
                s.Folder = p;
                all.Add(s);
            }
        }
        return all;
    }

    public static List<PlanStep> RevokePlan(string userId, FolderInfo folder, HashSet<string> mine) =>
        folder.Groups.Values.Where(g => mine.Contains(g.Id))
            .Select(g => new PlanStep { Text = Loc.F("Plan_RemoveFrom", g.Name), Op = PlanOp.RemoveGroup, GroupId = g.Id, UserId = userId, Folder = folder.Path })
            .ToList();

    /// <summary>Managed sub-folders: they keep their own permissions when access to the parent is revoked.</summary>
    public IEnumerable<string> ManagedSubfolders(string path) =>
        Folders.Values.Where(f => f.Managed && f.Path.StartsWith(path + "/", StringComparison.OrdinalIgnoreCase)).Select(f => f.Path).Order();
}

/// <summary>The user a plan is built for.</summary>
public sealed class PlanUser
{
    public string Id { get; init; } = "";
    public string Upn { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public string Email { get; init; } = "";
    public bool Internal { get; init; }
}
