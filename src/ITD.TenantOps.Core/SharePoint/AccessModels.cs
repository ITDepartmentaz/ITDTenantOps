using ITD.TenantOps.Core.Config;
using ITD.TenantOps.Core.Localization;

namespace ITD.TenantOps.Core.SharePoint;

public sealed class FolderGroup
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
}

/// <summary>A folder of the library and its permission state.</summary>
public sealed class FolderInfo
{
    public int ItemId { get; init; }
    /// <summary>Path relative to the library root, "A/B/C".</summary>
    public string Path { get; init; } = "";
    public string Name => Path[(Path.LastIndexOf('/') + 1)..];
    public bool Unique { get; set; }
    public string? Key { get; set; }
    public Dictionary<AccessLevel, FolderGroup> Groups { get; set; } = [];

    /// <summary>Closed by the app's scheme: own permissions, managed through the level groups.</summary>
    public bool Managed => Unique && Groups.Count > 0;

    public static string Parent(string path)
    {
        var i = path.LastIndexOf('/');
        return i < 0 ? "" : path[..i];
    }
}

public enum FolderState
{
    /// <summary>Closed with the app's four groups.</summary>
    Managed,
    /// <summary>Own permissions set by hand, not by the scheme.</summary>
    Custom,
    /// <summary>Inherits from the site: everyone with site access sees it.</summary>
    Open,
    /// <summary>Inherits from a parent folder with own permissions.</summary>
    Inherits,
}

public sealed class FolderAccessRow
{
    public string Name { get; init; } = "";
    public string Email { get; init; } = "";
    public AccessLevel Level { get; init; }
    public string LevelText => AccessLevels.Text(Level);
    public bool Internal { get; init; }
    public string TypeText => Loc.T(Internal ? "User_Member" : "User_Guest");
    public string UserId { get; init; } = "";
}

public enum PlanOp { None, AddGroup, RemoveGroup, AddVisitor }

/// <summary>One step of a change plan: shown first, executed after confirmation.</summary>
public sealed class PlanStep
{
    public string Text { get; init; } = "";
    public PlanOp Op { get; init; }
    public string? GroupId { get; init; }
    public string? UserId { get; init; }
    public string? Upn { get; init; }
    public string? Folder { get; set; }
    public bool IsWarning { get; init; }
}

public static class AccessLevels
{
    public static readonly AccessLevel[] All = [AccessLevel.RestrictedView, AccessLevel.Read, AccessLevel.NoDelete, AccessLevel.Contribute];

    public static string Text(AccessLevel l) => Loc.T("Level_" + l);
}
