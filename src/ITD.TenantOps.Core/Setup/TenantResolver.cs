using System.Net;
using System.Text.Json;
using ITD.TenantOps.Core.Localization;

namespace ITD.TenantOps.Core.Setup;

/// <summary>Finds the tenant ID of any domain via the public OpenID discovery document (no sign-in needed).</summary>
public static class TenantResolver
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    public static async Task<string> ResolveAsync(string domain, CancellationToken ct = default)
    {
        domain = NormalizeDomain(domain);
        if (domain.Length == 0) throw new ArgumentException(Loc.T("Err_DomainEmpty"));
        var url = $"https://login.microsoftonline.com/{Uri.EscapeDataString(domain)}/v2.0/.well-known/openid-configuration";
        using var resp = await Http.GetAsync(url, ct);
        if (resp.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.NotFound)
            throw new InvalidOperationException(Loc.F("Err_DomainNotFound", domain));
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        var issuer = doc.RootElement.GetProperty("issuer").GetString() ?? "";
        // issuer: https://login.microsoftonline.com/<tenant-id>/v2.0
        var id = issuer.Split('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(p => Guid.TryParse(p, out _));
        return id ?? throw new InvalidOperationException(Loc.F("Err_DomainNotFound", domain));
    }

    public static string NormalizeDomain(string input)
    {
        var s = input.Trim().ToLowerInvariant();
        var at = s.LastIndexOf('@');
        if (at >= 0) s = s[(at + 1)..];
        if (s.StartsWith("https://")) s = s[8..];
        if (s.StartsWith("http://")) s = s[7..];
        return s.Split('/')[0];
    }
}
