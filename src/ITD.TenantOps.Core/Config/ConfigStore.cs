using System.Text.Json;
using System.Text.Json.Serialization;

namespace ITD.TenantOps.Core.Config;

/// <summary>Per-Windows-user storage locations and JSON load/save of <see cref="AppConfig"/>.</summary>
public sealed class ConfigStore
{
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>Folder name under %LOCALAPPDATA%.</summary>
    public const string FolderName = "ITD TenantOps";

    /// <param name="dataFolder">Another data folder (the --data argument); null for %LOCALAPPDATA%\ITD TenantOps.</param>
    public ConfigStore(string? dataFolder = null)
    {
        DataFolder = dataFolder ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), FolderName);
        Directory.CreateDirectory(DataFolder);
    }

    public string DataFolder { get; }

    public string ConfigPath => Path.Combine(DataFolder, "config.json");
    public string CacheFolder => Path.Combine(DataFolder, "cache");
    public string LogFolder => Path.Combine(DataFolder, "logs");

    public string DefaultOutputFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "ITD TenantOps");

    public AppConfig Load()
    {
        if (!File.Exists(ConfigPath)) return new AppConfig();
        try
        {
            var json = File.ReadAllText(ConfigPath);
            return JsonSerializer.Deserialize<AppConfig>(json, JsonOptions) ?? new AppConfig();
        }
        catch (JsonException)
        {
            // keep the broken file for inspection and start clean
            File.Copy(ConfigPath, ConfigPath + ".broken", overwrite: true);
            return new AppConfig();
        }
    }

    public void Save(AppConfig config)
    {
        var tmp = ConfigPath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(config, JsonOptions));
        File.Move(tmp, ConfigPath, overwrite: true);
    }

    /// <summary>Deep copy, so a settings form can be edited and discarded.</summary>
    public static AppConfig Clone(AppConfig config) =>
        JsonSerializer.Deserialize<AppConfig>(JsonSerializer.Serialize(config, JsonOptions), JsonOptions)!;
}
