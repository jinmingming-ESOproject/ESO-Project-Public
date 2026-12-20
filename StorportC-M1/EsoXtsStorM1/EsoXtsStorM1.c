/*
 * EsoXtsStorM1 - Storport virtual miniport proof of concept.
 *
 * M1 scope (as built, 0.2.3.11):
 *   - one 16,777,216-byte LUN (32,768 x 512); capacity is otherwise free
 *   - 512-byte logical blocks (512e); 4Kn was tried and rolled back
 *   - RAM-backed storage (non-paged pool), no file or E: dependency
 *   - standard SCSI READ/WRITE/FLUSH path, no XTS yet
 *
 * Capacity is NOT constrained: 32,130 / 32,768 / 40,000 sectors all pass
 * Initialize-Disk and convert mbr (verified 2026-12-05). The historical
 * STATUS_INVALID_PARAMETER (87) on convert mbr came from AlignmentMask =
 * 0xFFF on a 512/512 disk: classpnp then rejects any transfer whose length
 * is not a multiple of 4 KiB, which is exactly what VDS does when it writes
 * the MBR boot code. Keep AlignmentMask = 0 for 512e.
 *
 * The data path is still serialized through one passive worker thread. This
 * keeps the Storport IRQL contract simple while the RAM copy itself is direct.
 * Correctness first; throughput comes later.
 */

#include "EsoXtsStorM1.h"
#include <ntstrsafe.h>

#define ESO_M1_REPORT_LUNS_OPCODE       0xA0
#define ESO_M1_PREVENT_ALLOW_OPCODE     0x1E
#define ESO_M1_WRITE_VERIFY_OPCODE      0x2E
#define ESO_M1_WRITE_VERIFY16_OPCODE    0x8E

static CHAR EsoM1VendorId[] = "ESO";
static CHAR EsoM1DeviceId[] = "ESO XTS M1";

/* Trace switch. MUST stay 0 for any driver that can be started by PnP:
 * writing a file from DriverEntry/HwFindAdapter/HwInitialize deadlocks the
 * storage stack (PnP holds the device-install lock while our ZwWriteFile
 * needs the very stack that is enumerating us). */
#ifndef ESO_M1_TRACE
#define ESO_M1_TRACE 0
#endif

/* Isolation probe.
 * 0 = normal
 * 1 = HwFindAdapter bails out with SP_RETURN_NOT_FOUND before touching anything
 * 2 = HwFindAdapter fills ConfigInfo completely, then returns SP_RETURN_NOT_FOUND
 * 3 = HwFindAdapter returns FOUND, HwInitialize returns FALSE immediately */
#ifndef ESO_M1_PROBE
#define ESO_M1_PROBE 0
#endif

static VOID EsoMarker(_In_z_ const CHAR *Path, _In_z_ const CHAR *Text);
static VOID EsoSerial(_In_z_ const CHAR *Text);
static LONG EsoM1SerialIoCount = 0;

/* Diagnostics only: read with the kernel debugger (dd eso!EsoM1*Count).
 * Deliberately no file or serial I/O so nothing runs in the PnP start path. */
static volatile LONG EsoM1StartIoCount = 0;
static volatile LONG EsoM1CompleteCount = 0;
static volatile LONG EsoM1Outstanding = 0;
static volatile LONG EsoM1PeakOutstanding = 0;
static volatile LONG EsoM1MapFailCount = 0;
static BOOLEAN EsoHwFindAdapter(
    _In_ PVOID DeviceExtension,
    _In_ PVOID HwContext,
    _In_ PVOID BusInformation,
    _In_z_ PCHAR ArgumentString,
    _Inout_ PPORT_CONFIGURATION_INFORMATION ConfigInfo);

static BOOLEAN EsoHwInitialize(_In_ PVOID DeviceExtension);
static VOID EsoHwFreeAdapterResources(_In_ PVOID DeviceExtension);
static BOOLEAN EsoHwStartIo(_In_ PVOID DeviceExtension, _In_ PSCSI_REQUEST_BLOCK Srb);
static BOOLEAN EsoHwResetBus(_In_ PVOID DeviceExtension, _In_ ULONG PathId);
static SCSI_ADAPTER_CONTROL_STATUS EsoHwAdapterControl(
    _In_ PVOID DeviceExtension,
    _In_ SCSI_ADAPTER_CONTROL_TYPE ControlType,
    _In_ PVOID Parameters);

static VOID EsoWorkerThread(_In_ PVOID Context);
static VOID EsoProcessSrb(_In_ PESO_M1_DEVICE_EXTENSION Ext, _In_ PSCSI_REQUEST_BLOCK Srb);
static VOID EsoHandleScsi(_In_ PESO_M1_DEVICE_EXTENSION Ext, _In_ PSCSI_REQUEST_BLOCK Srb);
static VOID EsoHandleIoControl(_In_ PESO_M1_DEVICE_EXTENSION Ext, _In_ PSCSI_REQUEST_BLOCK Srb);
static VOID EsoHandleInquiry(_In_ PESO_M1_DEVICE_EXTENSION Ext, _In_ PSCSI_REQUEST_BLOCK Srb);
static VOID EsoHandleReadCapacity(_In_ PESO_M1_DEVICE_EXTENSION Ext, _In_ PSCSI_REQUEST_BLOCK Srb);
static VOID EsoHandleModeSense(_In_ PESO_M1_DEVICE_EXTENSION Ext, _In_ PSCSI_REQUEST_BLOCK Srb);
static VOID EsoHandleRequestSense(_In_ PESO_M1_DEVICE_EXTENSION Ext, _In_ PSCSI_REQUEST_BLOCK Srb);
static VOID EsoHandleReportLuns(_In_ PESO_M1_DEVICE_EXTENSION Ext, _In_ PSCSI_REQUEST_BLOCK Srb);
static VOID EsoHandleReadWrite(_In_ PESO_M1_DEVICE_EXTENSION Ext, _In_ PSCSI_REQUEST_BLOCK Srb);
static VOID EsoHandleWriteSame(_In_ PESO_M1_DEVICE_EXTENSION Ext, _In_ PSCSI_REQUEST_BLOCK Srb);
static VOID EsoHandleSyncCache(_In_ PESO_M1_DEVICE_EXTENSION Ext, _In_ PSCSI_REQUEST_BLOCK Srb);
static VOID EsoHandleTestUnitReady(_In_ PESO_M1_DEVICE_EXTENSION Ext, _In_ PSCSI_REQUEST_BLOCK Srb);

static BOOLEAN EsoStart(_Inout_ PESO_M1_DEVICE_EXTENSION Ext);
static VOID EsoStop(_Inout_ PESO_M1_DEVICE_EXTENSION Ext);
static NTSTATUS EsoOpenBacking(_Inout_ PESO_M1_DEVICE_EXTENSION Ext);
static VOID EsoCloseBacking(_Inout_ PESO_M1_DEVICE_EXTENSION Ext);
static NTSTATUS EsoReadFile(_In_ PESO_M1_DEVICE_EXTENSION Ext, _In_ ULONGLONG Offset, _In_ PVOID Buffer, _In_ ULONG Length);
static NTSTATUS EsoWriteFile(_In_ PESO_M1_DEVICE_EXTENSION Ext, _In_ ULONGLONG Offset, _In_ PVOID Buffer, _In_ ULONG Length);
static NTSTATUS EsoFlushFile(_In_ PESO_M1_DEVICE_EXTENSION Ext);

static NTSTATUS EsoGetDataBuffer(_In_ PESO_M1_DEVICE_EXTENSION Ext, _In_ PSCSI_REQUEST_BLOCK Srb, _Out_ PVOID *Buffer);
static NTSTATUS EsoCopyDataOut(_In_ PESO_M1_DEVICE_EXTENSION Ext, _In_ PSCSI_REQUEST_BLOCK Srb, _In_ const void *Source, _In_ ULONG Length);
static VOID EsoCompleteSrb(_In_ PESO_M1_DEVICE_EXTENSION Ext, _In_ PSCSI_REQUEST_BLOCK Srb, _In_ UCHAR SrbStatus, _In_ UCHAR ScsiStatus);
static VOID EsoSetSense(_Inout_ PESO_M1_DEVICE_EXTENSION Ext, _In_ PSCSI_REQUEST_BLOCK Srb, _In_ UCHAR Key, _In_ UCHAR Asc, _In_ UCHAR Ascq);
static VOID EsoError(_In_ PESO_M1_DEVICE_EXTENSION Ext, _In_ PSCSI_REQUEST_BLOCK Srb, _In_ UCHAR SrbStatus, _In_ UCHAR Key, _In_ UCHAR Asc, _In_ UCHAR Ascq);
static UCHAR EsoBranchFromAsc(_In_ UCHAR Asc);
static VOID EsoLogFail(_In_ PESO_M1_DEVICE_EXTENSION Ext, _In_ PSCSI_REQUEST_BLOCK Srb, _In_ UCHAR Branch, _In_ UCHAR Asc, _In_ UCHAR Ascq, _In_ UCHAR SrbStatus);
static VOID EsoInvalidOpcode(_In_ PESO_M1_DEVICE_EXTENSION Ext, _In_ PSCSI_REQUEST_BLOCK Srb);
static ULONGLONG EsoGetLba10(_In_ PUCHAR Cdb);
static ULONG EsoGetBlocks10(_In_ PUCHAR Cdb);
static ULONGLONG EsoGetLba16(_In_ PUCHAR Cdb);
static ULONG EsoGetBlocks16(_In_ PUCHAR Cdb);

