using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ITD.TenantOps.Core.Graph;

/// <summary>
/// Minimal Microsoft Graph REST client: tenant-aware tokens, paging, throttling retries, readable errors.
/// A thin client keeps the single-file executable small and maps 1:1 to the documented REST calls.
/// </summary>
public sealed class GraphClient
{
    private const string BaseUrl = "https://graph.microsoft.com/";
    private static readonly HttpClient SharedHttp = new() { Timeout = TimeSpan.FromSeconds(100) };

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly TokenProvider _token;
    private readonly HttpClient _http;

    /// <summary>Returns an access token for a tenant; <c>forceRefresh</c> asks for a new one instead of the cached one.</summary>
    public delegate Task<string> TokenProvider(string tenantId, bool forceRefresh, CancellationToken ct);

    public GraphClient(TokenProvider tokenProvider) : this(tokenProvider, SharedHttp)
    {
    }

    internal GraphClient(TokenProvider tokenProvider, HttpClient http)
    {
        _token = tokenProvider;
        _http = http;
    }

    /// <summary>Client bound to a fixed access token (for example a temporary second account).</summary>
    public static GraphClient WithToken(string accessToken) => new((_, _, _) => Task.FromResult(accessToken));

    public async Task<T> GetAsync<T>(string tenantId, string path, CancellationToken ct = default)
    {
        using var resp = await SendRawAsync(tenantId, HttpMethod.Get, path, null, ct);
        return (await JsonSerializer.DeserializeAsync<T>(await resp.Content.ReadAsStreamAsync(ct), Json, ct))!;
    }

    public async Task<List<T>> GetAllAsync<T>(string tenantId, string path, CancellationToken ct = default)
    {
        var items = new List<T>();
        string? next = path;
        while (next is not null)
        {
            var page = await GetAsync<GraphPage<T>>(tenantId, next, ct);
            if (page.Value is not null) items.AddRange(page.Value);
            next = page.NextLink;
        }
        return items;
    }

    public async Task<string> GetStringAsync(string tenantId, string path, CancellationToken ct = default)
    {
        using var resp = await SendRawAsync(tenantId, HttpMethod.Get, path, null, ct);
        return await resp.Content.ReadAsStringAsync(ct);
    }

    public async Task<T?> SendAsync<T>(string tenantId, HttpMethod method, string path, object? body, CancellationToken ct = default)
    {
        using var resp = await SendRawAsync(tenantId, method, path, body, ct);
        if (resp.StatusCode == HttpStatusCode.NoContent || resp.Content.Headers.ContentLength == 0) return default;
        var text = await resp.Content.ReadAsStringAsync(ct);
        return string.IsNullOrWhiteSpace(text) ? default : JsonSerializer.Deserialize<T>(text, Json);
    }

    public async Task SendAsync(string tenantId, HttpMethod method, string path, object? body = null, CancellationToken ct = default)
    {
        using var _ = await SendRawAsync(tenantId, method, path, body, ct);
    }

    private async Task<HttpResponseMessage> SendRawAsync(string tenantId, HttpMethod method, string path, object? body, CancellationToken ct)
    {
        var url = path.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? path : BaseUrl + path.TrimStart('/');
        var refreshed = false;
        for (var attempt = 1; ; attempt++)
        {
            var token = await _token(tenantId, refreshed, ct);
            using var req = new HttpRequestMessage(method, url);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            if (body is not null)
                req.Content = new StringContent(JsonSerializer.Serialize(body, Json), Encoding.UTF8, "application/json");
            var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            if (resp.IsSuccessStatusCode) return resp;

            var transient = resp.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout;
            if (transient && attempt < 5)
            {
                var wait = resp.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(Math.Pow(2, attempt));
                resp.Dispose();
                await Task.Delay(wait, ct);
                continue;
            }
            var text = await resp.Content.ReadAsStringAsync(ct);
            var status = resp.StatusCode;
            resp.Dispose();
            var error = GraphException.From(status, text);
            if (!refreshed && error.MayBeStaleToken)
            {
                // a token cached before admin consent carries too few scopes: get a fresh one once and retry
                refreshed = true;
                continue;
            }
            throw error;
        }
    }

    public static string Escape(string value) => Uri.EscapeDataString(value);

    /// <summary>OData string literal (single quotes doubled).</summary>
    public static string Literal(string value) => "'" + value.Replace("'", "''") + "'";
}

public sealed class GraphPage<T>
{
    public List<T>? Value { get; set; }

    [JsonPropertyName("@odata.nextLink")]
    public string? NextLink { get; set; }
}

public sealed class GraphException(HttpStatusCode status, string code, string message) : Exception(message)
{
    public HttpStatusCode Status { get; } = status;
    public string Code { get; } = code;

    /// <summary>
    /// The request was refused in a way a newer token can fix: expired or revoked token (401), or a token issued
    /// before admin consent that lacks scopes (403 Authorization_RequestDenied / insufficient privileges / access denied).
    /// </summary>
    public bool MayBeStaleToken =>
        Status == HttpStatusCode.Unauthorized ||
        (Status == HttpStatusCode.Forbidden &&
         (Code.Equals("Authorization_RequestDenied", StringComparison.OrdinalIgnoreCase) ||
          Message.Contains("Insufficient privileges", StringComparison.OrdinalIgnoreCase) ||
          Code.Contains("UnauthorizedAccessException", StringComparison.OrdinalIgnoreCase) ||
          Message.Contains("Access denied", StringComparison.OrdinalIgnoreCase)));

    public static GraphException From(HttpStatusCode status, string body)
    {
        var code = ((int)status).ToString();
        var message = body;
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var e))
            {
                if (e.ValueKind == JsonValueKind.Object)
                {
                    if (e.TryGetProperty("code", out var c)) code = c.GetString() ?? code;
                    if (e.TryGetProperty("message", out var m))
                        message = m.ValueKind == JsonValueKind.Object && m.TryGetProperty("value", out var v) ? v.GetString() ?? body : m.GetString() ?? body;
                }
                else if (doc.RootElement.TryGetProperty("error_description", out var d))
                {
                    message = d.GetString() ?? body;
                }
            }
            else if (doc.RootElement.TryGetProperty("odata.error", out var oe) && oe.TryGetProperty("message", out var om))
            {
                // SharePoint REST error shape
                message = om.TryGetProperty("value", out var ov) ? ov.GetString() ?? body : body;
                if (oe.TryGetProperty("code", out var oc)) code = oc.GetString() ?? code;
            }
        }
        catch (JsonException)
        {
            if (message.Length > 400) message = message[..400];
        }
        return new GraphException(status, code, message);
    }
}
