#include "EsoDisk.h"
#include <ntstrsafe.h>

static DRIVER_UNLOAD EsoUnload;
static DRIVER_DISPATCH EsoPassThrough;
static DRIVER_DISPATCH EsoDispatchCreateClose;
static DRIVER_DISPATCH EsoDispatchReadWrite;
static DRIVER_DISPATCH EsoDispatchDeviceControl;

static NTSTATUS
EsoPassThrough(
    _In_ PDEVICE_OBJECT DeviceObject,
    _In_ PIRP Irp
    )
{
    PIO_STACK_LOCATION stack;
    PDEVICE_OBJECT deviceObject;
    PESO_FILTER_EXTENSION filterExtension;

    UNREFERENCED_PARAMETER(DeviceObject);

    stack = IoGetCurrentIrpStackLocation(Irp);
    deviceObject = stack->DeviceObject;
    filterExtension = (PESO_FILTER_EXTENSION)deviceObject->DeviceExtension;

    if (filterExtension->Magic != ESO_FILTER_MAGIC) {
        Irp->IoStatus.Status = STATUS_INVALID_DEVICE_REQUEST;
        Irp->IoStatus.Information = 0;
        IoCompleteRequest(Irp, IO_NO_INCREMENT);
        return STATUS_INVALID_DEVICE_REQUEST;
    }

    if (stack->MajorFunction == IRP_MJ_POWER) {
        PoStartNextPowerIrp(Irp);
        IoSkipCurrentIrpStackLocation(Irp);
        return PoCallDriver(filterExtension->LowerDevice, Irp);
    }

    IoSkipCurrentIrpStackLocation(Irp);
    return IoCallDriver(filterExtension->LowerDevice, Irp);
}

static NTSTATUS
EsoDispatchCreateClose(
    _In_ PDEVICE_OBJECT DeviceObject,
    _In_ PIRP Irp
    )
{
    PESO_DEVICE_EXTENSION controlExtension;

    UNREFERENCED_PARAMETER(DeviceObject);
    controlExtension = (PESO_DEVICE_EXTENSION)IoGetCurrentIrpStackLocation(Irp)->DeviceObject->DeviceExtension;

    if (controlExtension->Magic == ESO_DEVICE_MAGIC) {
        Irp->IoStatus.Status = STATUS_SUCCESS;
        Irp->IoStatus.Information = 0;
        IoCompleteRequest(Irp, IO_NO_INCREMENT);
        return STATUS_SUCCESS;
    }

    return EsoPassThrough(IoGetCurrentIrpStackLocation(Irp)->DeviceObject, Irp);
}

static NTSTATUS
EsoDispatchReadWrite(
    _In_ PDEVICE_OBJECT DeviceObject,
    _In_ PIRP Irp
    )
{
    PIO_STACK_LOCATION stack;
    PESO_FILTER_EXTENSION filterExtension;
    PESO_DEVICE_EXTENSION controlExtension;
    ULONG length;

    UNREFERENCED_PARAMETER(DeviceObject);

    stack = IoGetCurrentIrpStackLocation(Irp);
    filterExtension = (PESO_FILTER_EXTENSION)stack->DeviceObject->DeviceExtension;

    if (filterExtension->Magic != ESO_FILTER_MAGIC) {
        Irp->IoStatus.Status = STATUS_INVALID_DEVICE_REQUEST;
        Irp->IoStatus.Information = 0;
        IoCompleteRequest(Irp, IO_NO_INCREMENT);
        return STATUS_INVALID_DEVICE_REQUEST;
    }

    controlExtension = filterExtension->ControlExtension;
    if (controlExtension == NULL || controlExtension->Magic != ESO_DEVICE_MAGIC) {
        Irp->IoStatus.Status = STATUS_DEVICE_NOT_READY;
        Irp->IoStatus.Information = 0;
        IoCompleteRequest(Irp, IO_NO_INCREMENT);
        return STATUS_DEVICE_NOT_READY;
    }

    if (stack->MajorFunction == IRP_MJ_WRITE &&
        (filterExtension->Flags & ESO_ATTACH_FLAG_READ_ONLY) != 0) {
        Irp->IoStatus.Status = STATUS_ACCESS_DENIED;
        Irp->IoStatus.Information = 0;
        IoCompleteRequest(Irp, IO_NO_INCREMENT);
        return STATUS_ACCESS_DENIED;
    }

    if (stack->MajorFunction == IRP_MJ_READ) {
        length = stack->Parameters.Read.Length;
        InterlockedIncrement64(&controlExtension->ReadCount);
        InterlockedAdd64((PLONGLONG)&controlExtension->BytesRead, (LONGLONG)length);
    } else {
        length = stack->Parameters.Write.Length;
        InterlockedIncrement64(&controlExtension->WriteCount);
        InterlockedAdd64((PLONGLONG)&controlExtension->BytesWritten, (LONGLONG)length);
    }

    //
    // Skeleton stage: pass the IRP through unchanged.  The XTS transform
    // belongs here once the key/DEK plumbing lands.  Keeping the pass-through
    // path correct first is what makes the filter safe to load on a test box.
    //
    IoSkipCurrentIrpStackLocation(Irp);
    return IoCallDriver(filterExtension->LowerDevice, Irp);
}

