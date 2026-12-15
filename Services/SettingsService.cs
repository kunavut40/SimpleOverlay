using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace SimpleOverlay.Services;

public enum HudLayoutMode
{
    MicroPill,
    CompactHud,
    TextOnlyOsd // legacy JSON compatibility -> maps to CompactHud
}

/// <summary>
/// 12 curated multi-color 5-zone OSD text themes (zero black text, distinct color separation).
/// </summary>
public enum HudTheme
{
    Classic = 0,       // Sky / Orange / Indigo / Mint
    MsiPro = 1,        // Yellow / MSI Orange / Sky / Lime
    CyberNeon = 2,     // Neon Cyan / Hot Pink / Cyber Yellow / Violet
    Tactical = 3,      // Radar Green / Gold / Cyan / Coral
    CrimsonRog = 4,    // Crimson Red / Gold / Ice Cyan / Fuchsia
    ArcticFrost = 5,   // Ice Blue / Apricot / Lavender / Soft Mint
    MiamiSunset = 6,   // Hot Rose / Tangerine / Aqua / Orchid
    Emerald = 7,       // Emerald / Amber / Cobalt / Blossom
    SolarGold = 8,     // Solar Gold / Ruby Rose / Jade / Azure
    TokyoSynth = 9,    // Neon Purple / Sunset / Electric Cyan / Sakura
    NordAurora = 10,   // Frost Blue / Aurora Gold / Plum / Sage
    SakuraMint = 11    // Sakura Pink / Lemon / Baby Blue / Mint
}

public enum OverlayCharacter
{
    PsyduckXmas,
    Greymon,
    Cubone,
    SnorlaxXmas
}

public sealed class HudSettings
{
    public int SettingsVersion { get; set; } = 4;

    // Layout Preset
    public HudLayoutMode LayoutMode { get; set; } = HudLayoutMode.CompactHud;

    // Position & Scale
    public bool UseCustomPosition { get; set; }
    public double Left { get; set; }
    public double Top { get; set; }
    public OverlayCorner Corner { get; set; } = OverlayCorner.TopLeft;
    public double Scale { get; set; } = 1.0;
    public bool EdgeSnapEnabled { get; set; } = true;
    public bool TopEdgeFit { get; set; } = true;

    // Appearance (12 Multi-Color Text Themes + 0% Transparent OSD default)
    public HudTheme Theme { get; set; } = HudTheme.Classic;
    public double BackgroundOpacity { get; set; } = 0.00; // 0.00 .. 0.90
    public double TextOpacity { get; set; } = 1.00;       // 0.40 .. 1.00
    public bool CrispTextMode { get; set; } = true;       // true = Sharp Display, false = Smooth Ideal
    public bool TextOutlineShadow { get; set; } = false;  // optional crisp shadow for bright scenes
    public double CornerRadius { get; set; } = 12.0;      // 0, 6, 12

    // Minimal Module Visibility
    public bool ShowFrametimeGraph { get; set; } = true;
    public bool ShowCoresGraph { get; set; } = true;
    public bool ShowPower { get; set; } = true;
    public bool ShowClock { get; set; } = true;
    public bool ShowMemorySection { get; set; } = true;

    // Animated Bottom Character
    public bool ShowBottomCharacter { get; set; } = true;
    public OverlayCharacter SelectedCharacter { get; set; } = OverlayCharacter.PsyduckXmas;

    // Behavior & Performance
    public int PollingIntervalMs { get; set; } = 500;     // 250, 500, 1000
    public bool ThermalAlertColors { get; set; } = true;

    // Auto-Update (GitHub Releases)
    public bool AutoCheckUpdates { get; set; } = true;
    public bool AutoInstallUpdates { get; set; } = false;
}

public static class SettingsService
{
    private const string RunRegKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    private const string AppRegName = "SimpleOverlay";

    private static string FilePath => Path.Combine(AppContext.BaseDirectory, "simpleoverlay_settings.json");

    public static HudSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                string json = File.ReadAllText(FilePath);
                var s = JsonSerializer.Deserialize<HudSettings>(json);
                if (s != null)
                {
                    if (s.SettingsVersion < 4)
                    {
                        if (s.LayoutMode == HudLayoutMode.TextOnlyOsd)
                            s.LayoutMode = HudLayoutMode.CompactHud;
                        s.BackgroundOpacity = 0.00;
                        s.Theme = HudTheme.Classic;
                        s.TopEdgeFit = true;
                        s.TextOpacity = 1.00;
                        s.CrispTextMode = true;
                        s.SettingsVersion = 4;
                    }
                    Sanitize(s);
                    return s;
                }
            }
        }
        catch
        {
            // ignore corrupted settings
        }
        return new HudSettings();
    }

    public static void Save(HudSettings settings)
    {
        try
        {
            Sanitize(settings);
            string json = JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(FilePath, json);
        }
        catch
        {
            // ignore read-only directory
        }
    }

    private static void Sanitize(HudSettings s)
    {
        if (!Enum.IsDefined(s.LayoutMode)) s.LayoutMode = HudLayoutMode.CompactHud;
        if (s.LayoutMode == HudLayoutMode.TextOnlyOsd) s.LayoutMode = HudLayoutMode.CompactHud;
        if (!Enum.IsDefined(s.Theme)) s.Theme = HudTheme.Classic;
        if (!Enum.IsDefined(s.Corner)) s.Corner = OverlayCorner.TopLeft;
        if (!Enum.IsDefined(s.SelectedCharacter)) s.SelectedCharacter = OverlayCharacter.PsyduckXmas;

        s.Scale = Math.Clamp(s.Scale, 0.70, 1.40);
        s.BackgroundOpacity = Math.Clamp(s.BackgroundOpacity, 0.0, 0.90);
        s.TextOpacity = Math.Clamp(s.TextOpacity, 0.40, 1.00);
        s.CornerRadius = Math.Clamp(s.CornerRadius, 0.0, 14.0);
        if (s.PollingIntervalMs != 250 && s.PollingIntervalMs != 500 && s.PollingIntervalMs != 1000)
            s.PollingIntervalMs = 500;
    }

    public static bool IsAutoStartEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunRegKey, writable: false);
            return key?.GetValue(AppRegName) != null;
        }
        catch
        {
            return false;
        }
    }

    public static void SetAutoStart(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunRegKey, writable: true);
            if (key == null) return;

            if (enabled)
            {
                string? exe = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(exe))
                    key.SetValue(AppRegName, $"\"{exe}\"");
            }
            else
            {
                key.DeleteValue(AppRegName, throwOnMissingValue: false);
            }
        }
        catch
        {
            // ignore
        }
    }
}
