using ITD.TenantOps.Core.Config;
using ITD.TenantOps.Core.Localization;
using Microsoft.Identity.Client;
using Microsoft.Identity.Client.Extensions.Msal;

namespace ITD.TenantOps.Core.Auth;

/// <summary>
/// Single sign-in across tenants: one interactive login, then silent tokens for every tenant
/// (the operator is a member of the home tenant and a guest in partner tenants).
/// The MSAL token cache is encrypted with DPAPI for the current Windows user.
/// </summary>
public sealed class AuthService
{
    public const string GraphResource = "https://graph.microsoft.com";

    /// <summary>Microsoft Graph Command Line Tools: a well-known Microsoft public client (Graph only).</summary>
    public const string GraphCliClientId = "14d82eec-204b-4c2f-b7e8-296a70dab67e";

    /// <summary>Delegated Graph permissions the application needs.</summary>
    public static readonly string[] GraphPermissions =
    [
        "User.ReadWrite.All",
        "Group.ReadWrite.All",
        "GroupMember.ReadWrite.All",
        "Directory.Read.All",
        "Directory.AccessAsUser.All",
        "UserAuthenticationMethod.ReadWrite.All",
        "RoleManagement.ReadWrite.Directory",
        "User.Invite.All",
        "Reports.Read.All",
        "Policy.Read.All",
        "Organization.Read.All",
    ];

    /// <summary>Delegated SharePoint permission (folder permissions need SharePoint REST, not Graph).</summary>
    public const string SharePointPermission = "AllSites.FullControl";

    private static readonly TimeSpan InteractiveTimeout = TimeSpan.FromMinutes(3);
    private readonly SemaphoreSlim _interactiveLock = new(1, 1);
    private readonly string _cacheFolder;
    private const string CacheFile = "msal.cache";
    private IPublicClientApplication? _app;
    private MsalCacheHelper? _cacheHelper;
    private string? _clientId;
    private string _clientKind = ClientKinds.Existing;

    public AuthService(string cacheFolder)
    {
        _cacheFolder = cacheFolder;
    }

    public string? LoginHint { get; set; }

    /// <summary>Signed-in operator (null before sign-in).</summary>
    public IAccount? Account { get; private set; }

    public string? ClientId => _clientId;

    public bool SupportsSharePoint => _clientKind != ClientKinds.GraphCli;

    public async Task InitializeAsync(string clientId, string clientKind)
    {
        if (_app is not null && _clientId == clientId) return;
        _clientId = clientId;
        _clientKind = clientKind;
        (_app, _cacheHelper) = await CreateAppAsync(clientId, CacheFile);
        var accounts = (await _app.GetAccountsAsync()).ToList();
        Account = accounts.FirstOrDefault(a => string.Equals(a.Username, LoginHint, StringComparison.OrdinalIgnoreCase))
                  ?? accounts.FirstOrDefault();
    }

    private async Task<(IPublicClientApplication App, MsalCacheHelper Helper)> CreateAppAsync(string clientId, string cacheFile)
    {
        var app = PublicClientApplicationBuilder.Create(clientId)
            .WithAuthority("https://login.microsoftonline.com/organizations")
            .WithRedirectUri("http://localhost")
            .WithClientName("ITD TenantOps")
            .Build();
        Directory.CreateDirectory(_cacheFolder);
        var props = new StorageCreationPropertiesBuilder(cacheFile, _cacheFolder).Build(); // DPAPI on Windows
        var helper = await MsalCacheHelper.CreateAsync(props);
        helper.RegisterCache(app.UserTokenCache);
        return (app, helper);
    }

    private IPublicClientApplication App =>
        _app ?? throw new InvalidOperationException(Loc.T("Auth_NotInitialized"));

    private string[] ScopesFor(string resource)
    {
        resource = resource.TrimEnd('/');
        if (_clientKind == ClientKinds.GraphCli && resource == GraphResource)
            return GraphPermissions.Select(p => $"{GraphResource}/{p}").ToArray();
        return [$"{resource}/.default"];
    }

    /// <summary>Interactive sign-in (browser). Without a tenant ID the operator signs in to the home tenant.</summary>
    public async Task<AuthenticationResult> SignInAsync(string? tenantId = null, bool forceConsent = false, CancellationToken ct = default)
    {
        var result = await InteractiveAsync(ScopesFor(GraphResource), tenantId, LoginHint,
            forceConsent ? Prompt.Consent : (Account is null ? Prompt.SelectAccount : Prompt.NoPrompt), ct);
        Account = result.Account;
        LoginHint = result.Account.Username;
        return result;
    }