ULONG
DriverEntry(
    _In_ PVOID DriverObject,
    _In_ PVOID RegistryPath)
{
    HW_INITIALIZATION_DATA hwInit;
    ULONG status;

    EsoSerial("driver-entry");
    EsoMarker("\\??\\C:\\ESO-M1-driver.txt", "driver-entry");

    RtlZeroMemory(&hwInit, sizeof(hwInit));
    hwInit.HwInitializationDataSize = sizeof(HW_INITIALIZATION_DATA);
    hwInit.AdapterInterfaceType = Internal;
    hwInit.HwInitialize = EsoHwInitialize;
    hwInit.HwStartIo = EsoHwStartIo;
    hwInit.HwFindAdapter = EsoHwFindAdapter;
    hwInit.HwResetBus = EsoHwResetBus;
    hwInit.HwAdapterControl = EsoHwAdapterControl;
    hwInit.HwFreeAdapterResources = EsoHwFreeAdapterResources;

    hwInit.DeviceExtensionSize = sizeof(ESO_M1_DEVICE_EXTENSION);
    hwInit.SpecificLuExtensionSize = 0;
    hwInit.SrbExtensionSize = 0;
    hwInit.NumberOfAccessRanges = 0;
    /* Storport ignores this field; value 1 is an obsolete alias of
     * STOR_MAP_NON_READ_WRITE_BUFFERS. Kept equal to the real setting below so
     * nobody reads this line as "buffers already mapped". */
    hwInit.MapBuffers = STOR_MAP_ALL_BUFFERS_INCLUDING_READ_WRITE;
    hwInit.NeedPhysicalAddresses = FALSE;
    hwInit.TaggedQueuing = FALSE;
    hwInit.AutoRequestSense = FALSE;
    hwInit.MultipleRequestPerLu = TRUE;
    hwInit.ReceiveEvent = FALSE;

    hwInit.VendorIdLength = 3;
    hwInit.VendorId = EsoM1VendorId;
    hwInit.DeviceIdLength = 10;
    hwInit.DeviceId = EsoM1DeviceId;

    DbgPrint("EsoXtsStorM1: DriverEntry\n");
    status = StorPortInitialize(DriverObject, RegistryPath, &hwInit, NULL);
    if (NT_SUCCESS(status)) {
        EsoSerial("driver-init-ok");
        EsoMarker("\\??\\C:\\ESO-M1-driver.txt", "driver-init-ok");
    } else {
        EsoSerial("driver-init-fail");
        EsoMarker("\\??\\C:\\ESO-M1-driver.txt", "driver-init-fail");
        DbgPrint("EsoXtsStorM1: StorPortInitialize failed 0x%08X\n", status);
    }
    return status;
}

static VOID
EsoMarker(_In_z_ const CHAR *Path, _In_z_ const CHAR *Text)
{
#if ESO_M1_TRACE
    HANDLE fileHandle = NULL;
    OBJECT_ATTRIBUTES objectAttributes;
    UNICODE_STRING unicodePath;
    IO_STATUS_BLOCK ioStatus;
    WCHAR pathBuffer[260];
    ULONG index = 0;
    ULONG length = 0;
    NTSTATUS status;

    while (Path[index] != 0 && index < 259) {
        pathBuffer[index] = (WCHAR)Path[index];
        index++;
    }
    pathBuffer[index] = 0;

    RtlInitUnicodeString(&unicodePath, pathBuffer);
    InitializeObjectAttributes(
        &objectAttributes,
        &unicodePath,
        OBJ_CASE_INSENSITIVE | OBJ_KERNEL_HANDLE,
        NULL,
        NULL);

    status = ZwCreateFile(
        &fileHandle,
        FILE_GENERIC_WRITE | SYNCHRONIZE,
        &objectAttributes,
        &ioStatus,
        NULL,
        FILE_ATTRIBUTE_NORMAL,
        FILE_SHARE_READ | FILE_SHARE_WRITE,
        FILE_OVERWRITE_IF,
        FILE_SYNCHRONOUS_IO_NONALERT | FILE_NON_DIRECTORY_FILE,
        NULL,
        0);
    if (NT_SUCCESS(status)) {
        while (Text[length] != 0) {
            length++;
        }
        ZwWriteFile(
            fileHandle,
            NULL,
            NULL,
            NULL,
            &ioStatus,
            (PVOID)Text,
            length,
            NULL,
            NULL);
        ZwClose(fileHandle);
    }
#else
    UNREFERENCED_PARAMETER(Path);
    UNREFERENCED_PARAMETER(Text);
#endif
}

static VOID
EsoSerial(_In_z_ const CHAR *Text)
{
#if ESO_M1_TRACE
    while (*Text != 0) {
        WRITE_PORT_UCHAR((PUCHAR)0x3F8, (UCHAR)*Text);
        KeStallExecutionProcessor(100);
        Text++;
    }
    WRITE_PORT_UCHAR((PUCHAR)0x3F8, (UCHAR)'\r');
    KeStallExecutionProcessor(100);
    WRITE_PORT_UCHAR((PUCHAR)0x3F8, (UCHAR)'\n');
    KeStallExecutionProcessor(100);
#else
    UNREFERENCED_PARAMETER(Text);
#endif
}

static BOOLEAN
EsoHwFindAdapter(
    _In_ PVOID DeviceExtension,
    _In_ PVOID HwContext,
    _In_ PVOID BusInformation,
    _In_z_ PCHAR ArgumentString,
    _Inout_ PPORT_CONFIGURATION_INFORMATION ConfigInfo)
{
    /* Storport's HwStorFindAdapter takes FIVE parameters:
     *   (DeviceExtension, HwContext, BusInformation, ArgumentString, ConfigInfo)
     * The SCSI-port 7-parameter form (with LowerDevice / Again) MUST NOT be used:
     * ConfigInfo would be read from an uninitialised stack slot, and every write
     * through it corrupts Storport's own stack frame (observed: AV on saved rbx). */
    UNREFERENCED_PARAMETER(DeviceExtension);
    UNREFERENCED_PARAMETER(HwContext);
    UNREFERENCED_PARAMETER(BusInformation);
    UNREFERENCED_PARAMETER(ArgumentString);

#if ESO_M1_PROBE == 1
    DbgPrint("EsoXtsStorM1: probe 1, early FALSE (adapter not mine)\n");
    return FALSE;
#endif

    EsoSerial("find-enter");
    EsoMarker("\\??\\C:\\ESO-M1-find.txt", "find-enter");

#if ESO_M1_PROBE < 8
    ConfigInfo->AdapterInterfaceType = Internal;
#endif
#if ESO_M1_PROBE != 2 && ESO_M1_PROBE != 4
    /* Minimal set only: PORT_CONFIGURATION_INFORMATION is pre-initialized by
     * Storport for a virtual adapter; everything else keeps its default. */
#if ESO_M1_PROBE == 5
    ConfigInfo->Length = sizeof(PORT_CONFIGURATION_INFORMATION);
    ConfigInfo->SynchronizationModel = StorSynchronizeFullDuplex;
#endif
    ConfigInfo->NumberOfBuses = 1;
    ConfigInfo->MaximumTransferLength = 64 * 1024;
    ConfigInfo->MaximumNumberOfTargets = 1;
    ConfigInfo->MaximumNumberOfLogicalUnits = 1;
    ConfigInfo->VirtualDevice = TRUE;
    /* Value 3 is the only setting that also maps READ/WRITE buffers; the
     * obsolete value 1 (== TRUE) maps everything EXCEPT READ/WRITE, which left
     * Srb->DataBuffer as a raw user-mode VA and bugchecked 0x1A/0x4477. */
    ConfigInfo->MapBuffers = STOR_MAP_ALL_BUFFERS_INCLUDING_READ_WRITE;
    /* A 512e disk must not claim a 4 KiB alignment requirement. 0xFFF also made
     * IOCTL_STORAGE_QUERY_PROPERTY(StorageAccessAlignment) come back as a
     * 416-byte blob whose BytesPerLogicalSector decoded as 0x28, which is a
     * plausible reason VDS rounds the 440-byte MBR boot code to 440 instead of
     * 512 and then gets ERROR_INVALID_PARAMETER from classpnp. */
    ConfigInfo->AlignmentMask = 0;      /* 512e: claiming 4K here reproduces convert mbr 87 */
    /* With MapBuffers = 3 Storport really builds a scatter/gather list, and its
     * size comes from this field. Leaving it unset (0) made the adapter spin at
     * 100% on one core the moment the device was started. 64 KB / 4 KB + 1. */
    ConfigInfo->NumberOfPhysicalBreaks = 17;   /* (64 KiB / PAGE_SIZE) + 1 */
    /* We do not implement any WMI data block. Say so explicitly instead of
     * relying on Storport's pre-initialized default (the field is only
     * documented as "Supports WMI?" with no stated default), and answer every
     * SRB_FUNCTION_WMI with SRB_STATUS_INVALID_REQUEST. */
    ConfigInfo->WmiDataProvider = FALSE;
#elif ESO_M1_PROBE == 2 || ESO_M1_PROBE == 4
    ConfigInfo->SystemIoBusNumber = 0;
    ConfigInfo->BusInterruptLevel = 0;
    ConfigInfo->BusInterruptVector = 0;
    ConfigInfo->InterruptMode = Latched;
    ConfigInfo->DmaChannel = 0;
    ConfigInfo->DmaPort = 0;
    ConfigInfo->DmaWidth = Width8Bits;
    ConfigInfo->DmaSpeed = Compatible;
#endif

#if ESO_M1_PROBE == 2 || ESO_M1_PROBE == 4
    ConfigInfo->MaximumTransferLength = 1024 * 1024;
    ConfigInfo->NumberOfPhysicalBreaks = SP_UNINITIALIZED_VALUE;
    ConfigInfo->AlignmentMask = 0;
    ConfigInfo->NumberOfAccessRanges = 0;
    ConfigInfo->AccessRanges = NULL;

    ConfigInfo->Dma32BitAddresses = FALSE;
    ConfigInfo->Dma64BitAddresses = SCSI_DMA64_MINIPORT_SUPPORTED;
    ConfigInfo->MapBuffers = STOR_MAP_ALL_BUFFERS_INCLUDING_READ_WRITE;
    ConfigInfo->NeedPhysicalAddresses = FALSE;
    ConfigInfo->TaggedQueuing = FALSE;
    ConfigInfo->AutoRequestSense = FALSE;
    ConfigInfo->MultipleRequestPerLu = TRUE;
    ConfigInfo->ReceiveEvent = FALSE;

    ConfigInfo->MaximumNumberOfTargets = 1;
    ConfigInfo->MaximumNumberOfLogicalUnits = 1;
    ConfigInfo->VirtualDevice = TRUE;
    ConfigInfo->MapBuffers = STOR_MAP_ALL_BUFFERS_INCLUDING_READ_WRITE;
    ConfigInfo->WmiDataProvider = FALSE;
    ConfigInfo->SynchronizationModel = StorSynchronizeFullDuplex;
    ConfigInfo->InterruptSynchronizationMode = InterruptSupportNone;

    ConfigInfo->SrbType = SRB_TYPE_SCSI_REQUEST_BLOCK;
    ConfigInfo->AddressType = STORAGE_ADDRESS_TYPE_BTL8;
    ConfigInfo->MaxNumberOfIO = 32;
    ConfigInfo->MaxIOsPerLun = 32;
    ConfigInfo->InitialLunQueueDepth = 32;
    ConfigInfo->FeatureSupport = 0;
#endif

    EsoSerial("find-exit");
    EsoMarker("\\??\\C:\\ESO-M1-find.txt", "find-exit");
    DbgPrint("EsoXtsStorM1: FindAdapter found\n");
#if ESO_M1_PROBE == 2 || ESO_M1_PROBE == 4
    DbgPrint("EsoXtsStorM1: probe configured, returning FALSE\n");
    return FALSE;
#else
    return TRUE;
#endif
}

