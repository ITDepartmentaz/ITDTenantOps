using System.Globalization;
using System.Resources;

namespace ITD.TenantOps.Core.Localization;

/// <summary>
/// All user-visible text comes from Strings.resx (English, the neutral language).
/// Keeping text in one resource file makes wording consistent and a later translation possible.
/// </summary>
public static class Loc
{
    private static readonly ResourceManager Resources =
        new("ITD.TenantOps.Core.Localization.Strings", typeof(Loc).Assembly);

    public static string T(string key) => Resources.GetString(key, CultureInfo.InvariantCulture) ?? $"[{key}]";

    /// <summary>Formats with the Windows regional settings (dates, numbers).</summary>
    public static string F(string key, params object?[] args) => string.Format(CultureInfo.CurrentCulture, T(key), args);

    public static bool Has(string key) => Resources.GetString(key, CultureInfo.InvariantCulture) is not null;
}