static VOID
EsoFillStatus(
    _In_ PESO_DEVICE_EXTENSION ControlExtension,
    _Out_ PESO_STATUS Status
    )
{
    RtlZeroMemory(Status, sizeof(ESO_STATUS));
    Status->Magic = ESO_DEVICE_MAGIC;
    Status->Attached = ControlExtension->Attached ? 1u : 0u;
    Status->ReadCount = ControlExtension->ReadCount;
    Status->WriteCount = ControlExtension->WriteCount;
    Status->BytesRead = ControlExtension->BytesRead;
    Status->BytesWritten = ControlExtension->BytesWritten;
    Status->LastStatus = ControlExtension->LastStatus;
    RtlStringCchCopyW(Status->DevicePath, ESO_MAX_DEVICE_PATH, ControlExtension->TargetPath);
}

static NTSTATUS
EsoDetachFromDevice(
    _In_ PESO_DEVICE_EXTENSION ControlExtension
    )
{
    PESO_FILTER_EXTENSION filterExtension;

    if (!ControlExtension->Attached || ControlExtension->Filter == NULL) {
        return STATUS_INVALID_DEVICE_STATE;
    }

    filterExtension = ControlExtension->Filter;
    ControlExtension->Filter = NULL;
    ControlExtension->Attached = FALSE;
    ControlExtension->Flags = 0;
    ControlExtension->TargetPath[0] = UNICODE_NULL;

    if (filterExtension->LowerDevice != NULL) {
        IoDetachDevice(filterExtension->LowerDevice);
    }
    if (filterExtension->FilterDevice != NULL) {
        IoDeleteDevice(filterExtension->FilterDevice);
    }
    if (filterExtension->TargetFileObject != NULL) {
        ObDereferenceObject(filterExtension->TargetFileObject);
    }

    return STATUS_SUCCESS;
}

