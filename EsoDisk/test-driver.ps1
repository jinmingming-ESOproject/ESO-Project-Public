param(
    [string]$AttachPath = '',
    [switch]$Detach,
    [switch]$ReadOnly
)

$ErrorActionPreference = 'Stop'

$source = @'
using System;
using System.Runtime.InteropServices;

public static class EsoDiskCtl
{
    public const uint GENERIC_READ = 0x80000000;
    public const uint GENERIC_WRITE = 0x40000000;
    public const uint FILE_SHARE_READ = 0x00000001;
    public const uint FILE_SHARE_WRITE = 0x00000002;
    public const uint OPEN_EXISTING = 3;
    public const uint FILE_ATTRIBUTE_NORMAL = 0x80;

    public const uint IOCTL_ESO_ATTACH = 0x0007E000;
    public const uint IOCTL_ESO_DETACH = 0x0007E004;
    public const uint IOCTL_ESO_QUERY  = 0x00076008;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct EsoStatus
    {
        public uint Magic;
        public uint Attached;
        public long ReadCount;
        public long WriteCount;
        public ulong BytesRead;
        public ulong BytesWritten;
        public uint LastStatus;
        public uint Reserved;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string DevicePath;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct EsoAttachRequest
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string DevicePath;
        public uint Flags;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern IntPtr CreateFile(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool DeviceIoControl(
        IntPtr hDevice,
        uint dwIoControlCode,
        byte[] lpInBuffer,
        uint nInBufferSize,
        byte[] lpOutBuffer,
        uint nOutBufferSize,
        out uint lpBytesReturned,
        IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool CloseHandle(IntPtr hObject);
}
'@

Add-Type -TypeDefinition $source

$handle = [EsoDiskCtl]::CreateFile(
    '\\.\EsoDiskCtl',
    [EsoDiskCtl]::GENERIC_READ -bor [EsoDiskCtl]::GENERIC_WRITE,
    [EsoDiskCtl]::FILE_SHARE_READ -bor [EsoDiskCtl]::FILE_SHARE_WRITE,
    [IntPtr]::Zero,
    [EsoDiskCtl]::OPEN_EXISTING,
    [EsoDiskCtl]::FILE_ATTRIBUTE_NORMAL,
    [IntPtr]::Zero)

if ($handle -eq [IntPtr]::Zero -or $handle -eq [IntPtr](-1)) {
    $err = [Runtime.InteropServices.Marshal]::GetLastWin32Error()
    throw "CreateFile(\\.\EsoDiskCtl) failed. Win32=$err. Is the driver started?"
}

try {
    $status = [EsoDiskCtl+EsoStatus]::new()
    $statusSize = [Runtime.InteropServices.Marshal]::SizeOf([type][EsoDiskCtl+EsoStatus])
    $out = New-Object byte[] $statusSize
    $bytes = 0
    $ok = [EsoDiskCtl]::DeviceIoControl($handle, [EsoDiskCtl]::IOCTL_ESO_QUERY, $null, 0, $out, [uint32]$out.Length, [ref]$bytes, [IntPtr]::Zero)
    if (-not $ok) {
        $err = [Runtime.InteropServices.Marshal]::GetLastWin32Error()
        throw "IOCTL_ESO_QUERY failed. Win32=$err"
    }

    $outGch = [Runtime.InteropServices.GCHandle]::Alloc($out, [Runtime.InteropServices.GCHandleType]::Pinned)
    try {
        $status = [Runtime.InteropServices.Marshal]::PtrToStructure($outGch.AddrOfPinnedObject(), [type][EsoDiskCtl+EsoStatus])
    } finally {
        $outGch.Free()
    }
    [pscustomobject]@{
        Magic        = ('0x{0:X8}' -f $status.Magic)
        Attached     = [bool]$status.Attached
        ReadCount    = $status.ReadCount
        WriteCount   = $status.WriteCount
        BytesRead    = $status.BytesRead
        BytesWritten = $status.BytesWritten
        LastStatus   = ('0x{0:X8}' -f $status.LastStatus)
        DevicePath   = $status.DevicePath
    } | Format-List

    if (-not [string]::IsNullOrWhiteSpace($AttachPath)) {
        $request = [EsoDiskCtl+EsoAttachRequest]::new()
        $request.DevicePath = $AttachPath
        $request.Flags = if ($ReadOnly) { 1 } else { 0 }

        $inSize = [Runtime.InteropServices.Marshal]::SizeOf([type][EsoDiskCtl+EsoAttachRequest])
        $in = New-Object byte[] $inSize
        $gch = [Runtime.InteropServices.GCHandle]::Alloc($in, [Runtime.InteropServices.GCHandleType]::Pinned)
        try {
            [Runtime.InteropServices.Marshal]::StructureToPtr($request, $gch.AddrOfPinnedObject(), $false)
            $out2 = New-Object byte[] $statusSize
            $bytes2 = 0
            $ok2 = [EsoDiskCtl]::DeviceIoControl($handle, [EsoDiskCtl]::IOCTL_ESO_ATTACH, $in, [uint32]$in.Length, $out2, [uint32]$out2.Length, [ref]$bytes2, [IntPtr]::Zero)
            if (-not $ok2) {
                $err2 = [Runtime.InteropServices.Marshal]::GetLastWin32Error()
                throw "IOCTL_ESO_ATTACH('$AttachPath') failed. Win32=$err2"
            }
            $out2Gch = [Runtime.InteropServices.GCHandle]::Alloc($out2, [Runtime.InteropServices.GCHandleType]::Pinned)
            try {
                $status2 = [Runtime.InteropServices.Marshal]::PtrToStructure($out2Gch.AddrOfPinnedObject(), [type][EsoDiskCtl+EsoStatus])
            } finally {
                $out2Gch.Free()
            }
            [pscustomobject]@{
                Attached   = [bool]$status2.Attached
                DevicePath = $status2.DevicePath
                LastStatus = ('0x{0:X8}' -f $status2.LastStatus)
            } | Format-List
        } finally {
            $gch.Free()
        }
    }

    if ($Detach) {
        $bytes3 = 0
        $ok3 = [EsoDiskCtl]::DeviceIoControl($handle, [EsoDiskCtl]::IOCTL_ESO_DETACH, $null, 0, $null, 0, [ref]$bytes3, [IntPtr]::Zero)
        if (-not $ok3) {
            $err3 = [Runtime.InteropServices.Marshal]::GetLastWin32Error()
            throw "IOCTL_ESO_DETACH failed. Win32=$err3"
        }
        'Detached.'
    }
} finally {
    [EsoDiskCtl]::CloseHandle($handle) | Out-Null
}
