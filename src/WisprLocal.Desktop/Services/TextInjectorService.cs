using System.Diagnostics;
using System.Runtime.InteropServices;
using WpfClipboard = System.Windows.Clipboard;

namespace WisprLocal.Desktop.Services;

public sealed class TextInjectorService
{
    private const uint InputKeyboard = 1;
    private const uint KeyEventFKeyUp = 0x0002;
    private const uint KeyEventFExtendedKey = 0x0001;
    private const ushort VkControl = 0x11;
    private const ushort VkLControl = 0xA2;
    private const ushort VkRControl = 0xA3;
    private const ushort VkLShift = 0xA0;
    private const ushort VkRShift = 0xA1;
    private const ushort VkLMenu = 0xA4;
    private const ushort VkRMenu = 0xA5;
    private const ushort VkLWin = 0x5B;
    private const ushort VkRWin = 0x5C;
    private const ushort VkV = 0x56;

    /// <summary>
    /// Exposed for verification: must equal 40 bytes on x64 and 28 bytes on x86 for Win32 SendInput to accept it.
    /// </summary>
    internal static int InputStructSize => Marshal.SizeOf<INPUT>();

    public string? GetForegroundProcessName()
    {
        try
        {
            var hwnd = GetForegroundWindow();
            if (hwnd == nint.Zero)
            {
                return null;
            }

            _ = GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == 0)
            {
                return null;
            }

            using var process = Process.GetProcessById((int)pid);
            return process.ProcessName;
        }
        catch
        {
            return null;
        }
    }

    public async Task<bool> PasteTextAsync(string text, bool restoreClipboard)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        string? previousClipboardText = null;
        var hadText = false;

        if (restoreClipboard)
        {
            try
            {
                if (WpfClipboard.ContainsText())
                {
                    previousClipboardText = WpfClipboard.GetText();
                    hadText = true;
                }
            }
            catch
            {
                // Ignore clipboard read failures from locked clipboard owners.
            }
        }

        try
        {
            WpfClipboard.SetText(text);
        }
        catch
        {
            return false;
        }

        // Small pause lets Windows propagate clipboard ownership and finish releasing push-to-talk keys.
        await Task.Delay(70).ConfigureAwait(true);

        ReleaseStuckModifiers();
        var injected = SendCtrlV();

        if (restoreClipboard && hadText && previousClipboardText is not null && injected)
        {
            // Give slower Electron/browser apps time to read the clipboard before restoring.
            await Task.Delay(260).ConfigureAwait(true);
            try
            {
                WpfClipboard.SetText(previousClipboardText);
            }
            catch
            {
                // Best-effort clipboard restore.
            }
        }

        return injected;
    }

    /// <summary>
    /// Ensures lingering Alt/Ctrl/Shift/Win state from a push-to-talk key release
    /// cannot turn Ctrl+V into Ctrl+Alt+V or another shortcut.
    /// </summary>
    private static void ReleaseStuckModifiers()
    {
        var modifiers = new (ushort Vk, bool Extended)[]
        {
            (VkLMenu, false),
            (VkRMenu, true),
            (VkLControl, false),
            (VkRControl, true),
            (VkLShift, false),
            (VkRShift, true),
            (VkLWin, true),
            (VkRWin, true)
        };

        var releases = new List<INPUT>(modifiers.Length);
        foreach (var (vk, extended) in modifiers)
        {
            if ((GetAsyncKeyState(vk) & 0x8000) != 0)
            {
                var flags = KeyEventFKeyUp | (extended ? KeyEventFExtendedKey : 0);
                releases.Add(MakeKeyInput(vk, flags));
            }
        }

        if (releases.Count > 0)
        {
            var arr = releases.ToArray();
            _ = SendInput((uint)arr.Length, arr, InputStructSize);
        }
    }

    private static bool SendCtrlV()
    {
        var inputs = new INPUT[]
        {
            MakeKeyInput(VkControl, 0),
            MakeKeyInput(VkV, 0),
            MakeKeyInput(VkV, KeyEventFKeyUp),
            MakeKeyInput(VkControl, KeyEventFKeyUp)
        };

        var sent = SendInput((uint)inputs.Length, inputs, InputStructSize);
        return sent == inputs.Length;
    }

    private static INPUT MakeKeyInput(ushort vk, uint flags) => new()
    {
        type = InputKeyboard,
        u = new InputUnion
        {
            ki = new KEYBDINPUT
            {
                wVk = vk,
                wScan = 0,
                dwFlags = flags,
                time = 0,
                dwExtraInfo = nint.Zero
            }
        }
    };

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion u;
    }

    // MUST include MOUSEINPUT so sizeof(INPUT) matches native Win32 (40 bytes on x64, 28 bytes on x86).
    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)]
        public MOUSEINPUT mi;

        [FieldOffset(0)]
        public KEYBDINPUT ki;

        [FieldOffset(0)]
        public HARDWAREINPUT hi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public nint dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public nint dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HARDWAREINPUT
    {
        public uint uMsg;
        public ushort wParamL;
        public ushort wParamH;
    }
}
