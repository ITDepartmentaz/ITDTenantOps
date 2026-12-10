using System.Windows.Markup;
using ITD.TenantOps.Core.Localization;

namespace ITD.TenantOps.Infrastructure;

/// <summary>XAML: Text="{l:T Users_Title}" - text from Strings.resx.</summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class T(string key) : MarkupExtension
{
    public string Key { get; set; } = key;

    public override object ProvideValue(IServiceProvider serviceProvider) => Loc.T(Key);
}
