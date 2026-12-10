using ITD.TenantOps.Core.Auth;
using ITD.TenantOps.Core.Export;
using ITD.TenantOps.Core.Reports;
using ITD.TenantOps.Core.Setup;

namespace ITD.TenantOps.Tests;

public class ExportAndReportTests
{
    [Theory]
    [InlineData("plain", "plain")]
    [InlineData("a;b", "\"a;b\"")]
    [InlineData("say \"hi\"", "\"say \"\"hi\"\"\"")]
    [InlineData("=SUM(A1)", "'=SUM(A1)")]
    [InlineData("-5", "-5")]
    [InlineData("@cmd", "'@cmd")]
    [InlineData(null, "")]
    public void Csv_quote(string? value, string expected) => Assert.Equal(expected, CsvWriter.Quote(value, ";"));

    [Fact]
    public void Csv_file_has_bom_and_rows()
    {
        var path = Path.Combine(Path.GetTempPath(), $"itd-test-{Guid.NewGuid():N}.csv");
        try
        {
            CsvWriter.Write(path, ["A", "B"], [["1", "x;y"]], ";");
            var bytes = File.ReadAllBytes(path);
            Assert.Equal([0xEF, 0xBB, 0xBF], bytes[..3]);
            var lines = File.ReadAllLines(path);
            Assert.Equal(["A;B", "1;\"x;y\""], lines);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Safe_file_name() => Assert.Equal("a_b_c", CsvWriter.SafeFileName("a b:c"));

    [Fact]
    public void Activity_csv_takes_latest_date_per_user()
    {
        const string csv = "﻿Report Refresh Date,User Principal Name,Display Name,Exchange Last Activity Date,OneDrive Last Activity Date\n" +
                           "2026-01-10,anna@contoso.com,Anna,2026-01-05,2026-01-08\r\n" +
                           "2026-01-10,boris@contoso.com,Boris,,\n" +
                           "2026-01-10,\"c@contoso.com\",\"Smith, C\",2025-12-01,\n";
        var map = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        Assert.False(TenantReportService.ParseActivity(csv, map));
        Assert.Equal(new DateTime(2026, 1, 8), map["anna@contoso.com"]);
        Assert.False(map.ContainsKey("boris@contoso.com"));
        Assert.Equal(new DateTime(2025, 12, 1), map["c@contoso.com"]);
    }

    [Fact]
    public void Activity_csv_detects_concealed_names()
    {
        const string csv = "User Principal Name,Exchange Last Activity Date\nA1B2C3D4E5,2026-01-05\n";
        Assert.True(TenantReportService.ParseActivity(csv, []));
    }

    [Theory]
    [InlineData("https://contoso.com/", "contoso.com")]
    [InlineData("  user@Contoso.COM ", "contoso.com")]
    [InlineData("contoso.onmicrosoft.com", "contoso.onmicrosoft.com")]
    public void Normalize_domain(string input, string expected) => Assert.Equal(expected, TenantResolver.NormalizeDomain(input));

    [Fact]
    public void Token_tenant_id_claim()
    {
        static string B64(string s) => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(s)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var jwt = B64("{\"alg\":\"none\"}") + "." + B64("{\"tid\":\"00000000-0000-0000-0000-000000000001\",\"x\":1}") + ".";
        Assert.Equal("00000000-0000-0000-0000-000000000001", TokenInfo.TenantId(jwt));
        Assert.Null(TokenInfo.TenantId("garbage"));
    }
}
