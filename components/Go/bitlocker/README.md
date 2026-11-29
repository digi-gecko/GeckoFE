# GeckoFE BitLocker unlock (development)

**Not forensically qualified. Do not rely on this development implementation for
casework until independently validated on the intended WinPE build and hardware.**

Original Go implementation using the standard library and the local
[disk package](../disk/README.md). No external BitLocker decryption engine, driver,
DLL or password-recovery service is used. Format documentation and independent
cryptographic test vectors are references, not implementation dependencies.

The [C# application](../../C%23/BitLocker/BitLockerForm.cs) uses GeckoFE Common UI
components. Disk Tool must already approve a non-boot, read-only
physical source. The backend opens it with `GENERIC_READ` only and checks the open
handle, fresh device identity and entire approved inventory. The app holds a Disk Tool
lease while scanning, unlocking, exporting keys or acquiring an image. It never
mounts, changes protection, decrypts in place or enables Windows auto-unlock.

## Credentials and key chain

- User password or 48-digit recovery password: authenticate the VMK, then FVEK.
- Raw VMK: authenticate/decrypt the metadata FVEK.
- Raw FVEK: validate cipher/key length and the decrypted NTFS boot geometry.
  **This path cannot provide CCM authentication or recover a VMK.**
- `.BEK` startup key: match the protector GUID and authenticate the VMK.
- Suspended/clear-key protector: authenticate the VMK using its stored clear key.

A VMK may also authenticate cached recovery-password material, when present.
This does not reconstruct the user's password, arbitrary protectors or an absent
recovery password. There is no password guessing. Wrong credentials fail explicitly.

Keys are masked/hidden by default. **Show keys** and **Export keys** require explicit
confirmation. Exports are plaintext sensitive material: only a new file on a
writable destination approved in Disk Tool, without traversing reparse points, is allowed.
They include source identity and metadata fingerprint. Routine logs and acquisition
reports do not contain keys. Keep exports and test fixtures out of source control.

Private child-process stdin/stdout carries credentials and keys, never command-line
arguments or a temporary key file. Temporary byte buffers are cleared where possible.
**Memory erasure is not guaranteed:** immutable .NET/Go strings, serializer copies,
cryptographic key schedules, paging and external screenshots/dumps can retain secrets.
Forget clears retained references; it is not a secure-memory-erasure guarantee.

## Initial supported layout

Fully encrypted, stable NTFS volumes with version-2 metadata, the standard BitLocker
volume identifier and 512- or 4096-byte sectors:

| Method | Cipher |
|---|---|
| `0x8002` | AES-128-CBC |
| `0x8003` | AES-256-CBC |
| `0x8004` | AES-128-XTS |
| `0x8005` | AES-256-XTS |

All three metadata datasets must agree and their block CRCs must validate.
Ranges, reservations and relocated boot storage must be bounded and non-overlapping.
The single observed Surface record with entry version 5, entry type `0x001e`,
value type `0x001d`, and size 638 is preserved as opaque metadata; other
version-5 entries remain unsupported. Its meaning and Surface-volume behavior
are not independently qualified.
Both unlock and imaging read metadata through a partition-bounded, sector-aligned
adapter: short metadata fields are extracted from whole-sector reads, as required
by raw Windows disk handles. This also covers 4096-byte-sector boot-header reads.
Converting/partially encrypted, Vista/legacy, Elephant Diffuser, To Go FAT and
damaged/divergent metadata layouts are rejected. Used-space-only volumes have an
experimental EOW path: both descriptors and all map records must agree with the
volume geometry, and relocation logs must be validated and empty. Unknown or active
logs and unsupported layouts are rejected. This path is not yet independently
qualified on the intended WinPE build; do not rely on it for casework until that
validation is complete. There is no automatic
metadata-copy selection or damaged-sector recovery. Physical partition discovery
uses the Windows disk-layout IOCTL; image-file input is not exposed by the UI.

## Imaging

**Image decrypted partition** opens the real Flat Disk Imager with its source fixed
and Strict read policy enforced. The imager reopens the read-only physical source,
rechecks the selected metadata fingerprint and validates the FVEK before creating
output. RAW and E01 contain a **decrypted partition**, not an encrypted whole disk.
The physical source identity remains the safety-check identity; progress, free-space
requirements, hashing and output length use the partition size.

Original boot sectors are read from their encrypted relocated storage using that
storage's cipher position. Metadata reservations and the original relocated-storage
range appear as zeroes in the reconstructed view. Reports identify these transformations.
Source re-read compares the same reconstructed stream, not ciphertext disk hashes.
Direct FTK virtual-drive handoff is deferred; the application does not create a
Windows drive letter or kernel virtual disk.

## Build and tests

From this directory, with Go 1.24 or newer:

```powershell
go test ./...
go vet ./...
go build -trimpath -o bin\x64\geckobitlocker.exe .\cmd\geckobitlocker
```

The repository build publishes both `GeckoFE.BitLocker.exe` and `geckobitlocker.exe`,
plus the Disk Imager assemblies, into the shared application bundle.
`Build-GeckoFE.ps1 -SkipMedia` builds/tests applications without modifying a WIM.
Physical access is Windows-only; other platforms return an explicit unsupported error.

Tests cover RFC 3610 CCM, independently generated AES-256-CCM vectors, IEEE/NIST XTS
known-answer blocks (including nonzero data-unit numbers and both key sizes), CBC,
recovery-password/KDF rules, synthetic BEK parsing, and full synthetic reader
remapping/zeroing across all four ciphers and both sector sizes. Synthetic EOW tests
cover newest-record selection, encrypted and clear blocks, idle-log validation,
malformed descriptor copies, ambiguous records and active-log rejection. The imager tests
RAW/E01 decrypted-stream sizing, read-back and report semantics. These are not a
substitute for independent Windows full-sector/full-image comparisons.

Optional local Windows-created disposable-volume captures (including EOW descriptors,
maps and relocation logs for used-space-only fixtures):

```powershell
$env:GECKOFE_BITLOCKER_FIXTURE = 'C:\WinPE\BitLocker-TestFixture'
$env:GECKOFE_BITLOCKER_PASSWORD_FILE = 'C:\path\to\local-test-password.txt'
go test -v -run TestWindowsCreatedFixture .
```

[Collect-TestFixture.ps1](Collect-TestFixture.ps1) reads bounded encrypted samples
and, only if the disposable volume is already unlocked, Windows-decrypted reference
samples. It requires elevation, explicit device identity/size and disposable-data
confirmation; never use it against case evidence. It does not unlock the volume.
The read-only Windows reference handle uses `FSCTL_ALLOW_EXTENDED_DASD_IO` to
read the final partition sectors beyond normal filesystem I/O boundaries; this
does not grant write access or change disk protection.
The fixture test never logs credential or key values and never invents missing bytes.

Validation so far includes a Windows-created AES-128-CBC test volume: password,
VMK, FVEK and reconstructed recovery-password authentication. A subsequent unlocked
capture provided **12 byte-for-byte matching Windows plaintext samples**, including
NTFS boot data, an actual MFT record, metadata/relocated-storage areas and the final
partition sample. This is bounded-sample equality, not a full-volume comparison.
Tests also reject CRC changes, divergent datasets, duplicate metadata locations,
unsupported identifiers/ciphers, conversion states and malformed reservations.
Windows-created XTS/CBC-256, 4Kn, `.BEK` and clear-key fixtures, complete physical
acquisition, device-change tests and WinPE runtime qualification remain outstanding.
