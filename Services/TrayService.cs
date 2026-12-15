using System.Drawing;
using WinForms = System.Windows.Forms;

namespace SimpleOverlay.Services;

public enum OverlayCorner
{
    TopLeft,
    TopCenter,
    TopRight,
    BottomLeft,
    BottomRight
}

/// <summary>
/// Manages the Windows System Tray icon (Master Ball pixel art) & context menu.
/// </summary>
public sealed class TrayService : IDisposable
{
    private readonly WinForms.NotifyIcon _notifyIcon;
    private readonly Icon _trayIcon;
    private readonly WinForms.ToolStripMenuItem _moveModeItem;

    public event Action? OpenSettingsRequested;
    public event Action? ToggleOverlayRequested;
    public event Action? ToggleMoveModeRequested;
    public event Action<HudLayoutMode>? LayoutChanged;
    public event Action<HudTheme>? ThemeChanged;
    public event Action<OverlayCorner>? CornerChanged;
    public event Action<double>? ScaleChanged;
    public event Action? CheckUpdatesRequested;
    public event Action? RestartAsAdminRequested;
    public event Action? ExitRequested;

    public TrayService(bool isElevated)
    {
        _trayIcon = LoadMasterBallIcon();

        var menu = new WinForms.ContextMenuStrip();
        menu.Items.Add("ตั้งค่า Overlay... (F8)", null, (_, _) => OpenSettingsRequested?.Invoke());
        menu.Items.Add("แสดง / ซ่อน Overlay (F9)", null, (_, _) => ToggleOverlayRequested?.Invoke());

        _moveModeItem = new WinForms.ToolStripMenuItem("ปลดล็อก / ลากย้ายตำแหน่ง (F10)")
        {
            CheckOnClick = false
        };
        _moveModeItem.Click += (_, _) => ToggleMoveModeRequested?.Invoke();
        menu.Items.Add(_moveModeItem);

        menu.Items.Add(new WinForms.ToolStripSeparator());

        var layoutMenu = new WinForms.ToolStripMenuItem("รูปแบบ (Layout)");
        layoutMenu.DropDownItems.Add("1. Micro Pill (แนวนอน 1 แถว)", null, (_, _) => LayoutChanged?.Invoke(HudLayoutMode.MicroPill));
        layoutMenu.DropDownItems.Add("2. Compact OSD (แนวตั้งไร้พื้นหลัง)", null, (_, _) => LayoutChanged?.Invoke(HudLayoutMode.CompactHud));
        menu.Items.Add(layoutMenu);

        var themeMenu = new WinForms.ToolStripMenuItem("ธีมสีตัวอักษร (12 ธีม)");
        themeMenu.DropDownItems.Add("1. Classic (ต้นแบบ)", null, (_, _) => ThemeChanged?.Invoke(HudTheme.Classic));
        themeMenu.DropDownItems.Add("2. MSI Pro (Afterburner)", null, (_, _) => ThemeChanged?.Invoke(HudTheme.MsiPro));
        themeMenu.DropDownItems.Add("3. Cyber Neon", null, (_, _) => ThemeChanged?.Invoke(HudTheme.CyberNeon));
        themeMenu.DropDownItems.Add("4. Tactical (Esports)", null, (_, _) => ThemeChanged?.Invoke(HudTheme.Tactical));
        themeMenu.DropDownItems.Add("5. Crimson ROG", null, (_, _) => ThemeChanged?.Invoke(HudTheme.CrimsonRog));
        themeMenu.DropDownItems.Add("6. Arctic Frost", null, (_, _) => ThemeChanged?.Invoke(HudTheme.ArcticFrost));
        themeMenu.DropDownItems.Add("7. Miami Sunset", null, (_, _) => ThemeChanged?.Invoke(HudTheme.MiamiSunset));
        themeMenu.DropDownItems.Add("8. Emerald", null, (_, _) => ThemeChanged?.Invoke(HudTheme.Emerald));
        themeMenu.DropDownItems.Add("9. Solar Gold", null, (_, _) => ThemeChanged?.Invoke(HudTheme.SolarGold));
        themeMenu.DropDownItems.Add("10. Tokyo Synth", null, (_, _) => ThemeChanged?.Invoke(HudTheme.TokyoSynth));
        themeMenu.DropDownItems.Add("11. Nord Aurora", null, (_, _) => ThemeChanged?.Invoke(HudTheme.NordAurora));
        themeMenu.DropDownItems.Add("12. Sakura Mint", null, (_, _) => ThemeChanged?.Invoke(HudTheme.SakuraMint));
        menu.Items.Add(themeMenu);

        var posMenu = new WinForms.ToolStripMenuItem("จัดชิดขอบจอ (Fit Edge)");
        posMenu.DropDownItems.Add("ชิดบนซ้าย (Top-Left)", null, (_, _) => CornerChanged?.Invoke(OverlayCorner.TopLeft));
        posMenu.DropDownItems.Add("ชิดบนกลาง (Top-Center)", null, (_, _) => CornerChanged?.Invoke(OverlayCorner.TopCenter));
        posMenu.DropDownItems.Add("ชิดบนขวา (Top-Right)", null, (_, _) => CornerChanged?.Invoke(OverlayCorner.TopRight));
        posMenu.DropDownItems.Add("ชิดล่างซ้าย (Bottom-Left)", null, (_, _) => CornerChanged?.Invoke(OverlayCorner.BottomLeft));
        posMenu.DropDownItems.Add("ชิดล่างขวา (Bottom-Right)", null, (_, _) => CornerChanged?.Invoke(OverlayCorner.BottomRight));
        menu.Items.Add(posMenu);

        var scaleMenu = new WinForms.ToolStripMenuItem("ขนาด Overlay");
        scaleMenu.DropDownItems.Add("เล็ก (85%)", null, (_, _) => ScaleChanged?.Invoke(0.85));
        scaleMenu.DropDownItems.Add("ปกติ (100%)", null, (_, _) => ScaleChanged?.Invoke(1.00));
        scaleMenu.DropDownItems.Add("ใหญ่ (115%)", null, (_, _) => ScaleChanged?.Invoke(1.15));
        menu.Items.Add(scaleMenu);

        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add($"ตรวจหาอัปเดต ({UpdateService.GetCurrentVersionString()})", null, (_, _) => CheckUpdatesRequested?.Invoke());

        if (!isElevated)
        {
            menu.Items.Add("รีสตาร์ทแบบ Admin (เปิด FPS + CPU Temp/W)", null, (_, _) => RestartAsAdminRequested?.Invoke());
        }

        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("ออกจากโปรแกรม (Exit)", null, (_, _) => ExitRequested?.Invoke());

        _notifyIcon = new WinForms.NotifyIcon
        {
            Icon = _trayIcon,
            Text = $"SimpleOverlay {UpdateService.GetCurrentVersionString()} — F8 ตั้งค่า · F9 ซ่อน · F10 ลาก",
            Visible = true,
            ContextMenuStrip = menu
        };

        _notifyIcon.DoubleClick += (_, _) => OpenSettingsRequested?.Invoke();
    }

    public void SetMoveModeChecked(bool isMoveMode)
    {
        _moveModeItem.Checked = isMoveMode;
        _moveModeItem.Text = isMoveMode
            ? "ล็อกตำแหน่ง Overlay (F10)"
            : "ปลดล็อก / ลากย้ายตำแหน่ง (F10)";
    }

    public void ShowBalloon(string title, string message)
    {
        try
        {
            _notifyIcon.ShowBalloonTip(4000, title, message, WinForms.ToolTipIcon.Info);
        }
        catch { }
    }

    private static Icon LoadMasterBallIcon()
    {
        try
        {
            var info = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/app.ico"));
            if (info?.Stream != null)
            {
                using var s = info.Stream;
                return new Icon(s, new Size(32, 32));
            }
        }
        catch { }

        return SystemIcons.Application;
    }

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _trayIcon.Dispose();
    }
}
