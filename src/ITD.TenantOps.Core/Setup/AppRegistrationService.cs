using ITD.TenantOps.Core.Auth;
using ITD.TenantOps.Core.Graph;
using ITD.TenantOps.Core.Localization;

namespace ITD.TenantOps.Core.Setup;

/// <summary>
/// Creates the multi-tenant public-client app registration in the home tenant and grants admin consent there.
/// Runs once, with a token from the Microsoft Graph Command Line Tools client (Application.ReadWrite.All).
/// Partner tenants consent on the first sign-in of a Global Administrator into each of them.
/// </summary>
public static class AppRegistrationService
{
    public const string GraphAppId = "00000003-0000-0000-c000-000000000000";
    public const string SharePointAppId = "00000003-0000-0ff1-ce00-000000000000";
    public const string DefaultDisplayName = "ITD TenantOps";

    private sealed class ServicePrincipal
    {
        public string Id { get; set; } = "";
        public string? AppId { get; set; }
        public List<PermissionScope>? Oauth2PermissionScopes { get; set; }
    }

    private sealed class PermissionScope
    {
        public Guid Id { get; set; }
        public string? Value { get; set; }
    }

    private sealed class Application
    {
        public string Id { get; set; } = "";
        public string AppId { get; set; } = "";
    }

    public static async Task<string> CreateAsync(string accessToken, string tenantId, string displayName,
        IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var graph = GraphClient.WithToken(accessToken);

        progress?.Report(Loc.T("AppReg_ReadingPermissions"));
        var graphSp = await graph.GetAsync<ServicePrincipal>(tenantId,
            $"v1.0/servicePrincipals(appId='{GraphAppId}')?$select=id,appId,oauth2PermissionScopes", ct);
        ServicePrincipal? spoSp = null;
        try
        {
            spoSp = await graph.GetAsync<ServicePrincipal>(tenantId,
                $"v1.0/servicePrincipals(appId='{SharePointAppId}')?$select=id,appId,oauth2PermissionScopes", ct);
        }
        catch (GraphException)
        {
            // tenant without SharePoint Online: Graph permissions only
        }

        var graphScopes = AuthService.GraphPermissions
            .Select(p => graphSp.Oauth2PermissionScopes?.FirstOrDefault(s => s.Value == p))
            .OfType<PermissionScope>().ToList();
        var spoScope = spoSp?.Oauth2PermissionScopes?.FirstOrDefault(s => s.Value == AuthService.SharePointPermission);

        var access = new List<object>
        {
            new { resourceAppId = GraphAppId, resourceAccess = graphScopes.Select(s => new { id = s.Id, type = "Scope" }).ToArray() },
        };
        if (spoScope is not null)
            access.Add(new { resourceAppId = SharePointAppId, resourceAccess = new[] { new { id = spoScope.Id, type = "Scope" } } });

        progress?.Report(Loc.T("AppReg_Creating"));
        var app = await graph.SendAsync<Application>(tenantId, HttpMethod.Post, "v1.0/applications", new
        {
            displayName,
            signInAudience = "AzureADMultipleOrgs",
            isFallbackPublicClient = true,
            publicClient = new { redirectUris = new[] { "http://localhost" } },
            requiredResourceAccess = access,
        }, ct) ?? throw new InvalidOperationException(Loc.T("AppReg_Failed"));

        progress?.Report(Loc.T("AppReg_CreatingSp"));
        ServicePrincipal? sp = null;
        for (var i = 1; i <= 6 && sp is null; i++)
        {
            try
            {
                sp = await graph.SendAsync<ServicePrincipal>(tenantId, HttpMethod.Post, "v1.0/servicePrincipals", new { appId = app.AppId }, ct);
            }
            catch (GraphException) when (i < 6)
            {
                await Task.Delay(TimeSpan.FromSeconds(5), ct); // new application not replicated yet
            }
        }

        progress?.Report(Loc.T("AppReg_Consent"));
        await graph.SendAsync(tenantId, HttpMethod.Post, "v1.0/oauth2PermissionGrants", new
        {
            clientId = sp!.Id, consentType = "AllPrincipals", resourceId = graphSp.Id,
            scope = string.Join(' ', graphScopes.Select(s => s.Value)),
        }, ct);
        if (spoSp is not null && spoScope is not null)
        {
            await graph.SendAsync(tenantId, HttpMethod.Post, "v1.0/oauth2PermissionGrants", new
            {
                clientId = sp.Id, consentType = "AllPrincipals", resourceId = spoSp.Id, scope = spoScope.Value,
            }, ct);
        }
        return app.AppId;
    }

    /// <summary>URL where a Global Administrator of any tenant grants consent for the whole organization.</summary>
    public static string AdminConsentUrl(string tenantId, string clientId) =>
        $"https://login.microsoftonline.com/{tenantId}/adminconsent?client_id={clientId}&redirect_uri={Uri.EscapeDataString("http://localhost")}";
}
