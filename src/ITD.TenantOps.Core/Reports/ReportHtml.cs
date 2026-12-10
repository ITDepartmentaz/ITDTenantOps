using System.Net;
using System.Text;
using ITD.TenantOps.Core.Localization;

namespace ITD.TenantOps.Core.Reports;

/// <summary>Self-contained HTML version of the tenant report (light and dark, no external resources).</summary>
public static class ReportHtml
{
    private const string Css = """
        :root{--bg:#f5f5f5;--card:#fff;--fg:#242424;--muted:#616161;--line:#e0e0e0;--bad:#b10e1c;--badbg:#fdf3f4;--warn:#8a3707;--warnbg:#fff9f5;--accent:#0f6cbd}
        @media (prefers-color-scheme:dark){:root{--bg:#1f1f1f;--card:#292929;--fg:#f0f0f0;--muted:#adadad;--line:#3d3d3d;--bad:#f1707b;--badbg:#3b2326;--warn:#f4bfab;--warnbg:#3a2b22;--accent:#62abf5}}
        *{box-sizing:border-box}body{margin:0;background:var(--bg);color:var(--fg);font:14px/1.45 "Segoe UI",system-ui,sans-serif}
        main{max-width:1280px;margin:0 auto;padding:24px 16px 64px}h1{font-size:24px;font-weight:600;margin:0 0 4px}h2{font-size:16px;font-weight:600;margin:32px 0 6px}
        .muted{color:var(--muted)}.kpis{display:grid;grid-template-columns:repeat(auto-fit,minmax(160px,1fr));gap:12px;margin:20px 0}
        .kpi{background:var(--card);border:1px solid var(--line);border-radius:8px;padding:12px 14px}.kpi b{display:block;font-size:24px;font-weight:600;font-variant-numeric:tabular-nums}
        .kpi.bad b{color:var(--bad)}.tw{overflow-x:auto;background:var(--card);border:1px solid var(--line);border-radius:8px}
        table{border-collapse:collapse;width:100%;font-variant-numeric:tabular-nums}th,td{padding:7px 10px;border-bottom:1px solid var(--line);text-align:left;white-space:nowrap}
        th{font-weight:600;color:var(--muted);font-size:12px}tr:last-child td{border-bottom:0}
        tr.bad td{background:var(--badbg)}tr.warn td{background:var(--warnbg)}.note{font-size:13px;color:var(--muted);margin:0 0 8px}
        """;

    private static string E(object? s) => WebUtility.HtmlEncode(s?.ToString() ?? "");

    private static string Table<T>(IEnumerable<T> rows, (string Head, Func<T, object?> Value)[] cols, Func<T, string>? rowClass = null)
    {
        var list = rows.ToList();
        if (list.Count == 0) return $"<p class=\"muted\">{E(Loc.T("Report_None"))}</p>";
        var sb = new StringBuilder("<div class=\"tw\"><table><thead><tr>");
        foreach (var c in cols) sb.Append("<th>").Append(E(Loc.T(c.Head))).Append("</th>");
        sb.Append("</tr></thead><tbody>");
        foreach (var r in list)
        {
            sb.Append("<tr class=\"").Append(rowClass?.Invoke(r) ?? "").Append("\">");
            foreach (var c in cols) sb.Append("<td>").Append(E(c.Value(r))).Append("</td>");
            sb.Append("</tr>");
        }
        return sb.Append("</tbody></table></div>").ToString();
    }

    private static string Section(string titleKey, int count, string? noteKey, string table, params object[] noteArgs) =>
        $"<h2>{E(Loc.T(titleKey))} ({count})</h2>" + (noteKey is null ? "" : $"<p class=\"note\">{E(Loc.F(noteKey, noteArgs))}</p>") + table;

    private static string D(DateTime? d) => d?.ToString("yyyy-MM-dd") ?? "";

