using ITD.TenantOps.Core.Entra;
using ITD.TenantOps.Core.Graph;
using ITD.TenantOps.Infrastructure;

namespace ITD.TenantOps.ViewModels;

/// <summary>One row of the Users list. Holds the tenant and user objects it was built from.</summary>
public sealed class UserRow(TenantData tenant, GraphUser user)
{
    public TenantData Tenant { get; } = tenant;
    public GraphUser User { get; } = user;

    public string Id => User.Id;
    public string DisplayName => User.DisplayName ?? User.UserPrincipalName ?? User.Id;
    public string Upn => User.UserPrincipalName ?? "";
    public string Email => UserInfo.Email(User);
    public string TenantName => Tenant.Name;
    public string TenantColor => Tenant.Tenant.Color;
    public string TypeText => UserInfo.TypeText(User);
    public string StateText => UserInfo.StateText(User);
    public bool Enabled => User.Enabled;
    public bool IsGuest => User.IsGuest;
    public string Licenses => Tenant.LicensesText(User);
    public string Department => User.Department ?? "";
    public string JobTitle => User.JobTitle ?? "";
    public string Domain => UserInfo.Domain(User);
    public string Created => User.CreatedDateTime?.LocalDateTime.ToString("dd.MM.yyyy") ?? "";
    public string UsageLocation => User.UsageLocation ?? "";
    public bool IsSelf => UserInfo.IsSelf(User, Tenant.MeId, AppServices.Current.Operator);
}