static BOOLEAN
EsoHwInitialize(_In_ PVOID DeviceExtension)
{
    PESO_M1_DEVICE_EXTENSION ext = (PESO_M1_DEVICE_EXTENSION)DeviceExtension;

#if ESO_M1_PROBE == 3
    DbgPrint("EsoXtsStorM1: probe 3, HwInitialize returns FALSE\n");
    RtlZeroMemory(ext, sizeof(*ext));
    return FALSE;
#endif

#if ESO_M1_PROBE >= 5
    DbgPrint("EsoXtsStorM1: probe 5, HwInitialize minimal TRUE\n");
    RtlZeroMemory(ext, sizeof(*ext));
    return TRUE;
#endif

    EsoSerial("init-enter");
    EsoMarker("\\??\\C:\\ESO-M1-init.txt", "init-enter");
    RtlZeroMemory(ext, sizeof(*ext));
    EsoSerial("init-zeroed");
    KeInitializeSpinLock(&ext->QueueLock);
    InitializeListHead(&ext->QueueList);
    KeInitializeEvent(&ext->QueueEvent, NotificationEvent, FALSE);
    ext->QueueEventInitialized = TRUE;

    EsoSerial("init-starting");
    if (!EsoStart(ext)) {
        EsoSerial("init-start-fail");
        EsoMarker("\\??\\C:\\ESO-M1-init.txt", "init-fail");
        DbgPrint("EsoXtsStorM1: Initialize failed\n");
        return FALSE;
    }

    EsoSerial("init-start-ok");
    /* Storport defaults a virtual adapter's STORAGE_DEVICE_DESCRIPTOR.BusType
     * to Fibre Channel (0x06). VDS/StorageWMI then treat the disk as a SAN
     * disk and take a different path for the MBR boot-code write. Report a
     * virtual bus so the disk looks like a local virtual disk. */
    (VOID)StorPortSetAdapterBusType(ext, 14 /* BusTypeVirtual */);
    StorPortSetDeviceQueueDepth(ext, 0, 0, 0, 32);
    EsoSerial("init-depth-ok");
    EsoMarker("\\??\\C:\\ESO-M1-init.txt", "init-ok");
    DbgPrint("EsoXtsStorM1: Initialize ok\n");
    return TRUE;
}

static BOOLEAN
EsoHwStartIo(
    _In_ PVOID DeviceExtension,
    _In_ PSCSI_REQUEST_BLOCK Srb)
{
    PESO_M1_DEVICE_EXTENSION ext = (PESO_M1_DEVICE_EXTENSION)DeviceExtension;
    LONG outstanding;
    LONG peak;
    LONG ioIndex;

    ioIndex = InterlockedIncrement(&EsoM1StartIoCount);
    outstanding = InterlockedIncrement(&EsoM1Outstanding);
    peak = EsoM1PeakOutstanding;
    if (outstanding > peak) {
        EsoM1PeakOutstanding = outstanding;
    }
    if ((ioIndex & 0x1FF) == 0) {
        DbgPrint("EsoXtsStorM1: io=%ld complete=%ld outstanding=%ld peak=%ld mapfail=%ld\n",
                 ioIndex, EsoM1CompleteCount, outstanding, EsoM1PeakOutstanding,
                 EsoM1MapFailCount);
    }

    if (InterlockedIncrement(&EsoM1SerialIoCount) <= 8) {
        EsoSerial("startio");
    }

#if ESO_M1_PROBE >= 5
    EsoError(ext, Srb, SRB_STATUS_NO_DEVICE, SCSI_SENSE_NOT_READY, ESO_M1_ASC_NOT_READY, 0);
    return TRUE;
#endif

    if (ext->StopRequested || !ext->BackingReady) {
        EsoError(ext, Srb, SRB_STATUS_NO_DEVICE, SCSI_SENSE_NOT_READY, ESO_M1_ASC_NOT_READY, 0);
        return TRUE;
    }

    /* Process inline and complete immediately. For a Storport virtual miniport
     * (VirtualDevice = TRUE) HwStorStartIo runs at DISPATCH_LEVEL, so the RAM
     * copy, StorPortGetSystemAddress and RequestComplete are all legal here.
     * The previous queue + system-thread design only added IRQL and lifetime
     * hazards (a stuck SRB starved VDS and hung diskpart). */
    EsoProcessSrb(ext, Srb);
    return TRUE;
}

static BOOLEAN
EsoHwResetBus(
    _In_ PVOID DeviceExtension,
    _In_ ULONG PathId)
{
    PESO_M1_DEVICE_EXTENSION ext = (PESO_M1_DEVICE_EXTENSION)DeviceExtension;

    UNREFERENCED_PARAMETER(PathId);
    ext->HaveSense = FALSE;
    RtlZeroMemory(ext->LastSense, sizeof(ext->LastSense));
    return TRUE;
}

static SCSI_ADAPTER_CONTROL_STATUS
EsoHwAdapterControl(
    _In_ PVOID DeviceExtension,
    _In_ SCSI_ADAPTER_CONTROL_TYPE ControlType,
    _In_ PVOID Parameters)
{
    PESO_M1_DEVICE_EXTENSION ext = (PESO_M1_DEVICE_EXTENSION)DeviceExtension;

    switch (ControlType) {
    case ScsiQuerySupportedControlTypes:
    {
        PSCSI_SUPPORTED_CONTROL_TYPE_LIST list = (PSCSI_SUPPORTED_CONTROL_TYPE_LIST)Parameters;

        if (list != NULL && list->MaxControlType > ScsiRestartAdapter) {
            list->SupportedTypeList[ScsiStopAdapter] = TRUE;
            list->SupportedTypeList[ScsiRestartAdapter] = TRUE;
        }
        return ScsiAdapterControlSuccess;
    }

    case ScsiStopAdapter:
        EsoStop(ext);
        return ScsiAdapterControlSuccess;

    case ScsiRestartAdapter:
        EsoStop(ext);
        return EsoStart(ext) ? ScsiAdapterControlSuccess : ScsiAdapterControlUnsuccessful;

    default:
        return ScsiAdapterControlUnsuccessful;
    }
}

static VOID
EsoHwFreeAdapterResources(_In_ PVOID DeviceExtension)
{
    PESO_M1_DEVICE_EXTENSION ext = (PESO_M1_DEVICE_EXTENSION)DeviceExtension;

    if (ext != NULL) {
        EsoStop(ext);
    }
}

