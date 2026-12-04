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

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKey(uint uCode, uint uMapType);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hWnd);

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

        if (!TryParseVirtualKey(keyName, out ushort vk))
            return false;

        uint scanCode = MapVirtualKey(vk, 0);
        IntPtr lParamDown = (IntPtr)(1 | (scanCode << 16));
        IntPtr lParamUp = (IntPtr)(1 | (scanCode << 16) | (1u << 30) | (1u << 31));

        PostMessage(TargetWindowHandle, WmKeyDown, (IntPtr)vk, lParamDown);
        if (holdMs > 0) Thread.Sleep(holdMs);
        PostMessage(TargetWindowHandle, WmKeyUp, (IntPtr)vk, lParamUp);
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
        "Tab", "Space", "Z", "X", "C", "V", "Q", "E", "R", "Insert"
    };
}
