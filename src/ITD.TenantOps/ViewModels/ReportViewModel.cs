using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ITD.TenantOps.Core.Config;
using ITD.TenantOps.Core.Localization;
using ITD.TenantOps.Core.Reports;
using ITD.TenantOps.Infrastructure;

namespace ITD.TenantOps.ViewModels;

public sealed partial class TenantPick(TenantConfig tenant) : ObservableObject
{
    public TenantConfig Tenant { get; } = tenant;
    public string Name => Tenant.Name;
    [ObservableProperty] private bool _isChecked = true;
}

public sealed partial class ReportViewModel : PageViewModel
{
    public ReportViewModel()
    {
        App.ConfigChanged += RebuildTenants;
        RebuildTenants();
    }

    public override string Title => Loc.T("Nav_Report");
    public override string Subtitle => Loc.T("Report_Subtitle_Page");

    public ObservableCollection<TenantPick> Tenants { get; } = [];
    public ObservableCollection<ReportTenant> Summary { get; } = [];
    public ObservableCollection<ReportUser> NoMfa { get; } = [];
    public ObservableCollection<ReportAdmin> Admins { get; } = [];
    public ObservableCollection<ReportLicense> Licenses { get; } = [];
    public ObservableCollection<ReportUser> LicensedDisabled { get; } = [];

    [ObservableProperty] private int _inactiveDays = 30;
    [ObservableProperty] private bool _hasReport;
    [ObservableProperty] private string _kpiMembers = "";
    [ObservableProperty] private string _kpiGuests = "";
    [ObservableProperty] private string _kpiNoMfa = "";
    [ObservableProperty] private string _kpiLicenses = "";
    [ObservableProperty] private string _kpiLicOff = "";
    [ObservableProperty] private string _reportInfo = "";
    [ObservableProperty] private string? _htmlPath;

    private void RebuildTenants()
    {
        Tenants.Clear();
        foreach (var t in App.Config.Tenants) Tenants.Add(new TenantPick(t));
    }

    [RelayCommand]
    private async Task RunReportAsync()
    {
        var chosen = Tenants.Where(t => t.IsChecked).Select(t => t.Tenant).ToList();
        if (chosen.Count == 0) { Dialogs.Info(Title, Loc.T("Report_ChooseTenants")); return; }
        TenantReport? report = null;
        var folder = Path.Combine(App.OutputFolder, "Reports", DateTime.Now.ToString("yyyy-MM-dd_HHmm"));
        if (!await RunAsync(Loc.T("Report_Running"), async p =>
            {
                report = await new TenantReportService(App.Graph).BuildAsync(chosen, Math.Max(1, InactiveDays), p, CancellationToken.None);
                HtmlPath = await Task.Run(() => TenantReportService.Save(report, folder));
            })) return;
        Show(report!);
    }

    private void Show(TenantReport r)
    {
        void Fill<T>(ObservableCollection<T> target, IEnumerable<T> items)
        {
            target.Clear();
            foreach (var i in items) target.Add(i);
        }
        Fill(Summary, r.Tenants);
        Fill(NoMfa, r.NoMfa);
        Fill(Admins, r.Admins.OrderBy(a => a.Tenant).ThenBy(a => !a.IsGlobalAdmin).ThenBy(a => a.Role).ThenBy(a => a.Who));
        Fill(Licenses, r.Licenses.OrderBy(l => l.Tenant).ThenBy(l => !l.Paid).ThenBy(l => l.License));
        Fill(LicensedDisabled, r.LicensedDisabled);
        KpiMembers = r.Tenants.Sum(t => t.Members).ToString();
        KpiGuests = r.Tenants.Sum(t => t.Guests).ToString();
        KpiNoMfa = NoMfa.Count.ToString();
        KpiLicenses = $"{r.Tenants.Sum(t => t.LicUsed)} / {r.Tenants.Sum(t => t.LicTotal)}";
        KpiLicOff = LicensedDisabled.Count.ToString();
        ReportInfo = Loc.F("Report_Info", r.Created.ToString("dd.MM.yyyy HH:mm"), HtmlPath);
        HasReport = true;
        var failed = r.Tenants.Where(t => !t.Ok).Select(t => $"{t.Tenant}: {t.Error}").ToList();
        if (failed.Count > 0) Dialogs.Error(Loc.T("Report_SomeFailed"), failed);
    }

    [RelayCommand]
    private void OpenHtml()
    {
        if (HtmlPath is not null && File.Exists(HtmlPath)) Process.Start(new ProcessStartInfo(HtmlPath) { UseShellExecute = true });
    }

    [RelayCommand]
    private void OpenFolder()
    {
        var dir = HtmlPath is not null ? Path.GetDirectoryName(HtmlPath) : Path.Combine(App.OutputFolder, "Reports");
        if (dir is null) return;
        Directory.CreateDirectory(dir);
        Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
    }
}
