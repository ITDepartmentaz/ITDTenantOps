using ITD.TenantOps.Core.Auth;
using ITD.TenantOps.Core.Config;
using ITD.TenantOps.Core.Entra;
using ITD.TenantOps.Core.Graph;
using ITD.TenantOps.Core.Localization;
using ITD.TenantOps.Core.Logging;
using ITD.TenantOps.Core.SharePoint;

namespace ITD.TenantOps.Infrastructure;

/// <summary>Application-wide services (one instance per app run).</summary>
public sealed class AppServices
{
    private static AppServices? _current;

    public static AppServices Current => _current ?? throw new InvalidOperationException("AppServices not created");

    public AppServices(ConfigStore store)
    {
        Store = store;
        Config = store.Load();
        Auth = new AuthService(store.CacheFolder) { LoginHint = Config.OperatorUpn };
        Graph = new GraphClient((tenantId, refresh, ct) => Auth.GetAccessTokenAsync(tenantId, AuthService.GraphResource, refresh, ct));
        Log = new ActionLog(store.LogFolder) { Operator = Config.OperatorUpn ?? "" };
        Directory = new DirectoryService(Graph, Log, () => Config);
        Tenants = new TenantCache(this);
        _current = this;
    }

    public ConfigStore Store { get; }
    public AppConfig Config { get; private set; }
    public AuthService Auth { get; }
    public GraphClient Graph { get; }
    public ActionLog Log { get; }
    public DirectoryService Directory { get; }
    public TenantCache Tenants { get; }

    /// <summary>Raised after settings are saved.</summary>
    public event Action? ConfigChanged;

    public string? Operator => Auth.Account?.Username ?? Config.OperatorUpn;

    public string OutputFolder => string.IsNullOrWhiteSpace(Config.OutputFolder) ? Store.DefaultOutputFolder : Config.OutputFolder!;

    public async Task InitializeAuthAsync()
    {
        if (string.IsNullOrWhiteSpace(Config.ClientId)) return;
        await Auth.InitializeAsync(Config.ClientId!, Config.ClientKind);
        if (Auth.Account is not null) Log.Operator = Auth.Account.Username;
    }

    public void SaveConfig(AppConfig config)
    {
        Config = config;
        Store.Save(config);
        Auth.LoginHint = config.OperatorUpn;
        Log.Operator = Operator ?? "";
        Tenants.SyncWithConfig();
        ConfigChanged?.Invoke();
    }


    public SharePointClient CreateSharePointClient(string siteUrl)
    {
        var home = Config.HomeTenant?.TenantId ?? Config.HomeTenantId ?? throw new InvalidOperationException(Loc.T("Err_NoHomeTenant"));
        var host = new Uri(siteUrl).GetLeftPart(UriPartial.Authority);
        return new SharePointClient(siteUrl, (refresh, ct) => Auth.GetAccessTokenAsync(home, host, refresh, ct));
    }

    public AccessService CreateAccessService() =>
        new(Config, CreateSharePointClient(Config.SharePoint!.SiteUrl), Graph, Log);
}

/// <summary>Loaded tenants shared by the Users and Groups pages.</summary>
public sealed class TenantCache(AppServices app)
{
    private readonly Dictionary<string, TenantData> _data = new(StringComparer.OrdinalIgnoreCase);

    public event Action? Changed;

    public IReadOnlyCollection<TenantData> Loaded => app.Config.Tenants.Where(t => _data.ContainsKey(t.TenantId)).Select(t => _data[t.TenantId]).ToList();

    public TenantData? Get(string tenantId) => _data.GetValueOrDefault(tenantId);

    public async Task<TenantData> LoadAsync(TenantConfig t, CancellationToken ct = default)
    {
        var d = await app.Directory.LoadTenantAsync(t, ct);
        _data[t.TenantId] = d;
        Changed?.Invoke();
        return d;
    }

    /// <summary>Loads every configured tenant; returns "tenant: error" lines for the ones that failed.</summary>
    public async Task<List<string>> LoadAllAsync(IProgress<string>? progress, CancellationToken ct = default)
    {
        var errors = new List<string>();
        foreach (var t in app.Config.Tenants)
        {
            progress?.Report(Loc.F("Status_Loading", t.Name));
            try
            {
                _data[t.TenantId] = await app.Directory.LoadTenantAsync(t, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                errors.Add($"{t.Name}: {ex.Message.Split('\n')[0]}");
            }
        }
        Changed?.Invoke();
        return errors;
    }

    public void NotifyChanged() => Changed?.Invoke();

    public void SyncWithConfig()
    {
        foreach (var id in _data.Keys.ToList())
        {
            var cfg = app.Config.Tenants.FirstOrDefault(t => string.Equals(t.TenantId, id, StringComparison.OrdinalIgnoreCase));
            if (cfg is null) _data.Remove(id);
            else _data[id] = new TenantData
            {
                Tenant = cfg, OrgName = _data[id].OrgName, Domains = _data[id].Domains, InitialDomain = _data[id].InitialDomain,
                Skus = _data[id].Skus, SkuParts = _data[id].SkuParts, Users = _data[id].Users, Groups = _data[id].Groups,
                MeId = _data[id].MeId, Loaded = _data[id].Loaded,
            };
        }
        Changed?.Invoke();
    }

    public void Clear()
    {
        _data.Clear();
        Changed?.Invoke();
    }
}
