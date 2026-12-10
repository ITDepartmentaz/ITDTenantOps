using System.Text;
using System.Text.Json;

namespace ITD.TenantOps.Core.Auth;

/// <summary>Reads claims from an access token without validating it (display and routing only).</summary>
public static class TokenInfo
{
    public static string? Claim(string jwt, string name)
    {
        var parts = jwt.Split('.');
        if (parts.Length < 2) return null;
        var p = parts[1].Replace('-', '+').Replace('_', '/');
        p = p.PadRight(p.Length + (4 - p.Length % 4) % 4, '=');
        try
        {
            using var doc = JsonDocument.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(p)));
            return doc.RootElement.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        }
        catch (Exception e) when (e is FormatException or JsonException)
        {
            return null;
        }
    }

    public static string? TenantId(string jwt) => Claim(jwt, "tid");
}
