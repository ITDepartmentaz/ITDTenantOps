using ITD.TenantOps.Core.Config;
using ITD.TenantOps.Core.Graph;
using ITD.TenantOps.Core.Localization;
using ITD.TenantOps.Core.Logging;

namespace ITD.TenantOps.Core.Entra;

/// <summary>Users, groups and licenses in any configured tenant (Graph). Every write is logged.</summary>
public sealed class DirectoryService(GraphClient graph, ActionLog log, Func<AppConfig> config)
{
    private static readonly HashSet<string> MfaTypes =
        ["microsoftAuthenticator", "phone", "fido2", "softwareOath", "windowsHelloForBusiness", "platformCredential"];

    public static bool IsMfaMethod(string type) => MfaTypes.Contains(type);

    // ------------------------------------------------------------------ load

    public async Task<TenantData> LoadTenantAsync(TenantConfig tenant, CancellationToken ct = default)
    {
        var tid = tenant.TenantId;
        var orgTask = graph.GetAsync<GraphPage<Organization>>(tid, "v1.0/organization?$select=id,displayName,verifiedDomains", ct);
        var meTask = graph.GetAsync<GraphUser>(tid, "v1.0/me?$select=id,userPrincipalName", ct);
        var skuTask = graph.GetAllAsync<SubscribedSku>(tid, "v1.0/subscribedSkus", ct);
        var userTask = graph.GetAllAsync<GraphUser>(tid, $"v1.0/users?$select={GraphUser.Select}&$top=999", ct);
        var groupTask = graph.GetAllAsync<GraphGroup>(tid, $"v1.0/groups?$select={GraphGroup.Select}&$top=999", ct);
        await Task.WhenAll(orgTask, meTask, skuTask, userTask, groupTask);

        var org = orgTask.Result.Value?.FirstOrDefault();
        var d = new TenantData
        {
            Tenant = tenant,
            OrgName = org?.DisplayName ?? tenant.Name,
            Domains = (org?.VerifiedDomains ?? []).OrderBy(x => !x.IsDefault).ThenBy(x => x.Name).Select(x => x.Name).ToList(),
            InitialDomain = org?.VerifiedDomains?.FirstOrDefault(x => x.IsInitial)?.Name,
            MeId = meTask.Result.Id,
            Users = userTask.Result,
            Groups = groupTask.Result,
            Loaded = DateTimeOffset.Now,
        };
        foreach (var s in skuTask.Result)
        {
            d.SkuParts[s.SkuId] = s.SkuPartNumber ?? "";
            var total = s.PrepaidUnits?.Enabled ?? 0;
            if (total == 0 && s.ConsumedUnits == 0) continue;
            d.Skus.Add(new SkuInfo
            {
                SkuId = s.SkuId, Part = s.SkuPartNumber ?? "", Name = SkuCatalog.Name(s.SkuPartNumber),
                Total = total, Used = s.ConsumedUnits, Paid = SkuCatalog.IsPaid(s.SkuPartNumber), Status = s.CapabilityStatus,
            });
        }
        return d;
    }

    public async Task<GraphUser> RefreshUserAsync(TenantData t, string userId, CancellationToken ct = default)
    {
        var fresh = await graph.GetAsync<GraphUser>(t.TenantId, $"v1.0/users/{userId}?$select={GraphUser.Select}", ct);
        t.ReplaceUser(fresh);
        return fresh;
    }

    public async Task RefreshSkusAsync(TenantData t, CancellationToken ct = default)
    {
        foreach (var s in await graph.GetAllAsync<SubscribedSku>(t.TenantId, "v1.0/subscribedSkus", ct))
        {
            var info = t.Skus.FirstOrDefault(x => x.SkuId == s.SkuId);
            if (info is null) continue;
            info.Total = s.PrepaidUnits?.Enabled ?? 0;
            info.Used = s.ConsumedUnits;
        }
    }

    /// <summary>Users of a tenant whose name, UPN or mail starts with the text (server-side search).</summary>
    public async Task<List<GraphUser>> SearchUsersAsync(string tenantId, string text, CancellationToken ct = default)
    {
        var q = GraphClient.Literal(text.Trim());
        var f = GraphClient.Escape($"startswith(displayName,{q}) or startswith(userPrincipalName,{q}) or startswith(mail,{q})");
        return await graph.GetAllAsync<GraphUser>(tenantId, $"v1.0/users?$filter={f}&$select={GraphUser.Select}&$top=50", ct);
    }