    public static string Render(TenantReport r)
    {
        var noMfa = r.NoMfa.ToList();
        var licOff = r.LicensedDisabled.ToList();
        var inactive = r.Inactive.ToList();
        var never = r.NeverActive.ToList();
        var free = r.FreeSeats.ToList();
        var globals = r.GlobalAdmins.ToList();
        var members = r.Tenants.Sum(t => t.Members);
        var guests = r.Tenants.Sum(t => t.Guests);
        var used = r.Tenants.Sum(t => t.LicUsed);
        var total = r.Tenants.Sum(t => t.LicTotal);

        (string, Func<ReportUser, object?>)[] userCols =
            [("Col_Tenant", u => u.Tenant), ("Col_Name", u => u.Name), ("Col_Upn", u => u.Upn), ("Col_Licenses", u => u.Licenses), ("Col_LastActivity", u => D(u.LastActivity))];
        (string, Func<ReportLicense, object?>)[] licCols =
            [("Col_Tenant", l => l.Tenant), ("Col_License", l => l.License), ("Col_Total", l => l.Total), ("Col_Used", l => l.Used), ("Col_Free", l => l.Free), ("Col_Status", l => l.Status)];
        (string, Func<ReportAdmin, object?>)[] adminCols =
            [("Col_Tenant", a => a.Tenant), ("Col_Role", a => a.Role), ("Col_Who", a => a.Who), ("Col_Type", a => a.Type), ("Col_Mfa", a => a.Mfa)];

        var sb = new StringBuilder();
        sb.Append($"<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">");
        sb.Append($"<title>{E(Loc.T("Report_Title"))}</title><style>{Css}</style></head><body><main>");
        sb.Append($"<h1>{E(Loc.T("Report_Title"))}</h1>");
        sb.Append($"<div class=\"muted\">{E(Loc.F("Report_Subtitle", r.Created.ToString("dd.MM.yyyy HH:mm"), r.Tenants.Count))}</div>");
        sb.Append("<div class=\"kpis\">");
        sb.Append(Kpi("Report_KpiMembers", members.ToString(), false));
        sb.Append(Kpi("Report_KpiGuests", guests.ToString(), false));
        sb.Append(Kpi("Report_KpiNoMfa", noMfa.Count.ToString(), noMfa.Count > 0));
        sb.Append(Kpi("Report_KpiLicenses", $"{used} / {total}", false));
        sb.Append(Kpi("Report_KpiLicOff", licOff.Count.ToString(), licOff.Count > 0));
        sb.Append("</div>");

        sb.Append($"<h2>{E(Loc.T("Report_Tenants"))}</h2>");
        sb.Append(Table(r.Tenants,
            [("Col_Tenant", t => t.Tenant), ("Col_Org", t => t.Org), ("Col_Members", t => t.Members), ("Col_Guests", t => t.Guests),
             ("Col_Disabled", t => t.Disabled), ("Col_NoMfa", t => t.NoMfa), ("Col_GlobalAdmins", t => t.GlobalAdmins), ("Col_LicUsed", t => t.LicUsed),
             ("Col_LicTotal", t => t.LicTotal), ("Col_SecurityDefaults", t => t.SecurityDefaultsText), ("Col_Status", t => t.StatusText)],
            t => !t.Ok ? "bad" : t.SecurityDefaults == false || t.NoMfa > 0 ? "warn" : ""));
        sb.Append(Section("Report_SecNoMfa", noMfa.Count, "Report_NoteNoMfa", Table(noMfa, userCols)));
        sb.Append(Section("Report_SecGlobalAdmins", globals.Count, "Report_NoteGlobalAdmins",
            Table(globals, adminCols, a => a.NoMfa ? "bad" : "")));
        sb.Append(Section("Report_SecLicOff", licOff.Count, "Report_NoteLicOff", Table(licOff, userCols)));
        sb.Append(Section("Report_SecInactive", inactive.Count, "Report_NoteInactive", Table(inactive, userCols), r.InactiveDays));
        sb.Append(Section("Report_SecNeverActive", never.Count, null, Table(never, userCols)));
        sb.Append(Section("Report_SecFreeSeats", free.Count, null, Table(free, licCols)));
        var paid = r.Licenses.Where(l => l.Paid).OrderBy(l => l.Tenant).ThenBy(l => l.License).ToList();
        sb.Append(Section("Report_SecPaid", paid.Count, null, Table(paid, licCols, l => l.Status != "Enabled" ? "warn" : "")));
        var all = r.Admins.OrderBy(a => a.Tenant).ThenBy(a => a.Role).ThenBy(a => a.Who).ToList();
        sb.Append(Section("Report_SecAllRoles", all.Count, null, Table(all, adminCols)));
        sb.Append($"<p class=\"muted\" style=\"margin-top:32px\">{E(Loc.T("Report_Footer"))}</p></main></body></html>");
        return sb.ToString();
    }

    private static string Kpi(string key, string value, bool bad) =>
        $"<div class=\"kpi{(bad ? " bad" : "")}\"><span class=\"muted\">{E(Loc.T(key))}</span><b>{E(value)}</b></div>";
}
