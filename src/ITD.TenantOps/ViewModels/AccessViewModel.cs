using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ITD.TenantOps.Core.Config;
using ITD.TenantOps.Core.Localization;
using ITD.TenantOps.Core.SharePoint;
using ITD.TenantOps.Infrastructure;

namespace ITD.TenantOps.ViewModels;

public sealed partial class FolderNode(FolderInfo folder, FolderState state, Action onCheckedChanged) : ObservableObject
{
    public FolderInfo Folder { get; } = folder;
    public FolderState State { get; } = state;
    public string Name => Folder.Name;
    public string Path => Folder.Path;
    public ObservableCollection<FolderNode> Children { get; } = [];

    public string StateText => State switch
    {
        FolderState.Managed => Loc.T("Folder_Closed"),
        FolderState.Custom => Loc.T("Folder_Custom"),
        FolderState.Open => Loc.T("Folder_Open"),
        _ => "",
    };

    [ObservableProperty] private bool _isChecked;
    [ObservableProperty] private bool _isExpanded;
    [ObservableProperty] private bool _isSelected;

    partial void OnIsCheckedChanged(bool value) => onCheckedChanged();

    public IEnumerable<FolderNode> Descendants() => Children.SelectMany(c => c.Descendants().Prepend(c));
}

public sealed partial class AccessViewModel : PageViewModel
{
    private AccessService? _svc;

    public AccessViewModel()
    {
        App.ConfigChanged += () => { _svc = null; Roots.Clear(); OnPropertyChanged(nameof(IsConfigured)); OnPropertyChanged(nameof(NotConfigured)); };
    }

    public override string Title => Loc.T("Nav_Access");
    public override string Subtitle => App.Config.SharePoint is { } sp ? $"{sp.SiteUrl}  ·  {sp.LibraryTitle}" : Loc.T("Access_Subtitle");

    public bool IsConfigured => App.Config.SharePoint is { SiteUrl.Length: > 0, LibraryId.Length: > 0 } && App.Auth.SupportsSharePoint;
    public bool NotConfigured => !IsConfigured;

    public ObservableCollection<FolderNode> Roots { get; } = [];
    public ObservableCollection<FolderAccessRow> Members { get; } = [];

