using ITD.TenantOps.Infrastructure;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using ITD.TenantOps.ViewModels;

namespace ITD.TenantOps;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        WindowFit.Apply(this);
        DataContext = new MainViewModel();
    }

    private void Account_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { ContextMenu: { } menu } b)
        {
            menu.DataContext = DataContext;
            menu.PlacementTarget = b;
            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;
        }
    }
}
