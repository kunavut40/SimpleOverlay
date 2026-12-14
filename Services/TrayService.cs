using System.Drawing;
using WinForms = System.Windows.Forms;

namespace SimpleOverlay.Services;

public enum OverlayCorner
{
    TopLeft,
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

        var themeMenu = new WinForms.ToolStripMenuItem("ธีมสี (Theme)");
        themeMenu.DropDownItems.Add("ดำ (Black)", null, (_, _) => ThemeChanged?.Invoke(HudTheme.Black));
        themeMenu.DropDownItems.Add("เทา (Gray)", null, (_, _) => ThemeChanged?.Invoke(HudTheme.Gray));
        themeMenu.DropDownItems.Add("ขาว (White)", null, (_, _) => ThemeChanged?.Invoke(HudTheme.White));
        themeMenu.DropDownItems.Add("น้ำเงินเข้ม (Midnight)", null, (_, _) => ThemeChanged?.Invoke(HudTheme.Midnight));
        themeMenu.DropDownItems.Add("ม่วงไซเบอร์ (Cyber)", null, (_, _) => ThemeChanged?.Invoke(HudTheme.Cyber));
        themeMenu.DropDownItems.Add("เขียวเข้ม (Emerald)", null, (_, _) => ThemeChanged?.Invoke(HudTheme.Emerald));
        menu.Items.Add(themeMenu);

        var posMenu = new WinForms.ToolStripMenuItem("จัดชิดขอบจอ (Fit Edge)");
        posMenu.DropDownItems.Add("ชิดมุมซ้ายบน (0,0)", null, (_, _) => CornerChanged?.Invoke(OverlayCorner.TopLeft));
        posMenu.DropDownItems.Add("ชิดมุมขวาบน", null, (_, _) => CornerChanged?.Invoke(OverlayCorner.TopRight));
        posMenu.DropDownItems.Add("ชิดมุมซ้ายล่าง", null, (_, _) => CornerChanged?.Invoke(OverlayCorner.BottomLeft));
        posMenu.DropDownItems.Add("ชิดมุมขวาล่าง", null, (_, _) => CornerChanged?.Invoke(OverlayCorner.BottomRight));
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
