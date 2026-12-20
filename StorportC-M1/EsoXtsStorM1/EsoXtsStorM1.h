#pragma once

#include <ntifs.h>
#include <storport.h>
#include <ntddscsi.h>   /* SRB_IO_CONTROL for the private diagnostic ioctl */

#define ESO_M1_POOL_TAG          '1SOE'
/* 512-byte logical sectors on purpose: VDS/diskpart (and MSFT_Disk.Initialize)
 * write the 512-byte MBR boot code template with an unbuffered write, and
 * classpnp rejects any length that is not a multiple of the logical sector
 * size. A pure 4Kn disk therefore fails "convert mbr" and Initialize-Disk with
 * ERROR_INVALID_PARAMETER even though every 4 K aligned write works. */
#define ESO_M1_BLOCK_SIZE        512ULL   /* 512e, M1 final */
#define ESO_M1_BLOCK_COUNT       32768ULL  /* 16 MiB */
#define ESO_M1_BYTES             (ESO_M1_BLOCK_COUNT * ESO_M1_BLOCK_SIZE)

#define ESO_M1_ASC_INVALID_OPCODE       0x20
#define ESO_M1_ASC_LBA_OUT_OF_RANGE     0x21
#define ESO_M1_ASC_INVALID_FIELD_CDB    0x24
#define ESO_M1_ASC_LUN_NOT_SUPPORTED    0x25
#define ESO_M1_ASC_UNRECOVERED_READ     0x11
#define ESO_M1_ASC_WRITE_ERROR          0x0C
#define ESO_M1_ASC_NOT_READY            0x3A

typedef struct _ESO_M1_SRB_CONTEXT {
    LIST_ENTRY ListEntry;
    PSCSI_REQUEST_BLOCK Srb;
} ESO_M1_SRB_CONTEXT, *PESO_M1_SRB_CONTEXT;

/* Diagnostics: the storage stack rejects some VDS/StorageWMI requests before
 * they can be reasoned about from the outside. Keep the last few failures so
 * a user-mode probe can tell whether a failing operation ever reached us and,
 * if it did, exactly which CDB shape was refused. */
#define ESO_DIAG_REC_COUNT  16
#define ESO_DIAG_SIGNATURE  'XOSE'   /* 'ESOX' little endian */
#define ESO_DIAG_CONTROL_GET 1

typedef struct _ESO_DIAG_REC {
    ULONG Sequence;
    ULONG SrbStatus;
    ULONG TransferLength;
    UCHAR ScsiStatus;
    UCHAR Opcode;
    UCHAR SenseKey;
    UCHAR Asc;
    UCHAR Cdb[12];
} ESO_DIAG_REC, *PESO_DIAG_REC;

typedef struct _ESO_DIAG_DUMP {
    ULONG Version;
    ULONG SrbTotal;
    ULONG ErrorTotal;
    ULONG Sequence;
    ESO_DIAG_REC Recs[ESO_DIAG_REC_COUNT];
} ESO_DIAG_DUMP, *PESO_DIAG_DUMP;

/* One failure record per logged event. Storport's event text is a fixed
 * template and does not carry free strings, so the details have to ride in
 * DumpData as raw bytes. Branch: 1=opcode 2=lba 3=length/cdb field 4=buffer
 * 5=other. The record lives in the device extension because DumpData must
 * stay valid for the duration of the StorPortLogSystemEvent call. */
#define ESO_FAIL_LOG_MAX 16

typedef struct _ESO_M1_FAIL_REC {
    UCHAR     Branch;
    UCHAR     CdbLength;
    UCHAR     Cdb[16];
    UCHAR     Asc;
    UCHAR     Ascq;
    UCHAR     SrbStatus;
    UCHAR     Reserved[2];
    ULONG     TransferLength;
    ULONG     Blocks;
    ULONGLONG Lba;
} ESO_M1_FAIL_REC, *PESO_M1_FAIL_REC;

typedef struct _ESO_M1_DEVICE_EXTENSION {
    PUCHAR RamDisk;
    ULONG RamDiskBytes;
    BOOLEAN BackingReady;

    KSPIN_LOCK QueueLock;
    LIST_ENTRY QueueList;
    KEVENT QueueEvent;
    BOOLEAN QueueEventInitialized;
    BOOLEAN StopRequested;
    PETHREAD WorkerThread;

    UCHAR LastSense[18];
    BOOLEAN HaveSense;

    volatile LONG SrbTotal;
    volatile LONG ErrorTotal;
    volatile LONG DiagSequence;
    volatile LONG FailLogCount;
    volatile LONG SignatureFailCount;   /* Branch 7 noise: count all, log one */
    ESO_DIAG_REC DiagRing[ESO_DIAG_REC_COUNT];
    ESO_M1_FAIL_REC LastFail;
} ESO_M1_DEVICE_EXTENSION, *PESO_M1_DEVICE_EXTENSION;
