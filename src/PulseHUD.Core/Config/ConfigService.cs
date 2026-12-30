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

    public OverlayConfig Load(string? gpuName = null)
    {
        bool isRtx50OrDefault = string.IsNullOrWhiteSpace(gpuName) || Services.NvmlOverclockService.IsRtx50SeriesGpu(gpuName);
        try
        {
            if (!File.Exists(ConfigPath))
            {
                var defaults = new OverlayConfig
                {
                    OcProfiles = OverlayConfig.CreateDefaultOcProfilesForGpu(gpuName),
                    DefaultGameOcProfile = isRtx50OrDefault ? "Level 1" : "Stock"
                };
                Save(defaults);
                return defaults;
            }

            var json = File.ReadAllText(ConfigPath);
            var cfg = JsonSerializer.Deserialize<OverlayConfig>(json, JsonOptions);
            if (cfg == null) return new OverlayConfig();

            if (!isRtx50OrDefault)
            {
                bool isPascal = Services.NvmlOverclockService.IsPascalGpu(gpuName);
                if (cfg.OcProfiles == null || cfg.OcProfiles.Count == 0)
                {
                    cfg.OcProfiles = OverlayConfig.CreateDefaultOcProfilesForGpu(gpuName);
                    cfg.ActiveOcProfileName = "Stock";
                    cfg.DefaultGameOcProfile = isPascal ? "Pascal VF Sweet-Spot 950mV" : "Stock";
                    Save(cfg);
                }
                else if (isPascal && !cfg.OcProfiles.Any(p => p.Name.Equals("Pascal VF Sweet-Spot 950mV", StringComparison.OrdinalIgnoreCase)))
                {
                    // Migrate early placeholder Pascal profiles to 20-loop-verified GTX 1080 Ti V/F presets
                    var pascalDefaults = OverlayConfig.CreateDefaultOcProfilesForGpu(gpuName);
                    int insertAt = cfg.OcProfiles.FindIndex(p => p.Name.Equals("Stock", StringComparison.OrdinalIgnoreCase));
                    insertAt = insertAt >= 0 ? insertAt + 1 : 0;
                    foreach (var defProf in pascalDefaults.Where(p => p.Name.StartsWith("Pascal VF ", StringComparison.OrdinalIgnoreCase)))
                    {
                        if (!cfg.OcProfiles.Any(p => p.Name.Equals(defProf.Name, StringComparison.OrdinalIgnoreCase)))
                        {
                            cfg.OcProfiles.Insert(Math.Min(insertAt, cfg.OcProfiles.Count), defProf);
                            insertAt++;
                        }
                    }
                    Save(cfg);
                }
            }
            else if (cfg.OcProfiles == null || cfg.OcProfiles.Count == 0 ||
                !cfg.OcProfiles.Any(p => p.Name.Equals("Level 1", StringComparison.OrdinalIgnoreCase)))
            {
                cfg.OcProfiles = OverlayConfig.CreateDefaultOcProfiles();
                cfg.ActiveOcProfileName = "Stock";
                Save(cfg);
            }
            else
            {
                bool migrated = false;
                var defaults = OverlayConfig.CreateDefaultOcProfiles();
                int insertAt = cfg.OcProfiles.FindIndex(p => p.Name.Equals("Stock", StringComparison.OrdinalIgnoreCase));
                insertAt = insertAt >= 0 ? insertAt + 1 : 0;

                // Replace legacy VF Silent 950mV with superior 2/2-verified VF Silent 900mV (+900 MHz, +54 pts at -24 W)
                int old950Idx = cfg.OcProfiles.FindIndex(p => p.Name.Equals("VF Silent 950mV", StringComparison.OrdinalIgnoreCase));
                if (old950Idx >= 0 && !cfg.OcProfiles.Any(p => p.Name.Equals("VF Silent 900mV", StringComparison.OrdinalIgnoreCase)))
                {
                    cfg.OcProfiles[old950Idx] = defaults.First(p => p.Name == "VF Silent 900mV");
                    if (cfg.ActiveOcProfileName.Equals("VF Silent 950mV", StringComparison.OrdinalIgnoreCase))
                        cfg.ActiveOcProfileName = "VF Silent 900mV";
                    migrated = true;
                }

                foreach (var defName in new[] { "VF Ultra-Eco 875mV", "VF Silent 900mV", "VF Sweet-Spot 1025mV", "VF High-Tier 1085mV", "VF Taper Peak", "Smart UV" })
                {
                    if (!cfg.OcProfiles.Any(p => p.Name.Equals(defName, StringComparison.OrdinalIgnoreCase)))
                    {
                        var defProf = defaults.First(p => p.Name == defName);
                        cfg.OcProfiles.Insert(Math.Min(insertAt, cfg.OcProfiles.Count), defProf);
                        insertAt++;
                        migrated = true;
                    }
                    else
                    {
                        int existingIdx = cfg.OcProfiles.FindIndex(p => p.Name.Equals(defName, StringComparison.OrdinalIgnoreCase));
                        // Auto-upgrade legacy VF Taper Peak (+345->+270 >1025mV -> +390->+240 >975mV, ties 15,181 at -7.4W)
                        if (defName == "VF Taper Peak" && cfg.OcProfiles[existingIdx].VfKneeVoltageMv == 1025 && cfg.OcProfiles[existingIdx].CoreOffsetMhz == 345)
                        {
                            cfg.OcProfiles[existingIdx].VfKneeVoltageMv = 975;
                            cfg.OcProfiles[existingIdx].CoreOffsetMhz = 390;
                            cfg.OcProfiles[existingIdx].VfTaperHighShiftMhz = 240;
                            migrated = true;
                        }
                        if (existingIdx >= insertAt) insertAt = existingIdx + 1;
                    }
                }

                if (migrated) Save(cfg);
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