    /// <summary>
    /// Access token for a tenant and resource. Silent when possible, otherwise one browser window.
    /// <paramref name="forceRefresh"/> skips the cached access token, so scopes granted by a later admin consent are picked up.
    /// </summary>
    public async Task<string> GetAccessTokenAsync(string tenantId, string resource, bool forceRefresh = false, CancellationToken ct = default)
    {
        var scopes = ScopesFor(resource);
        if (Account is not null)
        {
            try
            {
                var silent = await App.AcquireTokenSilent(scopes, Account).WithTenantId(tenantId).WithForceRefresh(forceRefresh).ExecuteAsync(ct);
                return silent.AccessToken;
            }
            catch (MsalUiRequiredException)
            {
                // consent for this tenant or a fresh sign-in is needed: fall through to interactive
            }
        }
        var r = await InteractiveAsync(scopes, tenantId, LoginHint, Prompt.NoPrompt, ct);
        if (!string.IsNullOrEmpty(r.TenantId) && !string.Equals(r.TenantId, tenantId, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(Loc.F("Auth_WrongTenant", r.TenantId));
        Account ??= r.Account;
        return r.AccessToken;
    }

    private async Task<AuthenticationResult> InteractiveAsync(string[] scopes, string? tenantId, string? loginHint,
        Prompt prompt, CancellationToken ct)
    {
        await _interactiveLock.WaitAsync(ct);
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(InteractiveTimeout);
            var b = App.AcquireTokenInteractive(scopes)
                .WithUseEmbeddedWebView(false)
                .WithSystemWebViewOptions(BrowserPages())
                .WithPrompt(prompt);
            if (!string.IsNullOrEmpty(tenantId)) b = b.WithTenantId(tenantId);
            if (!string.IsNullOrEmpty(loginHint) && prompt != Prompt.SelectAccount) b = b.WithLoginHint(loginHint);
            try
            {
                return await b.ExecuteAsync(cts.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new TimeoutException(Loc.T("Auth_Timeout"));
            }
        }
        finally
        {
            _interactiveLock.Release();
        }
    }

    /// <summary>
    /// Sign in as a different account (for example a partner tenant's own administrator) without touching
    /// the operator session. The temporary account is removed from the cache afterwards.
    /// </summary>
    public async Task<TemporarySession> SignInOtherAccountAsync(string tenantId, CancellationToken ct = default)
    {
        var r = await InteractiveAsync(ScopesFor(GraphResource), tenantId, null, Prompt.SelectAccount, ct);
        if (!string.IsNullOrEmpty(r.TenantId) && !string.Equals(r.TenantId, tenantId, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(Loc.F("Auth_WrongTenant", r.TenantId));
        var isOperator = Account is not null && r.Account.HomeAccountId?.Identifier == Account.HomeAccountId?.Identifier;
        return new TemporarySession(r.AccessToken, r.Account.Username, async () =>
        {
            if (!isOperator) await App.RemoveAsync(r.Account);
        });
    }

    /// <summary>
    /// Token from the Microsoft Graph Command Line Tools client, used only once to create the app registration.
    /// </summary>
    public async Task<string> GetBootstrapTokenAsync(string? tenantId, CancellationToken ct = default)
    {
        var (boot, _) = await CreateAppAsync(GraphCliClientId, "msal.bootstrap.cache");
        string[] scopes = [$"{GraphResource}/Application.ReadWrite.All", $"{GraphResource}/DelegatedPermissionGrant.ReadWrite.All"];
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(InteractiveTimeout);
        var b = boot.AcquireTokenInteractive(scopes)
            .WithUseEmbeddedWebView(false)
            .WithSystemWebViewOptions(BrowserPages())
            .WithPrompt(Prompt.SelectAccount);
        if (!string.IsNullOrEmpty(tenantId)) b = b.WithTenantId(tenantId);
        var r = await b.ExecuteAsync(cts.Token);
        foreach (var a in await boot.GetAccountsAsync()) await boot.RemoveAsync(a);
        LoginHint ??= r.Account.Username;
        return r.AccessToken;
    }

    /// <summary>
    /// Replaces the cached access tokens of a tenant with fresh ones (after admin consent or a permission change),
    /// for Graph and, when given, a SharePoint host.
    /// </summary>
    public async Task RefreshTokensAsync(string tenantId, string? sharePointHost = null, CancellationToken ct = default)
    {
        await GetAccessTokenAsync(tenantId, GraphResource, forceRefresh: true, ct);
        if (!string.IsNullOrEmpty(sharePointHost) && SupportsSharePoint)
            await GetAccessTokenAsync(tenantId, sharePointHost, forceRefresh: true, ct);
    }

    /// <summary>
    /// Signs out: removes every account and token from memory and deletes the encrypted cache file,
    /// so the next sign-in starts with no tokens issued earlier.
    /// </summary>
    public async Task SignOutAsync()
    {
        Account = null;
        if (_app is null)
        {
            DeleteCacheFile();
            return;
        }
        foreach (var a in await _app.GetAccountsAsync()) await _app.RemoveAsync(a);
        _cacheHelper?.UnregisterCache(_app.UserTokenCache);
        DeleteCacheFile();
        // a new client instance has an empty in-memory cache bound to the (now empty) file
        (_app, _cacheHelper) = await CreateAppAsync(_clientId!, CacheFile);
    }

    /// <summary>Path of the encrypted token cache (for tests and diagnostics).</summary>
    public string CachePath => Path.Combine(_cacheFolder, CacheFile);

    private void DeleteCacheFile()
    {
        foreach (var f in new[] { CachePath, CachePath + ".lockfile" })
        {
            try
            {
                if (File.Exists(f)) File.Delete(f);
            }
            catch (IOException)
            {
                // the lock file may be held briefly by another instance; the cache itself was emptied above
            }
        }
    }

    private static SystemWebViewOptions BrowserPages() => new()
    {
        HtmlMessageSuccess = Page(Loc.T("Auth_BrowserSuccess")),
        HtmlMessageError = Page(Loc.T("Auth_BrowserError") + " {0} {1}"),
    };

    private static string Page(string text) =>
        "<!doctype html><html><head><meta charset=\"utf-8\"><title>ITD TenantOps</title></head>" +
        "<body style=\"font-family:Segoe UI,sans-serif;margin:48px;color:#242424\"><p style=\"font-size:16px\">" +
        System.Net.WebUtility.HtmlEncode(text).Replace("{0}", "{0}").Replace("{1}", "{1}") + "</p></body></html>";
}

/// <summary>Token of a temporary second account; dispose to forget the account.</summary>
public sealed class TemporarySession(string accessToken, string username, Func<Task> cleanup) : IAsyncDisposable
{
    public string AccessToken { get; } = accessToken;
    public string Username { get; } = username;
    public ValueTask DisposeAsync() => new(cleanup());
}
