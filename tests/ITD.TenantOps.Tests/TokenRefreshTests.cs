using System.Net;
using System.Text;
using ITD.TenantOps.Core.Auth;
using ITD.TenantOps.Core.Graph;
using ITD.TenantOps.Core.SharePoint;

namespace ITD.TenantOps.Tests;

public class TokenRefreshTests
{
    private const string Denied = """{"error":{"code":"Authorization_RequestDenied","message":"Insufficient privileges to complete the operation."}}""";

    /// <summary>Returns the queued responses in order and records the bearer token of every request.</summary>
    private sealed class FakeHandler(params (HttpStatusCode Status, string Body)[] responses) : HttpMessageHandler
    {
        private readonly Queue<(HttpStatusCode, string)> _queue = new(responses);
        public List<string?> Tokens { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Tokens.Add(request.Headers.Authorization?.Parameter);
            var (status, body) = _queue.Dequeue();
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    private static (GraphClient Client, List<bool> Refreshes) Graph(FakeHandler handler)
    {
        var refreshes = new List<bool>();
        var client = new GraphClient((_, refresh, _) =>
        {
            refreshes.Add(refresh);
            return Task.FromResult(refresh ? "fresh" : "cached");
        }, new HttpClient(handler));
        return (client, refreshes);
    }

    [Fact]
    public async Task Graph_retries_once_with_a_fresh_token_after_insufficient_privileges()
    {
        var handler = new FakeHandler((HttpStatusCode.Forbidden, Denied), (HttpStatusCode.OK, """{"id":"o1","displayName":"Contoso"}"""));
        var (client, refreshes) = Graph(handler);

        var org = await client.GetAsync<Organization>("t1", "v1.0/organization/o1");

        Assert.Equal("Contoso", org.DisplayName);
        Assert.Equal([false, true], refreshes);
        Assert.Equal(["cached", "fresh"], handler.Tokens);
    }

    [Fact]
    public async Task Graph_gives_up_after_one_refresh()
    {
        var handler = new FakeHandler((HttpStatusCode.Forbidden, Denied), (HttpStatusCode.Forbidden, Denied));
        var (client, refreshes) = Graph(handler);

        var ex = await Assert.ThrowsAsync<GraphException>(() => client.GetAsync<Organization>("t1", "v1.0/organization"));

        Assert.Equal("Authorization_RequestDenied", ex.Code);
        Assert.Equal([false, true], refreshes);
    }

    [Fact]
    public async Task Graph_does_not_refresh_for_other_errors()
    {
        var handler = new FakeHandler((HttpStatusCode.NotFound, """{"error":{"code":"Request_ResourceNotFound","message":"Not found"}}"""));
        var (client, refreshes) = Graph(handler);

        await Assert.ThrowsAsync<GraphException>(() => client.GetAsync<Organization>("t1", "v1.0/users/x"));

        Assert.Equal([false], refreshes);
    }

    [Fact]
    public async Task SharePoint_retries_once_with_a_fresh_token()
    {
        var handler = new FakeHandler(
            (HttpStatusCode.Forbidden, """{"odata.error":{"code":"-2147024891, System.UnauthorizedAccessException","message":{"value":"Access denied."}}}"""),
            (HttpStatusCode.OK, """{"Id":7,"Title":"Owner"}"""));
        var refreshes = new List<bool>();
        var sp = new SharePointClient("https://contoso.sharepoint.com/sites/x", (refresh, _) =>
        {
            refreshes.Add(refresh);
            return Task.FromResult(refresh ? "fresh" : "cached");
        }, new HttpClient(handler));

        var me = await sp.GetAsync<SpPrincipal>("web/currentuser");

        Assert.Equal(7, me.Id);
        Assert.Equal([false, true], refreshes);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "InvalidAuthenticationToken", "Access token has expired.", true)]
    [InlineData(HttpStatusCode.Forbidden, "Authorization_RequestDenied", "x", true)]
    [InlineData(HttpStatusCode.Forbidden, "403", "Insufficient privileges to complete the operation.", true)]
    [InlineData(HttpStatusCode.BadRequest, "Request_BadRequest", "Insufficient privileges", false)]
    [InlineData(HttpStatusCode.Forbidden, "Request_Forbidden", "Policy blocks this", false)]
    public void Stale_token_detection(HttpStatusCode status, string code, string message, bool expected) =>
        Assert.Equal(expected, new GraphException(status, code, message).MayBeStaleToken);

    [Fact]
    public async Task Sign_out_removes_the_token_cache_file()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"itd-auth-{Guid.NewGuid():N}");
        try
        {
            var auth = new AuthService(folder);
            await auth.InitializeAsync("00000000-0000-0000-0000-000000000001", ITD.TenantOps.Core.Config.ClientKinds.Created);
            await File.WriteAllTextAsync(auth.CachePath, "stale tokens");

            await auth.SignOutAsync();

            Assert.False(File.Exists(auth.CachePath) && (await File.ReadAllTextAsync(auth.CachePath)).Contains("stale"));
            Assert.Null(auth.Account);
        }
        finally
        {
            try { Directory.Delete(folder, true); } catch (IOException) { }
        }
    }
}
