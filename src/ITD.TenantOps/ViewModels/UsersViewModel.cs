using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ITD.TenantOps.Core.Config;
using ITD.TenantOps.Core.Entra;
using ITD.TenantOps.Core.Export;
using ITD.TenantOps.Core.Graph;
using ITD.TenantOps.Core.Localization;
using ITD.TenantOps.Infrastructure;

namespace ITD.TenantOps.ViewModels;

public sealed record Option<T>(string Text, T Value)
{
    public override string ToString() => Text;
}

public sealed partial class UsersViewModel : PageViewModel
{
    private bool _suspendFilter;
    private CancellationTokenSource? _detailsCts;

    public UsersViewModel()
    {
        App.Tenants.Changed += OnTenantsChanged;
        App.ConfigChanged += RebuildTenantOptions;
        TypeOptions = [new(Loc.T("Filter_All"), UserTypeFilter.Any), new(Loc.T("Filter_Members"), UserTypeFilter.Members), new(Loc.T("Filter_Guests"), UserTypeFilter.Guests)];
        SignInOptions = [new(Loc.T("Filter_All"), SignInFilter.Any), new(Loc.T("Filter_SignInAllowed"), SignInFilter.Allowed), new(Loc.T("Filter_SignInBlocked"), SignInFilter.Blocked)];
        _selectedType = TypeOptions[0];
        _selectedSignIn = SignInOptions[0];
        RebuildTenantOptions(); // also builds the license, domain and department options
    }

    public override string Title => Loc.T("Nav_Users");
    public override string Subtitle => Loc.T("Users_Subtitle");

    public ObservableCollection<Option<TenantConfig?>> TenantOptions { get; } = [];
    public List<Option<UserTypeFilter>> TypeOptions { get; }
    public List<Option<SignInFilter>> SignInOptions { get; }
    public ObservableCollection<Option<(LicenseFilterKind, string?)>> LicenseOptions { get; } = [];
    public ObservableCollection<Option<string?>> DomainOptions { get; } = [];
    public ObservableCollection<Option<string?>> DepartmentOptions { get; } = [];
    public ObservableCollection<UserRow> Rows { get; } = [];

