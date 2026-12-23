using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Input;

namespace WisprLocal.Desktop.Services;

public sealed record HotkeyOption(string Id, string DisplayName, int[] RequiredVirtualKeys, bool SuppressTriggerKey = false)
{
    private const string CustomPrefix = "Custom:";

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

    public static HotkeyOption FromId(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return Presets[0];
        }

        var preset = Presets.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));
        if (preset is not null)
        {
            return preset;
        }

        if (id.StartsWith(CustomPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var parts = id[CustomPrefix.Length..].Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var vks = new List<int>();
            foreach (var part in parts)
            {
                if (int.TryParse(part, out var vk) && vk is > 0 and < 256)
                {
                    vks.Add(vk);
                }
            }

            if (vks.Count > 0)
            {
                return BuildCustom(vks);
            }
        }

        return Presets[0];
    }

    public static HotkeyOption BuildCustom(IReadOnlyCollection<int> virtualKeys)
    {
        var ordered = virtualKeys
            .Distinct()
            .OrderBy(ModifierSortOrder)
            .ThenBy(k => k)
            .Take(3)
            .ToArray();

        if (ordered.Length == 0)
        {
            return Presets[0];
        }

        var id = CustomPrefix + string.Join('+', ordered);
        var label = string.Join(" + ", ordered.Select(GetKeyDisplayName)) + " (Hold)";
        var hasNonModifier = ordered.Any(k => !IsModifierKey(k));
        return new HotkeyOption(id, label, ordered, SuppressTriggerKey: hasNonModifier);
    }

    public static string GetKeyDisplayName(int vk) => vk switch
    {
        0xA2 => "Left Ctrl",
        0xA3 => "Right Ctrl",
        0x11 => "Ctrl",
        0xA0 => "Left Shift",
        0xA1 => "Right Shift",
        0x10 => "Shift",
        0xA4 => "Left Alt",
        0xA5 => "Right Alt",
        0x12 => "Alt",
        0x5B => "Left Win",
        0x5C => "Right Win",
        0x20 => "Space",
        0x14 => "Caps Lock",
        0x09 => "Tab",
        0xC0 => "`",
        _ => FormatKeyEnum(vk)
    };

    private static string FormatKeyEnum(int vk)
    {
        var key = KeyInterop.KeyFromVirtualKey(vk);
        return key == Key.None ? $"Key {vk}" : key.ToString();
    }

    private static bool IsModifierKey(int vk) => vk is 0x10 or 0x11 or 0x12 or 0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5 or 0x5B or 0x5C;

    private static int ModifierSortOrder(int vk) => vk switch
    {
        0x11 or 0xA2 or 0xA3 => 0,
        0x10 or 0xA0 or 0xA1 => 1,
        0x12 or 0xA4 or 0xA5 => 2,
        0x5B or 0x5C => 3,
        _ => 10
    };
}

/// <summary>
/// Push-to-talk global keyboard hook (WH_KEYBOARD_LL) with live custom key-capture support.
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

    private const int VkEscape = 0x1B;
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
    private readonly HashSet<int> _capturedKeys = [];
    private nint _hookId = nint.Zero;
    private HotkeyOption _currentOption = HotkeyOption.Presets[0];
    private bool _isChordActive;
    private bool _isCapturing;

    public event EventHandler? HotkeyPressed;
    public event EventHandler? HotkeyReleased;
    public event EventHandler<HotkeyOption>? CustomHotkeyCaptured;
    public event EventHandler? CaptureCancelled;

    public bool IsRegistered => _hookId != nint.Zero;
    public bool IsCapturing => _isCapturing;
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
        _capturedKeys.Clear();
        _isChordActive = false;
        _isCapturing = false;

        using var curProcess = Process.GetCurrentProcess();
        using var curModule = curProcess.MainModule;
        var moduleHandle = curModule is not null ? GetModuleHandle(curModule.ModuleName) : nint.Zero;

        _hookId = SetWindowsHookEx(WhKeyboardLl, _proc, moduleHandle, 0);
        return _hookId != nint.Zero;
    }

    public void BeginCapture()
    {
        _capturedKeys.Clear();
        _pressedKeys.Clear();
        _isChordActive = false;
        _isCapturing = true;
    }

    public void CancelCapture()
    {
        if (!_isCapturing)
        {
            return;
        }

        _isCapturing = false;
        _capturedKeys.Clear();
        _pressedKeys.Clear();
        CaptureCancelled?.Invoke(this, EventArgs.Empty);
    }

    public void Unregister()
    {
        if (_hookId != nint.Zero)
        {
            UnhookWindowsHookEx(_hookId);
            _hookId = nint.Zero;
        }

        _pressedKeys.Clear();
        _capturedKeys.Clear();
        _isChordActive = false;
        _isCapturing = false;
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

                if (_isCapturing)
                {
                    return HandleCaptureKey(vkCode, isKeyDown);
                }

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

    private nint HandleCaptureKey(int vkCode, bool isKeyDown)
    {
        if (isKeyDown)
        {
            if (vkCode == VkEscape)
            {
                CancelCapture();
                return 1;
            }

            if (_capturedKeys.Count < 3)
            {
                _capturedKeys.Add(vkCode);
            }

            _pressedKeys.Add(vkCode);
            return 1;
        }

        _pressedKeys.Remove(vkCode);

        // Finalize once the user releases all keys they held for the custom shortcut.
        if (_capturedKeys.Count > 0 && _pressedKeys.Count == 0)
        {
            var option = HotkeyOption.BuildCustom(_capturedKeys);
            _capturedKeys.Clear();
            _isCapturing = false;
            _currentOption = option;
            CustomHotkeyCaptured?.Invoke(this, option);
        }

        return 1;
    }

    /// <summary>
    /// Allows either left or right Ctrl/Shift/Alt/Win when a preset specifies a generic left modifier,
    /// while keeping exact keys (like RightAlt, RightCtrl, or custom keys) exact.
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
