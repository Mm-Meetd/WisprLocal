using System.Diagnostics;
using System.Runtime.InteropServices;

namespace WisprLocal.Desktop.Services;

public sealed record HotkeyOption(string Id, string DisplayName, int[] RequiredVirtualKeys, bool SuppressTriggerKey = false)
{
    public override string ToString() => DisplayName;

    public static IReadOnlyList<HotkeyOption> Presets { get; } =
    [
        new("RightAlt", "Right Alt (Hold)", [0xA5], SuppressTriggerKey: false),
        new("RightCtrl", "Right Ctrl (Hold)", [0xA3], SuppressTriggerKey: false),
        new("Ctrl+Win", "Ctrl + Win (Hold)", [0xA2, 0x5B], SuppressTriggerKey: false),
        new("Ctrl+Space", "Ctrl + Space (Hold)", [0xA2, 0x20], SuppressTriggerKey: true),
        new("Ctrl+Shift+Space", "Ctrl + Shift + Space (Hold)", [0xA2, 0xA0, 0x20], SuppressTriggerKey: true),
        new("Alt+Space", "Alt + Space (Hold)", [0xA4, 0x20], SuppressTriggerKey: true),
        new("F8", "F8 (Hold)", [0x77], SuppressTriggerKey: true),
        new("F9", "F9 (Hold)", [0x78], SuppressTriggerKey: true)
    ];

    public static HotkeyOption FromId(string? id) =>
        Presets.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase))
        ?? Presets[0];
}

/// <summary>
/// Push-to-talk global keyboard hook (WH_KEYBOARD_LL).
/// Fires <see cref="HotkeyPressed"/> once when the key/chord goes down,
/// and <see cref="HotkeyReleased"/> once when any key in the chord is released.
/// </summary>
public sealed class GlobalHotkeyService : IDisposable
{
    private const int WhKeyboardLl = 13;
    private const int WmKeyDown = 0x0100;
    private const int WmKeyUp = 0x0101;
    private const int WmSysKeyDown = 0x0104;
    private const int WmSysKeyUp = 0x0105;

    private const int VkLControl = 0xA2;
    private const int VkRControl = 0xA3;
    private const int VkLShift = 0xA0;
    private const int VkRShift = 0xA1;
    private const int VkLMenu = 0xA4;
    private const int VkRMenu = 0xA5;
    private const int VkLWin = 0x5B;
    private const int VkRWin = 0x5C;

    private readonly LowLevelKeyboardProc _proc;
    private readonly HashSet<int> _pressedKeys = [];
    private nint _hookId = nint.Zero;
    private HotkeyOption _currentOption = HotkeyOption.Presets[0];
    private bool _isChordActive;

    public event EventHandler? HotkeyPressed;
    public event EventHandler? HotkeyReleased;

    public bool IsRegistered => _hookId != nint.Zero;
    public HotkeyOption CurrentOption => _currentOption;

    public GlobalHotkeyService()
    {
        _proc = HookCallback;
    }

    public bool Register(HotkeyOption option)
    {
        ArgumentNullException.ThrowIfNull(option);

        Unregister();
        _currentOption = option;
        _pressedKeys.Clear();
        _isChordActive = false;

        using var curProcess = Process.GetCurrentProcess();
        using var curModule = curProcess.MainModule;
        var moduleHandle = curModule is not null ? GetModuleHandle(curModule.ModuleName) : nint.Zero;

        _hookId = SetWindowsHookEx(WhKeyboardLl, _proc, moduleHandle, 0);
        return _hookId != nint.Zero;
    }

    public void Unregister()
    {
        if (_hookId != nint.Zero)
        {
            UnhookWindowsHookEx(_hookId);
            _hookId = nint.Zero;
        }

        _pressedKeys.Clear();
        _isChordActive = false;
    }

    private nint HookCallback(int nCode, nint wParam, nint lParam)
    {
        if (nCode >= 0)
        {
            var msg = wParam.ToInt32();
            var isKeyDown = msg is WmKeyDown or WmSysKeyDown;
            var isKeyUp = msg is WmKeyUp or WmSysKeyUp;

            if (isKeyDown || isKeyUp)
            {
                var vkCode = Marshal.ReadInt32(lParam);
                var normalizedVk = NormalizeKey(vkCode, _currentOption.RequiredVirtualKeys);
                var suppress = false;

                if (isKeyDown)
                {
                    _pressedKeys.Add(normalizedVk);

                    if (!_isChordActive && IsChordSatisfied(_currentOption.RequiredVirtualKeys))
                    {
                        _isChordActive = true;
                        HotkeyPressed?.Invoke(this, EventArgs.Empty);
                        suppress = _currentOption.SuppressTriggerKey &&
                                   normalizedVk == _currentOption.RequiredVirtualKeys[^1];
                    }
                    else if (_isChordActive &&
                             _currentOption.SuppressTriggerKey &&
                             normalizedVk == _currentOption.RequiredVirtualKeys[^1])
                    {
                        // Swallow OS key-repeat while holding the trigger key.
                        suppress = true;
                    }
                }
                else if (isKeyUp)
                {
                    _pressedKeys.Remove(normalizedVk);

                    if (_isChordActive && IsKeyPartOfChord(normalizedVk, _currentOption.RequiredVirtualKeys))
                    {
                        _isChordActive = false;
                        HotkeyReleased?.Invoke(this, EventArgs.Empty);
                        suppress = _currentOption.SuppressTriggerKey &&
                                   normalizedVk == _currentOption.RequiredVirtualKeys[^1];
                    }
                }

                if (suppress)
                {
                    return 1;
                }
            }
        }

        return CallNextHookEx(_hookId, nCode, wParam, lParam);
    }

    /// <summary>
    /// Allows either left or right Ctrl/Shift/Alt/Win when the chord specifies a generic left modifier,
    /// while keeping RightAlt / RightCtrl exact.
    /// </summary>
    private static int NormalizeKey(int vkCode, int[] requiredKeys)
    {
        if (vkCode == VkRControl && requiredKeys.Contains(VkLControl) && !requiredKeys.Contains(VkRControl))
        {
            return VkLControl;
        }

        if (vkCode == VkRShift && requiredKeys.Contains(VkLShift) && !requiredKeys.Contains(VkRShift))
        {
            return VkLShift;
        }

        if (vkCode == VkRMenu && requiredKeys.Contains(VkLMenu) && !requiredKeys.Contains(VkRMenu))
        {
            return VkLMenu;
        }

        if (vkCode == VkRWin && requiredKeys.Contains(VkLWin) && !requiredKeys.Contains(VkRWin))
        {
            return VkLWin;
        }

        return vkCode;
    }

    private bool IsChordSatisfied(int[] requiredKeys)
    {
        foreach (var key in requiredKeys)
        {
            if (!_pressedKeys.Contains(key))
            {
                return false;
            }
        }

        return requiredKeys.Length > 0;
    }

    private static bool IsKeyPartOfChord(int vkCode, int[] requiredKeys)
    {
        foreach (var key in requiredKeys)
        {
            if (key == vkCode)
            {
                return true;
            }
        }

        return false;
    }

    public void Dispose() => Unregister();

    private delegate nint LowLevelKeyboardProc(int nCode, nint wParam, nint lParam);

    [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern nint SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, nint hMod, uint dwThreadId);

    [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(nint hhk);

    [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern nint CallNextHookEx(nint hhk, int nCode, nint wParam, nint lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern nint GetModuleHandle(string lpModuleName);
}