    [ObservableProperty] private Option<TenantConfig?>? _selectedTenant;
    [ObservableProperty] private string _query = "";
    [ObservableProperty] private Option<UserTypeFilter> _selectedType;
    [ObservableProperty] private Option<SignInFilter> _selectedSignIn;
    [ObservableProperty] private Option<(LicenseFilterKind, string?)>? _selectedLicense;
    [ObservableProperty] private Option<string?>? _selectedDomain;
    [ObservableProperty] private Option<string?>? _selectedDepartment;
    [ObservableProperty] private string _countText = "";
    [ObservableProperty] private bool _hasData;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection), nameof(BlockText), nameof(BlockGlyph))]
    [NotifyCanExecuteChangedFor(nameof(ToggleBlockCommand), nameof(RevokeSessionsCommand), nameof(ResetPasswordCommand),
        nameof(ResetMfaCommand), nameof(LicensesCommand), nameof(AddToGroupsCommand), nameof(OffboardCommand))]
    private UserRow? _selected;

    [ObservableProperty] private UserDetails? _details;
    [ObservableProperty] private bool _detailsLoading;
    [ObservableProperty] private string? _detailsError;

    public bool HasSelection => Selected is not null;
    public string BlockText => Selected is { Enabled: false } ? Loc.T("Cmd_Unblock") : Loc.T("Cmd_Block");
    public string BlockGlyph => Selected is { Enabled: false } ? "" : "";
    public IEnumerable<string> MfaLines => Details?.Methods.Select(m => $"{DirectoryService.MethodName(m.Type)}{(m.Detail is null ? "" : "  " + m.Detail)}") ?? [];

    partial void OnDetailsChanged(UserDetails? value) => OnPropertyChanged(nameof(MfaLines));

    private bool CanActOnSelected() => Selected is { IsSelf: false } && !IsBusy;
    private bool CanActOnSelectedIncludingSelf() => Selected is not null && !IsBusy;

    protected override void OnBusyChanged()
    {
        ToggleBlockCommand.NotifyCanExecuteChanged();
        RevokeSessionsCommand.NotifyCanExecuteChanged();
        ResetPasswordCommand.NotifyCanExecuteChanged();
        ResetMfaCommand.NotifyCanExecuteChanged();
        LicensesCommand.NotifyCanExecuteChanged();
        AddToGroupsCommand.NotifyCanExecuteChanged();
        OffboardCommand.NotifyCanExecuteChanged();
    }

    // ------------------------------------------------------------------ filters

    private void RebuildTenantOptions()
    {
        var keep = SelectedTenant?.Value?.TenantId;
        TenantOptions.Clear();
        TenantOptions.Add(new(Loc.T("Filter_AllLoaded"), null));
        foreach (var t in App.Config.Tenants) TenantOptions.Add(new(t.Name, t));
        SelectedTenant = TenantOptions.FirstOrDefault(o => o.Value?.TenantId == keep) ?? TenantOptions[0];
    }

    private void OnTenantsChanged()
    {
        RebuildFilterValues();
        ApplyFilter();
    }

    private void RebuildFilterValues()
    {
        _suspendFilter = true;
        var (lic, dom, dep) = UserFilter.Values(App.Tenants.Loaded, SelectedTenant?.Value?.TenantId);
        var keepLic = SelectedLicense?.Text;
        var keepDom = SelectedDomain?.Value;
        var keepDep = SelectedDepartment?.Value;
        LicenseOptions.Clear();
        LicenseOptions.Add(new(Loc.T("Filter_All"), (LicenseFilterKind.Any, null)));
        LicenseOptions.Add(new(Loc.T("Filter_NoLicense"), (LicenseFilterKind.None, null)));
        LicenseOptions.Add(new(Loc.T("Filter_AnyPaid"), (LicenseFilterKind.AnyPaid, null)));
        LicenseOptions.Add(new(Loc.T("Filter_FreeOnly"), (LicenseFilterKind.FreeOnly, null)));
        foreach (var l in lic) LicenseOptions.Add(new(l, (LicenseFilterKind.Specific, l)));
        DomainOptions.Clear();
        DomainOptions.Add(new(Loc.T("Filter_All"), null));
        foreach (var d in dom) DomainOptions.Add(new(d, d));
        DepartmentOptions.Clear();
        DepartmentOptions.Add(new(Loc.T("Filter_All"), null));
        DepartmentOptions.Add(new(Loc.T("Filter_NotSet"), ""));
        foreach (var d in dep) DepartmentOptions.Add(new(d, d));
        SelectedLicense = LicenseOptions.FirstOrDefault(o => o.Text == keepLic) ?? LicenseOptions[0];
        SelectedDomain = DomainOptions.FirstOrDefault(o => o.Value == keepDom) ?? DomainOptions[0];
        SelectedDepartment = DepartmentOptions.FirstOrDefault(o => o.Value == keepDep) ?? DepartmentOptions[0];
        _suspendFilter = false;
    }

    partial void OnSelectedTenantChanged(Option<TenantConfig?>? value)
    {
        RebuildFilterValues();
        ApplyFilter();
    }

    partial void OnQueryChanged(string value) => ApplyFilter();
    partial void OnSelectedTypeChanged(Option<UserTypeFilter> value) => ApplyFilter();
    partial void OnSelectedSignInChanged(Option<SignInFilter> value) => ApplyFilter();
    partial void OnSelectedLicenseChanged(Option<(LicenseFilterKind, string?)>? value) => ApplyFilter();
    partial void OnSelectedDomainChanged(Option<string?>? value) => ApplyFilter();
    partial void OnSelectedDepartmentChanged(Option<string?>? value) => ApplyFilter();

    private UserFilter CurrentFilter() => new()
    {
        TenantId = SelectedTenant?.Value?.TenantId,
        Query = Query,
        Type = SelectedType.Value,
        SignIn = SelectedSignIn.Value,
        License = SelectedLicense?.Value.Item1 ?? LicenseFilterKind.Any,
        LicenseName = SelectedLicense?.Value.Item2,
        Domain = SelectedDomain?.Value,
        Department = SelectedDepartment?.Value,
    };

    private void ApplyFilter()
    {
        if (_suspendFilter) return;
        var keepId = Selected?.Id;
        var keepTenant = Selected?.Tenant.TenantId;
        var rows = UserFilter.Apply(App.Tenants.Loaded, CurrentFilter()).Select(r => new UserRow(r.Tenant, r.User)).ToList();
        Rows.Clear();
        foreach (var r in rows) Rows.Add(r);
        HasData = App.Tenants.Loaded.Count > 0;
        CountText = HasData ? Loc.F("Users_Count", rows.Count, App.Tenants.Loaded.Sum(t => t.Users.Count)) : "";
        Selected = rows.FirstOrDefault(r => r.Id == keepId && r.Tenant.TenantId == keepTenant);
    }

    [RelayCommand]
    private void ClearFilters()
    {
        _suspendFilter = true;
        Query = "";
        SelectedType = TypeOptions[0];
        SelectedSignIn = SignInOptions[0];
        SelectedLicense = LicenseOptions.FirstOrDefault();
        SelectedDomain = DomainOptions.FirstOrDefault();
        SelectedDepartment = DepartmentOptions.FirstOrDefault();
        _suspendFilter = false;
        ApplyFilter();
    }

    // ------------------------------------------------------------------ details

    partial void OnSelectedChanged(UserRow? value)
    {
        Details = null;
        DetailsError = null;
        _detailsCts?.Cancel();
        if (value is null) return;
        _ = LoadDetailsAsync(value);
    }

    private async Task LoadDetailsAsync(UserRow row)
    {
        var cts = _detailsCts = new CancellationTokenSource();
        DetailsLoading = true;
        try
        {
            await Task.Delay(250, cts.Token); // do not load while the user scrolls with the keyboard
            var d = await App.Directory.GetUserDetailsAsync(row.Tenant, row.User, cts.Token);
            if (!cts.IsCancellationRequested && Selected == row) Details = d;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (Selected == row) DetailsError = Dialogs.Friendly(ex);
        }
        finally
        {
            if (_detailsCts == cts) DetailsLoading = false;
        }
    }

    // ------------------------------------------------------------------ load

    [RelayCommand]
    private async Task LoadAllAsync()
    {
        if (App.Config.Tenants.Count == 0) { Dialogs.Info(Loc.T("Nav_Users"), Loc.T("Users_NoTenants")); return; }
        List<string> errors = [];
        await RunAsync(Loc.T("Status_LoadingAll"), async p => errors = await App.Tenants.LoadAllAsync(p));
        if (errors.Count > 0) Dialogs.Error(Loc.T("Users_NotLoaded"), errors);
    }

    [RelayCommand]
    private async Task ReloadAsync()
    {
        var t = SelectedTenant?.Value;
        if (t is null)
        {
            await LoadAllAsync();
            return;
        }
        await RunAsync(Loc.F("Status_Loading", t.Name), () => App.Tenants.LoadAsync(t));
    }

    private async Task<TenantData?> EnsureTenantAsync(TenantConfig t)
    {
        var d = App.Tenants.Get(t.TenantId);
        if (d is not null) return d;
        await RunAsync(Loc.F("Status_Loading", t.Name), async () => d = await App.Tenants.LoadAsync(t));
        return d;
    }

    /// <summary>After a change: refresh the user from Graph and redraw the list, keeping the selection.</summary>
    private async Task RefreshAfterChangeAsync(UserRow row)
    {
        try
        {
            await App.Directory.RefreshUserAsync(row.Tenant, row.Id);
        }
        catch (GraphException)
        {
            // list will be refreshed on the next load
        }
        App.Tenants.NotifyChanged();
        Selected = Rows.FirstOrDefault(r => r.Id == row.Id && r.Tenant.TenantId == row.Tenant.TenantId);
    }

    private static string Target(UserRow r) => $"{r.DisplayName} ({r.Upn}), {r.TenantName}";

    // ------------------------------------------------------------------ actions on the selected user

    [RelayCommand(CanExecute = nameof(CanActOnSelected))]
    private async Task ToggleBlockAsync()
    {
        var row = Selected!;
        var enable = !row.Enabled;
        var title = enable ? Loc.T("Cmd_Unblock") : Loc.T("Cmd_Block");
        if (!Dialogs.Confirm(title, Loc.F(enable ? "Confirm_Unblock" : "Confirm_Block", Target(row)), primary: title, danger: !enable)) return;
        if (await RunAsync(title + "…", () => App.Directory.SetUserEnabledAsync(row.Tenant, row.User, enable)))
            await RefreshAfterChangeAsync(row);
    }

    [RelayCommand(CanExecute = nameof(CanActOnSelected))]
    private async Task RevokeSessionsAsync()
    {
        var row = Selected!;
        if (!Dialogs.Confirm(Loc.T("Cmd_RevokeSessions"), Loc.F("Confirm_Revoke", Target(row)), primary: Loc.T("Cmd_RevokeSessions"))) return;
        if (await RunAsync(Loc.T("Status_Revoking"), () => App.Directory.RevokeSessionsAsync(row.Tenant, row.User)))
            Dialogs.Info(Loc.T("Cmd_RevokeSessions"), Loc.F("Done_Revoke", row.DisplayName));
    }

    [RelayCommand(CanExecute = nameof(CanActOnSelected))]
    private async Task ResetPasswordAsync()
    {
        var row = Selected!;
        if (!Dialogs.Confirm(Loc.T("Cmd_ResetPassword"), Loc.F("Confirm_ResetPassword", Target(row)), primary: Loc.T("Cmd_ResetPassword"))) return;
        string pwd = "";
        if (await RunAsync(Loc.T("Status_ResettingPassword"), async () => pwd = await App.Directory.ResetPasswordAsync(row.Tenant, row.User)))
            Dialogs.Secret(Loc.T("Cmd_ResetPassword"), Loc.F("Done_ResetPassword", row.Upn), pwd);
    }

    [RelayCommand(CanExecute = nameof(CanActOnSelected))]
    private async Task ResetMfaAsync()
    {
        var row = Selected!;
        List<AuthMethod> methods = [];
        if (!await RunAsync(Loc.T("Status_ReadingMethods"), async () => methods = await App.Directory.GetAuthMethodsAsync(row.Tenant.TenantId, row.Id))) return;
        var removable = methods.Where(m => m.Type != "password").Select(m => $"{DirectoryService.MethodName(m.Type)} {m.Detail}".Trim()).ToList();
        if (removable.Count == 0) { Dialogs.Info(Loc.T("Cmd_ResetMfa"), Loc.F("Mfa_NothingToRemove", row.DisplayName)); return; }
        if (!Dialogs.Confirm(Loc.T("Cmd_ResetMfa"), Loc.F("Confirm_ResetMfa", Target(row)), removable, Loc.T("Cmd_ResetMfa"), danger: true,
                warning: Loc.T("Confirm_ResetMfaNote"))) return;
        (List<string> Removed, List<string> Failed) res = ([], []);
        if (await RunAsync(Loc.T("Status_ResettingMfa"), async () => res = await App.Directory.ResetMfaAsync(row.Tenant, row.User)))
        {
            if (res.Failed.Count > 0) Dialogs.Error(Loc.T("Mfa_PartlyFailed"), res.Failed);
            else Dialogs.Info(Loc.T("Cmd_ResetMfa"), Loc.F("Done_ResetMfa", res.Removed.Count), res.Removed);
            Selected = null;
            await RefreshAfterChangeAsync(row);
        }
    }

    [RelayCommand(CanExecute = nameof(CanActOnSelectedIncludingSelf))]
    private async Task LicensesAsync()
    {
        var row = Selected!;
        var t = row.Tenant;
        var have = row.User.SkuIds.ToHashSet();
        var skus = t.Skus.OrderBy(s => !s.Paid).ThenBy(s => s.Name).ToList();
        if (skus.Count == 0) { Dialogs.Info(Loc.T("Cmd_Licenses"), Loc.T("Licenses_None")); return; }
        var picked = Dialogs.Pick(Loc.F("Licenses_Title", row.DisplayName), Loc.F("Licenses_Hint", row.TenantName), skus,
            s => s.Name, s => Loc.F("Licenses_Free", s.Available, s.Total), multi: true, primary: Loc.T("Btn_Next"),
            preChecked: skus.Where(s => have.Contains(s.SkuId)), allowEmpty: true);
        if (picked is null) return;
        var pickedIds = picked.Select(s => s.SkuId).ToHashSet();
        var add = pickedIds.Where(id => !have.Contains(id)).ToList();
        var remove = have.Where(id => !pickedIds.Contains(id)).ToList();
        if (add.Count == 0 && remove.Count == 0) return;
        var noSeat = add.Select(id => skus.First(s => s.SkuId == id)).Where(s => s.Available <= 0).Select(s => s.Name).ToList();
        if (noSeat.Count > 0) { Dialogs.Error(Loc.F("Licenses_NoSeats", string.Join(", ", noSeat))); return; }
        var lines = add.Select(id => "+ " + t.SkuName(id)).Concat(remove.Select(id => "− " + t.SkuName(id)));
        if (!Dialogs.Confirm(Loc.T("Cmd_Licenses"), Loc.F("Confirm_Licenses", Target(row)), lines, Loc.T("Btn_Apply"),
                warning: remove.Count > 0 ? Loc.T("Licenses_RemoveWarning") : null)) return;
        if (await RunAsync(Loc.T("Status_Licenses"), async () =>
            {
                await App.Directory.SetLicensesAsync(t, row.User, add, remove);
                await App.Directory.RefreshSkusAsync(t);
            }))
            await RefreshAfterChangeAsync(row);
    }

    [RelayCommand(CanExecute = nameof(CanActOnSelectedIncludingSelf))]
    private async Task AddToGroupsAsync()
    {
        var row = Selected!;
        HashSet<string> mine = [];
        if (!await RunAsync(Loc.T("Status_ReadingGroups"), async () => mine = await App.Directory.GetUserGroupIdsAsync(row.Tenant.TenantId, row.Id))) return;
        var candidates = row.Tenant.Groups.Where(g => !mine.Contains(g.Id) && UserInfo.ReadOnlyReason(g) is null)
            .OrderBy(g => g.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToList();
        if (candidates.Count == 0) { Dialogs.Info(Loc.T("Cmd_AddToGroups"), Loc.T("Groups_NoCandidates")); return; }
        var pick = Dialogs.Pick(Loc.F("Groups_PickTitle", row.DisplayName), Loc.F("Groups_PickHint", row.TenantName), candidates,
            g => g.DisplayName ?? g.Id, g => UserInfo.KindText(UserInfo.Kind(g)), primary: Loc.T("Btn_Next"));
        if (pick is not { Count: > 0 }) return;
        if (!Dialogs.Confirm(Loc.T("Cmd_AddToGroups"), Loc.F("Confirm_AddToGroups", Target(row), pick.Count), pick.Select(g => g.DisplayName ?? g.Id),
                Loc.T("Btn_Add"))) return;
        var failed = new List<string>();
        if (await RunAsync(Loc.T("Status_AddingToGroups"), async () =>
            {
                foreach (var g in pick)
                    failed.AddRange((await App.Directory.AddGroupPeopleAsync(row.Tenant, g, [(row.Id, row.Upn)], owner: false)).Failed);
            }))
        {
            if (failed.Count > 0) Dialogs.Error(Loc.T("Groups_AddFailed"), failed);
            else Dialogs.Info(Loc.T("Cmd_AddToGroups"), Loc.F("Done_AddToGroups", row.DisplayName, pick.Count));
            OnSelectedChanged(Selected);
        }
    }

    [RelayCommand(CanExecute = nameof(CanActOnSelected))]
    private async Task OffboardAsync()
    {
        var row = Selected!;
        var f = new FormBuilder();
        f.Note(Loc.F("Offboard_Info", row.Upn, row.TenantName, row.Licenses.Length > 0 ? row.Licenses : Loc.T("Common_None")));
        var block = f.Check(Loc.T("Offboard_Block"), true);
        var revoke = f.Check(Loc.T("Offboard_Revoke"), true);
        var lic = f.Check(Loc.T("Offboard_RemoveLicenses"), false);
        f.Note(Loc.T("Offboard_LicenseWarning"), warning: true);
        if (!f.Show(Loc.F("Offboard_Title", row.DisplayName), Loc.T("Btn_Next"),
                () => block.IsChecked == true || revoke.IsChecked == true || lic.IsChecked == true ? null : Loc.T("Offboard_NothingChosen"))) return;
        var plan = new List<string>();
        if (block.IsChecked == true) plan.Add(Loc.T("Offboard_Block"));
        if (revoke.IsChecked == true) plan.Add(Loc.T("Offboard_Revoke"));
        if (lic.IsChecked == true) plan.Add(Loc.T("Offboard_RemoveLicenses"));
        if (!Dialogs.Confirm(Loc.T("Cmd_Offboard"), Loc.F("Confirm_Offboard", Target(row)), plan, Loc.T("Cmd_Offboard"), danger: true)) return;
        List<string> done = [];
        if (await RunAsync(Loc.T("Status_Offboarding"), async () =>
            {
                done = await App.Directory.OffboardAsync(row.Tenant, row.User, block.IsChecked == true, revoke.IsChecked == true, lic.IsChecked == true);
                if (lic.IsChecked == true) await App.Directory.RefreshSkusAsync(row.Tenant);
            }))
        {
            Dialogs.Info(Loc.T("Cmd_Offboard"), Loc.F("Done_Offboard", row.DisplayName), done);
            await RefreshAfterChangeAsync(row);
        }
    }

    // ------------------------------------------------------------------ new user, export

    [RelayCommand]
    private async Task NewUserAsync()
    {
        var tenantCfg = SelectedTenant?.Value ?? Selected?.Tenant.Tenant;
        if (tenantCfg is null)
        {
            var pick = Dialogs.Pick(Loc.T("NewUser_PickTenantTitle"), Loc.T("NewUser_PickTenant"), App.Config.Tenants, t => t.Name, t => t.Domain, multi: false);
            if (pick is not { Count: > 0 }) return;
            tenantCfg = pick[0];
        }
        var t = await EnsureTenantAsync(tenantCfg);
        if (t is null) return;

        var f = new FormBuilder();
        var first = f.Text(Loc.T("NewUser_First"));
        var last = f.Text(Loc.T("NewUser_Last"));
        var login = f.Text(Loc.T("NewUser_Login"));
        var loginEdited = false;
        login.TextChanged += (_, _) => { if (login.IsKeyboardFocusWithin) loginEdited = true; };
        void Suggest() { if (!loginEdited) login.Text = UserInfo.SuggestLogin(first.Text, last.Text); }
        first.TextChanged += (_, _) => Suggest();
        last.TextChanged += (_, _) => Suggest();
        var domains = t.Domains.Count > 0 ? t.Domains : [t.Tenant.Domain];
        var domain = f.Combo(Loc.T("NewUser_Domain"), domains.Cast<object>(), Math.Max(0, domains.FindIndex(d => !d.EndsWith(".onmicrosoft.com", StringComparison.OrdinalIgnoreCase))));
        var title = f.Text(Loc.T("NewUser_JobTitle"));
        var dept = f.Text(Loc.T("NewUser_Department"));
        var paid = t.Skus.Where(s => s.Paid).OrderBy(s => s.Name).ToList();
        var licItems = new List<object> { Loc.T("NewUser_NoLicense") };
        licItems.AddRange(paid.Select(s => (object)Loc.F("NewUser_LicenseItem", s.Name, s.Available)));
        var lic = f.Combo(Loc.T("NewUser_License"), licItems, paid.Count > 0 ? 1 : 0);
        f.Note(Loc.T("NewUser_PasswordNote"));
        string? Validate()
        {
            if (first.Text.Trim().Length == 0 || login.Text.Trim().Length == 0) return Loc.T("NewUser_ErrRequired");
            if (!UserInfo.LoginRegex().IsMatch(login.Text.Trim().ToLowerInvariant())) return Loc.T("NewUser_ErrLogin");
            if (lic.SelectedIndex > 0 && paid[lic.SelectedIndex - 1].Available <= 0) return Loc.F("NewUser_ErrNoSeats", paid[lic.SelectedIndex - 1].Name);
            return null;
        }
        if (!f.Show(Loc.F("NewUser_Title", t.Name), Loc.T("Btn_Next"), Validate)) return;

        var sku = lic.SelectedIndex > 0 ? paid[lic.SelectedIndex - 1] : null;
        var req = new NewUserRequest
        {
            FirstName = first.Text.Trim(), LastName = last.Text.Trim(), Login = login.Text.Trim().ToLowerInvariant(),
            Domain = (string)domain.SelectedItem, JobTitle = title.Text.Trim(), Department = dept.Text.Trim(), SkuId = sku?.SkuId,
        };
        var upn = $"{req.Login}@{req.Domain}";
        if (!Dialogs.Confirm(Loc.T("Cmd_NewUser"), Loc.F("Confirm_NewUser", t.Name),
                [$"{req.FirstName} {req.LastName}".Trim(), upn, Loc.F("NewUser_LineTitle", req.JobTitle), Loc.F("NewUser_LineDept", req.Department),
                 Loc.F("NewUser_LineLicense", sku?.Name ?? Loc.T("Common_None"))], Loc.T("Btn_Create"))) return;
        NewUserResult? res = null;
        if (!await RunAsync(Loc.F("Status_Creating", upn), async () => res = await App.Directory.CreateUserAsync(t, req))) return;
        App.Tenants.NotifyChanged();
        Selected = Rows.FirstOrDefault(r => r.Id == res!.User.Id);
        var lines = sku is null ? "" : "\n" + Loc.F("NewUser_LineLicense", res!.LicenseNote);
        Dialogs.Secret(Loc.T("NewUser_Created"), Loc.F("NewUser_CreatedText", res!.Upn) + lines, res.Password);
    }

    [RelayCommand]
    private void Export()
    {
        var rows = Rows.Select(r => (r.Tenant, r.User)).ToList();
        if (rows.Count == 0) { Dialogs.Info(Loc.T("Cmd_Export"), Loc.T("Export_Empty")); return; }
        var f = new FormBuilder();
        f.Note(Loc.F("Export_Info", rows.Count));
        var one = new RadioButton { Content = Loc.T("Export_OneFile"), IsChecked = true, Margin = new(0, 12, 0, 0) };
        var per = new RadioButton { Content = Loc.T("Export_PerDomain"), Margin = new(0, 8, 0, 0) };
        f.Add(one);
        f.Add(per);
        if (!f.Show(Loc.T("Cmd_Export"), Loc.T("Btn_Export"))) return;
        try
        {
            Directory.CreateDirectory(App.OutputFolder);
            if (one.IsChecked == true)
            {
                var dlg = new Microsoft.Win32.SaveFileDialog
                {
                    InitialDirectory = App.OutputFolder, FileName = $"users_{DateTime.Now:yyyy-MM-dd}.csv", Filter = "CSV|*.csv",
                };
                if (dlg.ShowDialog() != true) return;
                UserExport.ToFile(rows, dlg.FileName);
                Dialogs.Info(Loc.T("Cmd_Export"), Loc.F("Export_Done", rows.Count, dlg.FileName));
            }
            else
            {
                var dlg = new Microsoft.Win32.OpenFolderDialog { InitialDirectory = App.OutputFolder };
                if (dlg.ShowDialog() != true) return;
                var files = UserExport.ByDomain(rows, dlg.FolderName);
                Dialogs.Info(Loc.T("Cmd_Export"), Loc.F("Export_DoneFolder", dlg.FolderName), files);
                Process.Start(new ProcessStartInfo(dlg.FolderName) { UseShellExecute = true });
            }
        }
        catch (Exception ex)
        {
            Dialogs.Error(ex);
        }
    }
}
