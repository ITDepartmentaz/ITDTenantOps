using System.Text.RegularExpressions;

namespace ITD.TenantOps.Core.Entra;

/// <summary>Readable names of common license SKUs and the paid/free distinction.</summary>
public static partial class SkuCatalog
{
    private static readonly Dictionary<string, string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["SPB"] = "M365 Business Premium",
        ["SPB_NO_TEAMS"] = "M365 Business Premium (no Teams)",
        ["O365_BUSINESS_PREMIUM"] = "M365 Business Standard",
        ["O365_BUSINESS_PREMIUM_NO_TEAMS"] = "M365 Business Standard (no Teams)",
        ["O365_BUSINESS_ESSENTIALS"] = "M365 Business Basic",
        ["O365_BUSINESS_ESSENTIALS_NO_TEAMS"] = "M365 Business Basic (no Teams)",
        ["O365_BUSINESS"] = "M365 Apps for business",
        ["OFFICESUBSCRIPTION"] = "M365 Apps for enterprise",
        ["EXCHANGESTANDARD"] = "Exchange Online (Plan 1)",
        ["EXCHANGEENTERPRISE"] = "Exchange Online (Plan 2)",
        ["EXCHANGEDESKLESS"] = "Exchange Online Kiosk",
        ["ENTERPRISEPACK"] = "Office 365 E3",
        ["ENTERPRISEPREMIUM"] = "Office 365 E5",
        ["STANDARDPACK"] = "Office 365 E1",
        ["SPE_E3"] = "Microsoft 365 E3",
        ["SPE_E5"] = "Microsoft 365 E5",
        ["SPE_F1"] = "Microsoft 365 F3",
        ["POWER_BI_STANDARD"] = "Power BI (free)",
        ["POWER_BI_PRO"] = "Power BI Pro",
        ["POWER_BI_PRO_DEPT"] = "Power BI Pro (dept)",
        ["FLOW_FREE"] = "Power Automate (free)",
        ["TEAMS_EXPLORATORY"] = "Teams Exploratory",
        ["Microsoft_Teams_Exploratory_Dept"] = "Teams Exploratory",
        ["Microsoft_Teams_Essentials"] = "Teams Essentials",
        ["Microsoft_Teams_Enterprise_New"] = "Teams Enterprise",
        ["Microsoft_365_Copilot"] = "M365 Copilot",
        ["VISIOCLIENT"] = "Visio Plan 2",
        ["PROJECTPROFESSIONAL"] = "Project Plan 3",
        ["AAD_PREMIUM"] = "Entra ID P1",
        ["AAD_PREMIUM_P2"] = "Entra ID P2",
        ["EMS"] = "Enterprise Mobility + Security E3",
        ["INTUNE_A"] = "Intune Plan 1",
    };

    [GeneratedRegex("FREE|EXPLORATORY|^POWER_BI_STANDARD$|WINDOWS_STORE|^STREAM$|VIRAL|POWERAPPS_DEV|RIGHTSMANAGEMENT_ADHOC|_TRIAL|^DEVELOPERPACK",
        RegexOptions.IgnoreCase)]
    private static partial Regex FreeRegex();

    public static string Name(string? partNumber) =>
        partNumber is null ? "?" : Names.TryGetValue(partNumber, out var n) ? n : partNumber;

    public static bool IsPaid(string? partNumber) => partNumber is not null && !FreeRegex().IsMatch(partNumber);
}