static NTSTATUS
EsoAttachToDevice(
    _In_ PESO_DEVICE_EXTENSION ControlExtension,
    _In_z_ const WCHAR *DevicePath,
    _In_ ULONG Flags
    )
{
    NTSTATUS status;
    UNICODE_STRING targetName;
    PFILE_OBJECT targetFileObject = NULL;
    PDEVICE_OBJECT targetDevice = NULL;
    PDEVICE_OBJECT filterDevice = NULL;
    PDEVICE_OBJECT lowerDevice = NULL;
    PESO_FILTER_EXTENSION filterExtension = NULL;

    if (DevicePath == NULL || DevicePath[0] == UNICODE_NULL) {
        return STATUS_INVALID_PARAMETER;
    }

    if (ControlExtension->Attached) {
        status = EsoDetachFromDevice(ControlExtension);
        if (!NT_SUCCESS(status)) {
            return status;
        }
    }

    RtlInitUnicodeString(&targetName, DevicePath);
    status = IoGetDeviceObjectPointer(
                &targetName,
                FILE_READ_DATA | FILE_WRITE_DATA,
                &targetFileObject,
                &targetDevice);
    if (!NT_SUCCESS(status)) {
        return status;
    }

    status = IoCreateDevice(
                ControlExtension->DriverObject,
                sizeof(ESO_FILTER_EXTENSION),
                NULL,
                FILE_DEVICE_DISK,
                FILE_DEVICE_SECURE_OPEN,
                FALSE,
                &filterDevice);
    if (!NT_SUCCESS(status)) {
        ObDereferenceObject(targetFileObject);
        return status;
    }

    filterExtension = (PESO_FILTER_EXTENSION)filterDevice->DeviceExtension;
    RtlZeroMemory(filterExtension, sizeof(ESO_FILTER_EXTENSION));
    filterExtension->Magic = ESO_FILTER_MAGIC;
    filterExtension->FilterDevice = filterDevice;
    filterExtension->TargetDevice = targetDevice;
    filterExtension->TargetFileObject = targetFileObject;
    filterExtension->ControlExtension = ControlExtension;
    filterExtension->Flags = Flags;

    RtlStringCchCopyW(filterExtension->TargetPath, ESO_MAX_DEVICE_PATH, DevicePath);

    filterDevice->StackSize = targetDevice->StackSize + 1;
    filterDevice->AlignmentRequirement = targetDevice->AlignmentRequirement;
    filterDevice->SectorSize = targetDevice->SectorSize;
    filterDevice->Characteristics = targetDevice->Characteristics;
    filterDevice->Flags = targetDevice->Flags & (DO_BUFFERED_IO | DO_DIRECT_IO | DO_EXCLUSIVE);

    lowerDevice = IoAttachDeviceToDeviceStack(filterDevice, targetDevice);
    if (lowerDevice == NULL) {
        IoDeleteDevice(filterDevice);
        ObDereferenceObject(targetFileObject);
        return STATUS_NO_SUCH_DEVICE;
    }

    filterExtension->LowerDevice = lowerDevice;
    filterDevice->Flags &= ~DO_DEVICE_INITIALIZING;

    ControlExtension->Filter = filterExtension;
    ControlExtension->Attached = TRUE;
    ControlExtension->Flags = Flags;
    RtlStringCchCopyW(ControlExtension->TargetPath, ESO_MAX_DEVICE_PATH, DevicePath);
    ControlExtension->LastStatus = STATUS_SUCCESS;

    return STATUS_SUCCESS;
}

static PDEVICE_OBJECT g_EsoControlDevice = NULL;

static NTSTATUS
EsoDispatchDeviceControl(
    _In_ PDEVICE_OBJECT DeviceObject,
    _In_ PIRP Irp
    )
{
    PIO_STACK_LOCATION stack;
    PESO_DEVICE_EXTENSION controlExtension;
    NTSTATUS status = STATUS_INVALID_DEVICE_REQUEST;
    ULONG inputLength;
    ULONG outputLength;
    PVOID buffer;

    stack = IoGetCurrentIrpStackLocation(Irp);
    if (DeviceObject != g_EsoControlDevice) {
        return EsoPassThrough(DeviceObject, Irp);
    }
    controlExtension = (PESO_DEVICE_EXTENSION)DeviceObject->DeviceExtension;

    inputLength = stack->Parameters.DeviceIoControl.InputBufferLength;
    outputLength = stack->Parameters.DeviceIoControl.OutputBufferLength;
    buffer = Irp->AssociatedIrp.SystemBuffer;

    switch (stack->Parameters.DeviceIoControl.IoControlCode) {
    case IOCTL_ESO_ATTACH: {
        ESO_ATTACH_REQUEST request;

        if (buffer == NULL || inputLength < sizeof(ESO_ATTACH_REQUEST)) {
            status = STATUS_INVALID_PARAMETER;
            break;
        }

        RtlZeroMemory(&request, sizeof(request));
        RtlCopyMemory(&request, buffer, sizeof(request));
        request.DevicePath[ESO_MAX_DEVICE_PATH - 1] = UNICODE_NULL;

        status = EsoAttachToDevice(controlExtension, request.DevicePath, request.Flags);
        controlExtension->LastStatus = status;
        if (NT_SUCCESS(status) && buffer != NULL && outputLength >= sizeof(ESO_STATUS)) {
            EsoFillStatus(controlExtension, (PESO_STATUS)buffer);
            Irp->IoStatus.Information = sizeof(ESO_STATUS);
            status = STATUS_SUCCESS;
        }
        break;
    }

    case IOCTL_ESO_DETACH:
        status = EsoDetachFromDevice(controlExtension);
        controlExtension->LastStatus = status;
        break;

    case IOCTL_ESO_QUERY:
        if (buffer == NULL || outputLength < sizeof(ESO_STATUS)) {
            status = STATUS_BUFFER_TOO_SMALL;
            Irp->IoStatus.Information = sizeof(ESO_STATUS);
            break;
        }
        EsoFillStatus(controlExtension, (PESO_STATUS)buffer);
        Irp->IoStatus.Information = sizeof(ESO_STATUS);
        status = STATUS_SUCCESS;
        break;

    default:
        status = STATUS_INVALID_DEVICE_REQUEST;
        break;
    }

    Irp->IoStatus.Status = status;
    IoCompleteRequest(Irp, IO_NO_INCREMENT);
    return status;
}

