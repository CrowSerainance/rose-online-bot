using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace RoseOnlineTool.Core.Memory;

/// <summary>
/// Clean x64 LoadLibraryW DLL injector consolidated from RoseOnlineBot & WineBotRose,
/// with no hardcoded developer paths.
/// </summary>
public static class DllInjector
{
    private const uint ProcessCreateThread = 0x0002;
    private const uint ProcessQueryInformation = 0x0400;
    private const uint ProcessVmOperation = 0x0008;
    private const uint ProcessVmWrite = 0x0020;
    private const uint ProcessVmRead = 0x0010;
    private const uint MemCommit = 0x1000;
    private const uint MemReserve = 0x2000;
    private const uint MemRelease = 0x8000;
    private const uint PageReadWrite = 0x04;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr GetModuleHandle(string lpModuleName);

    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
    private static extern IntPtr GetProcAddress(IntPtr hModule, string procName);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr VirtualAllocEx(IntPtr hProcess, IntPtr lpAddress, UIntPtr dwSize, uint flAllocationType, uint flProtect);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool VirtualFreeEx(IntPtr hProcess, IntPtr lpAddress, UIntPtr dwSize, uint dwFreeType);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool WriteProcessMemory(IntPtr hProcess, IntPtr lpBaseAddress, byte[] lpBuffer, int nSize, out IntPtr lpNumberOfBytesWritten);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateRemoteThread(IntPtr hProcess, IntPtr lpThreadAttributes, UIntPtr dwStackSize, IntPtr lpStartAddress, IntPtr lpParameter, uint dwCreationFlags, IntPtr lpThreadId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    public static bool InjectDll(Process targetProcess, string dllPath, out string message)
    {
        if (!File.Exists(dllPath))
        {
            message = $"DLL not found: {dllPath}";
            return false;
        }

        string fullPath = Path.GetFullPath(dllPath);
        uint access = ProcessCreateThread | ProcessQueryInformation | ProcessVmOperation | ProcessVmWrite | ProcessVmRead;
        IntPtr hProc = OpenProcess(access, false, targetProcess.Id);
        if (hProc == IntPtr.Zero)
        {
            message = $"OpenProcess failed (Win32 {Marshal.GetLastWin32Error()}).";
            return false;
        }

        IntPtr remoteMem = IntPtr.Zero;
        IntPtr hThread = IntPtr.Zero;
        try
        {
            IntPtr hKernel32 = GetModuleHandle("kernel32.dll");
            IntPtr loadLibraryW = GetProcAddress(hKernel32, "LoadLibraryW");
            if (loadLibraryW == IntPtr.Zero)
            {
                message = "Could not resolve LoadLibraryW.";
                return false;
            }

            byte[] pathBytes = Encoding.Unicode.GetBytes(fullPath + "\0");
            remoteMem = VirtualAllocEx(hProc, IntPtr.Zero, (UIntPtr)pathBytes.Length, MemCommit | MemReserve, PageReadWrite);
            if (remoteMem == IntPtr.Zero)
            {
                message = $"VirtualAllocEx failed (Win32 {Marshal.GetLastWin32Error()}).";
                return false;
            }

            if (!WriteProcessMemory(hProc, remoteMem, pathBytes, pathBytes.Length, out _))
            {
                message = $"WriteProcessMemory failed (Win32 {Marshal.GetLastWin32Error()}).";
                return false;
            }

            hThread = CreateRemoteThread(hProc, IntPtr.Zero, UIntPtr.Zero, loadLibraryW, remoteMem, 0, IntPtr.Zero);
            if (hThread == IntPtr.Zero)
            {
                message = $"CreateRemoteThread failed (Win32 {Marshal.GetLastWin32Error()}).";
                return false;
            }

            WaitForSingleObject(hThread, 5000);
            message = $"Injected {Path.GetFileName(fullPath)} into PID {targetProcess.Id}.";
            return true;
        }
        finally
        {
            if (hThread != IntPtr.Zero) CloseHandle(hThread);
            if (remoteMem != IntPtr.Zero) VirtualFreeEx(hProc, remoteMem, UIntPtr.Zero, MemRelease);
            CloseHandle(hProc);
        }
    }
}