static BOOLEAN
EsoStart(_Inout_ PESO_M1_DEVICE_EXTENSION Ext)
{
    NTSTATUS status;

    EsoSerial("start-enter");
    EsoMarker("\\??\\C:\\ESO-M1-start.txt", "start-enter");
    if (Ext->BackingReady) {
        EsoSerial("start-already");
        return TRUE;
    }

    Ext->StopRequested = FALSE;

    status = EsoOpenBacking(Ext);
    if (!NT_SUCCESS(status)) {
        EsoSerial("start-alloc-fail");
        EsoMarker("\\??\\C:\\ESO-M1-start.txt", "alloc-fail");
        DbgPrint("EsoXtsStorM1: allocate RAM disk failed 0x%08X\n", status);
        EsoCloseBacking(Ext);
        return FALSE;
    }

    Ext->BackingReady = TRUE;
    EsoSerial("start-ready");
    return TRUE;
}

static VOID
EsoStop(_Inout_ PESO_M1_DEVICE_EXTENSION Ext)
{
    Ext->StopRequested = TRUE;
    EsoCloseBacking(Ext);
    Ext->BackingReady = FALSE;
}

#if 0 /* worker-thread design retired: SRBs are processed inline in HwStartIo */
static VOID
EsoWorkerThread(_In_ PVOID Context)
{
    PESO_M1_DEVICE_EXTENSION ext = (PESO_M1_DEVICE_EXTENSION)Context;
    PLIST_ENTRY entry;
    PESO_M1_SRB_CONTEXT ctx;

    EsoSerial("worker-enter");
    EsoMarker("\\??\\C:\\ESO-M1-worker.txt", "worker-enter");

    for (;;) {
        KeWaitForSingleObject(&ext->QueueEvent, Executive, KernelMode, FALSE, NULL);
        KeClearEvent(&ext->QueueEvent);

        for (;;) {
            entry = ExInterlockedRemoveHeadList(&ext->QueueList, &ext->QueueLock);
            if (entry == NULL) {
                break;
            }

            ctx = CONTAINING_RECORD(entry, ESO_M1_SRB_CONTEXT, ListEntry);
            EsoProcessSrb(ext, ctx->Srb);
            ExFreePoolWithTag(ctx, ESO_M1_POOL_TAG);
        }

        if (ext->StopRequested) {
            break;
        }
    }

    PsTerminateSystemThread(STATUS_SUCCESS);
}
#endif

static VOID
EsoProcessSrb(
    _In_ PESO_M1_DEVICE_EXTENSION Ext,
    _In_ PSCSI_REQUEST_BLOCK Srb)
{
    InterlockedIncrement(&Ext->SrbTotal);

    switch (Srb->Function) {
    case SRB_FUNCTION_EXECUTE_SCSI:
        EsoHandleScsi(Ext, Srb);
        break;

    case SRB_FUNCTION_IO_CONTROL:
        EsoHandleIoControl(Ext, Srb);
        break;

    case SRB_FUNCTION_FLUSH:
    case SRB_FUNCTION_SHUTDOWN:
        if (NT_SUCCESS(EsoFlushFile(Ext))) {
            EsoCompleteSrb(Ext, Srb, SRB_STATUS_SUCCESS, SCSISTAT_GOOD);
        } else {
            EsoError(Ext, Srb, SRB_STATUS_ERROR, SCSI_SENSE_HARDWARE_ERROR, 0, 0);
        }
        break;

    case SRB_FUNCTION_RESET_BUS:
    case SRB_FUNCTION_RESET_DEVICE:
    case SRB_FUNCTION_RESET_LOGICAL_UNIT:
    case SRB_FUNCTION_ABORT_COMMAND:
    case SRB_FUNCTION_TERMINATE_IO:
    case SRB_FUNCTION_RELEASE_QUEUE:
    case SRB_FUNCTION_LOCK_QUEUE:
    case SRB_FUNCTION_UNLOCK_QUEUE:
    case SRB_FUNCTION_QUIESCE_DEVICE:
    case SRB_FUNCTION_PNP:
    case SRB_FUNCTION_POWER:
    case SRB_FUNCTION_CLAIM_DEVICE:
    case SRB_FUNCTION_ATTACH_DEVICE:
    case SRB_FUNCTION_RELEASE_DEVICE:
    case SRB_FUNCTION_REMOVE_DEVICE:
        EsoCompleteSrb(Ext, Srb, SRB_STATUS_SUCCESS, SCSISTAT_GOOD);
        break;

    case SRB_FUNCTION_WMI:
        /* We implement no WMI data block. Completing this with SUCCESS and an
         * untouched buffer made WMI parse uninitialized memory and bugcheck
         * 0x50 inside nt!WmipTranslatePDOInstanceNames (WmipRegistrationWorker
         * -> WmipSendWmiIrp -> WmipForwardWmiIrp). Report "not supported". */
        EsoCompleteSrb(Ext, Srb, SRB_STATUS_INVALID_REQUEST, SCSISTAT_GOOD);
        break;

    default:
        EsoCompleteSrb(Ext, Srb, SRB_STATUS_INVALID_REQUEST, SCSISTAT_GOOD);
        break;
    }
}

static VOID
EsoHandleScsi(
    _In_ PESO_M1_DEVICE_EXTENSION Ext,
    _In_ PSCSI_REQUEST_BLOCK Srb)
{
    PUCHAR cdb;

    if (Srb->Cdb == NULL) {
        EsoError(Ext, Srb, SRB_STATUS_INVALID_REQUEST, SCSI_SENSE_ILLEGAL_REQUEST, ESO_M1_ASC_INVALID_FIELD_CDB, 0);
        return;
    }

    if (Srb->Lun != 0) {
        EsoError(Ext, Srb, SRB_STATUS_INVALID_LUN, SCSI_SENSE_ILLEGAL_REQUEST, ESO_M1_ASC_LUN_NOT_SUPPORTED, 0);
        return;
    }

    cdb = Srb->Cdb;
    switch (cdb[0]) {
    case SCSIOP_TEST_UNIT_READY:
        EsoHandleTestUnitReady(Ext, Srb);
        break;

    case SCSIOP_INQUIRY:
        EsoHandleInquiry(Ext, Srb);
        break;

    case SCSIOP_READ_CAPACITY:
    case SCSIOP_READ_CAPACITY16:
        EsoHandleReadCapacity(Ext, Srb);
        break;

    case SCSIOP_MODE_SENSE:
    case SCSIOP_MODE_SENSE10:
        EsoHandleModeSense(Ext, Srb);
        break;

    case SCSIOP_REQUEST_SENSE:
        EsoHandleRequestSense(Ext, Srb);
        break;

    case ESO_M1_REPORT_LUNS_OPCODE:
        EsoHandleReportLuns(Ext, Srb);
        break;

    case SCSIOP_READ6:
    case SCSIOP_WRITE6:
    case SCSIOP_READ:
    case SCSIOP_READ16:
    case SCSIOP_WRITE:
    case SCSIOP_WRITE16:
    case ESO_M1_WRITE_VERIFY_OPCODE:
    case ESO_M1_WRITE_VERIFY16_OPCODE:
        EsoHandleReadWrite(Ext, Srb);
        break;

    case SCSIOP_WRITE_SAME:
    case SCSIOP_WRITE_SAME16:
        EsoHandleWriteSame(Ext, Srb);
        break;

    case SCSIOP_UNMAP:
        /* Purely advisory: the backing store is a RAM disk with no thin
         * provisioning, so dropping the request is safe and lets the
         * optimizer path of format/diskpart finish instead of failing. */
        EsoCompleteSrb(Ext, Srb, SRB_STATUS_SUCCESS, SCSISTAT_GOOD);
        break;

    case SCSIOP_SYNCHRONIZE_CACHE:
    case SCSIOP_SYNCHRONIZE_CACHE16:
        EsoHandleSyncCache(Ext, Srb);
        break;

    case SCSIOP_START_STOP_UNIT:
    case ESO_M1_PREVENT_ALLOW_OPCODE:
    case SCSIOP_MODE_SELECT:
    case SCSIOP_MODE_SELECT10:
    case SCSIOP_VERIFY6:
    case SCSIOP_VERIFY:
    case SCSIOP_VERIFY16:
        EsoCompleteSrb(Ext, Srb, SRB_STATUS_SUCCESS, SCSISTAT_GOOD);
        break;

    default:
        EsoInvalidOpcode(Ext, Srb);
        break;
    }
}

static VOID
EsoHandleTestUnitReady(
    _In_ PESO_M1_DEVICE_EXTENSION Ext,
    _In_ PSCSI_REQUEST_BLOCK Srb)
{
    if (Ext->BackingReady && !Ext->StopRequested) {
        EsoCompleteSrb(Ext, Srb, SRB_STATUS_SUCCESS, SCSISTAT_GOOD);
    } else {
        EsoError(Ext, Srb, SRB_STATUS_ERROR, SCSI_SENSE_NOT_READY, ESO_M1_ASC_NOT_READY, 0);
    }
}

