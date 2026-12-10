using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ITD.TenantOps.Core.Config;
using ITD.TenantOps.Core.Entra;
using ITD.TenantOps.Core.Graph;
using ITD.TenantOps.Core.Localization;
using ITD.TenantOps.Infrastructure;

namespace ITD.TenantOps.ViewModels;

public sealed class GroupRow(TenantData tenant, GraphGroup group)
{
    public TenantData Tenant { get; } = tenant;
    public GraphGroup Group { get; } = group;
    public string Id => Group.Id;
    public string Name => Group.DisplayName ?? Group.Id;
    public string TenantName => Tenant.Name;
    public string TenantColor => Tenant.Tenant.Color;
    public GroupKind Kind => UserInfo.Kind(Group);
    public string KindText => UserInfo.KindText(Kind);
    public string Mail => Group.Mail ?? "";
    public string Description => Group.Description ?? "";
    public string? ReadOnlyReason => UserInfo.ReadOnlyReason(Group);
    public bool IsReadOnly => ReadOnlyReason is not null;
    public string Visibility => Group.Visibility switch { "Private" => Loc.T("Group_Private"), "Public" => Loc.T("Group_Public"), _ => "" };
}

public sealed partial class GroupsViewModel : PageViewModel
{
    private bool _suspend;

    public GroupsViewModel()
    {
        App.Tenants.Changed += ApplyFilter;
        App.ConfigChanged += RebuildTenantOptions;
        KindOptions =
        [
            new(Loc.T("Filter_All"), null),
            .. Enum.GetValues<GroupKind>().Select(k => new Option<GroupKind?>(UserInfo.KindText(k), k)),
        ];
        _selectedKind = KindOptions[0];
        RebuildTenantOptions();
    }

    public override string Title => Loc.T("Nav_Groups");
    public override string Subtitle => Loc.T("Groups_Subtitle");

    public ObservableCollection<Option<TenantConfig?>> TenantOptions { get; } = [];
    public List<Option<GroupKind?>> KindOptions { get; }
    public ObservableCollection<GroupRow> Rows { get; } = [];
    public ObservableCollection<GroupPerson> People { get; } = [];

