using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ITD.TenantOps.Core.Localization;
using ITD.TenantOps.Infrastructure;

namespace ITD.TenantOps.ViewModels;

public sealed partial class WizardStep(SettingsSection section, string title, string text, bool optional) : ObservableObject
{
    public SettingsSection Section { get; } = section;
    public string Title { get; } = title;
    public string Text { get; } = text;
    public bool Optional { get; } = optional;
    public int Number { get; init; }
    [ObservableProperty] private bool _isCurrent;
    [ObservableProperty] private bool _isDone;
}

/// <summary>First-run setup: the settings sections, one per step.</summary>
public sealed partial class WizardViewModel : ObservableObject
{
    public WizardViewModel()
    {
        Settings = new SettingsViewModel(wizard: true);
        Steps =
        [
            new(SettingsSection.Registration, Loc.T("Wizard_Step1"), Loc.T("Wizard_Step1Text"), false) { Number = 1 },
            new(SettingsSection.Tenants, Loc.T("Wizard_Step2"), Loc.T("Wizard_Step2Text"), false) { Number = 2 },
            new(SettingsSection.Organization, Loc.T("Wizard_Step3"), Loc.T("Wizard_Step3Text"), true) { Number = 3 },
            new(SettingsSection.SharePoint, Loc.T("Wizard_Step4"), Loc.T("Wizard_Step4Text"), true) { Number = 4 },
            new(SettingsSection.Partners, Loc.T("Wizard_Step5"), Loc.T("Wizard_Step5Text"), true) { Number = 5 },
        ];
        Go(0);
    }

    public SettingsViewModel Settings { get; }
    public IReadOnlyList<WizardStep> Steps { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Current), nameof(IsLast), nameof(NextText))]
    [NotifyCanExecuteChangedFor(nameof(BackCommand))]
    private int _index;

    public WizardStep Current => Steps[Index];
    public bool IsLast => Index == Steps.Count - 1;
    public string NextText => IsLast ? Loc.T("Btn_Finish") : Loc.T("Btn_Next");

    /// <summary>Raised when the wizard finished and the configuration was saved.</summary>
    public event Action? Completed;

    private void Go(int i)
    {
        Index = i;
        for (var k = 0; k < Steps.Count; k++)
        {
            Steps[k].IsCurrent = k == i;
            if (k < i) Steps[k].IsDone = true;
        }
        Settings.OnlySection = Steps[i].Section;
    }

    private bool CanBack() => Index > 0;

    [RelayCommand(CanExecute = nameof(CanBack))]
    private void Back() => Go(Index - 1);

    [RelayCommand]
    private void Next()
    {
        if (Settings.IsBusy) return;
        var err = Settings.ValidateStep(Current.Section);
        if (err is not null)
        {
            Dialogs.Error(err);
            return;
        }
        if (!IsLast)
        {
            Go(Index + 1);
            return;
        }
        if (Settings.TrySave()) Completed?.Invoke();
    }
}
