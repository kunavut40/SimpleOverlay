using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace SimpleOverlay.Services;

public enum HudTheme
{
    Black,
    Gray,
    White,
    Midnight,
    Cyber,
    Emerald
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
    // Position & Scale
    public bool UseCustomPosition { get; set; }
    public double Left { get; set; }
    public double Top { get; set; }
    public OverlayCorner Corner { get; set; } = OverlayCorner.TopLeft;
    public double Scale { get; set; } = 1.0;
    public bool EdgeSnapEnabled { get; set; } = true;

    // Appearance
    public HudTheme Theme { get; set; } = HudTheme.Black;
    public double BackgroundOpacity { get; set; } = 0.86; // 0.25 .. 1.0
    public double CornerRadius { get; set; } = 4.0;       // 0, 4, 10

    // Module Visibility
    public bool ShowFpsSection { get; set; } = true;
    public bool ShowFrametimeGraph { get; set; } = true;
    public bool ShowGpuSection { get; set; } = true;
    public bool ShowMemorySection { get; set; } = true;
    public bool ShowPerCoreSection { get; set; } = true;
    public bool ShowFooterHint { get; set; } = true;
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
        s.Scale = Math.Clamp(s.Scale, 0.70, 1.40);
        s.BackgroundOpacity = Math.Clamp(s.BackgroundOpacity, 0.25, 1.00);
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
