using System.Security.Cryptography;

namespace ITD.TenantOps.Core.Entra;

public static class PasswordGenerator
{
    private static readonly string[] Sets =
    [
        "ABCDEFGHJKLMNPQRSTUVWXYZ",
        "abcdefghijkmnpqrstuvwxyz",
        "23456789",
        "!@#$%*?-+=",
    ];

    /// <summary>Random password with at least one character of each class; no look-alike characters.</summary>
    public static string Generate(int length = 14)
    {
        var all = string.Concat(Sets);
        var chars = Sets.Select(s => s[RandomNumberGenerator.GetInt32(s.Length)]).ToList();
        while (chars.Count < length) chars.Add(all[RandomNumberGenerator.GetInt32(all.Length)]);
        // Fisher-Yates shuffle
        for (var i = chars.Count - 1; i > 0; i--)
        {
            var j = RandomNumberGenerator.GetInt32(i + 1);
            (chars[i], chars[j]) = (chars[j], chars[i]);
        }
        return new string(chars.ToArray());
    }
}
