using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ITD.TenantOps.Core.Export;
using ITD.TenantOps.Core.Localization;
using ITD.TenantOps.Core.Logging;
using ITD.TenantOps.Infrastructure;

namespace ITD.TenantOps.ViewModels;

public sealed partial class LogViewModel : PageViewModel
{
    private List<ActionEntry> _all = [];

    public LogViewModel()
    {
        App.Log.Written += e => Application.Current?.Dispatcher.BeginInvoke(() => { _all.Add(e); Apply(); });
    }

    public override string Title => Loc.T("Nav_Log");
    public override string Subtitle => Loc.F("Log_Subtitle", App.Log.Folder);

    public ObservableCollection<ActionEntry> Rows { get; } = [];

    [ObservableProperty] private string _query = "";
    [ObservableProperty] private bool _errorsOnly;
    [ObservableProperty] private string _countText = "";

    partial void OnQueryChanged(string value) => Apply();
    partial void OnErrorsOnlyChanged(bool value) => Apply();

    public override Task ActivateAsync()
    {
        _all = App.Log.ReadAll();
        Apply();
        return Task.CompletedTask;
    }

    private IEnumerable<ActionEntry> Filtered()
    {
        var q = Query.Trim();
        return _all.Where(e => !ErrorsOnly || e.Result != "ok")
            .Where(e => q.Length == 0 || $"{e.Operator} {e.Tenant} {e.Action} {e.Target} {e.Detail} {e.Error}".Contains(q, StringComparison.CurrentCultureIgnoreCase))
            .OrderByDescending(e => e.Time);
    }

    private void Apply()
    {
        Rows.Clear();
        foreach (var e in Filtered().Take(5000)) Rows.Add(e);
        CountText = Loc.F("Log_Count", Rows.Count, _all.Count);
    }

    [RelayCommand]
    private void Export()
    {
        var dlg = new Microsoft.Win32.SaveFileDialog { InitialDirectory = App.OutputFolder, FileName = $"actions_{DateTime.Now:yyyy-MM-dd}.csv", Filter = "CSV|*.csv" };
        Directory.CreateDirectory(App.OutputFolder);
        if (dlg.ShowDialog() != true) return;
        CsvWriter.Write(dlg.FileName,
            [.. new[] { "Col_Time", "Col_Operator", "Col_Tenant", "Col_Action", "Col_Target", "Col_Detail", "Col_Result", "Col_Error" }.Select(Loc.T)],
            Filtered().Select(e => (IReadOnlyList<string?>)[e.Time.ToString("yyyy-MM-dd HH:mm:ss"), e.Operator, e.Tenant, e.Action, e.Target, e.Detail, e.Result, e.Error]));
        Dialogs.Info(Loc.T("Cmd_Export"), Loc.F("Export_Done", Rows.Count, dlg.FileName));
    }

    [RelayCommand]
    private void OpenFolder() => Process.Start(new ProcessStartInfo(App.Log.Folder) { UseShellExecute = true });
}
