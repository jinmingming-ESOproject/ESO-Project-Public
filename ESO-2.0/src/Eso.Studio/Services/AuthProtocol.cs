using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace Eso.Studio.Services;

public enum AuthDecision : uint
{
    Deny = 0,
    ReadOnly = 1,
    ReadWrite = 2,
}

public sealed class AuthRequest
{
    public required string DevicePath { get; init; }
    public required uint Id { get; init; }
    public required uint ProcessId { get; init; }
    public required uint Access { get; init; }
    public required uint Level { get; init; }
    public required uint Flags { get; init; }
    public required uint PendingCount { get; init; }
    public required string ImageName { get; init; }

    public bool IsWrite => Access == 2;
    public string AccessText => IsWrite ? "写入" : "读取";
    public string DeviceLabel => DevicePath.Replace(@"\\.\", "");
}

public sealed class ProtectionInfo
{
    public uint Magic { get; init; }
    public uint Version { get; init; }
    public uint Level { get; init; }
    public uint WhitelistCount { get; init; }
    public ulong DeniedReads { get; init; }
    public ulong DeniedWrites { get; init; }
}

internal static class AuthProtocol
{
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint OpenExisting = 3;
    private const uint FileAttributeNormal = 0x80;
    private const uint IoctlProtectionGet = 0x00226410;
    private const uint IoctlProtectionSet = 0x0022E414;
    private const uint IoctlPolicyAdd = 0x0022E418;
    private const uint IoctlPolicyClear = 0x0022A41C;
    private const uint IoctlAuthQuery = 0x00226420;
    private const uint IoctlAuthRespond = 0x0022E424;
    private const int ProtectionQuerySize = 40;
    private const int PolicyEntrySize = 528;
    private const int AuthInfoSize = 552;
    private const int AuthResponseSize = 16;
    private const uint PolicyFlagReadOnly = 1;

    public static readonly string[] DevicePaths =
    {
        @"\\.\EsoXtsDisk",
        @"\\.\EsoXtsDisk0",
        @"\\.\EsoXtsDisk1",
        @"\\.\EsoXtsDisk2",
        @"\\.\EsoXtsDisk3",
        @"\\.\EsoXtsDisk4",
        @"\\.\EsoXtsDisk5",
        @"\\.\EsoXtsDisk6",
        @"\\.\EsoXtsDisk7",
    };

