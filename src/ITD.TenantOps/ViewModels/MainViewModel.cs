using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ITD.TenantOps.Core.Entra;
using ITD.TenantOps.Core.Localization;
using ITD.TenantOps.Infrastructure;

namespace ITD.TenantOps.ViewModels;

public sealed partial class NavItem(string glyph, PageViewModel page) : ObservableObject
{
    public string Glyph { get; } = glyph;
    public PageViewModel Page { get; } = page;
    public string Text => Page.Title;
    [ObservableProperty] private bool _isSelected;
}

public sealed partial class MainViewModel : ObservableObject
{
    public MainViewModel()
    {
        Items =
        [
            new("", new UsersViewModel()),
            new("", new GroupsViewModel()),
            new("", new AccessViewModel()),
            new("", new ReportViewModel()),
            new("", new AdminsViewModel()),
            new("", new LogViewModel()),
        ];
        SettingsItem = new NavItem("", new SettingsViewModel());
        foreach (var i in Items.Append(SettingsItem))
            i.PropertyChanged += (s, e) =>
            {
                if (e.PropertyName == nameof(NavItem.IsSelected) && s is NavItem { IsSelected: true } n) _ = SelectAsync(n);
            };
        AppServices.Current.ConfigChanged += UpdateAccount;
        UpdateAccount();
        Items[0].IsSelected = true;
    }

    public IReadOnlyList<NavItem> Items { get; }
    public NavItem SettingsItem { get; }

    [ObservableProperty] private PageViewModel? _current;
    [ObservableProperty] private string _accountName = "";
    [ObservableProperty] private string _accountDetail = "";
    [ObservableProperty] private string _accountInitials = "";

    private async Task SelectAsync(NavItem item)
    {
        Current = item.Page;
        try
        {
            await item.Page.ActivateAsync();
        }
        catch (Exception ex)
        {
            Dialogs.Error(ex);
        }
    }

    public void UpdateAccount()
    {
        var app = AppServices.Current;
        AccountName = app.Operator ?? Loc.T("Common_NotSignedIn");
        AccountInitials = app.Auth.Account is { } a ? UserInfo.Initials(a.Username.Split('@')[0]) : "";
        AccountDetail = Loc.F("Shell_Tenants", app.Config.Tenants.Count);
    }

    [RelayCommand]
    private async Task SignOutAsync()
    {
        if (!Dialogs.Confirm(Loc.T("Cmd_SignOut"), Loc.T("Confirm_SignOut"), primary: Loc.T("Cmd_SignOut"))) return;
        await AppServices.Current.Auth.SignOutAsync();
        AppServices.Current.Tenants.Clear();
        UpdateAccount();
    }

    [RelayCommand]
    private async Task SignInAsync()
    {
        var app = AppServices.Current;
        try
        {
            await app.InitializeAuthAsync();
            var r = await app.Auth.SignInAsync();
            app.Log.Operator = r.Account.Username;
        }
        catch (Exception ex)
        {
            Dialogs.Error(ex);
        }
        UpdateAccount();
    }
}
