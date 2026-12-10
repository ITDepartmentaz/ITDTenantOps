using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ITD.TenantOps.Infrastructure;

/// <summary>
/// Long text in grids: text columns end cut-off text with an ellipsis, and in grids with
/// <c>GridText.Trim="True"</c> (the AdminGrid style) a cell whose text is cut off shows the full text as its tooltip.
/// Cells whose text fits get no tooltip.
/// </summary>
public static class GridText
{
    public static readonly DependencyProperty TrimProperty = DependencyProperty.RegisterAttached(
        "Trim", typeof(bool), typeof(GridText), new PropertyMetadata(false, OnTrimChanged));

    public static bool GetTrim(DependencyObject d) => (bool)d.GetValue(TrimProperty);
    public static void SetTrim(DependencyObject d, bool value) => d.SetValue(TrimProperty, value);

    private static readonly Lazy<Style> TrimmedText = new(() =>
    {
        var style = new Style(typeof(TextBlock), DataGridTextColumn.DefaultElementStyle);
        style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
        style.Seal();
        return style;
    });

    private static void OnTrimChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not DataGrid grid || !(bool)e.NewValue) return;
        // columns declared in XAML are added after the style is applied
        grid.Loaded += (_, _) => TrimColumns(grid);
        grid.Columns.CollectionChanged += (_, _) => TrimColumns(grid);
        TrimColumns(grid);
    }

    /// <summary>
    /// DataGridTextColumn gives its TextBlocks an explicit style, so implicit TextBlock styles never reach them:
    /// text columns still on the built-in default element style get one based on it that trims with an ellipsis.
    /// </summary>
    private static void TrimColumns(DataGrid grid)
    {
        foreach (var c in grid.Columns.OfType<DataGridTextColumn>())
            if (DependencyPropertyHelper.GetValueSource(c, DataGridBoundColumn.ElementStyleProperty).BaseValueSource == BaseValueSource.Default)
                c.ElementStyle = TrimmedText.Value;
    }

    /// <summary>Call once at startup.</summary>
    public static void Register()
    {
        // ToolTipOpening is a direct event: it reaches the cell only, never the grid
        EventManager.RegisterClassHandler(typeof(DataGridCell), ToolTipService.ToolTipOpeningEvent, new ToolTipEventHandler(OnToolTipOpening));
    }

    private static void OnToolTipOpening(object sender, ToolTipEventArgs e)
    {
        // the AdminGridCell style gives every cell an empty placeholder tooltip so that this event is raised
        if (sender is not DataGridCell cell || cell.ToolTip is not string placeholder || placeholder.Length > 0) return;
        var grid = Parent<DataGrid>(cell);
        var cut = grid is not null && GetTrim(grid) ? TextBlocks(cell).Where(IsTrimmed).Select(t => t.Text).ToList() : [];
        if (cut.Count == 0)
        {
            e.Handled = true; // everything fits: no tooltip
            return;
        }
        cell.ToolTip = string.Join(Environment.NewLine, cut);
        // back to the placeholder afterwards, so the next hover measures again (text or column width may change)
        cell.ToolTipClosing += Reset;

        static void Reset(object s, ToolTipEventArgs _)
        {
            var c = (DataGridCell)s;
            c.ToolTipClosing -= Reset;
            c.ClearValue(FrameworkElement.ToolTipProperty);
        }
    }

    private static bool IsTrimmed(TextBlock tb)
    {
        if (string.IsNullOrEmpty(tb.Text) || !tb.IsVisible || tb.ToolTip is not null) return false;
        var typeface = new Typeface(tb.FontFamily, tb.FontStyle, tb.FontWeight, tb.FontStretch);
        var text = new FormattedText(tb.Text, System.Globalization.CultureInfo.CurrentUICulture, tb.FlowDirection, typeface,
            tb.FontSize, Brushes.Black, VisualTreeHelper.GetDpi(tb).PixelsPerDip);
        return text.WidthIncludingTrailingWhitespace > tb.ActualWidth - tb.Padding.Left - tb.Padding.Right + 0.5;
    }

    private static IEnumerable<TextBlock> TextBlocks(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is TextBlock tb) yield return tb;
            foreach (var inner in TextBlocks(child)) yield return inner;
        }
    }

    private static T? Parent<T>(DependencyObject d) where T : DependencyObject
    {
        for (var p = VisualTreeHelper.GetParent(d); p is not null; p = VisualTreeHelper.GetParent(p))
            if (p is T t) return t;
        return null;
    }
}