static VOID
EsoHandleInquiry(
    _In_ PESO_M1_DEVICE_EXTENSION Ext,
    _In_ PSCSI_REQUEST_BLOCK Srb)
{
    PUCHAR cdb = Srb->Cdb;
    /* Page code is the full byte: VPD pages 0x80/0x83 have bit 7 set,
     * so masking with 0x7F silently turns 0x83 into 0x03. */
    UCHAR page = cdb[2];
    BOOLEAN evpd = (cdb[1] & 0x01) != 0;

    if ((cdb[1] & 0x02) != 0) {
        EsoError(Ext, Srb, SRB_STATUS_ERROR, SCSI_SENSE_ILLEGAL_REQUEST, ESO_M1_ASC_INVALID_FIELD_CDB, 0);
        return;
    }

    if (!evpd) {
        UCHAR data[36];

        RtlZeroMemory(data, sizeof(data));
        data[0] = 0x00;      /* direct access block device, connected */
        data[2] = 0x05;      /* SPC-3 */
        data[3] = 0x02;      /* response data format */
        data[4] = (UCHAR)(sizeof(data) - 5);
        RtlCopyMemory(&data[8], "ESO     ", 8);
        RtlCopyMemory(&data[16], "XTS VDISK M1    ", 16);
        RtlCopyMemory(&data[32], "0.1 ", 4);

        if (!NT_SUCCESS(EsoCopyDataOut(Ext, Srb, data, sizeof(data)))) {
            EsoCompleteSrb(Ext, Srb, SRB_STATUS_INSUFFICIENT_RESOURCES, SCSISTAT_GOOD);
            return;
        }
        EsoCompleteSrb(Ext, Srb, SRB_STATUS_SUCCESS, SCSISTAT_GOOD);
        return;
    }

    if (page == 0x00) {
        UCHAR data[7];

        RtlZeroMemory(data, sizeof(data));
        data[0] = 0x00;
        data[1] = 0x00;
        data[3] = 0x03;
        data[4] = 0x00;
        data[5] = 0x80;
        data[6] = 0x83;

        if (!NT_SUCCESS(EsoCopyDataOut(Ext, Srb, data, sizeof(data)))) {
            EsoCompleteSrb(Ext, Srb, SRB_STATUS_INSUFFICIENT_RESOURCES, SCSISTAT_GOOD);
            return;
        }
        EsoCompleteSrb(Ext, Srb, SRB_STATUS_SUCCESS, SCSISTAT_GOOD);
        return;
    }

    if (page == 0x80) {
        UCHAR data[12];

        RtlZeroMemory(data, sizeof(data));
        data[0] = 0x00;
        data[1] = 0x80;
        data[3] = 0x08;
        RtlCopyMemory(&data[4], "ESOM1001", 8);

        if (!NT_SUCCESS(EsoCopyDataOut(Ext, Srb, data, sizeof(data)))) {
            EsoCompleteSrb(Ext, Srb, SRB_STATUS_INSUFFICIENT_RESOURCES, SCSISTAT_GOOD);
            return;
        }
        EsoCompleteSrb(Ext, Srb, SRB_STATUS_SUCCESS, SCSISTAT_GOOD);
        return;
    }

    if (page == 0x83) {
        /* Device Identification: T10 vendor ID (type 1) + NAA EUI-64 (type 3).
         * Windows needs at least one of these to build a stable instance ID;
         * without it every LUN shows up as "no unique ID" and multi-LUN will
         * collide on the same PnP instance. The M2 version derives the value
         * from the container GUID; M1 uses a fixed lab serial. */
        UCHAR data[40];

        RtlZeroMemory(data, sizeof(data));
        data[0] = 0x00;      /* peripheral device type */
        data[1] = 0x83;      /* page code */
        data[2] = 0x00;
        data[3] = 36;        /* page length: 20 + 12 + 4 */

        /* descriptor 1: T10 vendor identification, code set ASCII, type 1 */
        data[4] = 0x02;
        data[5] = 0x01;
        data[6] = 0x00;
        data[7] = 16;
        RtlCopyMemory(&data[8], "ESO     ESOM1001", 16);

        /* descriptor 2: NAA, code set binary, type 3, 8 bytes */
        data[24] = 0x01;
        data[25] = 0x03;
        data[26] = 0x00;
        data[27] = 0x08;
        data[28] = 0x20;     /* NAA 2, locally assigned */
        data[29] = 0x00;
        data[30] = 0x0E;
        data[31] = 0x50;
        data[32] = 0x00;
        data[33] = 0x00;
        data[34] = 0x00;
        data[35] = 0x01;

        if (!NT_SUCCESS(EsoCopyDataOut(Ext, Srb, data, sizeof(data)))) {
            EsoCompleteSrb(Ext, Srb, SRB_STATUS_INSUFFICIENT_RESOURCES, SCSISTAT_GOOD);
            return;
        }
        EsoCompleteSrb(Ext, Srb, SRB_STATUS_SUCCESS, SCSISTAT_GOOD);
        return;
    }

    EsoError(Ext, Srb, SRB_STATUS_ERROR, SCSI_SENSE_ILLEGAL_REQUEST, ESO_M1_ASC_INVALID_FIELD_CDB, 0);
}

static VOID
EsoHandleReadCapacity(
    _In_ PESO_M1_DEVICE_EXTENSION Ext,
    _In_ PSCSI_REQUEST_BLOCK Srb)
{
    UCHAR data[32];
    ULONGLONG lastLba = ESO_M1_BLOCK_COUNT - 1;
    ULONG blockLength = (ULONG)ESO_M1_BLOCK_SIZE;
    ULONG length;

    RtlZeroMemory(data, sizeof(data));

    if (Srb->Cdb[0] == SCSIOP_READ_CAPACITY) {
        data[0] = (UCHAR)(lastLba >> 24);
        data[1] = (UCHAR)(lastLba >> 16);
        data[2] = (UCHAR)(lastLba >> 8);
        data[3] = (UCHAR)(lastLba);
        data[4] = (UCHAR)(blockLength >> 24);
        data[5] = (UCHAR)(blockLength >> 16);
        data[6] = (UCHAR)(blockLength >> 8);
        data[7] = (UCHAR)(blockLength);
        length = 8;
    } else {
        data[0] = (UCHAR)(lastLba >> 56);
        data[1] = (UCHAR)(lastLba >> 48);
        data[2] = (UCHAR)(lastLba >> 40);
        data[3] = (UCHAR)(lastLba >> 32);
        data[4] = (UCHAR)(lastLba >> 24);
        data[5] = (UCHAR)(lastLba >> 16);
        data[6] = (UCHAR)(lastLba >> 8);
        data[7] = (UCHAR)(lastLba);
        data[8] = (UCHAR)(blockLength >> 24);
        data[9] = (UCHAR)(blockLength >> 16);
        data[10] = (UCHAR)(blockLength >> 8);
        data[11] = (UCHAR)(blockLength);
        length = 32;
    }

    if (!NT_SUCCESS(EsoCopyDataOut(Ext, Srb, data, length))) {
        EsoCompleteSrb(Ext, Srb, SRB_STATUS_INSUFFICIENT_RESOURCES, SCSISTAT_GOOD);
        return;
    }
    EsoCompleteSrb(Ext, Srb, SRB_STATUS_SUCCESS, SCSISTAT_GOOD);
}

static VOID
EsoHandleModeSense(
    _In_ PESO_M1_DEVICE_EXTENSION Ext,
    _In_ PSCSI_REQUEST_BLOCK Srb)
{
    UCHAR data[64];
    ULONG headerLength = (Srb->Cdb[0] == SCSIOP_MODE_SENSE10) ? 8 : 4;
    BOOLEAN dbd = (Srb->Cdb[1] & 0x08) != 0;
    UCHAR pageCode = (UCHAR)(Srb->Cdb[2] & 0x3F);
    ULONG blockDescriptorOffset = headerLength;
    ULONG pageOffset = headerLength + (dbd ? 0 : 8);
    ULONG totalLength = headerLength + (dbd ? 0 : 8);

    RtlZeroMemory(data, sizeof(data));

    if (!dbd) {
        ULONG blockLength = (ULONG)ESO_M1_BLOCK_SIZE;
        ULONG blockCount = (ESO_M1_BLOCK_COUNT > 0xFFFFFF) ? 0xFFFFFF : (ULONG)ESO_M1_BLOCK_COUNT;

        /* The 8-byte block descriptor is density(1) + block count(3) +
         * reserved(1) + block length(3). Reporting 0xFFFFFF blocks described a
         * 7.8 GiB medium while READ CAPACITY said 16 MiB; anything that trusts
         * MODE SENSE then computes a bogus transfer length. */
        data[blockDescriptorOffset + 0] = 0x00;
        data[blockDescriptorOffset + 1] = (UCHAR)(blockCount >> 16);
        data[blockDescriptorOffset + 2] = (UCHAR)(blockCount >> 8);
        data[blockDescriptorOffset + 3] = (UCHAR)(blockCount);
        data[blockDescriptorOffset + 4] = 0x00;
        data[blockDescriptorOffset + 5] = (UCHAR)(blockLength >> 16);
        data[blockDescriptorOffset + 6] = (UCHAR)(blockLength >> 8);
        data[blockDescriptorOffset + 7] = (UCHAR)(blockLength);
    }

    if (pageCode == 0x08 || pageCode == 0x3F) {
        data[pageOffset + 0] = 0x08;
        data[pageOffset + 1] = 0x12;
        totalLength += 20;
    }

    if (Srb->Cdb[0] == SCSIOP_MODE_SENSE10) {
        data[0] = 0x00;
        data[1] = (UCHAR)(totalLength - 2);
    } else {
        data[0] = (UCHAR)(totalLength - 1);
    }

    if (!NT_SUCCESS(EsoCopyDataOut(Ext, Srb, data, totalLength))) {
        EsoCompleteSrb(Ext, Srb, SRB_STATUS_INSUFFICIENT_RESOURCES, SCSISTAT_GOOD);
        return;
    }
    EsoCompleteSrb(Ext, Srb, SRB_STATUS_SUCCESS, SCSISTAT_GOOD);
}

