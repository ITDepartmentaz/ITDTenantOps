using System.Globalization;
using ITD.TenantOps.Core.Config;
using ITD.TenantOps.Core.Entra;
using ITD.TenantOps.Core.Export;
using ITD.TenantOps.Core.Graph;
using ITD.TenantOps.Core.Localization;

namespace ITD.TenantOps.Core.Reports;

public sealed class ReportUser
{
    public string Tenant { get; init; } = "";
    public string Name { get; init; } = "";
    public string Upn { get; init; } = "";
    public string? Mail { get; init; }
    public bool IsGuest { get; init; }
    public bool Enabled { get; init; }
    public string Licenses { get; init; } = "";
    /// <summary>null = not checked (guests, disabled); "" = no MFA; otherwise method list. "?" = error.</summary>
    public string? Mfa { get; init; }
    public DateTime? LastActivity { get; init; }
    public DateTime? Created { get; init; }
    public string? JobTitle { get; init; }
    public string? Department { get; init; }

    public bool NoMfa => Mfa == "";
    public string MfaText => Mfa switch { null => "", "" => Loc.T("Report_No"), "?" => Loc.T("Report_MfaUnknown"), _ => Loc.T("Report_Yes") + " (" + Mfa + ")" };
}

public sealed class ReportLicense
{
    public string Tenant { get; init; } = "";
    public string License { get; init; } = "";
    public string Part { get; init; } = "";
    public bool Paid { get; init; }
    public int Total { get; init; }
    public int Used { get; init; }
    public int Free => Total - Used;
    public string? Status { get; init; }
}

public sealed class ReportAdmin
{
    public string Tenant { get; init; } = "";
    public string Role { get; init; } = "";
    public string Who { get; init; } = "";
    public string Type { get; init; } = "";
    public string Mfa { get; init; } = "";
    public bool IsGlobalAdmin { get; init; }
    /// <summary>A user without any MFA method (not text-based, so it works in every language).</summary>
    public bool NoMfa { get; init; }
}

public sealed class ReportTenant
{
    public string Tenant { get; init; } = "";
    public string Org { get; set; } = "";
    public string Domains { get; set; } = "";
    public int Members { get; set; }
    public int Guests { get; set; }
    public int Disabled { get; set; }
    public int NoMfa { get; set; }
    public int GlobalAdmins { get; set; }
    public int LicUsed { get; set; }
    public int LicTotal { get; set; }
    /// <summary>null = unknown.</summary>
    public bool? SecurityDefaults { get; set; }
    public string Activity { get; set; } = "";
    public string? Error { get; set; }
    public bool Ok => Error is null;
    public string SecurityDefaultsText => SecurityDefaults switch { null => Loc.T("Report_Unknown"), true => Loc.T("Report_On"), false => Loc.T("Report_Off") };
    public string StatusText => Error is null ? Loc.T("Report_StatusOk") : Loc.T("Report_Error") + ": " + Error;
}

public sealed class TenantReport
{
    public DateTime Created { get; init; } = DateTime.Now;
    public int InactiveDays { get; init; } = 30;
    public List<ReportTenant> Tenants { get; } = [];
    public List<ReportUser> Users { get; } = [];
    public List<ReportLicense> Licenses { get; } = [];
    public List<ReportAdmin> Admins { get; } = [];
    /// <summary>Tenants whose activity report has real user names.</summary>
    public HashSet<string> TenantsWithActivity { get; } = [];

    public IEnumerable<ReportUser> NoMfa => Users.Where(u => u.NoMfa).OrderBy(u => u.Tenant).ThenBy(u => u.Name);
    public IEnumerable<ReportUser> LicensedDisabled => Users.Where(u => !u.Enabled && u.Licenses.Length > 0).OrderBy(u => u.Tenant).ThenBy(u => u.Name);
    public IEnumerable<ReportUser> Inactive => Users.Where(u => u.Enabled && !u.IsGuest && u.Licenses.Length > 0 &&
                                                               u.LastActivity is { } d && d < Created.AddDays(-InactiveDays)).OrderBy(u => u.LastActivity);
    public IEnumerable<ReportUser> NeverActive => Users.Where(u => u.Enabled && !u.IsGuest && u.Licenses.Length > 0 &&
                                                                   u.LastActivity is null && TenantsWithActivity.Contains(u.Tenant));
    public IEnumerable<ReportLicense> FreeSeats => Licenses.Where(l => l.Paid && l.Free > 0).OrderBy(l => l.Tenant).ThenBy(l => l.License);
    public IEnumerable<ReportAdmin> GlobalAdmins => Admins.Where(a => a.IsGlobalAdmin).OrderBy(a => a.Tenant).ThenBy(a => a.Who);
}

