using ITD.TenantOps.Core.Config;
using ITD.TenantOps.Core.Entra;
using ITD.TenantOps.Core.Graph;
using ITD.TenantOps.Core.Localization;
using ITD.TenantOps.Core.Logging;

namespace ITD.TenantOps.Core.SharePoint;

/// <summary>
/// Folder access in one SharePoint library of the home tenant. Each closed folder has four Entra security groups
/// (&lt;prefix&gt;-&lt;key&gt;-RestrictedView|Read|NoDelete|Contribute); access is given only through membership.
/// </summary>
public sealed class AccessService
{
    private readonly GraphClient _graph;
    private readonly ActionLog _log;
    private readonly AppConfig _config;
    private readonly string _tenantId;
    private HashSet<string>? _siteLogins;
    private readonly Dictionary<string, string> _alwaysReadIds = new(StringComparer.OrdinalIgnoreCase);

    public AccessService(AppConfig config, SharePointClient sp, GraphClient graph, ActionLog log)
    {
        _config = config;
        Sp = sp;
        _graph = graph;
        _log = log;
        _tenantId = config.HomeTenant?.TenantId ?? config.HomeTenantId ?? throw new InvalidOperationException(Loc.T("Err_NoHomeTenant"));
        Planner = new AccessPlanner(config.SharePoint ?? throw new InvalidOperationException(Loc.T("Err_NoSharePoint")));
    }

    public SharePointClient Sp { get; }
    public AccessPlanner Planner { get; }
    public SharePointConfig Settings => Planner.Config;
    public string? MeEmail { get; private set; }
    public string? InitialDomain { get; private set; }
    public SpPrincipal? OwnersGroup { get; private set; }
    public SpPrincipal? VisitorsGroup { get; private set; }
    public Dictionary<AccessLevel, int> RoleIds { get; } = [];
    /// <summary>Company entry group name -> Entra group ID.</summary>
    public Dictionary<string, string> CompanyGroups { get; private set; } = new(StringComparer.OrdinalIgnoreCase);

    private string Lib => $"web/lists(guid'{Settings.LibraryId}')";
    private string LibraryUrl => Settings.Host + string.Join('/', Settings.LibraryRootUrl.Split('/').Select(Uri.EscapeDataString));

    // ------------------------------------------------------------------ load

    /// <summary>Reads the current user and the site's Owners and Visitors groups (enough for creating entry groups).</summary>
    public async Task ConnectSiteGroupsAsync(CancellationToken ct = default)
    {
        var me = await Sp.GetAsync<SpPrincipal>("web/currentuser?$select=Id,Title,Email,LoginName", ct);
        MeEmail = me.Email;
        OwnersGroup = await Sp.GetAsync<SpPrincipal>("web/associatedownergroup?$select=Id,Title", ct);
        VisitorsGroup = await Sp.GetAsync<SpPrincipal>("web/associatedvisitorgroup?$select=Id,Title", ct);
    }

    public async Task ConnectAsync(CancellationToken ct = default)
    {
        await ConnectSiteGroupsAsync(ct);
        var defs = await GetRoleDefinitionsAsync(ct);
        foreach (var lvl in AccessLevels.All)
        {
            var want = Settings.Levels.GetValueOrDefault(lvl);
            var def = defs.FirstOrDefault(d => want is not null && want.Id != 0 && d.Id == want.Id)
                      ?? defs.FirstOrDefault(d => want is not null && string.Equals(d.Name, want.Name, StringComparison.OrdinalIgnoreCase));
            if (def is not null) RoleIds[lvl] = def.Id;
        }
        var org = (await _graph.GetAsync<GraphPage<Organization>>(_tenantId, "v1.0/organization?$select=verifiedDomains", ct)).Value?.FirstOrDefault();
        InitialDomain = org?.VerifiedDomains?.FirstOrDefault(d => d.IsInitial)?.Name;
        await LoadCompanyGroupsAsync(ct);
        await LoadFoldersAsync(ct);
    }

    public async Task<List<SpRoleDefinition>> GetRoleDefinitionsAsync(CancellationToken ct = default) =>
        await Sp.GetAllAsync<SpRoleDefinition>("web/roledefinitions?$select=Id,Name,RoleTypeKind,Hidden,BasePermissions", ct);

    public async Task<List<SpList>> GetLibrariesAsync(CancellationToken ct = default) =>
        await Sp.GetAllAsync<SpList>("web/lists?$filter=BaseTemplate eq 101 and Hidden eq false&$select=Id,Title,RootFolder/ServerRelativeUrl&$expand=RootFolder", ct);

