using System.Diagnostics;
using System.Runtime.InteropServices;

namespace RoseOnlineTool.Core.Actions;

/// <summary>
/// Universal Win32 input dispatcher that sends keystrokes to the target game window
/// via background PostMessage (WM_KEYDOWN/WM_KEYUP) without requiring memory offsets or DLL injection.
/// Works across all Rose Online client builds and patches.
/// </summary>
public sealed class WindowInputBackend
{
    private const uint WmKeyDown = 0x0100;
    private const uint WmKeyUp = 0x0101;
    private const uint WmSysKeyDown = 0x0104;
    private const uint WmSysKeyUp = 0x0105;
    private const uint WmLButtonDown = 0x0201;
    private const uint WmLButtonUp = 0x0202;
    private const uint WmMouseMove = 0x0200;
    private const ushort VkMenu = 0x12;     // Alt
    private const ushort VkControl = 0x11;  // Ctrl
    private const ushort VkShift = 0x10;    // Shift

    [StructLayout(LayoutKind.Sequential)]
    public struct Rect
    {
        public int Left, Top, Right, Bottom;
        public int Width => Right - Left;
        public int Height => Bottom - Top;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKey(uint uCode, uint uMapType);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr hWnd, out Rect lpRect);

    public IntPtr TargetWindowHandle { get; private set; }
    public string WindowTitle { get; private set; } = string.Empty;
    public bool HasValidWindow => TargetWindowHandle != IntPtr.Zero && IsWindow(TargetWindowHandle);

    public event Action<string>? Log;

    public bool BindToProcess(Process process)
    {
        process.Refresh();
        TargetWindowHandle = process.MainWindowHandle;
        WindowTitle = process.MainWindowTitle;
        if (HasValidWindow)
        {
            Log?.Invoke($"Bound input to window \"{WindowTitle}\" (HWND 0x{TargetWindowHandle.ToInt64():X}).");
            return true;
        }
        Log?.Invoke("Target process has no visible main window handle.");
        return false;
    }

    public void Unbind()
    {
        TargetWindowHandle = IntPtr.Zero;
        WindowTitle = string.Empty;
    }

    public bool SendKey(string keyName, int holdMs = 35)
    {
        if (!HasValidWindow || string.IsNullOrWhiteSpace(keyName))
            return false;

        string raw = keyName.Trim();
        bool useAlt = false;
        bool useCtrl = false;
        bool useShift = false;

        var parts = raw.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        string mainPart = parts[^1];
        for (int i = 0; i < parts.Length - 1; i++)
        {
            string mod = parts[i].ToUpperInvariant();
            if (mod == "ALT") useAlt = true;
            else if (mod is "CTRL" or "CONTROL") useCtrl = true;
            else if (mod == "SHIFT") useShift = true;
        }

        if (!TryParseVirtualKey(mainPart, out ushort vk))
            return false;

        uint scanCode = MapVirtualKey(vk, 0);

        if (useAlt)
        {
            uint altScan = MapVirtualKey(VkMenu, 0);
            IntPtr altDown = (IntPtr)(1 | (altScan << 16) | (1u << 29));
            IntPtr altUp = (IntPtr)(1 | (altScan << 16) | (1u << 30) | (1u << 31));
            IntPtr keyDown = (IntPtr)(1 | (scanCode << 16) | (1u << 29));
            IntPtr keyUp = (IntPtr)(1 | (scanCode << 16) | (1u << 29) | (1u << 30) | (1u << 31));

            PostMessage(TargetWindowHandle, WmSysKeyDown, (IntPtr)VkMenu, altDown);
            Thread.Sleep(15);
            PostMessage(TargetWindowHandle, WmSysKeyDown, (IntPtr)vk, keyDown);
            if (holdMs > 0) Thread.Sleep(holdMs);
            PostMessage(TargetWindowHandle, WmSysKeyUp, (IntPtr)vk, keyUp);
            Thread.Sleep(15);
            PostMessage(TargetWindowHandle, WmKeyUp, (IntPtr)VkMenu, altUp);
            return true;
        }

        if (useCtrl)
        {
            uint modScan = MapVirtualKey(VkControl, 0);
            PostMessage(TargetWindowHandle, WmKeyDown, (IntPtr)VkControl, (IntPtr)(1 | (modScan << 16)));
            Thread.Sleep(15);
        }
        if (useShift)
        {
            uint modScan = MapVirtualKey(VkShift, 0);
            PostMessage(TargetWindowHandle, WmKeyDown, (IntPtr)VkShift, (IntPtr)(1 | (modScan << 16)));
            Thread.Sleep(15);
        }

        IntPtr lParamDown = (IntPtr)(1 | (scanCode << 16));
        IntPtr lParamUp = (IntPtr)(1 | (scanCode << 16) | (1u << 30) | (1u << 31));

        PostMessage(TargetWindowHandle, WmKeyDown, (IntPtr)vk, lParamDown);
        if (holdMs > 0) Thread.Sleep(holdMs);
        PostMessage(TargetWindowHandle, WmKeyUp, (IntPtr)vk, lParamUp);

        if (useShift)
        {
            uint modScan = MapVirtualKey(VkShift, 0);
            Thread.Sleep(10);
            PostMessage(TargetWindowHandle, WmKeyUp, (IntPtr)VkShift, (IntPtr)(1 | (modScan << 16) | (1u << 30) | (1u << 31)));
        }
        if (useCtrl)
        {
            uint modScan = MapVirtualKey(VkControl, 0);
            Thread.Sleep(10);
            PostMessage(TargetWindowHandle, WmKeyUp, (IntPtr)VkControl, (IntPtr)(1 | (modScan << 16) | (1u << 30) | (1u << 31)));
        }

        return true;
    }