static VOID
EsoHandleRequestSense(
    _In_ PESO_M1_DEVICE_EXTENSION Ext,
    _In_ PSCSI_REQUEST_BLOCK Srb)
{
    UCHAR data[18];

    RtlZeroMemory(data, sizeof(data));
    data[0] = SCSI_SENSE_ERRORCODE_FIXED_CURRENT;
    data[7] = 10;

    if (Ext->HaveSense) {
        RtlCopyMemory(data, Ext->LastSense, sizeof(data));
    }

    if (!NT_SUCCESS(EsoCopyDataOut(Ext, Srb, data, sizeof(data)))) {
        EsoCompleteSrb(Ext, Srb, SRB_STATUS_INSUFFICIENT_RESOURCES, SCSISTAT_GOOD);
        return;
    }
    Ext->HaveSense = FALSE;
    EsoCompleteSrb(Ext, Srb, SRB_STATUS_SUCCESS, SCSISTAT_GOOD);
}

static VOID
EsoHandleReportLuns(
    _In_ PESO_M1_DEVICE_EXTENSION Ext,
    _In_ PSCSI_REQUEST_BLOCK Srb)
{
    UCHAR data[16];

    RtlZeroMemory(data, sizeof(data));
    data[3] = 0x08; /* one 8-byte LUN, LUN 0 */

    if (!NT_SUCCESS(EsoCopyDataOut(Ext, Srb, data, sizeof(data)))) {
        EsoCompleteSrb(Ext, Srb, SRB_STATUS_INSUFFICIENT_RESOURCES, SCSISTAT_GOOD);
        return;
    }
    EsoCompleteSrb(Ext, Srb, SRB_STATUS_SUCCESS, SCSISTAT_GOOD);
}

static VOID
EsoHandleReadWrite(
    _In_ PESO_M1_DEVICE_EXTENSION Ext,
    _In_ PSCSI_REQUEST_BLOCK Srb)
{
    UCHAR opcode = Srb->Cdb[0];
    BOOLEAN is6 = (opcode == SCSIOP_READ6 || opcode == SCSIOP_WRITE6);
    BOOLEAN isWrite = (opcode == SCSIOP_WRITE6 ||
                       opcode == SCSIOP_WRITE ||
                       opcode == SCSIOP_WRITE16 ||
                       opcode == ESO_M1_WRITE_VERIFY_OPCODE ||
                       opcode == ESO_M1_WRITE_VERIFY16_OPCODE);
    BOOLEAN is16 = (opcode == SCSIOP_READ16 ||
                    opcode == SCSIOP_WRITE16 ||
                    opcode == ESO_M1_WRITE_VERIFY16_OPCODE);
    ULONGLONG lba;
    ULONG blocks;
    ULONGLONG byteCount64;
    ULONG byteCount;
    LARGE_INTEGER offset;
    PVOID buffer;
    NTSTATUS status;

    if (is6) {
        /* READ(6)/WRITE(6): LBA is 21 bits across CDB[1..3], the length field
         * in CDB[4] encodes 256 blocks as zero. This is the shape VDS uses
         * when it zeroes the head/tail of a disk during clean/initialise, so
         * treating these opcodes as unsupported made diskpart fail with
         * "parameter incorrect" while every 10/16 byte command worked. */
        lba = ((ULONGLONG)(Srb->Cdb[1] & 0x1F) << 16) |
              ((ULONGLONG)Srb->Cdb[2] << 8) |
              (ULONGLONG)Srb->Cdb[3];
        blocks = Srb->Cdb[4];
        if (blocks == 0) {
            blocks = 256;
        }
    } else if (is16) {
        lba = EsoGetLba16(Srb->Cdb);
        blocks = EsoGetBlocks16(Srb->Cdb);
    } else {
        lba = EsoGetLba10(Srb->Cdb);
        blocks = EsoGetBlocks10(Srb->Cdb);
    }

    if (blocks == 0) {
        EsoCompleteSrb(Ext, Srb, SRB_STATUS_SUCCESS, SCSISTAT_GOOD);
        return;
    }

    if (lba >= ESO_M1_BLOCK_COUNT || (ULONGLONG)blocks > (ESO_M1_BLOCK_COUNT - lba)) {
        EsoError(Ext, Srb, SRB_STATUS_ERROR, SCSI_SENSE_ILLEGAL_REQUEST, ESO_M1_ASC_LBA_OUT_OF_RANGE, 0);
        return;
    }

    byteCount64 = (ULONGLONG)blocks * ESO_M1_BLOCK_SIZE;
    if (byteCount64 > 0xFFFFFFFFULL ||
        byteCount64 > (ULONGLONG)Srb->DataTransferLength) {
        EsoError(Ext, Srb, SRB_STATUS_ERROR, SCSI_SENSE_ILLEGAL_REQUEST, ESO_M1_ASC_INVALID_FIELD_CDB, 0);
        return;
    }

    byteCount = (ULONG)byteCount64;
    if (!NT_SUCCESS(EsoGetDataBuffer(Ext, Srb, &buffer)) ||
        (byteCount != 0 && buffer == NULL)) {
        /* A missing mapping is a resource problem, not a media error; mixing the
         * two makes every later diagnosis wrong. Branch 4 keeps it separable
         * from the sense-carrying rejects in the failure log. */
        EsoLogFail(Ext, Srb, 4, 0, 0, SRB_STATUS_INSUFFICIENT_RESOURCES);
        EsoCompleteSrb(Ext, Srb, SRB_STATUS_INSUFFICIENT_RESOURCES, SCSISTAT_GOOD);
        return;
    }

    offset.QuadPart = (LONGLONG)(lba * ESO_M1_BLOCK_SIZE);
    if (isWrite) {
        status = EsoWriteFile(Ext, (ULONGLONG)offset.QuadPart, buffer, byteCount);
    } else {
        status = EsoReadFile(Ext, (ULONGLONG)offset.QuadPart, buffer, byteCount);
    }

    if (!NT_SUCCESS(status)) {
        DbgPrint("EsoXtsStorM1: RAM I/O failed 0x%08X lba=%I64u blocks=%lu\n",
                 status, lba, blocks);
        EsoError(Ext, Srb, SRB_STATUS_ERROR, SCSI_SENSE_MEDIUM_ERROR,
                 isWrite ? ESO_M1_ASC_WRITE_ERROR : ESO_M1_ASC_UNRECOVERED_READ, 0);
        return;
    }

    Srb->DataTransferLength = byteCount;
    EsoCompleteSrb(Ext, Srb, SRB_STATUS_SUCCESS, SCSISTAT_GOOD);
}

static VOID
EsoHandleWriteSame(
    _In_ PESO_M1_DEVICE_EXTENSION Ext,
    _In_ PSCSI_REQUEST_BLOCK Srb)
{
    UCHAR opcode = Srb->Cdb[0];
    BOOLEAN is16 = (opcode == SCSIOP_WRITE_SAME16);
    BOOLEAN unmap = (Srb->Cdb[1] & 0x08) != 0;
    ULONGLONG lba;
    ULONG blocks;
    ULONGLONG byteOffset;
    ULONGLONG byteCount;
    ULONG partition;
    ULONG i;
    PVOID buffer = NULL;

    if (is16) {
        lba = EsoGetLba16(Srb->Cdb);
        blocks = ((ULONG)Srb->Cdb[10] << 24) | ((ULONG)Srb->Cdb[11] << 16) |
                 ((ULONG)Srb->Cdb[12] << 8) | (ULONG)Srb->Cdb[13];
    } else {
        lba = EsoGetLba10(Srb->Cdb);
        blocks = EsoGetBlocks10(Srb->Cdb);
    }

    if (blocks == 0) {
        /* WRITE SAME with a zero transfer length means "from this LBA to the
         * end of the medium" (SPC-4), unlike READ/WRITE where zero is a no-op
         * and unlike a naive "nothing to do" shortcut. */
        blocks = (ULONG)(ESO_M1_BLOCK_COUNT - lba);
    }

    if (lba >= ESO_M1_BLOCK_COUNT || (ULONGLONG)blocks > (ESO_M1_BLOCK_COUNT - lba)) {
        EsoError(Ext, Srb, SRB_STATUS_ERROR, SCSI_SENSE_ILLEGAL_REQUEST, ESO_M1_ASC_LBA_OUT_OF_RANGE, 0);
        return;
    }

    byteOffset = lba * (ULONGLONG)ESO_M1_BLOCK_SIZE;
    byteCount = (ULONGLONG)blocks * (ULONGLONG)ESO_M1_BLOCK_SIZE;
    if (!Ext->BackingReady || Ext->RamDisk == NULL ||
        byteOffset + byteCount > (ULONGLONG)Ext->RamDiskBytes) {
        EsoError(Ext, Srb, SRB_STATUS_ERROR, SCSI_SENSE_NOT_READY, ESO_M1_ASC_NOT_READY, 0);
        return;
    }

    if (!unmap) {
        if (!NT_SUCCESS(EsoGetDataBuffer(Ext, Srb, &buffer)) || buffer == NULL) {
            EsoCompleteSrb(Ext, Srb, SRB_STATUS_INSUFFICIENT_RESOURCES, SCSISTAT_GOOD);
            return;
        }
    }

    /* WRITE SAME fills the whole range with the single block carried in the
     * data buffer, or with zeros when the UNMAP bit is set. Storage uses this
     * to blank head/tail areas during clean, so it must actually write. */
    partition = (buffer != NULL && Srb->DataTransferLength >= ESO_M1_BLOCK_SIZE)
                    ? ESO_M1_BLOCK_SIZE
                    : 0;
    for (i = 0; i < blocks; i++) {
        PUCHAR target = Ext->RamDisk + (SIZE_T)(byteOffset + (ULONGLONG)i * ESO_M1_BLOCK_SIZE);
        if (partition != 0) {
            RtlCopyMemory(target, buffer, partition);
        } else {
            RtlZeroMemory(target, ESO_M1_BLOCK_SIZE);
        }
    }

    Srb->DataTransferLength = 0;
    EsoCompleteSrb(Ext, Srb, SRB_STATUS_SUCCESS, SCSISTAT_GOOD);
}

