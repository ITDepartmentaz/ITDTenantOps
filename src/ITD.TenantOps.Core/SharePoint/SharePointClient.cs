using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ITD.TenantOps.Core.Graph;

namespace ITD.TenantOps.Core.SharePoint;

/// <summary>
/// SharePoint REST (/_api) with a bearer token. Needed because Graph cannot break permission inheritance
/// of a folder without copying, nor assign SharePoint permission levels.
/// </summary>
public sealed class SharePointClient
{
    private static readonly HttpClient SharedHttp = new() { Timeout = TimeSpan.FromSeconds(100) };
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.General)
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly Func<bool, CancellationToken, Task<string>> _token;
    private readonly HttpClient _http;

    /// <param name="tokenProvider">Returns a token for the site's host; the bool asks for a fresh token instead of the cached one.</param>
    public SharePointClient(string siteUrl, Func<bool, CancellationToken, Task<string>> tokenProvider) : this(siteUrl, tokenProvider, SharedHttp)
    {
    }

    internal SharePointClient(string siteUrl, Func<bool, CancellationToken, Task<string>> tokenProvider, HttpClient http)
    {
        SiteUrl = siteUrl.TrimEnd('/');
        _token = tokenProvider;
        _http = http;
    }

    public string SiteUrl { get; }

    public async Task<T> GetAsync<T>(string api, CancellationToken ct = default)
    {
        var text = await SendAsync(HttpMethod.Get, api, null, false, ct);
        return JsonSerializer.Deserialize<T>(text, Json)!;
    }

    /// <summary>GET of a collection, following odata.nextLink.</summary>
    public async Task<List<T>> GetAllAsync<T>(string api, CancellationToken ct = default)
    {
        var list = new List<T>();
        string? next = api;
        while (next is not null)
        {
            var page = await GetAsync<SpPage<T>>(next, ct);
            if (page.Value is not null) list.AddRange(page.Value);
            next = page.NextLink;
        }
        return list;
    }

    public async Task<T?> PostAsync<T>(string api, object? body = null, bool verbose = false, CancellationToken ct = default)
    {
        var text = await SendAsync(HttpMethod.Post, api, body, verbose, ct);
        return string.IsNullOrWhiteSpace(text) ? default : JsonSerializer.Deserialize<T>(text, Json);
    }

    public Task PostAsync(string api, object? body = null, bool verbose = false, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, api, body, verbose, ct);

    private async Task<string> SendAsync(HttpMethod method, string api, object? body, bool verbose, CancellationToken ct)
    {
        var url = api.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? api : $"{SiteUrl}/_api/{api.TrimStart('/')}";
        var refreshed = false;
        for (var attempt = 1; ; attempt++)
        {
            using var req = new HttpRequestMessage(method, url);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await _token(refreshed, ct));
            req.Headers.Accept.ParseAdd("application/json;odata=nometadata");
            if (method != HttpMethod.Get)
            {
                var json = body is null ? "" : JsonSerializer.Serialize(body, Json);
                req.Content = new StringContent(json, Encoding.UTF8);
                req.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(verbose ? "application/json;odata=verbose" : "application/json;odata=nometadata");
            }
            using var resp = await _http.SendAsync(req, ct);
            var text = await resp.Content.ReadAsStringAsync(ct);
            if (resp.IsSuccessStatusCode) return text;
            if ((int)resp.StatusCode is 429 or 503 && attempt < 5)
            {
                await Task.Delay(resp.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(Math.Pow(2, attempt)), ct);
                continue;
            }
            var error = GraphException.From(resp.StatusCode, text);
            if (!refreshed && error.MayBeStaleToken)
            {
                refreshed = true; // retry once with a fresh token (see GraphException.MayBeStaleToken)
                continue;
            }
            throw error;
        }
    }

    public static string Escape(string s) => Uri.EscapeDataString(s.Replace("'", "''"));
}

public sealed class SpPage<T>
{
    public List<T>? Value { get; set; }

    [JsonPropertyName("odata.nextLink")]
    public string? NextLink { get; set; }
}

public sealed class SpList
{
    public Guid Id { get; set; }
    public string Title { get; set; } = "";
    public SpFolder? RootFolder { get; set; }
}

public sealed class SpFolder
{
    public string ServerRelativeUrl { get; set; } = "";
}

public sealed class SpListItem
{
    public int Id { get; set; }
    public string? FileRef { get; set; }
    public int FSObjType { get; set; }
    public bool HasUniqueRoleAssignments { get; set; }
}

public sealed class SpPrincipal
{
    public int Id { get; set; }
    public string? Title { get; set; }
    public string? LoginName { get; set; }
    public string? Email { get; set; }
    public int PrincipalType { get; set; }
}

public sealed class SpRoleDefinition
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public int RoleTypeKind { get; set; }
    public bool Hidden { get; set; }
    public SpBasePermissions? BasePermissions { get; set; }
}

public sealed class SpBasePermissions
{
    public string High { get; set; } = "0";
    public string Low { get; set; } = "0";
}

public sealed class SpRoleAssignment
{
    public int PrincipalId { get; set; }
    public SpPrincipal? Member { get; set; }
    public List<SpRoleDefinition>? RoleDefinitionBindings { get; set; }
}