    // ------------------------------------------------------------------ details

    public async Task<List<AuthMethod>> GetAuthMethodsAsync(string tenantId, string userId, CancellationToken ct = default) =>
        await graph.GetAllAsync<AuthMethod>(tenantId, $"v1.0/users/{userId}/authentication/methods", ct);

    public async Task<UserDetails> GetUserDetailsAsync(TenantData t, GraphUser u, CancellationToken ct = default)
    {
        var methodsTask = GetAuthMethodsAsync(t.TenantId, u.Id, ct);
        var memberTask = graph.GetAllAsync<DirectoryObject>(t.TenantId, $"v1.0/users/{u.Id}/memberOf?$select=id,displayName", ct);
        var f = GraphClient.Escape($"principalId eq '{u.Id}'");
        var rolesTask = graph.GetAllAsync<RoleAssignment>(t.TenantId, $"v1.0/roleManagement/directory/roleAssignments?$filter={f}&$expand=roleDefinition", ct);
        await Task.WhenAll(methodsTask, memberTask, rolesTask);
        return new UserDetails
        {
            Methods = methodsTask.Result,
            HasMfa = methodsTask.Result.Any(m => IsMfaMethod(m.Type)),
            Groups = memberTask.Result.Where(o => o.IsGroup).Select(o => o.DisplayName ?? o.Id).Order(StringComparer.CurrentCultureIgnoreCase).ToList(),
            Roles = rolesTask.Result.Select(r => r.RoleDefinition?.DisplayName ?? r.RoleDefinitionId).Distinct().Order().ToList(),
        };
    }

