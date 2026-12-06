using System.Text.Json;
using System.Text.Json.Serialization;

namespace PulseHUD.Core.Config;

public sealed class ConfigService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public string ConfigPath { get; }

    public ConfigService(string? customPath = null)
    {
        if (!string.IsNullOrWhiteSpace(customPath))
        {
            ConfigPath = customPath;
        }
        else
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            ConfigPath = Path.Combine(appData, "PulseHUD", "config.json");
        }
    }

    public OverlayConfig Load()
    {
        try
        {
            if (!File.Exists(ConfigPath))
            {
                var defaults = new OverlayConfig();
                Save(defaults);
                return defaults;
            }

            var json = File.ReadAllText(ConfigPath);
            var cfg = JsonSerializer.Deserialize<OverlayConfig>(json, JsonOptions);
            if (cfg == null) return new OverlayConfig();

            // Migrate legacy placeholder OC profiles or ensure Smart UV preset is present
            if (cfg.OcProfiles == null || cfg.OcProfiles.Count == 0 ||
                !cfg.OcProfiles.Any(p => p.Name.Equals("Level 1", StringComparison.OrdinalIgnoreCase)))
            {
                cfg.OcProfiles = OverlayConfig.CreateDefaultOcProfiles();
                cfg.ActiveOcProfileName = "Stock";
                Save(cfg);
            }
            else if (!cfg.OcProfiles.Any(p => p.Name.Equals("Smart UV", StringComparison.OrdinalIgnoreCase)))
            {
                var smartUv = OverlayConfig.CreateDefaultOcProfiles().First(p => p.Name == "Smart UV");
                cfg.OcProfiles.Insert(1, smartUv);
                Save(cfg);
            }
            if (string.IsNullOrWhiteSpace(cfg.Hotkeys.RunAbBenchmark))
            {
                cfg.Hotkeys.RunAbBenchmark = "Alt+Shift+B";
            }
            return cfg;
        }
        catch
        {
            return new OverlayConfig();
        }
    }

    public void Save(OverlayConfig config)
    {
        var dir = Path.GetDirectoryName(ConfigPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var json = JsonSerializer.Serialize(config, JsonOptions);
        var tempPath = ConfigPath + ".tmp";
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, ConfigPath, overwrite: true);
    }
}
