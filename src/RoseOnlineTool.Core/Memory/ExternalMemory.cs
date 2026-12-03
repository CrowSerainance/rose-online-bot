using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace RoseOnlineTool.Core.Memory;

public sealed class ExternalMemory : IDisposable
{
    private const uint ProcessAllAccess = 0x001F0FFF;
    private const uint PageExecuteReadWrite = 0x40;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadProcessMemory(
        IntPtr hProcess,
        IntPtr lpBaseAddress,
        [Out] byte[] lpBuffer,
        int dwSize,
        out IntPtr lpNumberOfBytesRead);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool WriteProcessMemory(
        IntPtr hProcess,
        IntPtr lpBaseAddress,
        byte[] lpBuffer,
        int nSize,
        out IntPtr lpNumberOfBytesWritten);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool VirtualProtectEx(
        IntPtr hProcess,
        IntPtr lpAddress,
        UIntPtr dwSize,
        uint flNewProtect,
        out uint lpflOldProtect);

    public IntPtr Handle { get; private set; }
    public int ProcessId { get; }
    public IntPtr MainModuleBase { get; }
    public int MainModuleSize { get; }
    public bool IsValid => Handle != IntPtr.Zero;

    public ExternalMemory(Process process)
    {
        ProcessId = process.Id;
        var mod = process.MainModule ?? throw new InvalidOperationException("Process main module is unavailable.");
        MainModuleBase = mod.BaseAddress;
        MainModuleSize = mod.ModuleMemorySize;
        Handle = OpenProcess(ProcessAllAccess, false, process.Id);
        if (Handle == IntPtr.Zero)
            throw new InvalidOperationException($"Failed to open process {process.Id} (Win32 error {Marshal.GetLastWin32Error()}). Try running as Administrator.");
    }

    public byte[] ReadBytes(IntPtr address, int count)
    {
        if (Handle == IntPtr.Zero || address == IntPtr.Zero || count <= 0)
            return Array.Empty<byte>();

        var buffer = new byte[count];
        if (!ReadProcessMemory(Handle, address, buffer, count, out var read) || read.ToInt64() <= 0)
            return Array.Empty<byte>();

        if (read.ToInt32() < count)
            Array.Resize(ref buffer, read.ToInt32());

        return buffer;
    }

    public T Read<T>(IntPtr address) where T : unmanaged
    {
        int size = Unsafe.SizeOf<T>();
        var bytes = ReadBytes(address, size);
        if (bytes.Length < size)
            return default;

        return MemoryMarshal.Read<T>(bytes);
    }

    public string ReadAnsiString(IntPtr address, int maxLength = 64)
    {
        var bytes = ReadBytes(address, maxLength);
        if (bytes.Length == 0) return string.Empty;
        int nullIdx = Array.IndexOf(bytes, (byte)0);
        int len = nullIdx >= 0 ? nullIdx : bytes.Length;
        return Encoding.ASCII.GetString(bytes, 0, len);
    }

    public bool Write<T>(IntPtr address, T value) where T : unmanaged
    {
        int size = Unsafe.SizeOf<T>();
        var buffer = new byte[size];
        MemoryMarshal.Write(buffer, in value);
        return WriteBytes(address, buffer);
    }

    public bool WriteBytes(IntPtr address, byte[] data, bool changeProtection = false)
    {
        if (Handle == IntPtr.Zero || address == IntPtr.Zero || data.Length == 0)
            return false;

        uint oldProtect = 0;
        if (changeProtection)
            VirtualProtectEx(Handle, address, (UIntPtr)data.Length, PageExecuteReadWrite, out oldProtect);

        bool ok = WriteProcessMemory(Handle, address, data, data.Length, out _);

        if (changeProtection)
            VirtualProtectEx(Handle, address, (UIntPtr)data.Length, oldProtect, out _);

        return ok;
    }

    public IntPtr FollowPointerChain(IntPtr baseAddress, params int[] offsets)
    {
        IntPtr current = baseAddress;
        foreach (int offset in offsets)
        {
            current = Read<IntPtr>(current);
            if (current == IntPtr.Zero) return IntPtr.Zero;
            current += offset;
        }
        return current;
    }

    /// <summary>
    /// Computes the 64-bit FNV-1a hash used by MSVC std::unordered_map in Rose Online's inventory table.
    /// Extrapolated from RoseOnlineBot's Player.GetInventory().
    /// </summary>
    public static ulong ComputeFnv1a64(ulong key)
    {
        const ulong offsetBasis = 0xCBF29CE484222325UL;
        const ulong prime = 0x100000001B3UL;

        ulong hash = offsetBasis;
        Span<byte> bytes = stackalloc byte[8];
        BitConverter.TryWriteBytes(bytes, key);
        for (int i = 0; i < 8; i++)
        {
            hash ^= bytes[i];
            hash *= prime;
        }
        return hash;
    }

    public void Dispose()
    {
        if (Handle != IntPtr.Zero)
        {
            CloseHandle(Handle);
            Handle = IntPtr.Zero;
        }
    }
}