static VOID
EsoHandleSyncCache(
    _In_ PESO_M1_DEVICE_EXTENSION Ext,
    _In_ PSCSI_REQUEST_BLOCK Srb)
{
    if (NT_SUCCESS(EsoFlushFile(Ext))) {
        EsoCompleteSrb(Ext, Srb, SRB_STATUS_SUCCESS, SCSISTAT_GOOD);
    } else {
        EsoError(Ext, Srb, SRB_STATUS_ERROR, SCSI_SENSE_HARDWARE_ERROR, 0, 0);
    }
}

static NTSTATUS
EsoOpenBacking(_Inout_ PESO_M1_DEVICE_EXTENSION Ext)
{
    Ext->RamDisk = NULL;
    Ext->RamDiskBytes = 0;
    Ext->BackingReady = FALSE;

    EsoSerial("alloc-enter");
    Ext->RamDisk = (PUCHAR)ExAllocatePoolWithTag(
        NonPagedPoolNx,
        (SIZE_T)ESO_M1_BYTES,
        ESO_M1_POOL_TAG);
    if (Ext->RamDisk == NULL) {
        DbgPrint("EsoXtsStorM1: RAM disk allocation failed, %I64u bytes\n",
                 (ULONGLONG)ESO_M1_BYTES);
        return STATUS_INSUFFICIENT_RESOURCES;
    }

    Ext->RamDiskBytes = (ULONG)ESO_M1_BYTES;
    EsoSerial("alloc-mem-ok");
    RtlZeroMemory(Ext->RamDisk, Ext->RamDiskBytes);
    EsoSerial("alloc-zero-ok");
    DbgPrint("EsoXtsStorM1: RAM disk ready, %lu bytes\n", Ext->RamDiskBytes);
    return STATUS_SUCCESS;
}

static VOID
EsoCloseBacking(_Inout_ PESO_M1_DEVICE_EXTENSION Ext)
{
    if (Ext->RamDisk != NULL) {
        ExFreePoolWithTag(Ext->RamDisk, ESO_M1_POOL_TAG);
        Ext->RamDisk = NULL;
    }
    Ext->RamDiskBytes = 0;
    Ext->BackingReady = FALSE;
}

static NTSTATUS
EsoReadFile(
    _In_ PESO_M1_DEVICE_EXTENSION Ext,
    _In_ ULONGLONG Offset,
    _In_ PVOID Buffer,
    _In_ ULONG Length)
{
    if (Length == 0) {
        return STATUS_SUCCESS;
    }

    if (Ext->RamDisk == NULL ||
        Offset > (ULONGLONG)Ext->RamDiskBytes ||
        (ULONGLONG)Length > (ULONGLONG)Ext->RamDiskBytes - Offset) {
        return STATUS_INVALID_PARAMETER;
    }

    RtlCopyMemory(Buffer, Ext->RamDisk + (SIZE_T)Offset, Length);
    return STATUS_SUCCESS;
}

static NTSTATUS
EsoWriteFile(
    _In_ PESO_M1_DEVICE_EXTENSION Ext,
    _In_ ULONGLONG Offset,
    _In_ PVOID Buffer,
    _In_ ULONG Length)
{
    if (Length == 0) {
        return STATUS_SUCCESS;
    }

    if (Ext->RamDisk == NULL ||
        Offset > (ULONGLONG)Ext->RamDiskBytes ||
        (ULONGLONG)Length > (ULONGLONG)Ext->RamDiskBytes - Offset) {
        return STATUS_INVALID_PARAMETER;
    }

    RtlCopyMemory(Ext->RamDisk + (SIZE_T)Offset, Buffer, Length);
    return STATUS_SUCCESS;
}

static NTSTATUS
EsoFlushFile(_In_ PESO_M1_DEVICE_EXTENSION Ext)
{
    return (Ext->RamDisk != NULL) ? STATUS_SUCCESS : STATUS_NO_MEDIA_IN_DEVICE;
}

static NTSTATUS
EsoGetDataBuffer(
    _In_ PESO_M1_DEVICE_EXTENSION Ext,
    _In_ PSCSI_REQUEST_BLOCK Srb,
    _Out_ PVOID *Buffer)
{
    ULONG status;

    *Buffer = NULL;
    if (Srb->DataTransferLength == 0) {
        return STATUS_SUCCESS;
    }

    /* With STOR_MAP_ALL_BUFFERS_INCLUDING_READ_WRITE Storport has already mapped
     * the buffer, so DataBuffer is a valid system address for READ/WRITE too.
     * Only fall back to an explicit mapping when it is absent. */
    if (Srb->DataBuffer != NULL) {
        *Buffer = Srb->DataBuffer;
        return STATUS_SUCCESS;
    }

    /* StorPortGetSystemAddress is ULONG FORCEINLINE returning a status code:
     * success == 0. Comparing the result against NULL is always true and would
     * silently turn every command into a zero-length transfer. */
    status = StorPortGetSystemAddress(Ext, Srb, Buffer);
    if (status != 0 || *Buffer == NULL) {
        *Buffer = NULL;
        return STATUS_INSUFFICIENT_RESOURCES;
    }

    return STATUS_SUCCESS;
}

static NTSTATUS
EsoCopyDataOut(
    _In_ PESO_M1_DEVICE_EXTENSION Ext,
    _In_ PSCSI_REQUEST_BLOCK Srb,
    _In_ const void *Source,
    _In_ ULONG Length)
{
    PVOID buffer = NULL;
    ULONG requested = Srb->DataTransferLength;
    ULONG copied = (requested < Length) ? requested : Length;

    /* The caller asked for no data at all: that is a valid no-op, not a
     * failure. (Turning it into INSUFFICIENT_RESOURCES here would make every
     * zero-length probe look like a resource shortage.) */
    if (copied == 0) {
        Srb->DataTransferLength = 0;
        return STATUS_SUCCESS;
    }

    if (!NT_SUCCESS(EsoGetDataBuffer(Ext, Srb, &buffer)) || buffer == NULL) {
        Srb->DataTransferLength = 0;
        return STATUS_INSUFFICIENT_RESOURCES;
    }

    RtlCopyMemory(buffer, Source, copied);
    Srb->DataTransferLength = copied;
    return STATUS_SUCCESS;
}

static VOID
EsoCompleteSrb(
    _In_ PESO_M1_DEVICE_EXTENSION Ext,
    _In_ PSCSI_REQUEST_BLOCK Srb,
    _In_ UCHAR SrbStatus,
    _In_ UCHAR ScsiStatus)
{
    Srb->SrbStatus = SrbStatus;
    Srb->ScsiStatus = ScsiStatus;
    if (SrbStatus == SRB_STATUS_INSUFFICIENT_RESOURCES) {
        InterlockedIncrement(&EsoM1MapFailCount);
    }
    InterlockedIncrement(&EsoM1CompleteCount);
    InterlockedDecrement(&EsoM1Outstanding);
    if (InterlockedIncrement(&EsoM1SerialIoCount) <= 16) {
        EsoSerial("complete");
    }
    StorPortNotification(RequestComplete, Ext, Srb);
}

static VOID
EsoSetSense(
    _Inout_ PESO_M1_DEVICE_EXTENSION Ext,
    _In_ PSCSI_REQUEST_BLOCK Srb,
    _In_ UCHAR Key,
    _In_ UCHAR Asc,
    _In_ UCHAR Ascq)
{
    UCHAR sense[18];
    UCHAR available;
    UCHAR copyLength;

    RtlZeroMemory(sense, sizeof(sense));
    sense[0] = SCSI_SENSE_ERRORCODE_FIXED_CURRENT;
    sense[2] = Key;
    sense[7] = 10;
    sense[12] = Asc;
    sense[13] = Ascq;

    RtlCopyMemory(Ext->LastSense, sense, sizeof(Ext->LastSense));
    Ext->HaveSense = TRUE;

    if (Srb->SenseInfoBuffer == NULL) {
        return;
    }

    available = Srb->SenseInfoBufferLength;
    copyLength = (available > sizeof(sense)) ? (UCHAR)sizeof(sense) : available;
    if (copyLength != 0) {
        RtlCopyMemory(Srb->SenseInfoBuffer, sense, copyLength);
        Srb->SenseInfoBufferLength = copyLength;
    }
}

