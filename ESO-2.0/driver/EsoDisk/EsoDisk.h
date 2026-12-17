#pragma once

#include <ntddk.h>
#include <wdm.h>

#define ESO_DISK_POOL_TAG          'ksoE'
#define ESO_DEVICE_MAGIC           0x45534456u   // 'ESDV'
#define ESO_FILTER_MAGIC           0x4553464Cu   // 'ESFL'

#define ESO_DISK_DEVICE_NAME       L"\\Device\\EsoDiskCtl"
#define ESO_DISK_SYMBOLIC_NAME     L"\\DosDevices\\EsoDiskCtl"
#define ESO_DISK_USER_PATH         L"\\\\.\\EsoDiskCtl"

#define ESO_MAX_DEVICE_PATH        260

//
// IOCTL codes are shared with driver/EsoDisk/test-driver.ps1.
// FILE_DEVICE_DISK = 0x00000007, METHOD_BUFFERED = 0.
//
#define IOCTL_ESO_ATTACH \
    CTL_CODE(FILE_DEVICE_DISK, 0x800, METHOD_BUFFERED, FILE_READ_DATA | FILE_WRITE_DATA)
#define IOCTL_ESO_DETACH \
    CTL_CODE(FILE_DEVICE_DISK, 0x801, METHOD_BUFFERED, FILE_READ_DATA | FILE_WRITE_DATA)
#define IOCTL_ESO_QUERY \
    CTL_CODE(FILE_DEVICE_DISK, 0x802, METHOD_BUFFERED, FILE_READ_DATA)

#define ESO_ATTACH_FLAG_READ_ONLY  0x00000001u

typedef struct _ESO_ATTACH_REQUEST {
    WCHAR DevicePath[ESO_MAX_DEVICE_PATH];
    ULONG Flags;
} ESO_ATTACH_REQUEST, *PESO_ATTACH_REQUEST;

typedef struct _ESO_STATUS {
    ULONG Magic;
    ULONG Attached;
    LONGLONG ReadCount;
    LONGLONG WriteCount;
    ULONGLONG BytesRead;
    ULONGLONG BytesWritten;
    ULONG LastStatus;
    ULONG Reserved;
    WCHAR DevicePath[ESO_MAX_DEVICE_PATH];
} ESO_STATUS, *PESO_STATUS;

typedef struct _ESO_FILTER_EXTENSION {
    ULONG Magic;
    PDEVICE_OBJECT FilterDevice;
    PDEVICE_OBJECT LowerDevice;
    PDEVICE_OBJECT TargetDevice;
    PFILE_OBJECT TargetFileObject;
    struct _ESO_DEVICE_EXTENSION *ControlExtension;
    ULONG Flags;
    WCHAR TargetPath[ESO_MAX_DEVICE_PATH];
} ESO_FILTER_EXTENSION, *PESO_FILTER_EXTENSION;

typedef struct _ESO_DEVICE_EXTENSION {
    ULONG Magic;
    PDRIVER_OBJECT DriverObject;
    PDEVICE_OBJECT ControlDevice;
    BOOLEAN Attached;
    ULONG Flags;
    LONGLONG ReadCount;
    LONGLONG WriteCount;
    ULONGLONG BytesRead;
    ULONGLONG BytesWritten;
    ULONG LastStatus;
    WCHAR TargetPath[ESO_MAX_DEVICE_PATH];
    PESO_FILTER_EXTENSION Filter;
} ESO_DEVICE_EXTENSION, *PESO_DEVICE_EXTENSION;