    /// <summary>
    /// Sends a background left-click at normalized (0..1, 0..1) client coordinates inside the game window.
    /// Used for smooth circular click-to-move roaming.
    /// </summary>
    public bool SendClickNormalized(float normX, float normY, int holdMs = 35)
    {
        if (!HasValidWindow || !GetClientRect(TargetWindowHandle, out var rect) || rect.Width <= 0 || rect.Height <= 0)
            return false;

        int x = Math.Clamp((int)(rect.Width * normX), 4, rect.Width - 4);
        int y = Math.Clamp((int)(rect.Height * normY), 4, rect.Height - 4);
        IntPtr lParam = (IntPtr)((y << 16) | (x & 0xFFFF));

        PostMessage(TargetWindowHandle, WmMouseMove, IntPtr.Zero, lParam);
        PostMessage(TargetWindowHandle, WmLButtonDown, (IntPtr)1, lParam);
        if (holdMs > 0) Thread.Sleep(holdMs);
        PostMessage(TargetWindowHandle, WmLButtonUp, IntPtr.Zero, lParam);
        return true;
    }

    public static bool TryParseVirtualKey(string keyName, out ushort vk)
    {
        string k = keyName.Trim().ToUpperInvariant();
        vk = k switch
        {
            "F1" => 0x70, "F2" => 0x71, "F3" => 0x72, "F4" => 0x73,
            "F5" => 0x74, "F6" => 0x75, "F7" => 0x76, "F8" => 0x77,
            "F9" => 0x78, "F10" => 0x79, "F11" => 0x7A, "F12" => 0x7B,
            "TAB" => 0x09,
            "SPACE" => 0x20,
            "ENTER" => 0x0D,
            "ESC" or "ESCAPE" => 0x1B,
            "INSERT" => 0x2D,
            _ => 0
        };

        if (vk != 0) return true;

        if (k.Length == 1)
        {
            char c = k[0];
            if (c is >= '0' and <= '9' or >= 'A' and <= 'Z')
            {
                vk = (ushort)c;
                return true;
            }
        }

        return false;
    }

    public static readonly string[] CommonKeys =
    {
        "F1", "F2", "F3", "F4", "F5", "F6", "F7", "F8", "F9", "F10", "F11", "F12",
        "1", "2", "3", "4", "5", "6", "7", "8", "9", "0",
        "Alt+1", "Alt+2", "Alt+3", "Alt+4", "Alt+5", "Alt+6", "Alt+7", "Alt+8", "Alt+9", "Alt+0",
        "Alt+F1", "Alt+F2", "Alt+F3", "Alt+F4", "Alt+F5", "Alt+F6", "Alt+F7", "Alt+F8", "Alt+F9", "Alt+F10", "Alt+F11", "Alt+F12",
        "Tab", "Space", "Z", "X", "C", "V", "Q", "E", "R", "Insert"
    };
}
