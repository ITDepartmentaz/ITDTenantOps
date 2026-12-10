using System.Globalization;
using System.Text.RegularExpressions;
using ITD.TenantOps.Core.Config;
using ITD.TenantOps.Core.Entra;
using ITD.TenantOps.Core.Localization;

namespace ITD.TenantOps.Tests;

public partial class LocalizationTests
{
    // a literal followed by "+" is a prefix of a dynamic key (checked in Dynamic_keys_exist)
    [GeneratedRegex("""Loc\.[TF]\("([A-Za-z0-9_]+)"(?!\s*\+)|\{l:T ([A-Za-z0-9_]+)\}""")]
    private static partial Regex KeyUse();

    private static string SourceRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "ITD.TenantOps.sln"))) return Path.Combine(d.FullName, "src");
        throw new DirectoryNotFoundException("solution folder not found");
    }

    [Fact]
    public void Every_key_used_in_code_and_xaml_has_a_string()
    {
        var missing = new SortedSet<string>();
        foreach (var file in Directory.EnumerateFiles(SourceRoot(), "*.*", SearchOption.AllDirectories)
                     .Where(f => (f.EndsWith(".cs") || f.EndsWith(".xaml")) && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")))
        {
            foreach (Match m in KeyUse().Matches(File.ReadAllText(file)))
            {
                var key = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
                if (!Loc.Has(key)) missing.Add(key);
            }
        }
        Assert.Empty(missing);
    }

    [Fact]
    public void Dynamic_keys_exist()
    {
        foreach (var l in Enum.GetValues<AccessLevel>()) Assert.True(Loc.Has("Level_" + l), "Level_" + l);
        foreach (var k in Enum.GetValues<GroupKind>()) Assert.True(Loc.Has("GroupKind_" + k), "GroupKind_" + k);
        foreach (var k in new[] { "User_Member", "User_Guest", "User_SignInAllowed", "User_SignInBlocked", "Groups_AddMembersTitle", "Groups_AddOwnersTitle",
                     "Confirm_AddMembers", "Confirm_AddOwners", "Confirm_RemoveMember", "Confirm_RemoveOwner", "Confirm_Block", "Confirm_Unblock" })
            Assert.True(Loc.Has(k), k);
    }

    [Fact]
    public void Source_and_strings_are_english_only()
    {
        var cyrillic = new Regex("[Ѐ-ӿ]");
        var hits = Directory.EnumerateFiles(SourceRoot(), "*.*", SearchOption.AllDirectories)
            .Where(f => (f.EndsWith(".cs") || f.EndsWith(".xaml") || f.EndsWith(".resx")) && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .Where(f => cyrillic.IsMatch(File.ReadAllText(f)))
            .Select(Path.GetFileName)
            .ToList();
        Assert.Empty(hits);
    }

    [Fact]
    public void Missing_key_is_visible() => Assert.Equal("[No_Such_Key]", Loc.T("No_Such_Key"));
}
