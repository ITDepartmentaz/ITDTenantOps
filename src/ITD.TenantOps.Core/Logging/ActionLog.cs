using System.Text;
using System.Text.Json;

namespace ITD.TenantOps.Core.Logging;

/// <summary>One write action performed by the operator. Passwords are never logged.</summary>
public sealed class ActionEntry
{
    public DateTimeOffset Time { get; set; }
    public string Operator { get; set; } = "";
    public string Tenant { get; set; } = "";
    public string Action { get; set; } = "";
    public string Target { get; set; } = "";
    public string Detail { get; set; } = "";
    /// <summary>"ok" or "error".</summary>
    public string Result { get; set; } = "ok";
    public string? Error { get; set; }
}

/// <summary>Append-only JSON Lines log, one file per month, in %LOCALAPPDATA%\ITD TenantOps\logs.</summary>
public sealed class ActionLog
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly object _gate = new();

    public ActionLog(string folder)
    {
        Folder = folder;
        Directory.CreateDirectory(folder);
    }

    public string Folder { get; }

    /// <summary>Operator shown in new entries.</summary>
    public string Operator { get; set; } = "";

    public event Action<ActionEntry>? Written;

    public void Write(string tenant, string action, string target, string detail = "", Exception? error = null)
    {
        var e = new ActionEntry
        {
            Time = DateTimeOffset.Now,
            Operator = Operator,
            Tenant = tenant,
            Action = action,
            Target = target,
            Detail = detail,
            Result = error is null ? "ok" : "error",
            Error = error?.Message,
        };
        var path = Path.Combine(Folder, $"actions-{e.Time:yyyy-MM}.jsonl");
        lock (_gate)
        {
            File.AppendAllText(path, JsonSerializer.Serialize(e, Json) + Environment.NewLine, Encoding.UTF8);
        }
        Written?.Invoke(e);
    }

    public List<ActionEntry> ReadAll()
    {
        var list = new List<ActionEntry>();
        lock (_gate)
        {
            foreach (var file in Directory.EnumerateFiles(Folder, "actions-*.jsonl").OrderBy(f => f))
            {
                foreach (var line in File.ReadLines(file))
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    try
                    {
                        if (JsonSerializer.Deserialize<ActionEntry>(line, Json) is { } e) list.Add(e);
                    }
                    catch (JsonException)
                    {
                        // skip a damaged line, keep the rest of the log readable
                    }
                }
            }
        }
        return list;
    }
}
