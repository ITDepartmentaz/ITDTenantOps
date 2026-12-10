using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ITD.TenantOps.Core.Config;
using ITD.TenantOps.Core.Localization;
using ITD.TenantOps.Core.Setup;
using ITD.TenantOps.Infrastructure;

namespace ITD.TenantOps.ViewModels;

public sealed partial class AdminTenantRow(TenantConfig tenant) : ObservableObject
{
    public TenantConfig Tenant { get; } = tenant;
    public string Name => Tenant.Name;
    public string Color => Tenant.Color;
    public bool IsHome => Tenant.IsHome;
    public string AcceptUrl => $"https://myapps.microsoft.com/?tenantid={Tenant.TenantId}";

    [ObservableProperty] private string _org = "";
    [ObservableProperty] private string _account = "";
    [ObservableProperty] private string _userType = "";
    [ObservableProperty] private string _roles = "";
    [ObservableProperty] private string _state = Loc.T("Admins_NotChecked");
    [ObservableProperty] private bool? _ok;
}

/// <summary>Operator as guest Global Administrator in partner tenants: check and set up.</summary>
public sealed partial class AdminsViewModel : PageViewModel
{
    public AdminsViewModel()
    {
        App.ConfigChanged += Rebuild;
        Rebuild();
    }

    public override string Title => Loc.T("Nav_Admins");
    public override string Subtitle => Loc.T("Admins_Subtitle");

    public ObservableCollection<AdminTenantRow> Rows { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SetupCommand), nameof(OpenAcceptCommand), nameof(CheckOneCommand))]
    private AdminTenantRow? _selected;

    public string OperatorText => Loc.F("Admins_Operator", App.Operator ?? Loc.T("Common_NotSignedIn"));

    private void Rebuild()
    {
        Rows.Clear();
        foreach (var t in App.Config.Tenants) Rows.Add(new AdminTenantRow(t));
        OnPropertyChanged(nameof(OperatorText));
    }

    protected override void OnBusyChanged()
    {
        SetupCommand.NotifyCanExecuteChanged();
        CheckOneCommand.NotifyCanExecuteChanged();
    }

    private CrossTenantAdminService Service => new(App.Auth, App.Graph, App.Log);

    private static void Apply(AdminTenantRow row, AdminCheckResult r)
    {
        row.Org = r.Org;
        row.Account = r.Account;
        row.UserType = r.UserType;
        row.Roles = r.Roles.Count > 0 ? string.Join(", ", r.Roles) : Loc.T("Admins_NoRole");
        row.Ok = r.Error is null && r.IsGlobalAdmin;
        row.State = r.Error is not null ? Loc.F("Admins_CannotSignIn", r.Error) : r.IsGlobalAdmin ? Loc.T("Admins_Ok") : Loc.T("Admins_NoGlobalAdmin");
    }

    [RelayCommand]
    private async Task CheckAllAsync()
    {
        await RunAsync(Loc.T("Admins_Checking"), async p =>
        {
            foreach (var row in Rows)
            {
                p.Report(Loc.F("Admins_CheckingTenant", row.Name));
                Apply(row, await Service.CheckAsync(row.Tenant));
            }
        });
        OnPropertyChanged(nameof(OperatorText));
    }

    private bool HasSelection() => Selected is not null && !IsBusy;
    private bool CanSetup() => Selected is { IsHome: false } && !IsBusy;

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private async Task CheckOneAsync()
    {
        var row = Selected!;
        await RunAsync(Loc.F("Admins_CheckingTenant", row.Name), async () => Apply(row, await Service.CheckAsync(row.Tenant)));
    }

    [RelayCommand(CanExecute = nameof(CanSetup))]
    private async Task SetupAsync()
    {
        var row = Selected!;
        var op = App.Operator;
        if (string.IsNullOrEmpty(op)) { Dialogs.Error(Loc.T("Common_NotSignedIn")); return; }
        var f = new FormBuilder();
        f.Note(Loc.F("Admins_SetupInfo", row.Name, op));
        var name = f.Text(Loc.T("Admins_GuestName"), Loc.F("Admins_GuestNameDefault", op, App.Config.HomeTenant?.Name ?? ""));
        if (!f.Show(Loc.F("Admins_SetupTitle", row.Name), Loc.T("Btn_Next"))) return;
        if (!Dialogs.Confirm(Loc.T("Cmd_SetupAdmin"), Loc.F("Confirm_SetupAdmin", op, row.Name),
                [Loc.T("Admins_StepSignIn"), Loc.F("Admins_StepInvite", op), Loc.T("Admins_StepRole")], Loc.T("Btn_Run"),
                warning: Loc.T("Admins_SetupWarning"))) return;
        AdminSetupResult? res = null;
        if (!await RunAsync(Loc.F("Admins_SettingUp", row.Name), async p => res = await Service.SetupAsync(row.Tenant, op, name.Text.Trim(), p))) return;
        row.State = Loc.T("Admins_SetupDone");
        Dialogs.Info(Loc.T("Cmd_SetupAdmin"), Loc.F("Admins_SetupResult", row.Name, res!.SignedInAs),
            [res.GuestState, res.RoleState, Loc.T("Admins_AcceptNext"), res.AcceptUrl]);
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void OpenAccept()
    {
        if (Selected is { } r) Process.Start(new ProcessStartInfo(r.AcceptUrl) { UseShellExecute = true });
    }
}
