using ITD.TenantOps.Core.Config;
using ITD.TenantOps.Core.Graph;

namespace ITD.TenantOps.Core.Entra;

/// <summary>Snapshot of one tenant loaded from Graph.</summary>
public sealed class TenantData
{
    public required TenantConfig Tenant { get; init; }
    public string OrgName { get; set; } = "";
    public List<string> Domains { get; set; } = [];
    public string? InitialDomain { get; set; }
    public List<SkuInfo> Skus { get; set; } = [];
    public Dictionary<Guid, string> SkuParts { get; set; } = [];
    public List<GraphUser> Users { get; set; } = [];
    public List<GraphGroup> Groups { get; set; } = [];

    /// <summary>Object ID of the signed-in operator in this tenant (member or guest).</summary>
    public string? MeId { get; set; }

    public DateTimeOffset Loaded { get; set; }

    public string TenantId => Tenant.TenantId;
    public string Name => Tenant.Name;

    public string SkuName(Guid skuId) => SkuCatalog.Name(SkuParts.GetValueOrDefault(skuId));

    public bool IsPaid(Guid skuId) => Skus.FirstOrDefault(s => s.SkuId == skuId)?.Paid
                                      ?? SkuCatalog.IsPaid(SkuParts.GetValueOrDefault(skuId));

    public IEnumerable<string> LicenseNames(GraphUser u) => u.SkuIds.Select(SkuName);

    public string LicensesText(GraphUser u) => string.Join(", ", LicenseNames(u));

    public void ReplaceUser(GraphUser fresh)
    {
        var i = Users.FindIndex(x => x.Id == fresh.Id);
        if (i >= 0) Users[i] = fresh; else Users.Add(fresh);
    }
}

public sealed class SkuInfo
{
    public Guid SkuId { get; init; }
    public string Part { get; init; } = "";
    public string Name { get; init; } = "";
    public int Total { get; set; }
    public int Used { get; set; }
    public bool Paid { get; init; }
    public string? Status { get; init; }
    public int Available => Total - Used;
}
