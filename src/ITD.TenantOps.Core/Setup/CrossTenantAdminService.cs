using ITD.TenantOps.Core.Auth;
using ITD.TenantOps.Core.Config;
using ITD.TenantOps.Core.Graph;
using ITD.TenantOps.Core.Localization;
using ITD.TenantOps.Core.Logging;
using ITD.TenantOps.Core.Reports;

namespace ITD.TenantOps.Core.Setup;

public sealed class AdminCheckResult
{
    public string Tenant { get; init; } = "";
    public string Org { get; init; } = "";
    public string Account { get; init; } = "";
    public string UserType { get; init; } = "";
    public List<string> Roles { get; init; } = [];
    public bool IsGlobalAdmin { get; init; }
    public string? Error { get; init; }
}

public sealed class AdminSetupResult
{
    public string Tenant { get; init; } = "";
    public string SignedInAs { get; init; } = "";
    public string GuestState { get; init; } = "";
    public string RoleState { get; init; } = "";
    public string AcceptUrl { get; init; } = "";
}

/// <summary>
/// Makes the operator a guest Global Administrator in a partner tenant (invitation without e-mail + role),
/// signing in once as that tenant's own administrator; and checks the result with the operator's own sign-in.
/// </summary>
public sealed class CrossTenantAdminService(AuthService auth, GraphClient operatorGraph, ActionLog log)
{
    /// <summary>Uses the operator's single sign-in: can the operator enter the tenant, and which roles does it have.</summary>
    public async Task<AdminCheckResult> CheckAsync(TenantConfig t, CancellationToken ct = default)
    {
        try
        {
            var org = (await operatorGraph.GetAsync<GraphPage<Organization>>(t.TenantId, "v1.0/organization?$select=displayName", ct)).Value?.FirstOrDefault();
            var me = await operatorGraph.GetAsync<GraphUser>(t.TenantId, "v1.0/me?$select=id,userPrincipalName,userType", ct);
            var f = GraphClient.Escape($"principalId eq '{me.Id}'");
            var ra = await operatorGraph.GetAllAsync<RoleAssignment>(t.TenantId, $"v1.0/roleManagement/directory/roleAssignments?$filter={f}&$expand=roleDefinition", ct);
            return new AdminCheckResult
            {
                Tenant = t.Name, Org = org?.DisplayName ?? "", Account = me.UserPrincipalName ?? "", UserType = me.UserType ?? "",
                Roles = ra.Select(r => r.RoleDefinition?.DisplayName ?? r.RoleDefinitionId).Distinct().Order().ToList(),
                IsGlobalAdmin = ra.Any(r => string.Equals(r.RoleDefinition?.TemplateId ?? r.RoleDefinitionId, TenantReportService.GlobalAdminTemplateId, StringComparison.OrdinalIgnoreCase)),
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new AdminCheckResult { Tenant = t.Name, Error = ex.Message.Split('\n')[0] };
        }
    }

    /// <summary>
    /// Opens a sign-in for the partner tenant's own administrator, invites <paramref name="operatorEmail"/> as a guest
    /// (no e-mail is sent) and assigns Global Administrator. The temporary sign-in is forgotten afterwards.
    /// </summary>
    public async Task<AdminSetupResult> SetupAsync(TenantConfig t, string operatorEmail, string guestDisplayName,
        IProgress<string>? progress, CancellationToken ct = default)
    {
        progress?.Report(Loc.F("CrossAdmin_SignInLocal", t.Name));
        await using var session = await auth.SignInOtherAccountAsync(t.TenantId, ct);
        var g = GraphClient.WithToken(session.AccessToken);
        var tid = t.TenantId;
        string guestState, roleState;
        var acceptUrl = $"https://myapps.microsoft.com/?tenantid={tid}";
        try
        {
            var f = GraphClient.Escape($"mail eq {GraphClient.Literal(operatorEmail)}");
            var existing = (await g.GetAsync<GraphPage<GraphUser>>(tid, $"v1.0/users?$filter={f}&$select=id,userPrincipalName,externalUserState", ct)).Value?.FirstOrDefault();
            string uid;
            if (existing is not null)
            {
                uid = existing.Id;
                guestState = Loc.F("CrossAdmin_GuestExists", existing.ExternalUserState ?? "");
            }
            else
            {
                progress?.Report(Loc.T("CrossAdmin_Inviting"));
                var inv = await g.SendAsync<Invitation>(tid, HttpMethod.Post, "v1.0/invitations", new
                {
                    invitedUserEmailAddress = operatorEmail,
                    invitedUserDisplayName = guestDisplayName,
                    inviteRedirectUrl = acceptUrl,
                    sendInvitationMessage = false,
                }, ct);
                uid = inv?.InvitedUser?.Id ?? throw new InvalidOperationException(Loc.T("CrossAdmin_InviteFailed"));
                guestState = Loc.T("CrossAdmin_GuestInvited");
            }

            var af = GraphClient.Escape($"principalId eq '{uid}' and roleDefinitionId eq '{TenantReportService.GlobalAdminTemplateId}'");
            var has = (await g.GetAsync<GraphPage<RoleAssignment>>(tid, $"v1.0/roleManagement/directory/roleAssignments?$filter={af}", ct)).Value?.Count > 0;
            if (has)
            {
                roleState = Loc.T("CrossAdmin_RoleExists");
            }
            else
            {
                // a new guest becomes visible to role management after a short delay
                for (var i = 1; ; i++)
                {
                    try
                    {
                        progress?.Report(Loc.F("CrossAdmin_AssigningRole", i));
                        await g.SendAsync(tid, HttpMethod.Post, "v1.0/roleManagement/directory/roleAssignments", new
                        {
                            principalId = uid, roleDefinitionId = TenantReportService.GlobalAdminTemplateId, directoryScopeId = "/",
                        }, ct);
                        break;
                    }
                    catch (GraphException) when (i < 12)
                    {
                        await Task.Delay(TimeSpan.FromSeconds(10), ct);
                    }
                }
                roleState = Loc.T("CrossAdmin_RoleAssigned");
            }
            log.Write(t.Name, "CrossTenantAdmin", operatorEmail, $"{guestState}; {roleState}; signed in as {session.Username}");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.Write(t.Name, "CrossTenantAdmin", operatorEmail, $"signed in as {session.Username}", ex);
            throw;
        }
        return new AdminSetupResult { Tenant = t.Name, SignedInAs = session.Username, GuestState = guestState, RoleState = roleState, AcceptUrl = acceptUrl };
    }
}
