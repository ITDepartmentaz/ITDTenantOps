using System.Text.Json.Serialization;

namespace ITD.TenantOps.Core.Graph;

public sealed class GraphUser
{
    public const string Select =
        "id,displayName,givenName,surname,userPrincipalName,mail,userType,accountEnabled,createdDateTime," +
        "assignedLicenses,jobTitle,department,usageLocation,externalUserState";

    public string Id { get; set; } = "";
    public string? DisplayName { get; set; }
    public string? GivenName { get; set; }
    public string? Surname { get; set; }
    public string? UserPrincipalName { get; set; }
    public string? Mail { get; set; }
    public string? UserType { get; set; }
    public bool? AccountEnabled { get; set; }
    public DateTimeOffset? CreatedDateTime { get; set; }
    public List<AssignedLicense>? AssignedLicenses { get; set; }
    public string? JobTitle { get; set; }
    public string? Department { get; set; }
    public string? UsageLocation { get; set; }
    public string? ExternalUserState { get; set; }

    [JsonIgnore] public bool IsGuest => string.Equals(UserType, "Guest", StringComparison.OrdinalIgnoreCase);
    [JsonIgnore] public bool Enabled => AccountEnabled ?? false;
    [JsonIgnore] public IEnumerable<Guid> SkuIds => AssignedLicenses?.Select(l => l.SkuId) ?? [];
}

public sealed class AssignedLicense
{
    public Guid SkuId { get; set; }
}

public sealed class GraphGroup
{
    public const string Select =
        "id,displayName,description,groupTypes,mailEnabled,securityEnabled,mail,isAssignableToRole," +
        "onPremisesSyncEnabled,visibility,createdDateTime";

    public string Id { get; set; } = "";
    public string? DisplayName { get; set; }
    public string? Description { get; set; }
    public List<string>? GroupTypes { get; set; }
    public bool? MailEnabled { get; set; }
    public bool? SecurityEnabled { get; set; }
    public string? Mail { get; set; }
    public bool? IsAssignableToRole { get; set; }
    public bool? OnPremisesSyncEnabled { get; set; }
    public string? Visibility { get; set; }
    public DateTimeOffset? CreatedDateTime { get; set; }

    [JsonIgnore] public bool IsUnified => GroupTypes?.Contains("Unified") == true;
    [JsonIgnore] public bool IsDynamic => GroupTypes?.Contains("DynamicMembership") == true;
}

public sealed class SubscribedSku
{
    public Guid SkuId { get; set; }
    public string? SkuPartNumber { get; set; }
    public int ConsumedUnits { get; set; }
    public string? CapabilityStatus { get; set; }
    public LicenseUnits? PrepaidUnits { get; set; }
}

public sealed class LicenseUnits
{
    public int Enabled { get; set; }
    public int Suspended { get; set; }
    public int Warning { get; set; }
}

public sealed class Organization
{
    public string Id { get; set; } = "";
    public string? DisplayName { get; set; }
    public List<VerifiedDomain>? VerifiedDomains { get; set; }
}

public sealed class VerifiedDomain
{
    public string Name { get; set; } = "";
    public bool IsDefault { get; set; }
    public bool IsInitial { get; set; }
}

public sealed class DirectoryObject
{
    [JsonPropertyName("@odata.type")] public string? ODataType { get; set; }
    public string Id { get; set; } = "";
    public string? DisplayName { get; set; }
    public string? UserPrincipalName { get; set; }
    public string? Mail { get; set; }
    public string? UserType { get; set; }

    [JsonIgnore] public bool IsUser => ODataType is null || ODataType.EndsWith(".user", StringComparison.OrdinalIgnoreCase);
    [JsonIgnore] public bool IsGroup => ODataType?.EndsWith(".group", StringComparison.OrdinalIgnoreCase) == true;
}

public sealed class AuthMethod
{
    [JsonPropertyName("@odata.type")] public string? ODataType { get; set; }
    public string Id { get; set; } = "";
    public string? DisplayName { get; set; }
    public string? PhoneNumber { get; set; }
    public string? EmailAddress { get; set; }
    public string? DeviceTag { get; set; }

    /// <summary>Short type: microsoftAuthenticator, phone, fido2, password, ...</summary>
    [JsonIgnore]
    public string Type
    {
        get
        {
            var t = (ODataType ?? "").Replace("#microsoft.graph.", "");
            return t.EndsWith("AuthenticationMethod") ? t[..^"AuthenticationMethod".Length] : t;
        }
    }

    [JsonIgnore]
    public string? Detail => new[] { DisplayName, PhoneNumber, EmailAddress, DeviceTag }.FirstOrDefault(s => !string.IsNullOrEmpty(s));
}

public sealed class RoleAssignment
{
    public string Id { get; set; } = "";
    public string PrincipalId { get; set; } = "";
    public string RoleDefinitionId { get; set; } = "";
    public string? DirectoryScopeId { get; set; }
    public RoleDefinition? RoleDefinition { get; set; }
}

public sealed class RoleDefinition
{
    public string Id { get; set; } = "";
    public string? DisplayName { get; set; }
    public string? TemplateId { get; set; }
}

public sealed class Invitation
{
    public string? InviteRedeemUrl { get; set; }
    public GraphUser? InvitedUser { get; set; }
}

public sealed class SecurityDefaultsPolicy
{
    public bool IsEnabled { get; set; }
}
