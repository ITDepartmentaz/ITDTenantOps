using System.Text.Json.Serialization;

namespace ITD.TenantOps.Core.Config;

/// <summary>
/// Settings of one Windows user. Stored as JSON in %LOCALAPPDATA%\ITD TenantOps\config.json.
/// Contains no secrets: tokens live in the separate DPAPI-protected MSAL cache.
/// </summary>
public sealed class AppConfig
{
    public int Version { get; set; } = 1;

    /// <summary>Application (client) ID of the multi-tenant app registration used for sign-in.</summary>
    public string? ClientId { get; set; }

    /// <summary>How the client ID was obtained: "created", "existing" or "graphcli" (Graph only, no SharePoint).</summary>
    public string ClientKind { get; set; } = ClientKinds.Existing;

    /// <summary>Account used for sign-in (login hint). Not a secret.</summary>
    public string? OperatorUpn { get; set; }

    /// <summary>Home tenant of the operator account.</summary>
    public string? HomeTenantId { get; set; }

    public List<TenantConfig> Tenants { get; set; } = [];

    /// <summary>Two-letter country code set on users before a license is assigned (Graph usageLocation).</summary>
    public string UsageLocation { get; set; } = "";

    /// <summary>Domains whose (non-guest) users are treated as own employees.</summary>
    public List<string> InternalDomains { get; set; } = [];

    public SharePointConfig? SharePoint { get; set; }

    /// <summary>Partner companies: guest e-mail domains and the group that gives their guests entry to the site.</summary>
    public List<PartnerCompany> Partners { get; set; } = [];

    /// <summary>People who automatically get "Read" on every folder that is closed.</summary>
    public List<UserRef> AlwaysRead { get; set; } = [];

    /// <summary>Folder where reports and exports are written by default.</summary>
    public string? OutputFolder { get; set; }

    [JsonIgnore]
    public TenantConfig? HomeTenant => Tenants.FirstOrDefault(t => t.IsHome) ??
                                       Tenants.FirstOrDefault(t => string.Equals(t.TenantId, HomeTenantId, StringComparison.OrdinalIgnoreCase));

    [JsonIgnore]
    public bool IsComplete => !string.IsNullOrWhiteSpace(ClientId) && Tenants.Count > 0;
}

public static class ClientKinds
{
    public const string Created = "created";
    public const string Existing = "existing";
    public const string GraphCli = "graphcli";
}

public sealed class TenantConfig
{
    public string TenantId { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>Domain the tenant was added by (for display only).</summary>
    public string Domain { get; set; } = "";
    public bool IsHome { get; set; }
    /// <summary>Accent color of the tenant chip, #RRGGBB.</summary>
    public string Color { get; set; } = "";

    public override string ToString() => Name;
}

public enum AccessLevel
{
    RestrictedView,
    Read,
    NoDelete,
    Contribute,
}

public sealed class SharePointConfig
{
    /// <summary>Absolute site URL, e.g. https://contoso.sharepoint.com/sites/Finance.</summary>
    public string SiteUrl { get; set; } = "";
    public string LibraryId { get; set; } = "";
    public string LibraryTitle { get; set; } = "";
    /// <summary>Server-relative URL of the library root folder, e.g. /sites/Finance/Shared Documents.</summary>
    public string LibraryRootUrl { get; set; } = "";

    /// <summary>Prefix of the four per-folder groups: &lt;prefix&gt;-&lt;key&gt;-&lt;level&gt;.</summary>
    public string FolderGroupPrefix { get; set; } = "SP-Site";

    /// <summary>Prefix of partner-company entry groups: &lt;prefix&gt;-&lt;company&gt;.</summary>
    public string CompanyGroupPrefix { get; set; } = "SP-Site";

    /// <summary>SharePoint permission level (role definition) per access level.</summary>
    public Dictionary<AccessLevel, RoleDefinitionRef> Levels { get; set; } = new()
    {
        [AccessLevel.RestrictedView] = new() { Name = "Restricted View" },
        [AccessLevel.Read] = new() { Name = "Read" },
        [AccessLevel.NoDelete] = new() { Name = "Contribute without Delete" },
        [AccessLevel.Contribute] = new() { Name = "Contribute" },
    };

    [JsonIgnore]
    public Uri SiteUri => new(SiteUrl.TrimEnd('/'));

    [JsonIgnore]
    public string Host => SiteUri.GetLeftPart(UriPartial.Authority);
}

public sealed class RoleDefinitionRef
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
}

public sealed class PartnerCompany
{
    public string Name { get; set; } = "";
    /// <summary>E-mail domains of this company's people (lower case).</summary>
    public List<string> Domains { get; set; } = [];
    /// <summary>Display name of the Entra group that lets this company's guests enter the site.</summary>
    public string EntryGroupName { get; set; } = "";
    /// <summary>Partner tenant this company corresponds to, if any.</summary>
    public string? TenantId { get; set; }
}

public sealed class UserRef
{
    public string Id { get; set; } = "";
    public string Upn { get; set; } = "";
    public string DisplayName { get; set; } = "";

    public override string ToString() => string.IsNullOrEmpty(DisplayName) ? Upn : $"{DisplayName} <{Upn}>";
}
