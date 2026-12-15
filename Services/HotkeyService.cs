using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace SimpleOverlay.Services;

/// <summary>
/// Global hotkeys:
///   F8  -> Open / Focus Settings window
///   F9  -> Show / Hide Overlay
///   F10 -> Toggle Drag / Move Mode
/// Always installs both RegisterHotKey and WH_KEYBOARD_LL (deduplicated via debounce)
/// so F8/F9/F10 respond reliably across games, full-screen apps, and single-file builds.
/// </summary>
public sealed class HotkeyService : IDisposable
{
    private const int WmHotkey = 0x0312;
    private const int HotkeySettingsId = 0x9000;
    private const int HotkeyToggleId = 0x9001;
    private const int HotkeyMoveId = 0x9002;
    private const uint ModNoRepeat = 0x4000;
    private const uint VkF8 = 0x77;
    private const uint VkF9 = 0x78;
    private const uint VkF10 = 0x79;

    private const int WhKeyboardLl = 13;
    private const int WmKeyDown = 0x0100;
    private const int WmSysKeyDown = 0x0104;

    private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    private readonly IntPtr _hwnd;
    private readonly HwndSource? _hwndSource;
    private bool _registeredF8;
    private bool _registeredF9;
    private bool _registeredF10;

    private IntPtr _hookId = IntPtr.Zero;
    private LowLevelKeyboardProc? _hookProc;
    private long _lastF8Ticks;
    private long _lastF9Ticks;
    private long _lastF10Ticks;

    public event Action? SettingsRequested;
    public event Action? ToggleRequested;
    public event Action? MoveModeToggleRequested;

    public HotkeyService(IntPtr hwnd)
    {
        _hwnd = hwnd;
        _hwndSource = HwndSource.FromHwnd(hwnd);
        _hwndSource?.AddHook(WndProc);

        _registeredF8 = RegisterHotKey(_hwnd, HotkeySettingsId, ModNoRepeat, VkF8);
        _registeredF9 = RegisterHotKey(_hwnd, HotkeyToggleId, ModNoRepeat, VkF9);
        _registeredF10 = RegisterHotKey(_hwnd, HotkeyMoveId, ModNoRepeat, VkF10);

        // Always install the low-level hook alongside RegisterHotKey so key presses
        // are caught reliably even if another app or game swallows WM_HOTKEY.
        InstallLowLevelHook();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey)
        {
            int id = wParam.ToInt32();
            if (id == HotkeySettingsId)
            {
                FireDebounced(ref _lastF8Ticks, SettingsRequested);
                handled = true;
            }
            else if (id == HotkeyToggleId)
            {
                FireDebounced(ref _lastF9Ticks, ToggleRequested);
                handled = true;
            }
            else if (id == HotkeyMoveId)
            {
                FireDebounced(ref _lastF10Ticks, MoveModeToggleRequested);
                handled = true;
            }
        }
        return IntPtr.Zero;
    }

    private void InstallLowLevelHook()
    {
        _hookProc = HookCallback;
        IntPtr hMod = GetModuleHandle(null);
        _hookId = SetWindowsHookEx(WhKeyboardLl, _hookProc, hMod, 0);
        if (_hookId == IntPtr.Zero)
        {
            _hookId = SetWindowsHookEx(WhKeyboardLl, _hookProc, IntPtr.Zero, 0);
        }
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && (wParam == (IntPtr)WmKeyDown || wParam == (IntPtr)WmSysKeyDown))
        {
            int vkCode = Marshal.ReadInt32(lParam);
            if (vkCode == VkF8)
                FireDebounced(ref _lastF8Ticks, SettingsRequested);
            else if (vkCode == VkF9)
                FireDebounced(ref _lastF9Ticks, ToggleRequested);
            else if (vkCode == VkF10)
                FireDebounced(ref _lastF10Ticks, MoveModeToggleRequested);
        }
        return CallNextHookEx(_hookId, nCode, wParam, lParam);
    }

    private static void FireDebounced(ref long lastTicks, Action? evt)
    {
        long now = Environment.TickCount64;
        if (now - lastTicks < 220) return;
        lastTicks = now;
        evt?.Invoke();
    }

    public void Dispose()
    {
        if (_registeredF8) { UnregisterHotKey(_hwnd, HotkeySettingsId); _registeredF8 = false; }
        if (_registeredF9) { UnregisterHotKey(_hwnd, HotkeyToggleId); _registeredF9 = false; }
        if (_registeredF10) { UnregisterHotKey(_hwnd, HotkeyMoveId); _registeredF10 = false; }
        _hwndSource?.RemoveHook(WndProc);

        if (_hookId != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_hookId);
            _hookId = IntPtr.Zero;
        }
    }
}