    public static AuthRequest? Query(string devicePath, out string? error)
    {
        error = null;
        IntPtr handle = Open(devicePath, out error);
        if (handle == IntPtr.Zero)
            return null;

        try
        {
            byte[] output = new byte[AuthInfoSize];
            uint bytes = 0;
            if (!DeviceIoControl(
                    handle,
                    IoctlAuthQuery,
                    null,
                    0,
                    output,
                    (uint)output.Length,
                    out bytes,
                    IntPtr.Zero))
            {
                int code = Marshal.GetLastWin32Error();
                if (code != 259) // ERROR_NO_MORE_ITEMS: queue empty.
                    error = $"{devicePath}: {new Win32Exception(code).Message} (Win32 {code})";
                return null;
            }

            if (bytes < AuthInfoSize)
            {
                error = $"{devicePath}: auth query returned {bytes} bytes, expected {AuthInfoSize}.";
                return null;
            }

            return new AuthRequest
            {
                DevicePath = devicePath,
                Id = BinaryPrimitives.ReadUInt32LittleEndian(output.AsSpan(8, 4)),
                ProcessId = BinaryPrimitives.ReadUInt32LittleEndian(output.AsSpan(12, 4)),
                Access = BinaryPrimitives.ReadUInt32LittleEndian(output.AsSpan(16, 4)),
                Level = BinaryPrimitives.ReadUInt32LittleEndian(output.AsSpan(20, 4)),
                Flags = BinaryPrimitives.ReadUInt32LittleEndian(output.AsSpan(24, 4)),
                PendingCount = BinaryPrimitives.ReadUInt32LittleEndian(output.AsSpan(28, 4)),
                ImageName = Encoding.Unicode.GetString(output, 32, 520).TrimEnd('\0'),
            };
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    public static bool Respond(string devicePath, uint id, AuthDecision decision, bool remember, out string? error)
    {
        error = null;
        IntPtr handle = Open(devicePath, out error);
        if (handle == IntPtr.Zero)
            return false;

        try
        {
            byte[] request = new byte[AuthResponseSize];
            BinaryPrimitives.WriteUInt32LittleEndian(request.AsSpan(0, 4), id);
            BinaryPrimitives.WriteUInt32LittleEndian(request.AsSpan(4, 4), (uint)decision);
            BinaryPrimitives.WriteUInt32LittleEndian(request.AsSpan(8, 4), remember ? 1U : 0U);

            uint bytes = 0;
            if (!DeviceIoControl(
                    handle,
                    IoctlAuthRespond,
                    request,
                    (uint)request.Length,
                    null,
                    0,
                    out bytes,
                    IntPtr.Zero))
            {
                int code = Marshal.GetLastWin32Error();
                error = $"{devicePath}: {new Win32Exception(code).Message} (Win32 {code})";
                return false;
            }

            return true;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    public static ProtectionInfo? GetProtection(string devicePath, out string? error)
    {
        error = null;
        IntPtr handle = Open(devicePath, out error);
        if (handle == IntPtr.Zero)
            return null;

        try
        {
            byte[] output = new byte[ProtectionQuerySize];
            uint bytes = 0;
            if (!DeviceIoControl(
                    handle,
                    IoctlProtectionGet,
                    null,
                    0,
                    output,
                    (uint)output.Length,
                    out bytes,
                    IntPtr.Zero))
            {
                int code = Marshal.GetLastWin32Error();
                error = $"{devicePath}: {new Win32Exception(code).Message} (Win32 {code})";
                return null;
            }

            if (bytes < ProtectionQuerySize)
            {
                error = $"{devicePath}: protection query returned {bytes} bytes.";
                return null;
            }

            return new ProtectionInfo
            {
                Magic = BinaryPrimitives.ReadUInt32LittleEndian(output.AsSpan(0, 4)),
                Version = BinaryPrimitives.ReadUInt32LittleEndian(output.AsSpan(4, 4)),
                Level = BinaryPrimitives.ReadUInt32LittleEndian(output.AsSpan(8, 4)),
                WhitelistCount = BinaryPrimitives.ReadUInt32LittleEndian(output.AsSpan(12, 4)),
                DeniedReads = BinaryPrimitives.ReadUInt64LittleEndian(output.AsSpan(16, 8)),
                DeniedWrites = BinaryPrimitives.ReadUInt64LittleEndian(output.AsSpan(24, 8)),
            };
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    public static bool SetProtection(string devicePath, uint level, out string? error)
    {
        error = null;
        if (level < 1 || level > 4)
        {
            error = "保护等级必须是 1–4。";
            return false;
        }

        IntPtr handle = Open(devicePath, out error);
        if (handle == IntPtr.Zero)
            return false;

        try
        {
            byte[] request = new byte[8];
            BinaryPrimitives.WriteUInt32LittleEndian(request.AsSpan(0, 4), level);
            uint bytes = 0;
            if (!DeviceIoControl(
                    handle,
                    IoctlProtectionSet,
                    request,
                    (uint)request.Length,
                    null,
                    0,
                    out bytes,
                    IntPtr.Zero))
            {
                int code = Marshal.GetLastWin32Error();
                error = $"{devicePath}: {new Win32Exception(code).Message} (Win32 {code})";
                return false;
            }

            return true;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    public static bool AddPolicy(string devicePath, string imageName, bool readOnly, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(imageName))
        {
            error = "映像名为空。";
            return false;
        }

        IntPtr handle = Open(devicePath, out error);
        if (handle == IntPtr.Zero)
            return false;

        try
        {
            byte[] request = new byte[PolicyEntrySize];
            byte[] imageBytes = Encoding.Unicode.GetBytes(imageName);
            if (imageBytes.Length > 518)
            {
                error = "映像名超出驱动 ABI 限制。";
                return false;
            }
            imageBytes.CopyTo(request, 0);
            BinaryPrimitives.WriteUInt32LittleEndian(
                request.AsSpan(520, 4),
                readOnly ? PolicyFlagReadOnly : 0U);

            uint bytes = 0;
            if (!DeviceIoControl(
                    handle,
                    IoctlPolicyAdd,
                    request,
                    (uint)request.Length,
                    null,
                    0,
                    out bytes,
                    IntPtr.Zero))
            {
                int code = Marshal.GetLastWin32Error();
                error = $"{devicePath}: {new Win32Exception(code).Message} (Win32 {code})";
                return false;
            }

            return true;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    public static bool ClearPolicy(string devicePath, out string? error)
    {
        error = null;
        IntPtr handle = Open(devicePath, out error);
        if (handle == IntPtr.Zero)
            return false;

        try
        {
            uint bytes = 0;
            if (!DeviceIoControl(
                    handle,
                    IoctlPolicyClear,
                    null,
                    0,
                    null,
                    0,
                    out bytes,
                    IntPtr.Zero))
            {
                int code = Marshal.GetLastWin32Error();
                error = $"{devicePath}: {new Win32Exception(code).Message} (Win32 {code})";
                return false;
            }

            return true;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    private static IntPtr Open(string path, out string? error)
    {
        error = null;
        IntPtr handle = CreateFileW(
            path,
            GenericRead | GenericWrite,
            0,
            IntPtr.Zero,
            OpenExisting,
            FileAttributeNormal,
            IntPtr.Zero);
        if (handle == new IntPtr(-1))
        {
            int code = Marshal.GetLastWin32Error();
            // Device absent / disabled is normal while no disk is attached.
            if (code != 2 && code != 5 && code != 1168)
                error = $"{path}: {new Win32Exception(code).Message} (Win32 {code})";
            return IntPtr.Zero;
        }
        return handle;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFileW(
        string fileName,
        uint desiredAccess,
        uint shareMode,
        IntPtr securityAttributes,
        uint creationDisposition,
        uint flagsAndAttributes,
        IntPtr templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(
        IntPtr device,
        uint controlCode,
        byte[]? inputBuffer,
        uint inputBufferSize,
        byte[]? outputBuffer,
        uint outputBufferSize,
        out uint bytesReturned,
        IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
}
