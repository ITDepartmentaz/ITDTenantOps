using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using ITD.TenantOps.Core.Localization;

namespace ITD.TenantOps.Infrastructure;

/// <summary>Fluent-style modal dialog: title, body, error line, primary + cancel buttons.</summary>
public sealed class DialogWindow : Window
{
    private readonly TextBlock _error;
    private readonly Button _primary;

    public DialogWindow(string title, UIElement body, string? primaryText, bool danger = false, string? cancelText = null, double width = 480)
    {
        Title = title;
        Width = width;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Background = Brushes.White;
        UseLayoutRounding = true;
        FontFamily = (FontFamily)Application.Current.FindResource("UiFont");
        Owner = Dialogs.Owner;
        if (Owner is null) WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var root = new DockPanel { Margin = new Thickness(24, 20, 24, 24), LastChildFill = true };

        var head = new TextBlock { Text = title, FontSize = 20, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) };
        DockPanel.SetDock(head, Dock.Top);
        root.Children.Add(head);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 24, 0, 0) };
        DockPanel.SetDock(buttons, Dock.Bottom);
        _primary = new Button
        {
            Content = primaryText ?? Loc.T("Btn_Ok"),
            Style = (Style)Application.Current.FindResource(danger ? "DangerButton" : "PrimaryButton"),
            IsDefault = true,
        };
        _primary.Click += (_, _) => Accept();
        if (primaryText is not null || cancelText is null) buttons.Children.Add(_primary);
        if (cancelText is not null)
        {
            var cancel = new Button { Content = cancelText, Style = (Style)Application.Current.FindResource("SecondaryButton"), IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
            buttons.Children.Add(cancel);
        }
        root.Children.Add(buttons);

        _error = new TextBlock { Foreground = (Brush)Application.Current.FindResource("Danger"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0), Visibility = Visibility.Collapsed };
        DockPanel.SetDock(_error, Dock.Bottom);
        root.Children.Add(_error);

        root.Children.Add(body);
        Content = root;
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { DialogResult = false; } };
    }

    /// <summary>Returns an error text to keep the dialog open, or null to accept.</summary>
    public Func<string?>? Validate { get; set; }

    private void Accept()
    {
        var err = Validate?.Invoke();
        if (err is not null)
        {
            _error.Text = err;
            _error.Visibility = Visibility.Visible;
            return;
        }
        DialogResult = true;
    }

    public bool ShowModal() => ShowDialog() == true;
}

/// <summary>Builds simple forms (label above control) for dialogs.</summary>
public sealed class FormBuilder
{
    public StackPanel Panel { get; } = new();

    private void Label(string text) =>
        Panel.Children.Add(new TextBlock { Text = text, Style = (Style)Application.Current.FindResource("FieldLabel"), Margin = new Thickness(0, 8, 0, 4) });

    public TextBox Text(string label, string initial = "", string? hint = null)
    {
        Label(label);
        var tb = new TextBox { Text = initial, Height = 32, VerticalContentAlignment = VerticalAlignment.Center };
        Panel.Children.Add(tb);
        if (hint is not null) Note(hint);
        return tb;
    }

    public ComboBox Combo(string label, IEnumerable<object> items, int selected = 0)
    {
        Label(label);
        var cb = new ComboBox { ItemsSource = items.ToList(), SelectedIndex = selected, Height = 32 };
        Panel.Children.Add(cb);
        return cb;
    }

    public CheckBox Check(string text, bool isChecked)
    {
        var c = new CheckBox { Content = text, IsChecked = isChecked, Margin = new Thickness(0, 8, 0, 0) };
        Panel.Children.Add(c);
        return c;
    }

    public TextBlock Note(string text, bool warning = false)
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 6, 0, 0) };
        if (warning)
        {
            t.Foreground = (Brush)Application.Current.FindResource("Warning");
            var b = new Border { Style = (Style)Application.Current.FindResource("WarningBar"), Child = t, Margin = new Thickness(0, 12, 0, 0) };
            t.Margin = new Thickness(0);
            Panel.Children.Add(b);
        }
        else
        {
            t.Foreground = (Brush)Application.Current.FindResource("TextSecondary");
            Panel.Children.Add(t);
        }
        return t;
    }

    public void Add(UIElement e) => Panel.Children.Add(e);

    public bool Show(string title, string primary, Func<string?>? validate = null, bool danger = false, double width = 480)
    {
        var w = new DialogWindow(title, Panel, primary, danger, Loc.T("Btn_Cancel"), width) { Validate = validate };
        return w.ShowModal();
    }
}

/// <summary>Item of a selection list.</summary>
public sealed class PickItem<T>(T value, string label, string? sub) : INotifyPropertyChanged
{
    private bool _checked;
    public T Value { get; } = value;
    public string Label { get; } = label;
    public string? Sub { get; } = sub;