/// <summary>Read-only report across tenants: licenses (paid vs free), admins and roles, MFA, security defaults, activity.</summary>
public sealed class TenantReportService(GraphClient graph)
{
    public const string GlobalAdminTemplateId = "62e90394-69f5-4237-9190-012177145e10";

    public async Task<TenantReport> BuildAsync(IEnumerable<TenantConfig> tenants, int inactiveDays, IProgress<string>? progress, CancellationToken ct)
    {
        var report = new TenantReport { InactiveDays = inactiveDays };
        foreach (var t in tenants)
        {
            var row = new ReportTenant { Tenant = t.Name };
            report.Tenants.Add(row);
            try
            {
                await LoadTenantAsync(t, row, report, progress, ct);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                row.Error = ex.Message.Split('\n')[0];
            }
        }
        return report;
    }

    private async Task LoadTenantAsync(TenantConfig t, ReportTenant row, TenantReport report, IProgress<string>? progress, CancellationToken ct)
    {
        var tid = t.TenantId;
        progress?.Report(Loc.F("Report_ProgressTenant", t.Name));
        var org = (await graph.GetAsync<GraphPage<Organization>>(tid, "v1.0/organization?$select=displayName,verifiedDomains", ct)).Value?.FirstOrDefault();
        row.Org = org?.DisplayName ?? "";
        row.Domains = string.Join(", ", org?.VerifiedDomains?.Select(d => d.Name) ?? []);
        try
        {
            row.SecurityDefaults = (await graph.GetAsync<SecurityDefaultsPolicy>(tid, "v1.0/policies/identitySecurityDefaultsEnforcementPolicy", ct)).IsEnabled;
        }
        catch (GraphException)
        {
            row.SecurityDefaults = null;
        }

        // licenses
        var skuParts = new Dictionary<Guid, string>();
        foreach (var s in await graph.GetAllAsync<SubscribedSku>(tid, "v1.0/subscribedSkus", ct))
        {
            skuParts[s.SkuId] = s.SkuPartNumber ?? "";
            var total = s.PrepaidUnits?.Enabled ?? 0;
            if (total == 0 && s.ConsumedUnits == 0) continue;
            report.Licenses.Add(new ReportLicense
            {
                Tenant = t.Name, License = SkuCatalog.Name(s.SkuPartNumber), Part = s.SkuPartNumber ?? "",
                Paid = SkuCatalog.IsPaid(s.SkuPartNumber), Total = total, Used = s.ConsumedUnits, Status = s.CapabilityStatus,
            });
        }

        // activity: last action in Exchange / OneDrive / SharePoint / Teams
        progress?.Report(Loc.F("Report_ProgressActivity", t.Name));
        var activity = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        var concealed = false;
        try
        {
            var csv = await graph.GetStringAsync(tid, "v1.0/reports/getOffice365ActiveUserDetail(period='D180')", ct);
            concealed = ParseActivity(csv, activity);
        }
        catch (GraphException)
        {
            // report not available (permissions or license)
        }
        if (!concealed && activity.Count > 0) report.TenantsWithActivity.Add(t.Name);
        row.Activity = concealed ? Loc.T("Report_ActivityHidden") : activity.Count > 0 ? Loc.T("Report_ActivityYes") : Loc.T("Report_ActivityNone");

        // users and MFA
        var users = await graph.GetAllAsync<GraphUser>(tid, $"v1.0/users?$select={GraphUser.Select}&$top=999", ct);
        var mfa = new Dictionary<string, string?>();
        var toCheck = users.Where(u => !u.IsGuest && u.Enabled).ToList();
        var done = 0;
        using var gate = new SemaphoreSlim(4);
        await Task.WhenAll(toCheck.Select(async u =>
        {
            await gate.WaitAsync(ct);
            try
            {
                var methods = await graph.GetAllAsync<AuthMethod>(tid, $"v1.0/users/{u.Id}/authentication/methods", ct);
                var m = methods.Select(x => x.Type).Where(DirectoryService.IsMfaMethod).Distinct().Order().ToList();
                lock (mfa) mfa[u.Id] = string.Join(", ", m);
            }
            catch (GraphException)
            {
                lock (mfa) mfa[u.Id] = "?";
            }
            finally
            {
                gate.Release();
                var n = Interlocked.Increment(ref done);
                if (n % 10 == 0 || n == toCheck.Count) progress?.Report(Loc.F("Report_ProgressMfa", t.Name, n, toCheck.Count));
            }
        }));

        var byId = new Dictionary<string, ReportUser>();
        foreach (var u in users)
        {
            var ru = new ReportUser
            {
                Tenant = t.Name, Name = u.DisplayName ?? "", Upn = u.UserPrincipalName ?? "", Mail = u.Mail,
                IsGuest = u.IsGuest, Enabled = u.Enabled,
                Licenses = string.Join(", ", u.SkuIds.Select(id => SkuCatalog.Name(skuParts.GetValueOrDefault(id)))),
                Mfa = mfa.GetValueOrDefault(u.Id),
                LastActivity = activity.TryGetValue(u.UserPrincipalName ?? "", out var d) ? d : null,
                Created = u.CreatedDateTime?.LocalDateTime, JobTitle = u.JobTitle, Department = u.Department,
            };
            byId[u.Id] = ru;
            report.Users.Add(ru);
        }

        // admins
        progress?.Report(Loc.F("Report_ProgressAdmins", t.Name));
        foreach (var ra in await graph.GetAllAsync<RoleAssignment>(tid, "v1.0/roleManagement/directory/roleAssignments?$expand=roleDefinition", ct))
        {
            string who, type, mfaText = "";
            var noMfa = false;
            if (byId.TryGetValue(ra.PrincipalId, out var p))
            {
                who = $"{p.Name} <{p.Upn}>";
                type = Loc.T(p.IsGuest ? "User_Guest" : "User_Member");
                mfaText = p.MfaText;
                noMfa = p.NoMfa;
            }
            else
            {
                try
                {
                    var o = await graph.GetAsync<DirectoryObject>(tid, $"v1.0/directoryObjects/{ra.PrincipalId}", ct);
                    who = o.DisplayName ?? o.Id;
                    type = UserInfo.ObjectKind(o);
                }
                catch (GraphException)
                {
                    who = Loc.F("Report_ExternalPartner", ra.PrincipalId);
                    type = Loc.T("Report_TypeUnknown");
                }
            }
            var templateId = ra.RoleDefinition?.TemplateId ?? ra.RoleDefinitionId;
            report.Admins.Add(new ReportAdmin
            {
                Tenant = t.Name, Role = ra.RoleDefinition?.DisplayName ?? ra.RoleDefinitionId, Who = who, Type = type, Mfa = mfaText, NoMfa = noMfa,
                IsGlobalAdmin = string.Equals(templateId, GlobalAdminTemplateId, StringComparison.OrdinalIgnoreCase),
            });
        }

        var tu = report.Users.Where(u => u.Tenant == t.Name).ToList();
        var members = tu.Where(u => !u.IsGuest && u.Enabled).ToList();
        row.Members = members.Count;
        row.Guests = tu.Count(u => u.IsGuest);
        row.Disabled = tu.Count(u => !u.Enabled);
        row.NoMfa = members.Count(u => u.NoMfa);
        row.GlobalAdmins = report.Admins.Count(a => a.Tenant == t.Name && a.IsGlobalAdmin);
        var paid = report.Licenses.Where(l => l.Tenant == t.Name && l.Paid).ToList();
        row.LicUsed = paid.Sum(l => l.Used);
        row.LicTotal = paid.Sum(l => l.Total);
    }

