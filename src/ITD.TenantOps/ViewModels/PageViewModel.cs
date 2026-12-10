using CommunityToolkit.Mvvm.ComponentModel;
using ITD.TenantOps.Infrastructure;

namespace ITD.TenantOps.ViewModels;

public abstract partial class PageViewModel : ObservableObject
{
    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private string _status = "";

    protected static AppServices App => AppServices.Current;

    public abstract string Title { get; }
    public virtual string Subtitle => "";

    /// <summary>Runs an operation with busy state and progress text; shows errors in a dialog.</summary>
    protected async Task<bool> RunAsync(string status, Func<IProgress<string>, Task> work)
    {
        if (IsBusy) return false;
        IsBusy = true;
        Status = status;
        var progress = new Progress<string>(s => Status = s);
        try
        {
            await work(progress);
            return true;
        }
        catch (Exception ex)
        {
            Dialogs.Error(ex);
            return false;
        }
        finally
        {
            IsBusy = false;
            Status = "";
        }
    }

    protected Task<bool> RunAsync(string status, Func<Task> work) => RunAsync(status, _ => work());

    public virtual Task ActivateAsync() => Task.CompletedTask;

    partial void OnIsBusyChanged(bool value) => OnBusyChanged();

    protected virtual void OnBusyChanged()
    {
    }
}