    public bool IsChecked
    {
        get => _checked;
        set { _checked = value; PropertyChanged?.Invoke(this, new(nameof(IsChecked))); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

public static class Dialogs
{
    public static Window? Owner =>
        Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive && w.IsVisible) ??
        (Application.Current?.MainWindow is { IsVisible: true } m ? m : null);

    private static UIElement Body(string message, IEnumerable<string>? lines, string? warning)
    {
        var p = new StackPanel();
        if (message.Length > 0)
            p.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, FontSize = 14 });
        var list = lines?.ToList();
        if (list is { Count: > 0 })
        {
            var items = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
            foreach (var l in list)
            {
                var isHeader = l.StartsWith('[') && l.EndsWith(']');
                items.Children.Add(new TextBlock
                {
                    Text = isHeader ? l.Trim('[', ']') : l, TextWrapping = TextWrapping.Wrap, FontSize = 14,
                    FontWeight = isHeader ? FontWeights.SemiBold : FontWeights.Normal,
                    Margin = isHeader ? new Thickness(0, 8, 0, 2) : new Thickness(12, 2, 0, 2),
                });
            }
            var sv = new ScrollViewer { Content = items, MaxHeight = 360, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            p.Children.Add(sv);
        }
        if (warning is not null)
        {
            p.Children.Add(new Border
            {
                Style = (Style)Application.Current.FindResource("WarningBar"),
                Margin = new Thickness(0, 12, 0, 0),
                Child = new TextBlock { Text = warning, TextWrapping = TextWrapping.Wrap, Foreground = (Brush)Application.Current.FindResource("Warning") },
            });
        }
        return p;
    }

    /// <summary>Confirmation of a write action. The title names the action, the message names the target.</summary>
    public static bool Confirm(string title, string message, IEnumerable<string>? lines = null, string? primary = null, bool danger = false, string? warning = null) =>
        new DialogWindow(title, Body(message, lines, warning), primary ?? Loc.T("Btn_Run"), danger, Loc.T("Btn_Cancel"), 520).ShowModal();

    /// <summary>Three-way question: true = yes, false = no, null = cancel.</summary>
    public static bool? Ask(string title, string message, string yes, string no, string? warning = null)
    {
        bool? result = null;
        var body = Body(message, null, warning);
        var w = new DialogWindow(title, body, yes, false, Loc.T("Btn_Cancel"), 520);
        // add the "no" button next to the primary one
        var root = (DockPanel)w.Content;
        var buttons = root.Children.OfType<StackPanel>().First();
        var noBtn = new Button { Content = no, Style = (Style)Application.Current.FindResource("SecondaryButton"), Margin = new Thickness(8, 0, 0, 0) };
        noBtn.Click += (_, _) => { result = false; w.DialogResult = false; };
        buttons.Children.Insert(1, noBtn);
        if (w.ShowModal()) return true;
        return result;
    }

    public static void Info(string title, string message, IEnumerable<string>? lines = null) =>
        new DialogWindow(title, Body(message, lines, null), Loc.T("Btn_Close"), false, null, 520).ShowModal();

    public static void Error(string message, IEnumerable<string>? lines = null) =>
        new DialogWindow(Loc.T("Dlg_ErrorTitle"), Body(message, lines, null), Loc.T("Btn_Close"), false, null, 520).ShowModal();

    public static void Error(Exception ex) => Error(Friendly(ex));

    public static string Friendly(Exception ex)
    {
        if (ex is AggregateException { InnerException: { } inner }) ex = inner;
        return ex switch
        {
            Microsoft.Identity.Client.MsalServiceException m when m.ErrorCode == "access_denied" => Loc.T("Err_AccessDenied"),
            Microsoft.Identity.Client.MsalClientException m when m.ErrorCode == "authentication_canceled" => Loc.T("Err_SignInCanceled"),
            Microsoft.Identity.Client.MsalException m => Loc.F("Err_SignIn", m.Message.Split('\n')[0]),
            OperationCanceledException => Loc.T("Err_Canceled"),
            _ => ex.Message,
        };
    }

    /// <summary>Shows a one-time secret (temporary password) with a copy button.</summary>
    public static void Secret(string title, string message, string secret)
    {
        var p = new StackPanel();
        p.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, FontSize = 14 });
        var row = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        var copy = new Button { Content = Loc.T("Btn_Copy"), Style = (Style)Application.Current.FindResource("SecondaryButton"), Margin = new Thickness(8, 0, 0, 0) };
        DockPanel.SetDock(copy, Dock.Right);
        var tb = new TextBox { Text = secret, IsReadOnly = true, FontFamily = new FontFamily("Consolas"), FontSize = 18, Height = 36, VerticalContentAlignment = VerticalAlignment.Center };
        copy.Click += (_, _) => { Clipboard.SetText(secret); copy.Content = Loc.T("Btn_Copied"); };
        row.Children.Add(copy);
        row.Children.Add(tb);
        p.Children.Add(row);
        new DialogWindow(title, p, Loc.T("Btn_Close"), false, null, 520).ShowModal();
    }

    public static string? Input(string title, string label, string initial = "", string? hint = null, Func<string, string?>? validate = null, string? primary = null)
    {
        var f = new FormBuilder();
        var tb = f.Text(label, initial, hint);
        tb.Loaded += (_, _) => { tb.Focus(); tb.SelectAll(); };
        return f.Show(title, primary ?? Loc.T("Btn_Ok"), validate is null ? null : () => validate(tb.Text.Trim())) ? tb.Text.Trim() : null;
    }

    /// <summary>Searchable list with check boxes (or single selection). Returns the chosen values.</summary>
    public static List<T>? Pick<T>(string title, string hint, IEnumerable<T> values, Func<T, string> label, Func<T, string?>? sub = null,
        bool multi = true, string? primary = null, IEnumerable<T>? preChecked = null, bool allowEmpty = false)
    {
        var pre = preChecked?.ToHashSet();
        var items = new ObservableCollection<PickItem<T>>(values.Select(v => new PickItem<T>(v, label(v), sub?.Invoke(v)) { IsChecked = pre?.Contains(v) == true }));
        var view = CollectionViewSource.GetDefaultView(items);
        var p = new DockPanel();
        var top = new StackPanel();
        DockPanel.SetDock(top, Dock.Top);
        top.Children.Add(new TextBlock { Text = hint, TextWrapping = TextWrapping.Wrap, Foreground = (Brush)Application.Current.FindResource("TextSecondary") });
        var search = new TextBox { Height = 32, Margin = new Thickness(0, 8, 0, 8), VerticalContentAlignment = VerticalAlignment.Center };
        top.Children.Add(search);
        p.Children.Add(top);
        var count = new TextBlock { Margin = new Thickness(0, 8, 0, 0), Foreground = (Brush)Application.Current.FindResource("TextSecondary") };
        DockPanel.SetDock(count, Dock.Bottom);
        p.Children.Add(count);

        var list = new ListBox
        {
            Height = 360, ItemsSource = view, SelectionMode = multi ? SelectionMode.Extended : SelectionMode.Single,
            BorderThickness = new Thickness(1), BorderBrush = (Brush)Application.Current.FindResource("Stroke"),
        };
        VirtualizingPanel.SetIsVirtualizing(list, true);
        var tpl = new DataTemplate();
        var stack = new FrameworkElementFactory(typeof(StackPanel));
        stack.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        if (multi)
        {
            var cb = new FrameworkElementFactory(typeof(CheckBox));
            cb.SetBinding(ToggleButton_IsChecked, new Binding("IsChecked") { Mode = BindingMode.TwoWay });
            cb.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            cb.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 4, 0));
            stack.AppendChild(cb);
        }
        var texts = new FrameworkElementFactory(typeof(StackPanel));
        var t1 = new FrameworkElementFactory(typeof(TextBlock));
        t1.SetBinding(TextBlock.TextProperty, new Binding("Label"));
        var t2 = new FrameworkElementFactory(typeof(TextBlock));
        t2.SetBinding(TextBlock.TextProperty, new Binding("Sub"));
        t2.SetValue(TextBlock.FontSizeProperty, 12.0);
        t2.SetValue(TextBlock.ForegroundProperty, Application.Current.FindResource("TextSecondary"));
        texts.AppendChild(t1);
        texts.AppendChild(t2);
        stack.AppendChild(texts);
        tpl.VisualTree = stack;
        list.ItemTemplate = tpl;
        p.Children.Add(list);

        void UpdateCount() => count.Text = multi ? Loc.F("Pick_Selected", items.Count(i => i.IsChecked)) : "";
        foreach (var i in items) i.PropertyChanged += (_, _) => UpdateCount();
        UpdateCount();
        search.TextChanged += (_, _) =>
        {
            var q = search.Text.Trim();
            view.Filter = q.Length == 0 ? null : o => o is PickItem<T> pi &&
                (pi.Label.Contains(q, StringComparison.CurrentCultureIgnoreCase) || (pi.Sub?.Contains(q, StringComparison.CurrentCultureIgnoreCase) ?? false));
        };
        list.KeyDown += (_, e) =>
        {
            if (multi && e.Key == Key.Space)
            {
                foreach (var s in list.SelectedItems.OfType<PickItem<T>>()) s.IsChecked = !s.IsChecked;
                e.Handled = true;
            }
        };
        search.Loaded += (_, _) => search.Focus();
        var w = new DialogWindow(title, p, primary ?? Loc.T("Btn_Select"), false, Loc.T("Btn_Cancel"), 600)
        {
            Validate = () => multi
                ? allowEmpty || items.Any(i => i.IsChecked) ? null : Loc.T("Pick_NothingSelected")
                : list.SelectedItem is null ? Loc.T("Pick_NothingSelected") : null,
        };
        if (!multi) list.MouseDoubleClick += (_, _) => { if (list.SelectedItem is not null) w.DialogResult = true; };
        if (!w.ShowModal()) return null;
        return multi ? items.Where(i => i.IsChecked).Select(i => i.Value).ToList()
                     : list.SelectedItem is PickItem<T> one ? [one.Value] : [];
    }

    private static readonly DependencyProperty ToggleButton_IsChecked = System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty;
}