    public async Task<HashSet<string>> GetUserGroupIdsAsync(string tenantId, string userId, CancellationToken ct = default)
    {
        var list = await graph.GetAllAsync<DirectoryObject>(tenantId, $"v1.0/users/{userId}/memberOf?$select=id&$top=999", ct);
        return list.Select(o => o.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    // ------------------------------------------------------------------ user actions

    private void GuardSelf(TenantData t, GraphUser u)
    {
        if (UserInfo.IsSelf(u, t.MeId, config().OperatorUpn))
            throw new InvalidOperationException(Loc.T("Err_SelfAction"));
    }

    private async Task Logged(TenantData t, string action, string target, string detail, Func<Task> work)
    {
        try
        {
            await work();
            log.Write(t.Name, action, target, detail);
        }
        catch (Exception ex)
        {
            log.Write(t.Name, action, target, detail, ex);
            throw;
        }
    }

    public Task SetUserEnabledAsync(TenantData t, GraphUser u, bool enabled, CancellationToken ct = default)
    {
        GuardSelf(t, u);
        return Logged(t, enabled ? "Unblock" : "Block", u.UserPrincipalName ?? u.Id, "", () =>
            graph.SendAsync(t.TenantId, HttpMethod.Patch, $"v1.0/users/{u.Id}", new { accountEnabled = enabled }, ct));
    }

    public Task RevokeSessionsAsync(TenantData t, GraphUser u, CancellationToken ct = default)
    {
        GuardSelf(t, u);
        return Logged(t, "RevokeSessions", u.UserPrincipalName ?? u.Id, "", () =>
            graph.SendAsync(t.TenantId, HttpMethod.Post, $"v1.0/users/{u.Id}/revokeSignInSessions", null, ct));
    }

    public Task SetLicensesAsync(TenantData t, GraphUser u, IReadOnlyCollection<Guid> add, IReadOnlyCollection<Guid> remove, CancellationToken ct = default)
    {
        var parts = new List<string>();
        if (add.Count > 0) parts.Add("+ " + string.Join(", ", add.Select(t.SkuName)));
        if (remove.Count > 0) parts.Add("- " + string.Join(", ", remove.Select(t.SkuName)));
        return Logged(t, "Licenses", u.UserPrincipalName ?? u.Id, string.Join("; ", parts), async () =>
        {
            if (add.Count > 0 && string.IsNullOrEmpty(u.UsageLocation))
            {
                var loc = config().UsageLocation;
                if (string.IsNullOrWhiteSpace(loc)) throw new InvalidOperationException(Loc.T("Err_NoUsageLocation"));
                await graph.SendAsync(t.TenantId, HttpMethod.Patch, $"v1.0/users/{u.Id}", new { usageLocation = loc }, ct);
            }
            await graph.SendAsync(t.TenantId, HttpMethod.Post, $"v1.0/users/{u.Id}/assignLicense", new
            {
                addLicenses = add.Select(id => new { skuId = id, disabledPlans = Array.Empty<Guid>() }).ToArray(),
                removeLicenses = remove.ToArray(),
            }, ct);
        });
    }

    /// <summary>Sets a new temporary password (change at next sign-in) and returns it. Not logged.</summary>
    public async Task<string> ResetPasswordAsync(TenantData t, GraphUser u, CancellationToken ct = default)
    {
        GuardSelf(t, u);
        var pwd = PasswordGenerator.Generate();
        await Logged(t, "ResetPassword", u.UserPrincipalName ?? u.Id, Loc.T("Log_TempPassword"), () =>
            graph.SendAsync(t.TenantId, HttpMethod.Patch, $"v1.0/users/{u.Id}",
                new { passwordProfile = new { password = pwd, forceChangePasswordNextSignIn = true } }, ct));
        return pwd;
    }

    /// <summary>Removes every sign-in method except the password; the user registers MFA again at next sign-in.</summary>
    public async Task<(List<string> Removed, List<string> Failed)> ResetMfaAsync(TenantData t, GraphUser u, CancellationToken ct = default)
    {
        GuardSelf(t, u);
        var removed = new List<string>();
        var failed = new List<string>();
        try
        {
            // the default method can only be removed last, so several passes
            for (var round = 1; round <= 3; round++)
            {
                var left = (await GetAuthMethodsAsync(t.TenantId, u.Id, ct)).Where(m => m.Type != "password").ToList();
                if (left.Count == 0) break;
                foreach (var m in left)
                {
                    try
                    {
                        await graph.SendAsync(t.TenantId, HttpMethod.Delete, $"v1.0/users/{u.Id}/authentication/{m.Type}Methods/{m.Id}", null, ct);
                        removed.Add($"{MethodName(m.Type)} {m.Detail}".Trim());
                    }
                    catch (GraphException ex) when (round < 3)
                    {
                        _ = ex; // retry in the next round
                    }
                    catch (GraphException ex)
                    {
                        failed.Add($"{MethodName(m.Type)}: {ex.Message}");
                    }
                }
            }
            log.Write(t.Name, "ResetMFA", u.UserPrincipalName ?? u.Id, Loc.F("Log_Removed", string.Join(", ", removed)),
                failed.Count > 0 ? new InvalidOperationException(string.Join("; ", failed)) : null);
        }
        catch (Exception ex) when (ex is not InvalidOperationException)
        {
            log.Write(t.Name, "ResetMFA", u.UserPrincipalName ?? u.Id, string.Join(", ", removed), ex);
            throw;
        }
        return (removed, failed);
    }

    public static string MethodName(string type) => Loc.Has("Method_" + type) ? Loc.T("Method_" + type) : type;

    public async Task<List<string>> OffboardAsync(TenantData t, GraphUser u, bool block, bool revoke, bool removeLicenses, CancellationToken ct = default)
    {
        GuardSelf(t, u);
        var done = new List<string>();
        if (block) { await SetUserEnabledAsync(t, u, false, ct); done.Add(Loc.T("Off_Blocked")); }
        if (revoke) { await RevokeSessionsAsync(t, u, ct); done.Add(Loc.T("Off_Revoked")); }
        if (removeLicenses && u.SkuIds.Any())
        {
            await SetLicensesAsync(t, u, [], u.SkuIds.ToList(), ct);
            done.Add(Loc.T("Off_LicensesRemoved"));
        }
        log.Write(t.Name, "Offboard", u.UserPrincipalName ?? u.Id, string.Join(", ", done));
        return done;
    }

    public async Task<NewUserResult> CreateUserAsync(TenantData t, NewUserRequest r, CancellationToken ct = default)
    {
        var upn = $"{r.Login}@{r.Domain}".ToLowerInvariant();
        var f = GraphClient.Escape($"userPrincipalName eq {GraphClient.Literal(upn)}");
        var existing = await graph.GetAsync<GraphPage<GraphUser>>(t.TenantId, $"v1.0/users?$filter={f}&$select=id", ct);
        if (existing.Value is { Count: > 0 }) throw new InvalidOperationException(Loc.F("Err_UserExists", upn));
        var loc = config().UsageLocation;
        var pwd = PasswordGenerator.Generate();
        var body = new Dictionary<string, object?>
        {
            ["accountEnabled"] = true,
            ["displayName"] = $"{r.FirstName} {r.LastName}".Trim(),
            ["givenName"] = NullIfEmpty(r.FirstName),
            ["surname"] = NullIfEmpty(r.LastName),
            ["mailNickname"] = r.Login,
            ["userPrincipalName"] = upn,
            ["usageLocation"] = NullIfEmpty(loc),
            ["jobTitle"] = NullIfEmpty(r.JobTitle),
            ["department"] = NullIfEmpty(r.Department),
            ["passwordProfile"] = new { password = pwd, forceChangePasswordNextSignIn = true },
        };
        GraphUser? created = null;
        await Logged(t, "CreateUser", upn, $"{r.JobTitle} {r.Department}".Trim(), async () =>
            created = await graph.SendAsync<GraphUser>(t.TenantId, HttpMethod.Post, "v1.0/users",
                body.Where(kv => kv.Value is not null).ToDictionary(kv => kv.Key, kv => kv.Value), ct));
        var user = created!;
        string? licenseNote = null;
        if (r.SkuId is { } sku)
        {
            // a new user is not visible to the licensing service for a few seconds
            for (var i = 1; i <= 6; i++)
            {
                try
                {
                    user.UsageLocation ??= loc;
                    await SetLicensesAsync(t, user, [sku], [], ct);
                    licenseNote = Loc.T("NewUser_LicenseAssigned");
                    break;
                }
                catch (GraphException ex) when (i < 6)
                {
                    _ = ex;
                    await Task.Delay(TimeSpan.FromSeconds(5), ct);
                }
                catch (GraphException ex)
                {
                    licenseNote = Loc.F("NewUser_LicenseFailed", ex.Message);
                }
            }
            await RefreshSkusAsync(t, ct);
        }
        var fresh = await RefreshUserAsync(t, user.Id, ct);
        return new NewUserResult(fresh, upn, pwd, licenseNote);
    }

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    // ------------------------------------------------------------------ groups

    public async Task<List<GroupPerson>> GetGroupPeopleAsync(string tenantId, GraphGroup g, CancellationToken ct = default)
    {
        const string sel = "id,displayName,userPrincipalName,mail,userType";
        var membersTask = graph.GetAllAsync<DirectoryObject>(tenantId, $"v1.0/groups/{g.Id}/members?$select={sel}&$top=999", ct);
        var ownersTask = graph.GetAllAsync<DirectoryObject>(tenantId, $"v1.0/groups/{g.Id}/owners?$select={sel}&$top=999", ct);
        await Task.WhenAll(membersTask, ownersTask);
        var ownerIds = ownersTask.Result.Select(o => o.Id).ToHashSet();
        var memberIds = membersTask.Result.Select(o => o.Id).ToHashSet();
        return membersTask.Result.Concat(ownersTask.Result.Where(o => !memberIds.Contains(o.Id)))
            .Select(o => new GroupPerson
            {
                Id = o.Id,
                Name = o.DisplayName ?? o.Id,
                Upn = o.UserPrincipalName ?? o.Mail ?? "",
                Kind = UserInfo.ObjectKind(o),
                IsMember = memberIds.Contains(o.Id),
                IsOwner = ownerIds.Contains(o.Id),
            })
            .OrderBy(p => !p.IsOwner).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>Adds directory objects to a group as members or owners; "already exists" counts as done.</summary>
    public async Task<(List<string> Done, List<string> Failed)> AddGroupPeopleAsync(TenantData t, GraphGroup g,
        IEnumerable<(string Id, string Label)> people, bool owner, CancellationToken ct = default)
    {
        var rel = owner ? "owners" : "members";
        var done = new List<string>();
        var failed = new List<string>();
        foreach (var (id, label) in people)
        {
            try
            {
                await graph.SendAsync(t.TenantId, HttpMethod.Post, $"v1.0/groups/{g.Id}/{rel}/$ref",
                    new Dictionary<string, string> { ["@odata.id"] = $"https://graph.microsoft.com/v1.0/directoryObjects/{id}" }, ct);
                done.Add(label);
            }
            catch (GraphException ex) when (ex.Message.Contains("already exist", StringComparison.OrdinalIgnoreCase))
            {
                done.Add(Loc.F("Group_AlreadyIn", label));
            }
            catch (GraphException ex)
            {
                failed.Add($"{label}: {ex.Message}");
            }
        }
        var action = owner ? "GroupAddOwner" : "GroupAddMember";
        if (done.Count > 0) log.Write(t.Name, action, string.Join(", ", done), g.DisplayName ?? g.Id);
        if (failed.Count > 0) log.Write(t.Name, action, g.DisplayName ?? g.Id, "", new InvalidOperationException(string.Join("; ", failed)));
        return (done, failed);
    }

    public Task RemoveGroupPersonAsync(TenantData t, GraphGroup g, GroupPerson p, bool owner, CancellationToken ct = default)
    {
        var rel = owner ? "owners" : "members";
        return Logged(t, owner ? "GroupRemoveOwner" : "GroupRemoveMember", p.Upn.Length > 0 ? p.Upn : p.Name, g.DisplayName ?? g.Id, () =>
            graph.SendAsync(t.TenantId, HttpMethod.Delete, $"v1.0/groups/{g.Id}/{rel}/{p.Id}/$ref", null, ct));
    }

    public async Task<GraphGroup> CreateGroupAsync(TenantData t, string name, string? description, GroupKind kind, string nickname, CancellationToken ct = default)
    {
        var body = new Dictionary<string, object?>
        {
            ["displayName"] = name,
            ["mailNickname"] = nickname,
            ["description"] = string.IsNullOrWhiteSpace(description) ? null : description.Trim(),
        };
        if (kind == GroupKind.Microsoft365)
        {
            body["mailEnabled"] = true; body["securityEnabled"] = false; body["groupTypes"] = new[] { "Unified" }; body["visibility"] = "Private";
        }
        else
        {
            body["mailEnabled"] = false; body["securityEnabled"] = true; body["groupTypes"] = Array.Empty<string>();
        }
        GraphGroup? g = null;
        await Logged(t, "GroupCreate", name, UserInfo.KindText(kind), async () =>
            g = await graph.SendAsync<GraphGroup>(t.TenantId, HttpMethod.Post, "v1.0/groups",
                body.Where(kv => kv.Value is not null).ToDictionary(kv => kv.Key, kv => kv.Value), ct));
        t.Groups.Add(g!);
        return g!;
    }

    public async Task DeleteGroupAsync(TenantData t, GraphGroup g, CancellationToken ct = default)
    {
        await Logged(t, "GroupDelete", g.DisplayName ?? g.Id, UserInfo.KindText(UserInfo.Kind(g)), () =>
            graph.SendAsync(t.TenantId, HttpMethod.Delete, $"v1.0/groups/{g.Id}", null, ct));
        t.Groups.RemoveAll(x => x.Id == g.Id);
    }
}

public sealed class UserDetails
{
    public List<AuthMethod> Methods { get; init; } = [];
    public bool HasMfa { get; init; }
    public List<string> Groups { get; init; } = [];
    public List<string> Roles { get; init; } = [];
}

public sealed class GroupPerson
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Upn { get; init; } = "";
    public string Kind { get; init; } = "";
    public bool IsMember { get; init; }
    public bool IsOwner { get; init; }

    public string Role => IsMember && IsOwner ? Loc.T("Group_RoleBoth") : IsOwner ? Loc.T("Group_RoleOwner") : Loc.T("Group_RoleMember");
}

public sealed class NewUserRequest
{
    public string FirstName { get; init; } = "";
    public string LastName { get; init; } = "";
    public string Login { get; init; } = "";
    public string Domain { get; init; } = "";
    public string? JobTitle { get; init; }
    public string? Department { get; init; }
    public Guid? SkuId { get; init; }
}

public sealed record NewUserResult(GraphUser User, string Upn, string Password, string? LicenseNote);
