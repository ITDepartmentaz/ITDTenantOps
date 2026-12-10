using System.Windows;
using System.Windows.Controls;
using ITD.TenantOps.ViewModels;

namespace ITD.TenantOps.Views;

public partial class AccessView : UserControl
{
    public AccessView() => InitializeComponent();

    private void Tree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (DataContext is AccessViewModel vm) vm.OnTreeSelectionChanged(e.NewValue as FolderNode);
    }
}