static VOID
EsoUnload(
    _In_ PDRIVER_OBJECT DriverObject
    )
{
    PESO_DEVICE_EXTENSION controlExtension;
    UNICODE_STRING symbolicName;

    controlExtension = (PESO_DEVICE_EXTENSION)DriverObject->DeviceObject->DeviceExtension;
    if (controlExtension != NULL && controlExtension->Magic == ESO_DEVICE_MAGIC) {
        if (controlExtension->Attached) {
            EsoDetachFromDevice(controlExtension);
        }

        RtlInitUnicodeString(&symbolicName, ESO_DISK_SYMBOLIC_NAME);
        IoDeleteSymbolicLink(&symbolicName);

        if (controlExtension->ControlDevice != NULL) {
            g_EsoControlDevice = NULL;
            IoDeleteDevice(controlExtension->ControlDevice);
        }
    }
}

NTSTATUS
DriverEntry(
    _In_ PDRIVER_OBJECT DriverObject,
    _In_ PUNICODE_STRING RegistryPath
    )
{
    NTSTATUS status;
    UNICODE_STRING deviceName;
    UNICODE_STRING symbolicName;
    PDEVICE_OBJECT controlDevice = NULL;
    PESO_DEVICE_EXTENSION controlExtension;
    ULONG index;

    UNREFERENCED_PARAMETER(RegistryPath);

    for (index = 0; index <= IRP_MJ_MAXIMUM_FUNCTION; index++) {
        DriverObject->MajorFunction[index] = EsoPassThrough;
    }
    DriverObject->MajorFunction[IRP_MJ_CREATE] = EsoDispatchCreateClose;
    DriverObject->MajorFunction[IRP_MJ_CLOSE] = EsoDispatchCreateClose;
    DriverObject->MajorFunction[IRP_MJ_READ] = EsoDispatchReadWrite;
    DriverObject->MajorFunction[IRP_MJ_WRITE] = EsoDispatchReadWrite;
    DriverObject->MajorFunction[IRP_MJ_DEVICE_CONTROL] = EsoDispatchDeviceControl;
    DriverObject->DriverUnload = EsoUnload;

    RtlInitUnicodeString(&deviceName, ESO_DISK_DEVICE_NAME);
    status = IoCreateDevice(
                DriverObject,
                sizeof(ESO_DEVICE_EXTENSION),
                &deviceName,
                FILE_DEVICE_DISK,
                FILE_DEVICE_SECURE_OPEN,
                FALSE,
                &controlDevice);
    if (!NT_SUCCESS(status)) {
        return status;
    }

    controlExtension = (PESO_DEVICE_EXTENSION)controlDevice->DeviceExtension;
    RtlZeroMemory(controlExtension, sizeof(ESO_DEVICE_EXTENSION));
    controlExtension->Magic = ESO_DEVICE_MAGIC;
    controlExtension->DriverObject = DriverObject;
    controlExtension->ControlDevice = controlDevice;
    controlExtension->LastStatus = STATUS_SUCCESS;
    g_EsoControlDevice = controlDevice;

    controlDevice->Flags |= DO_BUFFERED_IO;
    controlDevice->Flags &= ~DO_DEVICE_INITIALIZING;

    RtlInitUnicodeString(&symbolicName, ESO_DISK_SYMBOLIC_NAME);
    status = IoCreateSymbolicLink(&symbolicName, &deviceName);
    if (!NT_SUCCESS(status)) {
        IoDeleteDevice(controlDevice);
        return status;
    }

    return STATUS_SUCCESS;
}
