using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ITD.TenantOps.Core.Auth;
using ITD.TenantOps.Core.Config;
using ITD.TenantOps.Core.Graph;
using ITD.TenantOps.Core.Localization;
using ITD.TenantOps.Core.Setup;
using ITD.TenantOps.Core.SharePoint;
using ITD.TenantOps.Infrastructure;

namespace ITD.TenantOps.ViewModels;

public enum SettingsSection
{
    Registration,
    Tenants,
    Organization,
    SharePoint,
    Partners,
}

public sealed partial class LevelMapping(AccessLevel level) : ObservableObject
{
    public AccessLevel Level { get; } = level;
    public string Text => AccessLevels.Text(Level);
    [ObservableProperty] private string _roleName = "";
}

/// <summary>
/// Settings page and first-run wizard. Edits a working copy of the configuration; nothing is stored until Save.
/// </summary>
public sealed partial class SettingsViewModel : PageViewModel
{
    private static readonly string[] Palette = ["#0F6CBD", "#C239B3", "#107C10", "#CA5010", "#8764B8", "#038387", "#986F0B", "#4F6BED", "#D13438", "#69797E"];

    private AppConfig _work = new();
    private List<SpRoleDefinition> _roleDefs = [];

    public SettingsViewModel(bool wizard = false)
    {
        IsWizard = wizard;
        Reset();
    }

    public override string Title => Loc.T("Nav_Settings");
    public override string Subtitle => Loc.F("Settings_Subtitle", App.Store.ConfigPath);

    public bool IsWizard { get; }