    public async Task LoadCompanyGroupsAsync(CancellationToken ct = default)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var prefix = Settings.CompanyGroupPrefix + "-";
        var f = GraphClient.Escape($"startswith(displayName,{GraphClient.Literal(prefix)})");
        foreach (var g in await _graph.GetAllAsync<GraphGroup>(_tenantId, $"v1.0/groups?$filter={f}&$select=id,displayName&$top=999", ct))
        {
            if (g.DisplayName is { } n && !Planner.IsFolderGroupName(n)) map[n] = g.Id;
        }
        foreach (var p in _config.Partners.Where(p => p.EntryGroupName.Length > 0 && !map.ContainsKey(p.EntryGroupName)))
        {
            var pf = GraphClient.Escape($"displayName eq {GraphClient.Literal(p.EntryGroupName)}");
            var g = (await _graph.GetAsync<GraphPage<GraphGroup>>(_tenantId, $"v1.0/groups?$filter={pf}&$select=id,displayName", ct)).Value?.FirstOrDefault();
            if (g is not null) map[p.EntryGroupName] = g.Id;
        }
        CompanyGroups = map.OrderBy(kv => kv.Key).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);
    }

    public async Task LoadFoldersAsync(CancellationToken ct = default)
    {
        var root = Settings.LibraryRootUrl.TrimEnd('/') + "/";
        List<SpListItem> items;
        const string sel = "$select=Id,FileRef,FSObjType,HasUniqueRoleAssignments&$top=5000";
        try
        {
            items = await Sp.GetAllAsync<SpListItem>($"{Lib}/items?{sel}&$filter=FSObjType eq 1", ct);
        }
        catch (GraphException)
        {
            // large lists refuse a filter on a non-indexed column: read everything and filter here
            items = (await Sp.GetAllAsync<SpListItem>($"{Lib}/items?{sel}", ct)).Where(i => i.FSObjType == 1).ToList();
        }
        var levelByRole = RoleIds.ToDictionary(kv => kv.Value, kv => kv.Key);
        var map = new Dictionary<string, FolderInfo>(StringComparer.OrdinalIgnoreCase);
        using var gate = new SemaphoreSlim(6);
        var tasks = new List<Task>();
        foreach (var it in items)
        {
            var refPath = it.FileRef ?? "";
            if (!refPath.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
            var rel = refPath[root.Length..];
            if (rel == "Forms" || rel.StartsWith("Forms/", StringComparison.OrdinalIgnoreCase)) continue;
            var f = new FolderInfo { ItemId = it.Id, Path = rel, Unique = it.HasUniqueRoleAssignments };
            map[rel] = f;
            if (!f.Unique) continue;
            tasks.Add(Task.Run(async () =>
            {
                await gate.WaitAsync(ct);
                try
                {
                    var ras = await Sp.GetAllAsync<SpRoleAssignment>($"{Lib}/items({f.ItemId})/roleassignments?$expand=Member,RoleDefinitionBindings", ct);
                    foreach (var ra in ras)
                    {
                        var m = Planner.GroupRegex.Match(ra.Member?.Title ?? "");
                        var login = ra.Member?.LoginName ?? "";
                        if (!m.Success || !login.StartsWith("c:0t.c|tenant|", StringComparison.OrdinalIgnoreCase)) continue;
                        var lvl = Enum.Parse<AccessLevel>(m.Groups["lvl"].Value, true);
                        // count the group only if it has its own level here (SharePoint adds "Limited Access" on parents)
                        if (!(ra.RoleDefinitionBindings ?? []).Any(r => levelByRole.TryGetValue(r.Id, out var l) && l == lvl)) continue;
                        lock (f)
                        {
                            f.Key = m.Groups["key"].Value;
                            f.Groups[lvl] = new FolderGroup { Id = login.Split('|')[^1], Name = ra.Member!.Title! };
                        }
                    }
                }
                finally
                {
                    gate.Release();
                }
            }, ct));
        }
        await Task.WhenAll(tasks);
        Planner.Folders = map;
    }

    // ------------------------------------------------------------------ people

    public async Task<List<FolderAccessRow>> GetFolderAccessAsync(FolderInfo f, CancellationToken ct = default)
    {
        var rows = new List<FolderAccessRow>();
        foreach (var (lvl, g) in f.Groups.OrderBy(kv => kv.Key))
        {
            List<DirectoryObject> members;
            try
            {
                members = await _graph.GetAllAsync<DirectoryObject>(_tenantId, $"v1.0/groups/{g.Id}/members?$select=id,displayName,mail,userPrincipalName&$top=999", ct);
            }
            catch (GraphException)
            {
                continue; // group deleted in Entra
            }
            rows.AddRange(members.Where(m => m.IsUser).Select(m => new FolderAccessRow
            {
                Name = m.DisplayName ?? "", Email = UserInfo.Email(m.Mail, m.UserPrincipalName), Level = lvl,
                Internal = UserInfo.IsInternal(m.UserPrincipalName, _config.InternalDomains), UserId = m.Id,
            }));
        }
        return rows.OrderBy(r => r.Level).ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public async Task<PlanUser?> FindUserAsync(string email, CancellationToken ct = default)
    {
        var e = email.Trim().ToLowerInvariant();
        const string sel = "id,displayName,mail,userPrincipalName,userType";
        var f = GraphClient.Escape($"mail eq {GraphClient.Literal(e)} or userPrincipalName eq {GraphClient.Literal(e)}");
        var u = (await _graph.GetAsync<GraphPage<GraphUser>>(_tenantId, $"v1.0/users?$filter={f}&$select={sel}", ct)).Value?.FirstOrDefault();
        if (u is null && InitialDomain is not null)
        {
            try
            {
                u = await _graph.GetAsync<GraphUser>(_tenantId, $"v1.0/users/{GraphClient.Escape(UserInfo.GuestUpnFor(e, InitialDomain))}?$select={sel}", ct);
            }
            catch (GraphException)
            {
                u = null;
            }
        }
        return u is null ? null : ToPlanUser(u);
    }

    private PlanUser ToPlanUser(GraphUser u) => new()
    {
        Id = u.Id, Upn = u.UserPrincipalName ?? "", DisplayName = u.DisplayName ?? "", Email = UserInfo.Email(u),
        Internal = UserInfo.IsInternal(u.UserPrincipalName, _config.InternalDomains),
    };

    public async Task<HashSet<string>> GetUserGroupIdsAsync(string userId, CancellationToken ct = default)
    {
        var list = await _graph.GetAllAsync<DirectoryObject>(_tenantId, $"v1.0/users/{userId}/memberOf?$select=id&$top=999", ct);
        return list.Select(o => o.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Is the internal user in the site Visitors or Owners SharePoint group?</summary>
    public async Task<bool> IsInSiteAsync(string upn, CancellationToken ct = default)
    {
        if (_siteLogins is null)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var g in new[] { VisitorsGroup, OwnersGroup }.OfType<SpPrincipal>())
                foreach (var u in await Sp.GetAllAsync<SpPrincipal>($"web/sitegroups({g.Id})/users?$select=LoginName", ct))
                    if (u.LoginName is { } l) set.Add(l.Split('|')[^1]);
            _siteLogins = set;
        }
        return _siteLogins.Contains(upn);
    }

    /// <summary>Company group for a guest: chosen explicitly, or by e-mail domain from the partner mapping.</summary>
    public string? CompanyGroupFor(string email, string? chosenGroupName)
    {
        var name = chosenGroupName;
        if (name is null)
        {
            var domain = email[(email.LastIndexOf('@') + 1)..].ToLowerInvariant();
            name = _config.Partners.FirstOrDefault(p => p.Domains.Contains(domain, StringComparer.OrdinalIgnoreCase))?.EntryGroupName;
        }
        return name is not null && CompanyGroups.TryGetValue(name, out var id) ? id : null;
    }

    public async Task<List<PlanStep>> BuildGrantPlanAsync(PlanUser user, IReadOnlyList<string> paths, AccessLevel level, string? companyGroupId, CancellationToken ct = default)
    {
        var mine = await GetUserGroupIdsAsync(user.Id, ct);
        var inSite = user.Internal && await IsInSiteAsync(user.Upn, ct);
        return Planner.MultiGrantPlan(user, paths, level, companyGroupId, mine, CompanyGroups, () => inSite);
    }

    public async Task<List<PlanStep>> BuildRevokePlanAsync(string userId, IReadOnlyList<string> paths, CancellationToken ct = default)
    {
        var mine = await GetUserGroupIdsAsync(userId, ct);
        return paths.SelectMany(p => AccessPlanner.RevokePlan(userId, Planner.Folders[p], mine)).ToList();
    }

    public async Task ExecutePlanAsync(IEnumerable<PlanStep> steps, string action, string userEmail, CancellationToken ct = default)
    {
        foreach (var s in steps.Where(s => s.Op != PlanOp.None))
        {
            try
            {
                switch (s.Op)
                {
                    case PlanOp.AddGroup:
                        await AddToGroupAsync(s.GroupId!, s.UserId!, ct);
                        break;
                    case PlanOp.RemoveGroup:
                        await _graph.SendAsync(_tenantId, HttpMethod.Delete, $"v1.0/groups/{s.GroupId}/members/{s.UserId}/$ref", null, ct);
                        break;
                    case PlanOp.AddVisitor:
                        await AddToSiteGroupAsync(VisitorsGroup!.Id, $"i:0#.f|membership|{s.Upn}", ct);
                        _siteLogins?.Add(s.Upn!);
                        break;
                }
                _log.Write(Settings.SiteUrl, action, userEmail, $"{s.Folder}: {s.Text}");
            }
            catch (Exception ex)
            {
                _log.Write(Settings.SiteUrl, action, userEmail, $"{s.Folder}: {s.Text}", ex);
                throw;
            }
        }
    }

    private async Task AddToGroupAsync(string groupId, string userId, CancellationToken ct)
    {
        try
        {
            await _graph.SendAsync(_tenantId, HttpMethod.Post, $"v1.0/groups/{groupId}/members/$ref",
                new Dictionary<string, string> { ["@odata.id"] = $"https://graph.microsoft.com/v1.0/directoryObjects/{userId}" }, ct);
        }
        catch (GraphException ex) when (ex.Message.Contains("already exist", StringComparison.OrdinalIgnoreCase))
        {
            // already a member: the goal is reached
        }
    }

    private async Task AddToSiteGroupAsync(int siteGroupId, string loginName, CancellationToken ct)
    {
        await Sp.PostAsync("web/ensureuser", new { logonName = loginName }, ct: ct);
        await Sp.PostAsync($"web/sitegroups({siteGroupId})/users",
            new Dictionary<string, object> { ["__metadata"] = new { type = "SP.User" }, ["LoginName"] = loginName }, verbose: true, ct: ct);
    }

    public async Task<PlanUser?> InviteGuestAsync(string email, string name, CancellationToken ct = default)
    {
        try
        {
            await _graph.SendAsync<Invitation>(_tenantId, HttpMethod.Post, "v1.0/invitations", new
            {
                invitedUserEmailAddress = email,
                invitedUserDisplayName = name,
                inviteRedirectUrl = LibraryUrl,
                sendInvitationMessage = true,
            }, ct);
            _log.Write(Settings.SiteUrl, "Invite", email, name);
        }
        catch (Exception ex)
        {
            _log.Write(Settings.SiteUrl, "Invite", email, name, ex);
            throw;
        }
        return await FindUserAsync(email, ct);
    }

    // ------------------------------------------------------------------ closing folders

    /// <summary>
    /// Closes a folder: creates the four groups, breaks inheritance without copying (sub-folders untouched),
    /// grants Owners full control and each group its level, optionally copies the parent's people, adds "always read" people.
    /// Returns problems with "always read" people (the folder itself is closed).
    /// </summary>
    public async Task<List<string>> CloseFolderAsync(string path, string key, bool copyParent, IProgress<string>? progress, CancellationToken ct = default)
    {
        var folder = Planner.Folders[path];
        var missingRoles = AccessLevels.All.Where(l => !RoleIds.ContainsKey(l)).ToList();
        if (missingRoles.Count > 0)
            throw new InvalidOperationException(Loc.F("Err_RoleMissing", string.Join(", ", missingRoles.Select(l => Settings.Levels.GetValueOrDefault(l)?.Name ?? l.ToString()))));
        var names = AccessLevels.All.ToDictionary(l => l, l => Planner.GroupName(key, l));

        // 1. groups
        foreach (var n in names.Values)
        {
            var f = GraphClient.Escape($"displayName eq {GraphClient.Literal(n)}");
            if ((await _graph.GetAsync<GraphPage<GraphGroup>>(_tenantId, $"v1.0/groups?$filter={f}&$select=id", ct)).Value?.Count > 0)
                throw new InvalidOperationException(Loc.F("Err_GroupExists", n));
        }
        var ids = new Dictionary<AccessLevel, string>();
        foreach (var (lvl, n) in names)
        {
            progress?.Report(Loc.F("Close_CreatingGroup", n));
            var nick = n.Length <= 64 ? n : n[..55] + "-" + Guid.NewGuid().ToString("N")[..8];
            var g = await _graph.SendAsync<GraphGroup>(_tenantId, HttpMethod.Post, "v1.0/groups", new
            {
                displayName = n,
                description = $"{Settings.SiteUri.AbsolutePath.TrimEnd('/')} / {path} - {AccessLevels.Text(lvl)}",
                mailEnabled = false,
                securityEnabled = true,
                mailNickname = UserInfo.NicknameRegex().IsMatch(nick) ? nick : UserInfo.MailNickname(nick),
            }, ct);
            ids[lvl] = g!.Id;
            _log.Write(Settings.SiteUrl, "GroupCreate", n, path);
        }

        // 2. wait until SharePoint sees the new groups
        var principal = new Dictionary<AccessLevel, int>();
        foreach (var (lvl, gid) in ids)
        {
            for (var i = 1; ; i++)
            {
                try
                {
                    var u = await Sp.PostAsync<SpPrincipal>("web/ensureuser", new { logonName = $"c:0t.c|tenant|{gid}" }, ct: ct);
                    principal[lvl] = u!.Id;
                    break;
                }
                catch (GraphException) when (i < 18)
                {
                    progress?.Report(Loc.F("Close_WaitingSharePoint", names[lvl], i));
                    await Task.Delay(TimeSpan.FromSeconds(10), ct);
                }
                catch (GraphException)
                {
                    throw new InvalidOperationException(Loc.F("Err_SharePointNotSeeing", names[lvl], Planner.GroupName(key, AccessLevel.Read)));
                }
            }
        }

        // 3. people of the parent folder (before inheritance is broken)
        var copy = new List<(AccessLevel Level, string Id, string Email)>();
        if (copyParent && Planner.Governing(FolderInfo.Parent(path)) is { Managed: true } parent)
        {
            foreach (var (lvl, g) in parent.Groups)
                foreach (var m in await _graph.GetAllAsync<DirectoryObject>(_tenantId, $"v1.0/groups/{g.Id}/members?$select=id,mail,userPrincipalName&$top=999", ct))
                    copy.Add((lvl, m.Id, UserInfo.Email(m.Mail, m.UserPrincipalName)));
        }

        // 4. break inheritance without copying and without touching sub-folders
        progress?.Report(Loc.T("Close_BreakingInheritance"));
        var item = $"{Lib}/items({folder.ItemId})";
        await Sp.PostAsync($"{item}/breakroleinheritance(copyRoleAssignments=false,clearSubscopes=false)", ct: ct);
        var fullControl = await Sp.GetAsync<SpRoleDefinition>("web/roledefinitions/getbytype(5)?$select=Id", ct);
        if (OwnersGroup is not null)
            await Sp.PostAsync($"{item}/roleassignments/addroleassignment(principalid={OwnersGroup.Id},roledefid={fullControl.Id})", ct: ct);
        foreach (var (lvl, pid) in principal)
        {
            progress?.Report(Loc.F("Close_Granting", Settings.Levels[lvl].Name, names[lvl]));
            await Sp.PostAsync($"{item}/roleassignments/addroleassignment(principalid={pid},roledefid={RoleIds[lvl]})", ct: ct);
        }
        _log.Write(Settings.SiteUrl, "CloseFolder", "", path, null);

        // 5. copy people of the parent
        foreach (var c in copy)
        {
            await AddToGroupAsync(ids[c.Level], c.Id, ct);
            _log.Write(Settings.SiteUrl, "Grant", c.Email, $"{path}: {names[c.Level]} ({Loc.T("Close_CopiedFromParent")})");
        }

        // 6. "always read" people
        var problems = new List<string>();
        foreach (var r in _config.AlwaysRead)
        {
            try
            {
                if (!_alwaysReadIds.TryGetValue(r.Upn, out var uid))
                {
                    uid = r.Id.Length > 0 ? r.Id : (await FindUserAsync(r.Upn, ct))?.Id ?? throw new InvalidOperationException(Loc.T("Err_UserNotFound"));
                    _alwaysReadIds[r.Upn] = uid;
                }
                if (copy.Any(c => c.Id == uid)) continue; // already copied with its own level
                progress?.Report(Loc.F("Close_AlwaysRead", r.Upn));
                await AddToGroupAsync(ids[AccessLevel.Read], uid, ct);
                _log.Write(Settings.SiteUrl, "Grant", r.Upn, $"{path}: {names[AccessLevel.Read]} ({Loc.T("Close_Automatic")})");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.Write(Settings.SiteUrl, "Grant", r.Upn, $"{path}: {names[AccessLevel.Read]}", ex);
                problems.Add($"{path} - {r.Upn}: {ex.Message.Split('\n')[0]}");
            }
        }

        // 7. local state, so the next folders of a batch see this one as closed
        folder.Unique = true;
        folder.Key = key;
        folder.Groups = ids.ToDictionary(kv => kv.Key, kv => new FolderGroup { Id = kv.Value, Name = names[kv.Key] });
        return problems;
    }

    // ------------------------------------------------------------------ reports and setup helpers

    /// <summary>Text summary: where the user has access and whether they can enter the site.</summary>
    public async Task<(PlanUser User, string Site, List<(string Folder, AccessLevel Level)> Folders)> UserAccessAsync(string email, CancellationToken ct = default)
    {
        var u = await FindUserAsync(email, ct) ?? throw new InvalidOperationException(Loc.F("Err_NotInTenant", email));
        var mine = await GetUserGroupIdsAsync(u.Id, ct);
        var list = new List<(string, AccessLevel)>();
        foreach (var f in Planner.Folders.Values.Where(f => f.Managed).OrderBy(f => f.Path))
            foreach (var (lvl, g) in f.Groups)
                if (mine.Contains(g.Id)) list.Add((f.Path, lvl));
        string site;
        if (u.Internal)
        {
            site = await IsInSiteAsync(u.Upn, ct) ? Loc.T("Site_Yes") : Loc.T("Site_NoVisitors");
        }
        else
        {
            var c = CompanyGroups.Where(kv => mine.Contains(kv.Value)).Select(kv => kv.Key).ToList();
            site = c.Count > 0 ? Loc.F("Site_YesVia", string.Join(", ", c)) : Loc.T("Site_NoCompany");
        }
        return (u, site, list);
    }

    /// <summary>Creates the custom permission level "Contribute without Delete" (Contribute minus delete rights).</summary>
    public async Task<SpRoleDefinition> CreateNoDeleteLevelAsync(string name, CancellationToken ct = default)
    {
        var contribute = await Sp.GetAsync<SpRoleDefinition>("web/roledefinitions/getbytype(3)?$select=Id,BasePermissions", ct);
        var low = ulong.Parse(contribute.BasePermissions!.Low);
        const ulong deleteListItems = 1UL << 3, deleteVersions = 1UL << 6;
        low &= ~(deleteListItems | deleteVersions);
        var def = await Sp.PostAsync<SpRoleDefinition>("web/roledefinitions", new Dictionary<string, object>
        {
            ["__metadata"] = new { type = "SP.RoleDefinition" },
            ["Name"] = name,
            ["Description"] = Loc.T("Level_NoDeleteDescription"),
            ["Order"] = 160,
            ["BasePermissions"] = new Dictionary<string, object>
            {
                ["__metadata"] = new { type = "SP.BasePermissions" },
                ["High"] = contribute.BasePermissions.High,
                ["Low"] = low.ToString(),
            },
        }, verbose: true, ct: ct);
        _log.Write(Settings.SiteUrl, "CreatePermissionLevel", name, "");
        return def!;
    }

    /// <summary>Creates a partner-company entry group and adds it to the site Visitors group.</summary>
    public async Task<string> CreateCompanyGroupAsync(string groupName, string company, CancellationToken ct = default)
    {
        var g = await _graph.SendAsync<GraphGroup>(_tenantId, HttpMethod.Post, "v1.0/groups", new
        {
            displayName = groupName,
            description = Loc.F("Company_GroupDescription", company, Settings.SiteUrl),
            mailEnabled = false,
            securityEnabled = true,
            mailNickname = UserInfo.MailNickname(groupName),
        }, ct);
        _log.Write(Settings.SiteUrl, "GroupCreate", groupName, company);
        for (var i = 1; ; i++)
        {
            try
            {
                await AddToSiteGroupAsync(VisitorsGroup!.Id, $"c:0t.c|tenant|{g!.Id}", ct);
                break;
            }
            catch (GraphException) when (i < 18)
            {
                await Task.Delay(TimeSpan.FromSeconds(10), ct);
            }
        }
        CompanyGroups[groupName] = g!.Id;
        return g.Id;
    }
}