    [ObservableProperty] private string _folderTitle = "";
    [ObservableProperty] private string _folderState = "";
    [ObservableProperty] private string _checkedText = "";
    [ObservableProperty] private bool _membersLoading;
    [ObservableProperty] private bool _connected;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(GrantCommand), nameof(RevokeCommand), nameof(CloseCommand), nameof(ChangeLevelCommand), nameof(CheckSubfoldersCommand))]
    private FolderNode? _selectedNode;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ChangeLevelCommand), nameof(RevokeCommand))]
    private FolderAccessRow? _selectedMember;

    /// <summary>Members list belongs to this (governing) folder; null when nothing is shown.</summary>
    private FolderInfo? _shownFolder;

    private List<string> CheckedPaths => Roots.SelectMany(r => r.Descendants().Prepend(r)).Where(n => n.IsChecked).Select(n => n.Path).Order().ToList();

    /// <summary>Checked folders, or the selected one when nothing is checked.</summary>
    private List<string> TargetPaths => CheckedPaths is { Count: > 0 } c ? c : SelectedNode is { } n ? [n.Path] : [];

    private bool IsManaged(string p) => _svc?.Planner.Get(p)?.Managed == true;

    protected override void OnBusyChanged() => UpdateCommands();

    private void UpdateCommands()
    {
        GrantCommand.NotifyCanExecuteChanged();
        RevokeCommand.NotifyCanExecuteChanged();
        CloseCommand.NotifyCanExecuteChanged();
        ChangeLevelCommand.NotifyCanExecuteChanged();
        CheckSubfoldersCommand.NotifyCanExecuteChanged();
        UserAccessCommand.NotifyCanExecuteChanged();
    }

    public override async Task ActivateAsync()
    {
        OnPropertyChanged(nameof(IsConfigured));
        OnPropertyChanged(nameof(NotConfigured));
        OnPropertyChanged(nameof(Subtitle));
        if (IsConfigured && _svc is null && !IsBusy) await ReloadAsync();
    }

    [RelayCommand]
    private async Task ReloadAsync()
    {
        if (!IsConfigured) return;
        var keep = SelectedNode?.Path;
        var keepChecked = CheckedPaths.ToHashSet();
        if (await RunAsync(Loc.T("Access_Connecting"), async () =>
            {
                if (_svc is null)
                {
                    var svc = App.CreateAccessService();
                    await svc.ConnectAsync();
                    _svc = svc;
                }
                else
                {
                    await _svc.LoadCompanyGroupsAsync();
                    await _svc.LoadFoldersAsync();
                }
            }))
        {
            Connected = true;
            BuildTree(keep, keepChecked);
            var missing = AccessLevels.All.Where(l => !_svc!.RoleIds.ContainsKey(l)).ToList();
            if (missing.Count > 0)
                Dialogs.Error(Loc.F("Err_RoleMissing", string.Join(", ", missing.Select(l => App.Config.SharePoint!.Levels.GetValueOrDefault(l)?.Name ?? l.ToString()))));
        }
    }

    private void BuildTree(string? selectPath, HashSet<string> check)
    {
        Roots.Clear();
        var nodes = new Dictionary<string, FolderNode>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in _svc!.Planner.Folders.Values.OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase))
        {
            var n = new FolderNode(f, _svc.Planner.State(f), OnCheckedChanged) { IsChecked = check.Contains(f.Path) };
            var parent = FolderInfo.Parent(f.Path);
            if (parent.Length > 0 && nodes.TryGetValue(parent, out var pn)) pn.Children.Add(n);
            else Roots.Add(n);
            nodes[f.Path] = n;
        }
        foreach (var r in Roots) r.IsExpanded = true;
        foreach (var p in check)
            for (var q = FolderInfo.Parent(p); q.Length > 0; q = FolderInfo.Parent(q))
                if (nodes.TryGetValue(q, out var a)) a.IsExpanded = true;
        if (selectPath is not null && nodes.TryGetValue(selectPath, out var sel))
        {
            for (var q = FolderInfo.Parent(selectPath); q.Length > 0; q = FolderInfo.Parent(q))
                if (nodes.TryGetValue(q, out var a)) a.IsExpanded = true;
            sel.IsSelected = true;
            SelectedNode = sel;
            _ = ShowFolderAsync(sel);
        }
        else
        {
            SelectedNode = null;
            ClearDetails();
        }
        OnCheckedChanged();
    }

    private void OnCheckedChanged()
    {
        var c = CheckedPaths.Count;
        CheckedText = c > 0 ? Loc.F("Access_Checked", c) : "";
        UpdateCommands();
    }

    public void OnTreeSelectionChanged(FolderNode? node)
    {
        SelectedNode = node;
        if (node is null) ClearDetails();
        else _ = ShowFolderAsync(node);
    }

    private void ClearDetails()
    {
        FolderTitle = "";
        FolderState = Loc.T("Access_SelectFolder");
        Members.Clear();
        _shownFolder = null;
    }

    private async Task ShowFolderAsync(FolderNode node)
    {
        Members.Clear();
        _shownFolder = null;
        var f = node.Folder;
        FolderTitle = f.Path;
        var gov = _svc!.Planner.Governing(f.Path);
        FolderInfo? show = null;
        switch (node.State)
        {
            case Core.SharePoint.FolderState.Managed:
                FolderState = Loc.F("Access_StateClosed", _svc.Planner.GroupName(f.Key!, AccessLevel.Read).Replace("-Read", "-…"));
                show = f;
                break;
            case Core.SharePoint.FolderState.Custom:
                FolderState = Loc.T("Access_StateCustom");
                break;
            case Core.SharePoint.FolderState.Inherits:
                FolderState = Loc.F("Access_StateInherits", gov!.Path);
                if (gov.Managed) show = gov;
                break;
            default:
                FolderState = Loc.T("Access_StateOpen");
                break;
        }
        if (show is null) return;
        MembersLoading = true;
        try
        {
            var rows = await _svc.GetFolderAccessAsync(show);
            if (SelectedNode != node) return;
            foreach (var r in rows) Members.Add(r);
            _shownFolder = show;
        }
        catch (Exception ex)
        {
            if (SelectedNode == node) FolderState += "\n" + Dialogs.Friendly(ex);
        }
        finally
        {
            MembersLoading = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanCheckSubfolders))]
    private void CheckSubfolders()
    {
        var n = SelectedNode!;
        foreach (var c in n.Children) c.IsChecked = true;
        n.IsExpanded = true;
    }

    private bool CanCheckSubfolders() => SelectedNode is { Children.Count: > 0 } && !IsBusy;

    [RelayCommand]
    private void UncheckAll()
    {
        foreach (var n in Roots.SelectMany(r => r.Descendants().Prepend(r))) n.IsChecked = false;
    }

    // ------------------------------------------------------------------ grant / change / revoke

    private bool CanGrant() => _svc is not null && !IsBusy && TargetPaths.Count > 0 && (CheckedPaths.Count > 0 || IsManaged(TargetPaths[0]));
    private bool CanChangeLevel() => _svc is not null && !IsBusy && CheckedPaths.Count == 0 && SelectedMember is not null && SelectedNode is not null && IsManaged(SelectedNode.Path);
    private bool CanRevoke() => _svc is not null && !IsBusy && (CheckedPaths.Count > 0 || (SelectedMember is not null && SelectedNode is not null && IsManaged(SelectedNode.Path)));
    private bool CanClose() => _svc is not null && !IsBusy && TargetPaths.Count > 0 && (CheckedPaths.Count > 0 || _svc.Planner.Get(TargetPaths[0])?.Unique == false);

    private bool AllManaged(List<string> paths)
    {
        var bad = paths.Where(p => !IsManaged(p)).ToList();
        if (bad.Count == 0) return true;
        Dialogs.Error(Loc.T("Access_NotAllManaged"), bad);
        return false;
    }

    [RelayCommand(CanExecute = nameof(CanGrant))]
    private Task GrantAsync() => StartGrantAsync("", AccessLevel.NoDelete);

    [RelayCommand(CanExecute = nameof(CanChangeLevel))]
    private Task ChangeLevelAsync()
    {
        var m = SelectedMember!;
        return StartGrantAsync(m.Email, m.Level);
    }

    private async Task StartGrantAsync(string email, AccessLevel level)
    {
        var paths = TargetPaths;
        if (paths.Count == 0 || !AllManaged(paths)) return;
        var svc = _svc!;

        var f = new FormBuilder();
        var tbEmail = f.Text(Loc.T("Grant_Email"), email);
        var tbName = f.Text(Loc.T("Grant_GuestName"));
        var levels = AccessLevels.All.Select(l => (object)AccessLevels.Text(l)).ToList();
        var cbLevel = f.Combo(Loc.T("Grant_Level"), levels, Array.IndexOf(AccessLevels.All, level));
        var companies = new List<object> { Loc.T("Grant_CompanyAuto") };
        companies.AddRange(svc.CompanyGroups.Keys);
        var cbCompany = f.Combo(Loc.T("Grant_Company"), companies);
        f.Note(Loc.T("Grant_Hint"));
        var title = paths.Count > 1 ? Loc.F("Grant_TitleMany", paths.Count) : Loc.F("Grant_TitleOne", paths[0]);
        if (!f.Show(title, Loc.T("Btn_Next"), () => tbEmail.Text.Contains('@') ? null : Loc.T("Grant_ErrEmail"))) return;
        var mail = tbEmail.Text.Trim();
        var lvl = AccessLevels.All[cbLevel.SelectedIndex];
        var company = cbCompany.SelectedIndex > 0 ? (string)cbCompany.SelectedItem : null;

        PlanUser? user = null;
        if (!await RunAsync(Loc.F("Status_Finding", mail), async () => user = await svc.FindUserAsync(mail))) return;
        if (user is null)
        {
            var domain = mail[(mail.LastIndexOf('@') + 1)..].ToLowerInvariant();
            if (App.Config.InternalDomains.Contains(domain, StringComparer.OrdinalIgnoreCase))
            {
                Dialogs.Error(Loc.F("Grant_EmployeeNotFound", mail));
                return;
            }
            if (!Dialogs.Confirm(Loc.T("Grant_InviteTitle"), Loc.F("Grant_InviteText", mail), null, Loc.T("Btn_Invite"))) return;
            var name = tbName.Text.Trim().Length > 0 ? tbName.Text.Trim() : mail;
            if (!await RunAsync(Loc.F("Status_Inviting", mail), async () => user = await svc.InviteGuestAsync(mail, name))) return;
            if (user is null) { Dialogs.Error(Loc.T("Grant_InvitedNotFound")); return; }
        }

        var companyId = user.Internal ? null : svc.CompanyGroupFor(user.Email, company);
        List<PlanStep> plan = [];
        if (!await RunAsync(Loc.T("Status_Planning"), async () => plan = await svc.BuildGrantPlanAsync(user, paths, lvl, companyId))) return;
        if (!ConfirmPlan(Loc.F("Grant_ConfirmTitle", user.DisplayName), Loc.F("Grant_ConfirmText", user.DisplayName, user.Email, AccessLevels.Text(lvl)), plan)) return;
        if (await RunAsync(Loc.T("Status_Applying"), () => svc.ExecutePlanAsync(plan, "Grant", user.Email)))
        {
            Dialogs.Info(Loc.T("Cmd_Grant"), Loc.T("Access_Applied"));
            if (SelectedNode is { } n) await ShowFolderAsync(n);
        }
    }

    private static bool ConfirmPlan(string title, string text, List<PlanStep> plan)
    {
        if (!plan.Any(s => s.Op != PlanOp.None))
        {
            Dialogs.Info(title, Loc.T("Access_NothingToDo"), plan.Select(s => s.Text));
            return false;
        }
        var lines = new List<string>();
        string? last = null;
        foreach (var s in plan)
        {
            if (s.Folder is not null && s.Folder != last) { lines.Add($"[{s.Folder}]"); last = s.Folder; }
            lines.Add(s.Text);
        }
        var warn = plan.FirstOrDefault(s => s.IsWarning)?.Text;
        return Dialogs.Confirm(title, text, lines, Loc.T("Btn_Apply"), warning: warn);
    }

    [RelayCommand(CanExecute = nameof(CanRevoke))]
    private async Task RevokeAsync()
    {
        var svc = _svc!;
        var paths = CheckedPaths;
        string email, userId, display;
        if (paths.Count > 0)
        {
            if (!AllManaged(paths)) return;
            var input = Dialogs.Input(Loc.T("Cmd_Revoke"), Loc.F("Revoke_EmailLabel", paths.Count), SelectedMember?.Email ?? "",
                validate: s => s.Contains('@') ? null : Loc.T("Grant_ErrEmail"), primary: Loc.T("Btn_Next"));
            if (input is null) return;
            PlanUser? u = null;
            if (!await RunAsync(Loc.F("Status_Finding", input), async () => u = await svc.FindUserAsync(input))) return;
            if (u is null) { Dialogs.Error(Loc.F("Err_NotInTenant", input)); return; }
            email = u.Email; userId = u.Id; display = u.DisplayName;
        }
        else
        {
            var m = SelectedMember!;
            paths = [_shownFolder?.Path ?? SelectedNode!.Path];
            email = m.Email; userId = m.UserId; display = m.Name;
        }
        List<PlanStep> plan = [];
        if (!await RunAsync(Loc.T("Status_Planning"), async () => plan = await svc.BuildRevokePlanAsync(userId, paths))) return;
        if (paths.Count == 1)
        {
            var subs = svc.Planner.ManagedSubfolders(paths[0]).ToList();
            if (subs.Count > 0) plan.Add(new PlanStep { Text = Loc.F("Revoke_SubfoldersKept", string.Join(", ", subs)) });
        }
        if (!ConfirmPlan(Loc.F("Revoke_ConfirmTitle", display), Loc.F("Revoke_ConfirmText", display, email), plan)) return;
        if (await RunAsync(Loc.T("Status_Applying"), () => svc.ExecutePlanAsync(plan, "Revoke", email)) && SelectedNode is { } n)
            await ShowFolderAsync(n);
    }

    // ------------------------------------------------------------------ close folders

    [RelayCommand(CanExecute = nameof(CanClose))]
    private async Task CloseAsync()
    {
        var svc = _svc!;
        var checkedPaths = CheckedPaths;
        var alwaysRead = App.Config.AlwaysRead.Count > 0 ? Loc.F("Close_AlwaysReadNote", string.Join(", ", App.Config.AlwaysRead.Select(a => a.Upn))) : "";
        Dictionary<string, string> keys;
        if (checkedPaths.Count > 0)
        {
            var bad = checkedPaths.Where(p => svc.Planner.Get(p)?.Unique == true).ToList();
            if (bad.Count > 0) { Dialogs.Error(Loc.T("Close_AlreadyUnique"), bad); return; }
            keys = svc.Planner.BatchKeys(checkedPaths);
        }
        else
        {
            var path = SelectedNode!.Path;
            var key = Dialogs.Input(Loc.T("Cmd_Close"), Loc.F("Close_KeyLabel", path, svc.Settings.FolderGroupPrefix), AccessPlanner.SuggestedKey(path),
                Loc.T("Close_KeyHint"), s => AccessPlanner.IsValidKey(s) ? null : Loc.T("Close_ErrKey"), Loc.T("Btn_Next"));
            if (key is null) return;
            keys = new() { [path] = key };
        }

        var list = keys.Select(kv => $"{kv.Key}  →  {svc.Planner.GroupName(kv.Value, AccessLevel.Read).Replace("-Read", "-…")}").ToList();
        var needCopy = keys.Keys.Any(p => svc.Planner.Governing(FolderInfo.Parent(p))?.Managed == true ||
                                         keys.Keys.Any(q => p.StartsWith(q + "/", StringComparison.OrdinalIgnoreCase)));
        bool copy;
        if (needCopy)
        {
            var parents = keys.Keys.Select(p => svc.Planner.Governing(FolderInfo.Parent(p))?.Path).OfType<string>().Distinct().ToList();
            var answer = Dialogs.Ask(Loc.T("Cmd_Close"),
                Loc.F("Close_CopyQuestion", string.Join("\n", list), string.Join(", ", parents)) + alwaysRead,
                Loc.T("Close_CopyYes"), Loc.T("Close_CopyNo"));
            if (answer is null) return;
            copy = answer.Value;
        }
        else
        {
            if (!Dialogs.Confirm(Loc.T("Cmd_Close"), Loc.T("Close_Confirm") + alwaysRead, list, Loc.T("Cmd_Close"), danger: false,
                    warning: Loc.T("Close_TimeNote"))) return;
            copy = false;
        }

        var closed = new List<string>();
        var problems = new List<string>();
        var n = 0;
        await RunAsync(Loc.T("Status_Closing"), async progress =>
        {
            foreach (var (path, key) in keys.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
            {
                n++;
                var p = new Progress<string>(s => ((IProgress<string>)progress).Report($"({n}/{keys.Count}) {path}: {s}"));
                problems.AddRange(await svc.CloseFolderAsync(path, key, copy, p));
                closed.Add($"{path}  ({svc.Planner.GroupName(key, AccessLevel.Read).Replace("-Read", "-…")})");
            }
        });
        await ReloadAsync();
        if (closed.Count > 0 || keys.Count > 1) Dialogs.Info(Loc.T("Cmd_Close"), Loc.F("Close_Done", closed.Count, keys.Count), closed);
        if (problems.Count > 0) Dialogs.Error(Loc.T("Close_AlwaysReadFailed"), problems);
    }

    // ------------------------------------------------------------------ user access report

    [RelayCommand]
    private async Task UserAccessAsync()
    {
        if (_svc is null) return;
        var email = Dialogs.Input(Loc.T("Cmd_UserAccess"), Loc.T("Grant_Email"), SelectedMember?.Email ?? "",
            validate: s => s.Contains('@') ? null : Loc.T("Grant_ErrEmail"), primary: Loc.T("Btn_Show"));
        if (email is null) return;
        (PlanUser User, string Site, List<(string Folder, AccessLevel Level)> Folders) r = default;
        if (!await RunAsync(Loc.F("Status_Finding", email), async () => r = await _svc.UserAccessAsync(email)) || r.Folders is null || r.User is null) return;
        var lines = r.Folders.Count > 0 ? r.Folders.Select(x => $"{x.Folder}: {AccessLevels.Text(x.Level)}").ToList() : [Loc.T("UserAccess_None")];
        Dialogs.Info(Loc.T("Cmd_UserAccess"), Loc.F("UserAccess_Text", r.User.DisplayName, r.User.Email, r.Site), lines.Append(Loc.T("UserAccess_Note")));
    }
}