static VOID
EsoError(
    _In_ PESO_M1_DEVICE_EXTENSION Ext,
    _In_ PSCSI_REQUEST_BLOCK Srb,
    _In_ UCHAR SrbStatus,
    _In_ UCHAR Key,
    _In_ UCHAR Asc,
    _In_ UCHAR Ascq)
{
    LONG seq = InterlockedIncrement(&Ext->DiagSequence);
    PESO_DIAG_REC rec = &Ext->DiagRing[(ULONG)seq % ESO_DIAG_REC_COUNT];

    InterlockedIncrement(&Ext->ErrorTotal);
    RtlZeroMemory(rec, sizeof(*rec));
    rec->Sequence = (ULONG)seq;
    rec->SrbStatus = SrbStatus;
    rec->ScsiStatus = SCSISTAT_CHECK_CONDITION;
    rec->TransferLength = Srb->DataTransferLength;
    rec->SenseKey = Key;
    rec->Asc = Asc;
    if (Srb->Cdb != NULL) {
        rec->Opcode = Srb->Cdb[0];
        RtlCopyMemory(rec->Cdb, Srb->Cdb, sizeof(rec->Cdb));
    }

    EsoSetSense(Ext, Srb, Key, Asc, Ascq);
    EsoLogFail(Ext, Srb, EsoBranchFromAsc(Asc), Asc, Ascq, SrbStatus);
    EsoCompleteSrb(Ext, Srb, SrbStatus, SCSISTAT_CHECK_CONDITION);
}

static UCHAR
EsoBranchFromAsc(
    _In_ UCHAR Asc)
{
    switch (Asc) {
    case ESO_M1_ASC_INVALID_OPCODE:
        return 1;
    case ESO_M1_ASC_LBA_OUT_OF_RANGE:
        return 2;
    case ESO_M1_ASC_INVALID_FIELD_CDB:
        return 3;
    default:
        return 5;
    }
}

static VOID
EsoLogFail(
    _In_ PESO_M1_DEVICE_EXTENSION Ext,
    _In_ PSCSI_REQUEST_BLOCK Srb,
    _In_ UCHAR Branch,
    _In_ UCHAR Asc,
    _In_ UCHAR Ascq,
    _In_ UCHAR SrbStatus)
{
    STOR_LOG_EVENT_DETAILS details;
    PESO_M1_FAIL_REC rec = &Ext->LastFail;
    ULONG maxSize = sizeof(details);
    ULONG n;

    /* A failing Initialize-Disk/convert mbr retries, so an unthrottled log
     * floods the System log within one operation. 16 per adapter is enough
     * to answer "did it reach us and which shape"; LastFail stays readable
     * through the control channel for later rounds. */
    /* Branch 7 is an IO_CONTROL whose signature is not ours: the system
     * probing the adapter, not a defect. Count every one, log only the
     * first, and leave the 16-event budget for real failures. */
    if (Branch == 7 && InterlockedIncrement(&Ext->SignatureFailCount) > 1) {
        return;
    }
    if (Ext->FailLogCount >= ESO_FAIL_LOG_MAX) {
        return;
    }
    InterlockedIncrement(&Ext->FailLogCount);

    RtlZeroMemory(rec, sizeof(*rec));
    rec->Branch = Branch;
    rec->CdbLength = Srb->CdbLength;
    rec->Asc = Asc;
    rec->Ascq = Ascq;
    rec->SrbStatus = SrbStatus;
    rec->TransferLength = Srb->DataTransferLength;
    if (Srb->Cdb != NULL) {
        n = Srb->CdbLength;
        if (n == 0 || n > sizeof(rec->Cdb)) {
            n = (n == 0) ? 6 : (ULONG)sizeof(rec->Cdb);
        }
        RtlCopyMemory(rec->Cdb, Srb->Cdb, n);

        switch (rec->Cdb[0]) {
        case SCSIOP_READ6:
        case SCSIOP_WRITE6:
            rec->Lba = ((ULONGLONG)(rec->Cdb[1] & 0x1F) << 16) |
                       ((ULONGLONG)rec->Cdb[2] << 8) |
                       (ULONGLONG)rec->Cdb[3];
            rec->Blocks = rec->Cdb[4] ? rec->Cdb[4] : 256;
            break;
        case SCSIOP_READ16:
        case SCSIOP_WRITE16:
        case ESO_M1_WRITE_VERIFY16_OPCODE:
            rec->Lba = EsoGetLba16(rec->Cdb);
            rec->Blocks = EsoGetBlocks16(rec->Cdb);
            break;
        default:
            rec->Lba = EsoGetLba10(rec->Cdb);
            rec->Blocks = EsoGetBlocks10(rec->Cdb);
            break;
        }
    }

    RtlZeroMemory(&details, sizeof(details));
    details.InterfaceRevision = STOR_CURRENT_LOG_INTERFACE_REVISION;
    details.Size = sizeof(details);
    details.EventAssociation = StorEventLunAssociation;
    details.LunId = Srb->Lun;
    details.ErrorCode = Branch;
    details.UniqueId = rec->Cdb[0];
    details.DumpDataSize = sizeof(*rec);
    details.DumpData = rec;

    StorPortLogSystemEvent(Ext, &details, &maxSize);
}

static VOID
EsoHandleIoControl(
    _In_ PESO_M1_DEVICE_EXTENSION Ext,
    _In_ PSCSI_REQUEST_BLOCK Srb)
{
    PSRB_IO_CONTROL control = (PSRB_IO_CONTROL)Srb->DataBuffer;
    PVOID buffer = NULL;
    ULONG required;
    ESO_DIAG_DUMP dump;
    ULONG i;

    if (control == NULL || Srb->DataTransferLength < sizeof(SRB_IO_CONTROL)) {
        /* Too small to even carry a header: this is a malformed private ioctl. */
        EsoLogFail(Ext, Srb, 6, 0, 0, SRB_STATUS_INVALID_REQUEST);
        EsoCompleteSrb(Ext, Srb, SRB_STATUS_INVALID_REQUEST, SCSISTAT_GOOD);
        return;
    }

    if (RtlCompareMemory(control->Signature, "ESOX", 4) != 4) {
        /* Signature mismatch is NOT a success: M2 must not mistake a typo in
         * the ATTACH payload for "channel works". Log it and fail loudly. */
        EsoLogFail(Ext, Srb, 7, 0, 0, SRB_STATUS_INVALID_REQUEST);
        EsoCompleteSrb(Ext, Srb, SRB_STATUS_INVALID_REQUEST, SCSISTAT_GOOD);
        return;
    }

    if (control->ControlCode != ESO_DIAG_CONTROL_GET) {
        control->ReturnCode = 1;
        EsoCompleteSrb(Ext, Srb, SRB_STATUS_SUCCESS, SCSISTAT_GOOD);
        return;
    }

    required = sizeof(SRB_IO_CONTROL) + sizeof(ESO_DIAG_DUMP);
    if (Srb->DataTransferLength < required ||
        !NT_SUCCESS(EsoGetDataBuffer(Ext, Srb, &buffer)) || buffer == NULL) {
        control->ReturnCode = 2;
        EsoCompleteSrb(Ext, Srb, SRB_STATUS_INVALID_REQUEST, SCSISTAT_GOOD);
        return;
    }

    RtlZeroMemory(&dump, sizeof(dump));
    dump.Version = 1;
    dump.SrbTotal = (ULONG)Ext->SrbTotal;
    dump.ErrorTotal = (ULONG)Ext->ErrorTotal;
    dump.Sequence = (ULONG)Ext->DiagSequence;
    for (i = 0; i < ESO_DIAG_REC_COUNT; i++) {
        dump.Recs[i] = Ext->DiagRing[i];
    }

    control->ReturnCode = 0;
    RtlCopyMemory((PUCHAR)buffer + sizeof(SRB_IO_CONTROL), &dump, sizeof(dump));
    Srb->DataTransferLength = required;
    EsoCompleteSrb(Ext, Srb, SRB_STATUS_SUCCESS, SCSISTAT_GOOD);
}

static VOID
EsoInvalidOpcode(
    _In_ PESO_M1_DEVICE_EXTENSION Ext,
    _In_ PSCSI_REQUEST_BLOCK Srb)
{
    EsoError(Ext, Srb, SRB_STATUS_ERROR, SCSI_SENSE_ILLEGAL_REQUEST, ESO_M1_ASC_INVALID_OPCODE, 0);
}

static ULONGLONG
EsoGetLba10(_In_ PUCHAR Cdb)
{
    return ((ULONGLONG)Cdb[2] << 24) |
           ((ULONGLONG)Cdb[3] << 16) |
           ((ULONGLONG)Cdb[4] << 8) |
           (ULONGLONG)Cdb[5];
}

static ULONG
EsoGetBlocks10(_In_ PUCHAR Cdb)
{
    return ((ULONG)Cdb[7] << 8) | (ULONG)Cdb[8];
}

static ULONGLONG
EsoGetLba16(_In_ PUCHAR Cdb)
{
    return ((ULONGLONG)Cdb[2] << 56) |
           ((ULONGLONG)Cdb[3] << 48) |
           ((ULONGLONG)Cdb[4] << 40) |
           ((ULONGLONG)Cdb[5] << 32) |
           ((ULONGLONG)Cdb[6] << 24) |
           ((ULONGLONG)Cdb[7] << 16) |
           ((ULONGLONG)Cdb[8] << 8) |
           (ULONGLONG)Cdb[9];
}

static ULONG
EsoGetBlocks16(_In_ PUCHAR Cdb)
{
    return ((ULONG)Cdb[10] << 24) |
           ((ULONG)Cdb[11] << 16) |
           ((ULONG)Cdb[12] << 8) |
           (ULONG)Cdb[13];
}