    /// <summary>Parses the Office 365 active user CSV. Returns true if user names are concealed in reports.</summary>
    internal static bool ParseActivity(string csv, Dictionary<string, DateTime> activity)
    {
        var lines = csv.TrimStart('﻿').Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0) return false;
        var head = SplitCsv(lines[0]);
        var upnCol = head.FindIndex(h => h.Equals("User Principal Name", StringComparison.OrdinalIgnoreCase));
        var dateCols = head.Select((h, i) => (h, i)).Where(x => x.h.EndsWith("Last Activity Date", StringComparison.OrdinalIgnoreCase)).Select(x => x.i).ToList();
        if (upnCol < 0) return false;
        var concealed = false;
        foreach (var line in lines.Skip(1))
        {
            var cells = SplitCsv(line.TrimEnd('\r'));
            if (cells.Count <= upnCol) continue;
            var upn = cells[upnCol];
            if (upn.Length > 0 && !upn.Contains('@')) { concealed = true; continue; }
            DateTime? max = null;
            foreach (var c in dateCols)
            {
                if (c < cells.Count && DateTime.TryParse(cells[c], CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) && (max is null || d > max))
                    max = d;
            }
            if (max is not null) activity[upn] = max.Value;
        }
        return concealed;
    }

    private static List<string> SplitCsv(string line)
    {
        var res = new List<string>();
        var sb = new System.Text.StringBuilder();
        var q = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (q)
            {
                if (c == '"' && i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                else if (c == '"') q = false;
                else sb.Append(c);
            }
            else if (c == '"') q = true;
            else if (c == ',') { res.Add(sb.ToString()); sb.Clear(); }
            else sb.Append(c);
        }
        res.Add(sb.ToString());
        return res;
    }

    // ------------------------------------------------------------------ output

    /// <summary>Writes report.html, users.csv, licenses.csv, admins.csv and summary.csv; returns the HTML path.</summary>
    public static string Save(TenantReport r, string folder)
    {
        Directory.CreateDirectory(folder);
        CsvWriter.Write(Path.Combine(folder, "summary.csv"),
            [.. new[] { "Col_Tenant", "Col_Org", "Col_Domains", "Col_Members", "Col_Guests", "Col_Disabled", "Col_NoMfa", "Col_GlobalAdmins", "Col_LicUsed", "Col_LicTotal", "Col_SecurityDefaults", "Col_Activity", "Col_Status" }.Select(Loc.T)],
            r.Tenants.Select(x => (IReadOnlyList<string?>)[x.Tenant, x.Org, x.Domains, I(x.Members), I(x.Guests), I(x.Disabled), I(x.NoMfa), I(x.GlobalAdmins), I(x.LicUsed), I(x.LicTotal), x.SecurityDefaultsText, x.Activity, x.StatusText]));
        CsvWriter.Write(Path.Combine(folder, "users.csv"),
            [.. new[] { "Col_Tenant", "Col_Name", "Col_Upn", "Col_Mail", "Col_Type", "Col_SignIn", "Col_Licenses", "Col_Mfa", "Col_LastActivity", "Col_Created", "Col_JobTitle", "Col_Department" }.Select(Loc.T)],
            r.Users.Select(u => (IReadOnlyList<string?>)[u.Tenant, u.Name, u.Upn, u.Mail, Loc.T(u.IsGuest ? "User_Guest" : "User_Member"), Loc.T(u.Enabled ? "User_SignInAllowed" : "User_SignInBlocked"), u.Licenses, u.MfaText, D(u.LastActivity), D(u.Created), u.JobTitle, u.Department]));
        CsvWriter.Write(Path.Combine(folder, "licenses.csv"),
            [.. new[] { "Col_Tenant", "Col_License", "Col_SkuPart", "Col_Paid", "Col_Total", "Col_Used", "Col_Free", "Col_Status" }.Select(Loc.T)],
            r.Licenses.Select(l => (IReadOnlyList<string?>)[l.Tenant, l.License, l.Part, Loc.T(l.Paid ? "Report_Yes" : "Report_No"), I(l.Total), I(l.Used), I(l.Free), l.Status]));
        CsvWriter.Write(Path.Combine(folder, "admins.csv"),
            [.. new[] { "Col_Tenant", "Col_Role", "Col_Who", "Col_Type", "Col_Mfa" }.Select(Loc.T)],
            r.Admins.Select(a => (IReadOnlyList<string?>)[a.Tenant, a.Role, a.Who, a.Type, a.Mfa]));
        var path = Path.Combine(folder, "report.html");
        File.WriteAllText(path, ReportHtml.Render(r), new System.Text.UTF8Encoding(true));
        return path;
    }

    private static string I(int v) => v.ToString(CultureInfo.InvariantCulture);
    private static string D(DateTime? d) => d?.ToString("yyyy-MM-dd") ?? "";
}
