using System.Text.RegularExpressions;
using ITD.TenantOps.Core.Graph;
using ITD.TenantOps.Core.Localization;

namespace ITD.TenantOps.Core.Entra;

/// <summary>Helpers that interpret users and groups the same way everywhere in the app.</summary>
public static partial class UserInfo
{
    [GeneratedRegex("^(?<x>.+)#EXT#@", RegexOptions.IgnoreCase)]
    private static partial Regex GuestUpn();

    /// <summary>
    /// Real e-mail of a user. Guests without mail: name_domain.com#EXT#@tenant -> name@domain.com.
    /// </summary>
    public static string Email(string? mail, string? upn)
    {
        if (!string.IsNullOrEmpty(mail)) return mail;
        upn ??= "";
        var m = GuestUpn().Match(upn);
        if (m.Success)
        {
            var x = m.Groups["x"].Value;
            var i = x.LastIndexOf('_');
            if (i > 0) return x[..i] + "@" + x[(i + 1)..];
        }
        return upn;
    }

    public static string Email(GraphUser u) => Email(u.Mail, u.UserPrincipalName);

    /// <summary>Mail domain; for guests the domain of their home address.</summary>
    public static string Domain(GraphUser u) => Domain(u.Mail, u.UserPrincipalName);

    public static string Domain(string? mail, string? upn)
    {
        var addr = Email(mail, upn);
        var at = addr.LastIndexOf('@');
        return (at >= 0 ? addr[(at + 1)..] : addr).ToLowerInvariant();
    }

    public static bool IsExternalUpn(string? upn) => upn?.Contains("#EXT#", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>Own employee: not a guest UPN and the UPN domain is one of the internal domains.</summary>
    public static bool IsInternal(string? upn, IEnumerable<string> internalDomains)
    {
        if (string.IsNullOrEmpty(upn) || IsExternalUpn(upn)) return false;
        var d = upn[(upn.LastIndexOf('@') + 1)..].ToLowerInvariant();
        return internalDomains.Any(x => string.Equals(x, d, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Guest UPN that B2B creates in a tenant for an external address.</summary>
    public static string GuestUpnFor(string email, string initialDomain) =>
        email.Trim().ToLowerInvariant().Replace('@', '_') + "#EXT#@" + initialDomain;

    /// <summary>
    /// Is this user the signed-in operator? Compared by object ID in the tenant and by sign-in name,
    /// including the guest form name_domain#EXT#@... used in partner tenants.
    /// </summary>
    public static bool IsSelf(GraphUser u, string? meId, string? operatorUpn)
    {
        if (!string.IsNullOrEmpty(meId) && u.Id == meId) return true;
        if (string.IsNullOrEmpty(operatorUpn)) return false;
        var op = operatorUpn.ToLowerInvariant();
        if (string.Equals(u.UserPrincipalName, op, StringComparison.OrdinalIgnoreCase)) return true;
        if (string.Equals(u.Mail, op, StringComparison.OrdinalIgnoreCase)) return true;
        var guestPrefix = op.Replace('@', '_') + "#ext#";
        return u.UserPrincipalName?.StartsWith(guestPrefix, StringComparison.OrdinalIgnoreCase) == true;
    }

    public static string Initials(string? name)
    {
        var parts = (name ?? "").Split([' ', '.', '_', '-'], StringSplitOptions.RemoveEmptyEntries)
            .Where(p => char.IsLetterOrDigit(p[0])).ToArray();
        return parts.Length switch
        {
            0 => "?",
            1 => parts[0][..Math.Min(2, parts[0].Length)].ToUpperInvariant(),
            _ => (char.ToUpperInvariant(parts[0][0]).ToString() + char.ToUpperInvariant(parts[^1][0])),
        };
    }

    public static string TypeText(GraphUser u) => Loc.T(u.IsGuest ? "User_Guest" : "User_Member");

    public static string StateText(GraphUser u) => Loc.T(u.Enabled ? "User_SignInAllowed" : "User_SignInBlocked");

    // ---------------------------------------------------------------- groups

    public static GroupKind Kind(GraphGroup g)
    {
        if (g.IsUnified) return GroupKind.Microsoft365;
        if (g.MailEnabled == true && g.SecurityEnabled == true) return GroupKind.MailSecurity;
        if (g.MailEnabled == true) return GroupKind.Distribution;
        return GroupKind.Security;
    }

    public static string KindText(GroupKind k) => Loc.T("GroupKind_" + k);

    /// <summary>Reason the membership of the group cannot be changed from the app, or null.</summary>
    public static string? ReadOnlyReason(GraphGroup g)
    {
        if (g.OnPremisesSyncEnabled == true) return Loc.T("GroupRO_Synced");
        if (g.IsDynamic) return Loc.T("GroupRO_Dynamic");
        if (g.MailEnabled == true && !g.IsUnified) return Loc.T("GroupRO_Exchange");
        if (g.IsAssignableToRole == true) return Loc.T("GroupRO_Role");
        return null;
    }

    public static string ObjectKind(DirectoryObject o)
    {
        var t = o.ODataType ?? "";
        if (t.EndsWith(".user", StringComparison.OrdinalIgnoreCase) || t.Length == 0)
            return Loc.T(string.Equals(o.UserType, "Guest", StringComparison.OrdinalIgnoreCase) ? "User_Guest" : "User_Member");
        if (t.EndsWith(".group", StringComparison.OrdinalIgnoreCase)) return Loc.T("Obj_Group");
        if (t.EndsWith(".device", StringComparison.OrdinalIgnoreCase)) return Loc.T("Obj_Device");
        if (t.EndsWith(".servicePrincipal", StringComparison.OrdinalIgnoreCase)) return Loc.T("Obj_App");
        return Loc.T("Obj_Other");
    }

    /// <summary>Mail nickname from a display name: Latin letters and digits only.</summary>
    public static string MailNickname(string name)
    {
        var n = new string(name.Where(c => c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9')).ToArray());
        if (n.Length == 0) n = "group" + Random.Shared.Next(1000, 9999);
        return n[..Math.Min(56, n.Length)];
    }

    /// <summary>Default login: first letter of the first name + "." + last name (Latin only).</summary>
    public static string SuggestLogin(string first, string last)
    {
        var raw = (first.Trim().Length > 0 ? first.Trim()[..1] : "") + "." + last.Trim();
        var s = new string(raw.ToLowerInvariant().Where(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '.' or '_' or '-').ToArray());
        return s.Trim('.');
    }

    [GeneratedRegex("^[a-z0-9][a-z0-9._-]*$")]
    public static partial Regex LoginRegex();

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._-]*$")]
    public static partial Regex NicknameRegex();
}

public enum GroupKind
{
    Security,
    Microsoft365,
    MailSecurity,
    Distribution,
}
