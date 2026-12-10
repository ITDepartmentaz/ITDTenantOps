using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using ITD.TenantOps.Core.Entra;

namespace ITD.TenantOps.Infrastructure;

public sealed class BoolToVisibility : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var b = value switch { bool x => x, null => false, string s => s.Length > 0, int i => i > 0, System.Collections.ICollection c => c.Count > 0, _ => true };
        return b ^ Invert ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class InverseBool : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is not true;
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => value is not true;
}

public sealed class InitialsConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => UserInfo.Initials(value as string);
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Stable avatar color from a name (Fluent "colorful" avatar palette).</summary>
public sealed class NameToBrush : IValueConverter
{
    private static readonly string[] Palette =
        ["#0F6CBD", "#8764B8", "#038387", "#CA5010", "#4F6BED", "#C239B3", "#00809D", "#986F0B", "#498205", "#C50F1F", "#5C2E91", "#0078D4"];

    public static Brush For(string? s)
    {
        var h = 0;
        foreach (var c in s ?? "") h = unchecked(h * 31 + c);
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(Palette[Math.Abs(h % Palette.Length)]));
        brush.Freeze();
        return brush;
    }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => For(value as string);
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>List of strings to "a, b, c".</summary>
public sealed class JoinList : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is IEnumerable<string> list ? string.Join(", ", list) : "";

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>"#RRGGBB" to brush; falls back to a color derived from the parameter-less value.</summary>
public sealed class HexToBrush : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is string s && s.StartsWith('#'))
        {
            try
            {
                return new SolidColorBrush((Color)ColorConverter.ConvertFromString(s));
            }
            catch (FormatException)
            {
            }
        }
        return NameToBrush.For(value as string);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
