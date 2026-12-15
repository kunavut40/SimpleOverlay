using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace SimpleOverlay.Services;

public enum HudLayoutMode
{
    MicroPill,
    CompactHud,
    TextOnlyOsd
}

public enum HudTheme
{
    Black = 0,
    Gray = 1,
    White = 2,
    Navy = 3,
    Emerald = 4,
    Crimson = 5,
    Amber = 6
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
    public int SettingsVersion { get; set; } = 2;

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

    // Appearance
    public HudTheme Theme { get; set; } = HudTheme.Black;
    public double BackgroundOpacity { get; set; } = 0.70; // 0.00 .. 0.95
    public double CornerRadius { get; set; } = 12.0;      // 0, 6, 12

    // Minimal Module Visibility
    public bool ShowFrametimeGraph { get; set; } = true;
    public bool ShowCoresGraph { get; set; } = true;
    public bool ShowPower { get; set; } = true;
    public bool ShowClock { get; set; } = true;
    public bool ShowMemorySection { get; set; } = true;

    // Animated Bottom Character (from GitHub SimpleOverlay)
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
                    if (s.SettingsVersion < 2)
                    {
                        s.LayoutMode = HudLayoutMode.CompactHud;
                        s.BackgroundOpacity = 0.70;
                        s.CornerRadius = 12.0;
                        s.TopEdgeFit = true;
                        s.SettingsVersion = 2;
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
        if (!Enum.IsDefined(s.Theme)) s.Theme = HudTheme.Black;
        if (!Enum.IsDefined(s.Corner)) s.Corner = OverlayCorner.TopLeft;
        if (!Enum.IsDefined(s.SelectedCharacter)) s.SelectedCharacter = OverlayCharacter.PsyduckXmas;

        s.Scale = Math.Clamp(s.Scale, 0.70, 1.40);
        s.BackgroundOpacity = Math.Clamp(s.BackgroundOpacity, 0.0, 0.95);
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