    [ObservableProperty] private Option<TenantConfig?>? _selectedTenant;
    [ObservableProperty] private Option<GroupKind?> _selectedKind;
    [ObservableProperty] private string _query = "";
    [ObservableProperty] private string _countText = "";
    [ObservableProperty] private string _peopleSummary = "";
    [ObservableProperty] private bool _hasData;
    [ObservableProperty] private bool _peopleLoading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    [NotifyCanExecuteChangedFor(nameof(DeleteGroupCommand), nameof(AddMembersCommand), nameof(AddOwnersCommand),
        nameof(RemoveMemberCommand), nameof(RemoveOwnerCommand))]
    private GroupRow? _selected;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveMemberCommand), nameof(RemoveOwnerCommand))]
    private GroupPerson? _selectedPerson;

    public bool HasSelection => Selected is not null;

    protected override void OnBusyChanged()
    {
        DeleteGroupCommand.NotifyCanExecuteChanged();
        AddMembersCommand.NotifyCanExecuteChanged();
        AddOwnersCommand.NotifyCanExecuteChanged();
        RemoveMemberCommand.NotifyCanExecuteChanged();
        RemoveOwnerCommand.NotifyCanExecuteChanged();
    }

    private void RebuildTenantOptions()
    {
        var keep = SelectedTenant?.Value?.TenantId;
        _suspend = true;
        TenantOptions.Clear();
        TenantOptions.Add(new(Loc.T("Filter_AllLoaded"), null));
        foreach (var t in App.Config.Tenants) TenantOptions.Add(new(t.Name, t));
        SelectedTenant = TenantOptions.FirstOrDefault(o => o.Value?.TenantId == keep) ?? TenantOptions[0];
        _suspend = false;
        ApplyFilter();
    }

    partial void OnSelectedTenantChanged(Option<TenantConfig?>? value) => ApplyFilter();
    partial void OnSelectedKindChanged(Option<GroupKind?> value) => ApplyFilter();
    partial void OnQueryChanged(string value) => ApplyFilter();

    private void ApplyFilter()
    {
        if (_suspend) return;
        var keepId = Selected?.Id;
        var tid = SelectedTenant?.Value?.TenantId;
        var kind = SelectedKind.Value;
        var q = Query.Trim();
        var rows = App.Tenants.Loaded
            .Where(t => tid is null || t.TenantId == tid)
            .SelectMany(t => t.Groups.Select(g => new GroupRow(t, g)))
            .Where(r => kind is null || r.Kind == kind)
            .Where(r => q.Length == 0 || $"{r.Name} {r.Mail} {r.Description}".Contains(q, StringComparison.CurrentCultureIgnoreCase))
            .OrderBy(r => r.TenantName).ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        Rows.Clear();
        foreach (var r in rows) Rows.Add(r);
        HasData = App.Tenants.Loaded.Count > 0;
        CountText = HasData ? Loc.F("Groups_Count", rows.Count) : "";
        var again = rows.FirstOrDefault(r => r.Id == keepId);
        if (again is null || !ReferenceEquals(again.Group, Selected?.Group)) Selected = again;
    }

    partial void OnSelectedChanged(GroupRow? value)
    {
        People.Clear();
        PeopleSummary = "";
        if (value is not null) _ = LoadPeopleAsync(value);
    }

    private async Task LoadPeopleAsync(GroupRow row)
    {
        PeopleLoading = true;
        try
        {
            var people = await App.Directory.GetGroupPeopleAsync(row.Tenant.TenantId, row.Group);
            if (Selected != row) return;
            People.Clear();
            foreach (var p in people) People.Add(p);
            PeopleSummary = Loc.F("Groups_PeopleSummary", people.Count(p => p.IsMember), people.Count(p => p.IsOwner));
        }
        catch (Exception ex)
        {
            if (Selected == row) PeopleSummary = Dialogs.Friendly(ex);
        }
        finally
        {
            PeopleLoading = false;
        }
    }

    private bool CanEditMembers() => Selected is { IsReadOnly: false } && !IsBusy;
    private bool CanDelete() => Selected is not null && Selected.Group.OnPremisesSyncEnabled != true && !IsBusy;
    private bool CanRemoveMember() => CanEditMembers() && SelectedPerson is { IsMember: true };
    private bool CanRemoveOwner() => CanEditMembers() && SelectedPerson is { IsOwner: true };

    [RelayCommand]
    private async Task LoadAllAsync()
    {
        List<string> errors = [];
        await RunAsync(Loc.T("Status_LoadingAll"), async p => errors = await App.Tenants.LoadAllAsync(p));
        if (errors.Count > 0) Dialogs.Error(Loc.T("Users_NotLoaded"), errors);
    }

    [RelayCommand]
    private async Task ReloadAsync()
    {
        var t = SelectedTenant?.Value;
        if (t is null) { await LoadAllAsync(); return; }
        await RunAsync(Loc.F("Status_Loading", t.Name), () => App.Tenants.LoadAsync(t));
    }

    [RelayCommand]
    private async Task NewGroupAsync()
    {
        var cfg = SelectedTenant?.Value ?? Selected?.Tenant.Tenant;
        if (cfg is null)
        {
            var pick = Dialogs.Pick(Loc.T("NewUser_PickTenantTitle"), Loc.T("NewGroup_PickTenant"), App.Config.Tenants, t => t.Name, t => t.Domain, multi: false);
            if (pick is not { Count: > 0 }) return;
            cfg = pick[0];
        }
        var t = App.Tenants.Get(cfg.TenantId);
        if (t is null && !await RunAsync(Loc.F("Status_Loading", cfg.Name), async () => t = await App.Tenants.LoadAsync(cfg))) return;

        var f = new FormBuilder();
        var name = f.Text(Loc.T("NewGroup_Name"));
        var desc = f.Text(Loc.T("NewGroup_Description"));
        var kind = f.Combo(Loc.T("NewGroup_Type"), [UserInfo.KindText(GroupKind.Security), UserInfo.KindText(GroupKind.Microsoft365)]);
        var nick = f.Text(Loc.T("NewGroup_Nickname"));
        var nickEdited = false;
        nick.TextChanged += (_, _) => { if (nick.IsKeyboardFocusWithin) nickEdited = true; };
        name.TextChanged += (_, _) => { if (!nickEdited) nick.Text = UserInfo.MailNickname(name.Text); };
        f.Note(Loc.T("NewGroup_Hint"));
        if (!f.Show(Loc.F("NewGroup_Title", t!.Name), Loc.T("Btn_Next"), () =>
                name.Text.Trim().Length == 0 ? Loc.T("NewGroup_ErrName") :
                !UserInfo.NicknameRegex().IsMatch(nick.Text.Trim()) ? Loc.T("NewGroup_ErrNickname") : null)) return;
        var gName = name.Text.Trim();
        var gKind = kind.SelectedIndex == 1 ? GroupKind.Microsoft365 : GroupKind.Security;
        string? warning = t.Groups.Any(g => string.Equals(g.DisplayName, gName, StringComparison.CurrentCultureIgnoreCase))
            ? Loc.F("NewGroup_Duplicate", gName) : null;
        if (!Dialogs.Confirm(Loc.T("Cmd_NewGroup"), Loc.F("Confirm_NewGroup", t.Name),
                [gName, Loc.F("NewGroup_LineType", UserInfo.KindText(gKind)), Loc.F("NewGroup_LineNick", nick.Text.Trim()), desc.Text.Trim()],
                Loc.T("Btn_Create"), warning: warning)) return;
        GraphGroup? created = null;
        if (!await RunAsync(Loc.T("Status_CreatingGroup"), async () => created = await App.Directory.CreateGroupAsync(t, gName, desc.Text, gKind, nick.Text.Trim()))) return;
        Query = "";
        SelectedKind = KindOptions[0];
        App.Tenants.NotifyChanged();
        Selected = Rows.FirstOrDefault(r => r.Id == created!.Id);
        Dialogs.Info(Loc.T("Cmd_NewGroup"), Loc.F("Done_NewGroup", gName) + (gKind == GroupKind.Microsoft365 ? "\n\n" + Loc.T("NewGroup_M365Note") : ""));
    }

    [RelayCommand(CanExecute = nameof(CanDelete))]
    private async Task DeleteGroupAsync()
    {
        var row = Selected!;
        var restore = row.Kind == GroupKind.Microsoft365 ? Loc.T("DeleteGroup_M365") : Loc.T("DeleteGroup_Security");
        if (!Dialogs.Confirm(Loc.T("Cmd_DeleteGroup"), Loc.F("Confirm_DeleteGroup", row.Name, row.KindText, row.TenantName), null,
                Loc.T("Btn_Delete"), danger: true, warning: restore)) return;
        if (await RunAsync(Loc.T("Status_DeletingGroup"), () => App.Directory.DeleteGroupAsync(row.Tenant, row.Group)))
        {
            Selected = null;
            App.Tenants.NotifyChanged();
        }
    }

    [RelayCommand(CanExecute = nameof(CanEditMembers))]
    private Task AddMembersAsync() => AddPeopleAsync(owner: false);

    [RelayCommand(CanExecute = nameof(CanEditMembers))]
    private Task AddOwnersAsync() => AddPeopleAsync(owner: true);

    private async Task AddPeopleAsync(bool owner)
    {
        var row = Selected!;
        var existing = People.Where(p => owner ? p.IsOwner : p.IsMember).Select(p => p.Id).ToHashSet();
        var candidates = row.Tenant.Users.Where(u => !existing.Contains(u.Id))
            .OrderBy(u => u.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToList();
        var pick = Dialogs.Pick(Loc.F(owner ? "Groups_AddOwnersTitle" : "Groups_AddMembersTitle", row.Name), Loc.F("Groups_AddHint", row.TenantName), candidates,
            u => u.DisplayName ?? u.Id,
            u => $"{u.UserPrincipalName}{(u.IsGuest ? "  ·  " + Loc.T("User_Guest") : "")}{(u.Enabled ? "" : "  ·  " + Loc.T("User_SignInBlocked"))}",
            primary: Loc.T("Btn_Next"));
        if (pick is not { Count: > 0 }) return;
        var names = pick.Take(15).Select(u => $"{u.DisplayName} <{u.UserPrincipalName}>").ToList();
        if (pick.Count > 15) names.Add(Loc.F("Common_AndMore", pick.Count - 15));
        if (!Dialogs.Confirm(Loc.T(owner ? "Cmd_AddOwners" : "Cmd_AddMembers"),
                Loc.F(owner ? "Confirm_AddOwners" : "Confirm_AddMembers", row.Name, row.TenantName, pick.Count), names, Loc.T("Btn_Add"))) return;
        (List<string> Done, List<string> Failed) res = ([], []);
        if (await RunAsync(Loc.T("Status_Adding"), async () =>
                res = await App.Directory.AddGroupPeopleAsync(row.Tenant, row.Group, pick.Select(u => (u.Id, u.UserPrincipalName ?? u.Id)), owner)))
        {
            if (res.Failed.Count > 0) Dialogs.Error(Loc.T("Groups_AddFailed"), res.Failed);
            await LoadPeopleAsync(row);
        }
    }

    [RelayCommand(CanExecute = nameof(CanRemoveMember))]
    private Task RemoveMemberAsync() => RemovePersonAsync(owner: false);

    [RelayCommand(CanExecute = nameof(CanRemoveOwner))]
    private Task RemoveOwnerAsync() => RemovePersonAsync(owner: true);

    private async Task RemovePersonAsync(bool owner)
    {
        var row = Selected!;
        var p = SelectedPerson!;
        if (!Dialogs.Confirm(Loc.T(owner ? "Cmd_RemoveOwner" : "Cmd_RemoveMember"),
                Loc.F(owner ? "Confirm_RemoveOwner" : "Confirm_RemoveMember", $"{p.Name} ({p.Upn})", row.Name, row.TenantName), null,
                Loc.T("Btn_Remove"), danger: true)) return;
        if (await RunAsync(Loc.T("Status_Removing"), () => App.Directory.RemoveGroupPersonAsync(row.Tenant, row.Group, p, owner)))
            await LoadPeopleAsync(row);
    }
}
