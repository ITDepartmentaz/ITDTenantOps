using ITD.TenantOps.Infrastructure;
using System.Windows;
using ITD.TenantOps.ViewModels;

namespace ITD.TenantOps.Views;

public partial class WizardWindow : Window
{
    public WizardWindow()
    {
        InitializeComponent();
        WindowFit.Apply(this);
        var vm = new WizardViewModel();
        vm.Completed += () => DialogResult = true; // closes the dialog
        DataContext = vm;
    }
}