    // ---------------------------------------------------------------- sections (wizard shows one at a time)

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowRegistration), nameof(ShowTenants), nameof(ShowOrganization), nameof(ShowSharePoint), nameof(ShowPartners))]
    private SettingsSection? _onlySection;

    public bool ShowRegistration => OnlySection is null or SettingsSection.Registration;
    public bool ShowTenants => OnlySection is null or SettingsSection.Tenants;
    public bool ShowOrganization => OnlySection is null or SettingsSection.Organization;
    public bool ShowSharePoint => OnlySection is null or SettingsSection.SharePoint;
    public bool ShowPartners => OnlySection is null or SettingsSection.Partners;

    // ---------------------------------------------------------------- registration and sign-in

    public IReadOnlyList<Option<string>> ClientKindOptions { get; } =
    [
        new(Loc.T("ClientKind_Created"), ClientKinds.Created),
        new(Loc.T("ClientKind_Existing"), ClientKinds.Existing),
        new(Loc.T("ClientKind_GraphCli"), ClientKinds.GraphCli),
    ];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsGraphCli), nameof(CanEditClientId))]
    private Option<string>? _clientKind;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SignInCommand), nameof(OpenConsentCommand))]
    private string _clientId = "";

    [ObservableProperty] private string _signedInText = "";

    public bool IsGraphCli => ClientKind?.Value == ClientKinds.GraphCli;
    public bool CanEditClientId => !IsGraphCli;

    partial void OnClientKindChanged(Option<string>? value)
    {
        if (value?.Value == ClientKinds.GraphCli) ClientId = AuthService.GraphCliClientId;
        else if (ClientId == AuthService.GraphCliClientId) ClientId = "";
    }

    // ---------------------------------------------------------------- tenants

    public ObservableCollection<TenantConfig> Tenants { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveTenantCommand), nameof(RenameTenantCommand), nameof(MoveUpCommand), nameof(MoveDownCommand),
        nameof(TestTenantCommand), nameof(OpenConsentCommand))]
    private TenantConfig? _selectedTenant;

    // ---------------------------------------------------------------- organization

    [ObservableProperty] private string _internalDomains = "";
    [ObservableProperty] private string _usageLocation = "";
    [ObservableProperty] private string _outputFolder = "";


    // ---------------------------------------------------------------- SharePoint

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConnectSiteCommand))]
    private string _siteUrl = "";

    public ObservableCollection<SpList> Libraries { get; } = [];
    [ObservableProperty] private SpList? _selectedLibrary;
    [ObservableProperty] private string _libraryText = "";
    [ObservableProperty] private string _folderPrefix = "SP-Site";
    [ObservableProperty] private string _companyPrefix = "SP-Site";
    public ObservableCollection<string> RoleNames { get; } = [];
    public ObservableCollection<LevelMapping> Levels { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CreateNoDeleteLevelCommand), nameof(CreateEntryGroupCommand))]
    private bool _siteConnected;

    partial void OnSelectedLibraryChanged(SpList? value)
    {
        if (value is not null) LibraryText = $"{value.Title} ({value.RootFolder?.ServerRelativeUrl})";
    }

    // ---------------------------------------------------------------- partners and always-read

    public ObservableCollection<PartnerCompany> Partners { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(EditPartnerCommand), nameof(RemovePartnerCommand), nameof(CreateEntryGroupCommand))]
    private PartnerCompany? _selectedPartner;

    public ObservableCollection<UserRef> AlwaysRead { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveAlwaysReadCommand))]
    private UserRef? _selectedAlwaysRead;

    // ================================================================ load / save

    public override Task ActivateAsync()
    {
        if (!IsWizard) Reset();
        return Task.CompletedTask;
    }

    [RelayCommand]
    private void Reset()
    {
        _work = ConfigStore.Clone(App.Config);
        ClientKind = string.IsNullOrEmpty(_work.ClientId)
            ? ClientKindOptions[0] // new setup: suggest creating an own registration
            : ClientKindOptions.FirstOrDefault(o => o.Value == _work.ClientKind) ?? ClientKindOptions[0];
        ClientId = _work.ClientId ?? (ClientKind.Value == ClientKinds.GraphCli ? AuthService.GraphCliClientId : "");
        UpdateSignedIn();

        Tenants.Clear();
        foreach (var t in _work.Tenants) Tenants.Add(t);

        InternalDomains = string.Join(", ", _work.InternalDomains);
        UsageLocation = _work.UsageLocation;
        OutputFolder = _work.OutputFolder ?? "";

        var sp = _work.SharePoint ?? new SharePointConfig();
        SiteUrl = sp.SiteUrl;
        Libraries.Clear();
        SelectedLibrary = null;
        LibraryText = sp.LibraryTitle.Length > 0 ? $"{sp.LibraryTitle} ({sp.LibraryRootUrl})" : "";
        FolderPrefix = sp.FolderGroupPrefix;
        CompanyPrefix = sp.CompanyGroupPrefix;
        RoleNames.Clear();
        Levels.Clear();
        foreach (var lvl in AccessLevels.All)
        {
            var name = sp.Levels.GetValueOrDefault(lvl)?.Name ?? "";
            if (name.Length > 0 && !RoleNames.Contains(name)) RoleNames.Add(name);
            Levels.Add(new LevelMapping(lvl) { RoleName = name });
        }
        _roleDefs = [];
        SiteConnected = false;

        Partners.Clear();
        foreach (var p in _work.Partners) Partners.Add(p);
        AlwaysRead.Clear();
        foreach (var u in _work.AlwaysRead) AlwaysRead.Add(u);
    }

    private void UpdateSignedIn() =>
        SignedInText = App.Auth.Account is { } a && App.Auth.ClientId == ClientId.Trim()
            ? Loc.F("Settings_SignedInAs", a.Username)
            : Loc.T("Settings_NotSignedIn");

    /// <summary>Collects the edited values into a new configuration; returns an error text when something is invalid.</summary>
    private string? Build(out AppConfig cfg)
    {
        cfg = ConfigStore.Clone(_work);
        cfg.ClientKind = ClientKind?.Value ?? ClientKinds.Existing;
        cfg.ClientId = ClientId.Trim();
        if (cfg.ClientId.Length > 0 && !Guid.TryParse(cfg.ClientId, out _)) return Loc.T("Err_ClientIdFormat");
        cfg.Tenants = [.. Tenants];
        cfg.InternalDomains = SplitList(InternalDomains);
        cfg.UsageLocation = UsageLocation.Trim().ToUpperInvariant();
        if (cfg.UsageLocation.Length is not (0 or 2)) return Loc.T("Err_UsageLocation");
        cfg.OutputFolder = string.IsNullOrWhiteSpace(OutputFolder) ? null : OutputFolder.Trim();

        var url = SiteUrl.Trim().TrimEnd('/');
        if (url.Length == 0)
        {
            cfg.SharePoint = null;
        }
        else
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps) return Loc.T("Err_SiteUrl");
            var sp = cfg.SharePoint ?? new SharePointConfig();
            if (!string.Equals(sp.SiteUrl, url, StringComparison.OrdinalIgnoreCase) && SelectedLibrary is null)
            {
                sp.LibraryId = sp.LibraryTitle = sp.LibraryRootUrl = "";
            }
            sp.SiteUrl = url;
            if (SelectedLibrary is { } lib)
            {
                sp.LibraryId = lib.Id.ToString();
                sp.LibraryTitle = lib.Title;
                sp.LibraryRootUrl = lib.RootFolder?.ServerRelativeUrl ?? "";
            }
            if (!AccessPlanner.IsValidPrefix(FolderPrefix.Trim()) || !AccessPlanner.IsValidPrefix(CompanyPrefix.Trim())) return Loc.T("Err_Prefix");
            sp.FolderGroupPrefix = FolderPrefix.Trim();
            sp.CompanyGroupPrefix = CompanyPrefix.Trim();
            foreach (var m in Levels)
            {
                var def = _roleDefs.FirstOrDefault(d => string.Equals(d.Name, m.RoleName, StringComparison.OrdinalIgnoreCase));
                var old = sp.Levels.GetValueOrDefault(m.Level);
                sp.Levels[m.Level] = new RoleDefinitionRef
                {
                    Name = m.RoleName.Trim(),
                    Id = def?.Id ?? (string.Equals(old?.Name, m.RoleName.Trim(), StringComparison.OrdinalIgnoreCase) ? old!.Id : 0),
                };
            }
            cfg.SharePoint = sp;
        }
        cfg.Partners = [.. Partners];
        cfg.AlwaysRead = [.. AlwaysRead];
        if (cfg.Tenants.Count > 0 && !cfg.Tenants.Any(t => t.IsHome) && cfg.HomeTenantId is { } home)
        {
            foreach (var t in cfg.Tenants) t.IsHome = string.Equals(t.TenantId, home, StringComparison.OrdinalIgnoreCase);
        }
        return null;
    }

    private static List<string> SplitList(string text) =>
        text.Split([',', ';', ' ', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(TenantResolver.NormalizeDomain).Where(d => d.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Validates and stores the configuration. Returns false (after showing why) when it cannot be saved.</summary>
    public bool TrySave()
    {
        var err = Build(out var cfg);
        if (err is not null)
        {
            Dialogs.Error(err);
            return false;
        }
        App.SaveConfig(cfg);
        _work = ConfigStore.Clone(cfg);
        return true;
    }

    [RelayCommand]
    private void Save()
    {
        if (TrySave()) Status = Loc.T("Settings_Saved");
    }

    /// <summary>Validation for one wizard step; null when the step is complete.</summary>
    public string? ValidateStep(SettingsSection s) => s switch
    {
        SettingsSection.Registration when string.IsNullOrWhiteSpace(ClientId) => Loc.T("Wizard_NeedClientId"),
        SettingsSection.Registration when App.Auth.Account is null => Loc.T("Wizard_NeedSignIn"),
        SettingsSection.Tenants when Tenants.Count == 0 => Loc.T("Wizard_NeedTenant"),
        _ => Build(out _),
    };

    // ================================================================ registration commands

    [RelayCommand]
    private async Task CreateRegistrationAsync()
    {
        if (!Dialogs.Confirm(Loc.T("Cmd_CreateRegistration"), Loc.T("Confirm_CreateRegistration"),
                [Loc.T("AppReg_Line1"), Loc.T("AppReg_Line2"), Loc.T("AppReg_Line3")], Loc.T("Btn_Create"),
                warning: Loc.T("AppReg_Warning"))) return;
        await RunAsync(Loc.T("AppReg_SigningIn"), async p =>
        {
            var token = await App.Auth.GetBootstrapTokenAsync(_work.HomeTenantId);
            var tid = TokenInfo.TenantId(token) ?? throw new InvalidOperationException(Loc.T("AppReg_Failed"));
            var appId = await AppRegistrationService.CreateAsync(token, tid, "ITD TenantOps", p);
            App.Log.Write(tid, "AppRegistrationCreate", appId, "");
            _work.HomeTenantId = tid;
            ClientKind = ClientKindOptions.First(o => o.Value == ClientKinds.Created);
            ClientId = appId;
            Dialogs.Info(Loc.T("Cmd_CreateRegistration"), Loc.F("AppReg_Done", appId), [Loc.T("AppReg_Replication")]);
        });
    }

    private bool HasClientId() => Guid.TryParse(ClientId.Trim(), out _);

    [RelayCommand(CanExecute = nameof(HasClientId))]
    private async Task SignInAsync()
    {
        await RunAsync(Loc.T("Settings_SigningIn"), async () =>
        {
            App.Auth.LoginHint = _work.OperatorUpn;
            await App.Auth.InitializeAsync(ClientId.Trim(), ClientKind?.Value ?? ClientKinds.Existing);
            var r = await App.Auth.SignInAsync();
            _work.OperatorUpn = r.Account.Username;
            App.Log.Operator = r.Account.Username;
            var tid = r.TenantId;
            if (string.IsNullOrEmpty(tid)) return;
            _work.HomeTenantId = tid;
            var home = Tenants.FirstOrDefault(t => string.Equals(t.TenantId, tid, StringComparison.OrdinalIgnoreCase));
            if (home is null)
            {
                var org = await OrgNameAsync(tid);
                var domain = r.Account.Username.Split('@').LastOrDefault() ?? "";
                home = new TenantConfig { TenantId = tid, Name = org ?? domain, Domain = domain, Color = NextColor() };
                Tenants.Insert(0, home);
            }
            foreach (var t in Tenants) t.IsHome = ReferenceEquals(t, home);
            RefreshTenants();
        });
        UpdateSignedIn();
    }

    [RelayCommand]
    private async Task SignOutAsync()
    {
        if (!Dialogs.Confirm(Loc.T("Cmd_SignOut"), Loc.T("Confirm_SignOut"), primary: Loc.T("Cmd_SignOut"))) return;
        await App.Auth.SignOutAsync();
        App.Tenants.Clear();
        UpdateSignedIn();
    }

    private async Task<string?> OrgNameAsync(string tenantId)
    {
        var page = await App.Graph.GetAsync<GraphPage<Organization>>(tenantId, "v1.0/organization?$select=id,displayName");
        return page.Value?.FirstOrDefault()?.DisplayName;
    }

    // ================================================================ tenant commands

    private bool HasTenant() => SelectedTenant is not null && !IsBusy;

    private string NextColor() => Palette.FirstOrDefault(c => Tenants.All(t => !string.Equals(t.Color, c, StringComparison.OrdinalIgnoreCase)))
                                  ?? Palette[Tenants.Count % Palette.Length];

    private void RefreshTenants()
    {
        var sel = SelectedTenant;
        var list = Tenants.ToList();
        Tenants.Clear();
        foreach (var t in list) Tenants.Add(t);
        SelectedTenant = sel;
    }

    [RelayCommand]
    private async Task AddTenantAsync()
    {
        var domain = Dialogs.Input(Loc.T("Cmd_AddTenant"), Loc.T("Tenants_Domain"), hint: Loc.T("Tenants_DomainHint"),
            validate: s => TenantResolver.NormalizeDomain(s).Contains('.') ? null : Loc.T("Err_Domain"));
        if (domain is null) return;
        domain = TenantResolver.NormalizeDomain(domain);
        string? tid = null;
        if (!await RunAsync(Loc.F("Tenants_Resolving", domain), async () => tid = await TenantResolver.ResolveAsync(domain))) return;
        var existing = Tenants.FirstOrDefault(t => string.Equals(t.TenantId, tid, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            Dialogs.Info(Loc.T("Cmd_AddTenant"), Loc.F("Tenants_AlreadyAdded", domain, existing.Name));
            SelectedTenant = existing;
            return;
        }
        var name = Dialogs.Input(Loc.T("Cmd_AddTenant"), Loc.T("Tenants_Name"), domain.Split('.')[0], Loc.F("Tenants_Resolved", domain, tid!),
            s => s.Trim().Length > 0 ? null : Loc.T("Err_Required"));
        if (name is null) return;
        var t = new TenantConfig
        {
            TenantId = tid!, Name = name.Trim(), Domain = domain, Color = NextColor(),
            IsHome = string.Equals(tid, _work.HomeTenantId, StringComparison.OrdinalIgnoreCase),
        };
        Tenants.Add(t);
        SelectedTenant = t;
    }

    [RelayCommand(CanExecute = nameof(HasTenant))]
    private void RenameTenant()
    {
        var t = SelectedTenant!;
        var name = Dialogs.Input(Loc.T("Cmd_Rename"), Loc.T("Tenants_Name"), t.Name, validate: s => s.Trim().Length > 0 ? null : Loc.T("Err_Required"));
        if (name is null) return;
        t.Name = name.Trim();
        RefreshTenants();
    }

    [RelayCommand(CanExecute = nameof(HasTenant))]
    private void RemoveTenant()
    {
        var t = SelectedTenant!;
        if (!Dialogs.Confirm(Loc.T("Cmd_RemoveTenant"), Loc.F("Confirm_RemoveTenant", t.Name), [Loc.T("Tenants_RemoveNote")],
                Loc.T("Btn_Remove"), danger: true)) return;
        Tenants.Remove(t);
        foreach (var p in Partners.Where(p => p.TenantId == t.TenantId)) p.TenantId = null;
    }

    [RelayCommand(CanExecute = nameof(HasTenant))]
    private void MoveUp() => Move(-1);

    [RelayCommand(CanExecute = nameof(HasTenant))]
    private void MoveDown() => Move(1);

    private void Move(int delta)
    {
        var t = SelectedTenant!;
        var i = Tenants.IndexOf(t);
        var j = i + delta;
        if (j < 0 || j >= Tenants.Count) return;
        Tenants.Move(i, j);
        SelectedTenant = t;
    }

    [RelayCommand(CanExecute = nameof(HasTenant))]
    private async Task TestTenantAsync()
    {
        var t = SelectedTenant!;
        if (!HasClientId()) { Dialogs.Error(Loc.T("Wizard_NeedClientId")); return; }
        string? org = null;
        if (!await RunAsync(Loc.F("Tenants_Testing", t.Name), async () =>
            {
                await App.Auth.InitializeAsync(ClientId.Trim(), ClientKind?.Value ?? ClientKinds.Existing);
                // a fresh token: one cached before admin consent would lack the newly granted scopes
                await App.Auth.RefreshTokensAsync(t.TenantId, SharePointHostFor(t));
                org = await OrgNameAsync(t.TenantId);
            })) return;
        Dialogs.Info(Loc.T("Cmd_TestTenant"), Loc.F("Tenants_TestOk", t.Name, org ?? Loc.T("Report_Unknown")));
        UpdateSignedIn();
    }

    private bool CanConsent() => SelectedTenant is not null && HasClientId();

    [RelayCommand(CanExecute = nameof(CanConsent))]
    private async Task OpenConsentAsync()
    {
        var t = SelectedTenant!;
        var url = AppRegistrationService.AdminConsentUrl(t.TenantId, ClientId.Trim());
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        // wait until the admin has finished in the browser, then replace tokens issued before the consent
        Dialogs.Info(Loc.T("Cmd_Consent"), Loc.F("Tenants_ConsentWait", t.Name));
        if (App.Auth.Account is null || !HasClientId()) return;
        if (await RunAsync(Loc.F("Tenants_RefreshingTokens", t.Name), async () =>
            {
                await App.Auth.InitializeAsync(ClientId.Trim(), ClientKind?.Value ?? ClientKinds.Existing);
                await App.Auth.RefreshTokensAsync(t.TenantId, SharePointHostFor(t));
            }))
            Status = Loc.F("Tenants_TokensRefreshed", t.Name);
    }

    /// <summary>SharePoint host whose token should be refreshed together with Graph (home tenant only).</summary>
    private string? SharePointHostFor(TenantConfig t)
    {
        if (!t.IsHome) return null;
        var url = SiteUrl.Trim();
        return Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps ? u.GetLeftPart(UriPartial.Authority) : null;
    }

    // ================================================================ organization

    [RelayCommand]
    private void BrowseOutput()
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { InitialDirectory = string.IsNullOrWhiteSpace(OutputFolder) ? App.OutputFolder : OutputFolder };
        if (dlg.ShowDialog() == true) OutputFolder = dlg.FolderName;
    }

    // ================================================================ SharePoint

    private bool CanConnectSite() => SiteUrl.Trim().StartsWith("https://", StringComparison.OrdinalIgnoreCase) && !IsBusy;

    /// <summary>A temporary access service for the edited site (settings may not be saved yet).</summary>
    private AccessService TempAccess()
    {
        var err = Build(out var cfg);
        if (err is not null) throw new InvalidOperationException(err);
        if (cfg.SharePoint is null) throw new InvalidOperationException(Loc.T("Err_NoSharePoint"));
        if (cfg.HomeTenant is null && cfg.HomeTenantId is null) throw new InvalidOperationException(Loc.T("Err_NoHomeTenant"));
        var home = cfg.HomeTenant?.TenantId ?? cfg.HomeTenantId!;
        var host = cfg.SharePoint.Host;
        var sp = new SharePointClient(cfg.SharePoint.SiteUrl, (refresh, ct) => App.Auth.GetAccessTokenAsync(home, host, refresh, ct));
        return new AccessService(cfg, sp, App.Graph, App.Log);
    }

    [RelayCommand(CanExecute = nameof(CanConnectSite))]
    private async Task ConnectSiteAsync()
    {
        if (!App.Auth.SupportsSharePoint) { Dialogs.Error(Loc.T("Err_GraphCliNoSharePoint")); return; }
        await RunAsync(Loc.T("Settings_Connecting"), async () =>
        {
            var svc = TempAccess();
            var libs = await svc.GetLibrariesAsync();
            _roleDefs = await svc.GetRoleDefinitionsAsync();
            Libraries.Clear();
            foreach (var l in libs.OrderBy(l => l.Title)) Libraries.Add(l);
            var cur = _work.SharePoint?.LibraryId;
            SelectedLibrary = Libraries.FirstOrDefault(l => l.Id.ToString().Equals(cur, StringComparison.OrdinalIgnoreCase))
                              ?? AccessPlanner.DefaultLibrary(Libraries);
            SyncRoleNames();
            SuggestPrefixes();
            SiteConnected = true;
        });
    }

    /// <summary>
    /// First setup only: while both prefixes are still the untouched default, propose one based on the site name,
    /// so groups are not all named after the placeholder "SP-Site".
    /// </summary>
    private void SuggestPrefixes()
    {
        var def = new SharePointConfig().FolderGroupPrefix;
        if (_work.SharePoint is not null || FolderPrefix != def || CompanyPrefix != def) return;
        if (AccessPlanner.SuggestPrefix(SiteUrl) is not { } p) return;
        FolderPrefix = CompanyPrefix = p;
    }


    private void SyncRoleNames()
    {
        var keep = Levels.Select(l => l.RoleName).ToList();
        RoleNames.Clear();
        foreach (var d in _roleDefs.Where(d => !d.Hidden).OrderBy(d => d.Name)) RoleNames.Add(d.Name);
        for (var i = 0; i < Levels.Count; i++)
        {
            if (keep[i].Length > 0 && !RoleNames.Contains(keep[i])) RoleNames.Add(keep[i]);
            Levels[i].RoleName = keep[i];
        }
    }

    private bool CanSiteWrite() => SiteConnected && !IsBusy;

    [RelayCommand(CanExecute = nameof(CanSiteWrite))]
    private async Task CreateNoDeleteLevelAsync()
    {
        var map = Levels.First(l => l.Level == AccessLevel.NoDelete);
        var name = map.RoleName.Length > 0 ? map.RoleName : "Contribute without Delete";
        if (_roleDefs.Any(d => string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            Dialogs.Info(Loc.T("Cmd_CreateNoDelete"), Loc.F("Settings_LevelExists", name));
            return;
        }
        if (!Dialogs.Confirm(Loc.T("Cmd_CreateNoDelete"), Loc.F("Confirm_CreateNoDelete", name, SiteUrl.Trim()), [Loc.T("Level_NoDeleteDescription")],
                Loc.T("Btn_Create"))) return;
        await RunAsync(Loc.T("Settings_CreatingLevel"), async () =>
        {
            var svc = TempAccess();
            var def = await svc.CreateNoDeleteLevelAsync(name);
            _roleDefs.Add(def);
            SyncRoleNames();
            map.RoleName = def.Name;
        });
    }

    // ================================================================ partners

    private bool HasPartner() => SelectedPartner is not null && !IsBusy;

    private PartnerCompany? ShowPartnerForm(PartnerCompany? p)
    {
        var f = new FormBuilder();
        var name = f.Text(Loc.T("Partners_Name"), p?.Name ?? "");
        var domains = f.Text(Loc.T("Partners_Domains"), string.Join(", ", p?.Domains ?? []), Loc.T("Partners_DomainsHint"));
        var group = f.Text(Loc.T("Partners_EntryGroup"), p?.EntryGroupName ?? "", Loc.F("Partners_EntryGroupHint", CompanyPrefix.Trim()));
        object none = Loc.T("Partners_NoTenant");
        var tenantItems = new List<object> { none };
        tenantItems.AddRange(Tenants);
        var sel = p?.TenantId is { } tid ? Math.Max(0, Tenants.ToList().FindIndex(t => t.TenantId == tid) + 1) : 0;
        var tenant = f.Combo(Loc.T("Partners_Tenant"), tenantItems, sel);
        name.TextChanged += (_, _) =>
        {
            if (p is null) group.Text = $"{CompanyPrefix.Trim()}-{UserFilterSafe(name.Text)}";
        };
        if (!f.Show(p is null ? Loc.T("Cmd_AddPartner") : Loc.T("Cmd_EditPartner"), p is null ? Loc.T("Btn_Add") : Loc.T("Btn_Save"), () =>
            {
                if (name.Text.Trim().Length == 0) return Loc.T("Err_Required");
                if (SplitList(domains.Text).Count == 0) return Loc.T("Err_Domain");
                return null;
            })) return null;
        return new PartnerCompany
        {
            Name = name.Text.Trim(),
            Domains = SplitList(domains.Text).Select(d => d.ToLowerInvariant()).ToList(),
            EntryGroupName = group.Text.Trim(),
            TenantId = tenant.SelectedItem is TenantConfig t ? t.TenantId : null,
        };
    }

    private static string UserFilterSafe(string s) => new(s.Trim().Where(c => char.IsLetterOrDigit(c) || c is '-' or '_').ToArray());

    [RelayCommand]
    private void AddPartner()
    {
        var p = ShowPartnerForm(null);
        if (p is null) return;
        Partners.Add(p);
        SelectedPartner = p;
    }

    [RelayCommand(CanExecute = nameof(HasPartner))]
    private void EditPartner()
    {
        var old = SelectedPartner!;
        var p = ShowPartnerForm(old);
        if (p is null) return;
        Partners[Partners.IndexOf(old)] = p;
        SelectedPartner = p;
    }

    [RelayCommand(CanExecute = nameof(HasPartner))]
    private void RemovePartner()
    {
        var p = SelectedPartner!;
        if (!Dialogs.Confirm(Loc.T("Cmd_RemovePartner"), Loc.F("Confirm_RemovePartner", p.Name), [Loc.T("Partners_RemoveNote")],
                Loc.T("Btn_Remove"), danger: true)) return;
        Partners.Remove(p);
    }

    private bool CanCreateEntryGroup() => SiteConnected && SelectedPartner is { EntryGroupName.Length: > 0 } && !IsBusy;

    [RelayCommand(CanExecute = nameof(CanCreateEntryGroup))]
    private async Task CreateEntryGroupAsync()
    {
        var p = SelectedPartner!;
        if (!Dialogs.Confirm(Loc.T("Cmd_CreateEntryGroup"), Loc.F("Confirm_CreateEntryGroup", p.EntryGroupName, p.Name),
                [Loc.F("Partners_EntryLine1", p.EntryGroupName), Loc.F("Partners_EntryLine2", SiteUrl.Trim())], Loc.T("Btn_Create"))) return;
        await RunAsync(Loc.T("Settings_CreatingGroup"), async () =>
        {
            var svc = TempAccess();
            await svc.ConnectSiteGroupsAsync();
            await svc.LoadCompanyGroupsAsync();
            if (svc.CompanyGroups.ContainsKey(p.EntryGroupName))
            {
                Dialogs.Info(Loc.T("Cmd_CreateEntryGroup"), Loc.F("Partners_GroupExists", p.EntryGroupName));
                return;
            }
            await svc.CreateCompanyGroupAsync(p.EntryGroupName, p.Name);
            Dialogs.Info(Loc.T("Cmd_CreateEntryGroup"), Loc.F("Partners_GroupCreated", p.EntryGroupName));
        });
    }

    // ================================================================ always-read

    [RelayCommand]
    private async Task AddAlwaysReadAsync()
    {
        var home = Tenants.FirstOrDefault(t => t.IsHome)?.TenantId ?? _work.HomeTenantId;
        if (home is null) { Dialogs.Error(Loc.T("Err_NoHomeTenant")); return; }
        var text = Dialogs.Input(Loc.T("Cmd_AddAlwaysRead"), Loc.T("AlwaysRead_Search"), hint: Loc.T("AlwaysRead_SearchHint"),
            validate: s => s.Trim().Length >= 2 ? null : Loc.T("Err_SearchShort"));
        if (text is null) return;
        List<GraphUserLite> found = [];
        if (!await RunAsync(Loc.T("Status_Searching"), async () =>
            {
                found = (await App.Directory.SearchUsersAsync(home, text))
                    .Select(u => new GraphUserLite(u.Id, u.UserPrincipalName ?? "", u.DisplayName ?? "", u.Mail)).ToList();
            })) return;
        found = found.Where(u => AlwaysRead.All(a => a.Id != u.Id)).ToList();
        if (found.Count == 0) { Dialogs.Info(Loc.T("Cmd_AddAlwaysRead"), Loc.F("AlwaysRead_NotFound", text)); return; }
        var pick = Dialogs.Pick(Loc.T("Cmd_AddAlwaysRead"), Loc.T("AlwaysRead_PickHint"), found, u => u.DisplayName, u => u.Upn, multi: true, primary: Loc.T("Btn_Add"));
        if (pick is not { Count: > 0 }) return;
        foreach (var u in pick) AlwaysRead.Add(new UserRef { Id = u.Id, Upn = u.Mail ?? u.Upn, DisplayName = u.DisplayName });
    }

    private sealed record GraphUserLite(string Id, string Upn, string DisplayName, string? Mail);

    private bool HasAlwaysRead() => SelectedAlwaysRead is not null;

    [RelayCommand(CanExecute = nameof(HasAlwaysRead))]
    private void RemoveAlwaysRead() => AlwaysRead.Remove(SelectedAlwaysRead!);

    protected override void OnBusyChanged()
    {
        ConnectSiteCommand.NotifyCanExecuteChanged();
        CreateNoDeleteLevelCommand.NotifyCanExecuteChanged();
        CreateEntryGroupCommand.NotifyCanExecuteChanged();
        RemoveTenantCommand.NotifyCanExecuteChanged();
        TestTenantCommand.NotifyCanExecuteChanged();
    }
}
