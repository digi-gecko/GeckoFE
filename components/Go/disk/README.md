# geckodisk — GeckoFE disk access

Package `geckofe/disk` is the one implementation of physical-disk access in GeckoFE. It is
original, standard-library Go (no CGO, DLLs or third-party modules) and builds for x64
and ARM64. geckoimager uses it directly; `geckodisk.exe` serves it to the C# tools
(`DiskService` in `components\C#\Common\Storage`).

| File | Contents |
|---|---|
| `disk.go` | The `Disk` record, identity comparison (`Same`), the guard (`Verify`), IOCTL decoders. |
| `bitlocker.go` | Boot-sector and partition-type classification (BitLocker, LUKS, Apple Core Storage/APFS, disk-encryption boot loaders, random-looking contents) and drive-layout parsing. |
| `ata.go` | Decoding of ATA IDENTIFY / DCO pages (HPA, DCO), SMART attributes and the NVMe health log. |
| `ata_windows.go` | Read-only ATA commands by ATA pass-through, or SAT through USB bridges; the NVMe health log query. |
| `windows.go` | Inspection, inventory, attribute changes, volume extents, drive letters, boot-disk identification, the encryption scan. |
| `cmd/geckodisk` | The JSON-lines service. |

## What it does

- **Inventory.** Every `\\.\PhysicalDriveN`: model, serial, bus, size, sector size, the
  offline and read-only attributes (the read-only state is confirmed with
  `IOCTL_DISK_IS_WRITABLE`), and an identity: a SHA-256 of the device-ID descriptor, or of
  model and serial when the device has none. Duplicate identities block the disks. No
  filesystem is read.
- **Access changes.** Offline/read-only attributes are set only in Windows PE, only on
  the device that was approved, and confirmed by re-reading them.
- **Drive letters** for the visible basic-data volumes of a disk the examiner mounted.
- **Boot disk** from Windows PE's boot source, or by matching the per-build
  `BootMedia.id` tag on removable disks only.
- **Encryption scan** (op `bitlocker`). Windows reports the partition layout; the first sector
  of each partition is read through a read-only handle and classified: BitLocker (`-FVE-FS-` or
  its identifier), LUKS (`LUKS\xBA\xBE`), Apple Core Storage (partition type; FileVault 2
  likely), APFS (FileVault cannot be confirmed), or "possibly encrypted" when there is no
  filesystem and the contents look random (VeraCrypt and TrueCrypt have no plain header). On MBR
  disks the boot track is searched for VeraCrypt, TrueCrypt, PGP and SafeBoot boot loaders.
  `Encryption` summarises; `Status` still says whether BitLocker is present. Nothing is mounted.
- **Hidden areas** (op `hidden-areas`). IDENTIFY DEVICE (user-addressable sectors), READ NATIVE
  MAX ADDRESS EXT (HPA) and DEVICE CONFIGURATION IDENTIFY (DCO), by ATA pass-through or, through
  USB bridges and write-blockers, SAT (ATA PASS-THROUGH(16)). These commands only read; SET MAX
  and DCO RESTORE are never sent. Pass-through needs a handle opened for reading and writing,
  which writes nothing. NVMe disks have no HPA or DCO.
- **Health** (op `health`). SMART RETURN STATUS and READ DATA for ATA disks (reallocated,
  pending, uncorrectable sectors; power-on hours; temperature), the SMART / Health log for NVMe
  (critical warning, media errors, spare, wear). `Warning` or `Failing` suggests the Retry read
  policy.
- **Guard (`Verify`).** Fails unless the inventory is exactly the approved disks, each the
  same device in its approved access: `any`, `read-only`, `protected` (offline and
  read-only), `mounted-read-only`, `writable` (online and writable) or `boot` (any state, and
  it may be removed: WinPE runs from RAM). Any other disk appearing or disappearing fails, and
  the error names it (model and serial).

## geckodisk protocol

One JSON request per line on stdin, one reply per line on stdout, until stdin closes. A
leading UTF-8 byte-order mark is ignored. Operations: `list`, `get`, `change`, `extents`,
`boot-disk`, `assign-letters`, `bitlocker`, `hidden-areas`, `health`, `verify`; the full list is at the top of
[main.go](cmd/geckodisk/main.go). Every reply has `Ok`, and `Error` when it failed.
`geckodisk list` prints the inventory once, for diagnostics (it needs administrator rights,
which Windows PE always has).

## Test

```powershell
cd components\Go\disk
go test ./...
```

The decoders, classifier, layout parser, identity comparison, guard and the service
protocol are tested without disks; `GeckoFE.Tests` also drives the real `geckodisk.exe`.
