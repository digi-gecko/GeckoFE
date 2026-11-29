# geckoimager — GeckoFE acquisition engine

`geckoimager.exe` acquires one disk to RAW or E01. Disk Imager starts it, sends the
request on stdin and answers its safety checks; the engine never decides on its own
that a disk is safe to use. It is original, standard-library Go (no CGO, no DLLs, no
third-party modules) and uses the sibling [EWF library](../ewf/README.md).

## Behaviour

- **Read-only source.** The source is opened with `GENERIC_READ` only. About once a
  second geckoimager itself checks, through the shared [disk package](../disk/README.md):
  the source's identity, size, sector size and read-only protection (through its open
  handle and a fresh one); the destination's identity, that it is online and writable,
  and that the output volume lies entirely on it; and that the whole disk inventory is
  still exactly the `inventory` Disk Tool approved.
- **Controller approval.** In physical mode every check also asks the controller
  (Disk Imager), which confirms its lease with Disk Tool. No answer
  within five seconds, a rejection or a closed stdin stops the acquisition as a
  *safety stop*.
- **Output.** A new folder `<outputRoot>\<imageName>` (never reused). RAW is one `.raw`
  file; E01 is segmented (8 GiB maximum by default) or single-file, compressed balanced
  (default), fast, best or none. Images are written as `.partial` files and renamed only
  after verification.
- **Hashes.** MD5, SHA-1 and SHA-256 of every byte acquired.
- **Read-back.** The finished image is re-read through `FILE_FLAG_NO_BUFFERING`, so the
  bytes come from the destination disk, not the Windows file cache, and must reproduce
  all three hashes (E01 is also fully decoded and structure-checked). A drive's own
  internal cache is outside the operating system's control. Small reads (an E01 chunk's
  table entry and data) are served from a few 4 MiB read-ahead windows, each one device
  read, and decoding overlaps the three hashes, which run in parallel.
- **Read policy.** Strict (default) stops at the first read error, reporting the byte
  range of the failing read. Recovery isolates a failed 4 MiB read into sectors, retries
  each failed sector once, then zero-fills it and records the range (at most 4096
  disjoint ranges). Only Windows media errors 23 (CRC), 27 (sector not found) and
  30 (read fault) allow substitution; 1117 and every other error stop the acquisition,
  because USB bridges report resets and removal that way.
- **Report.** `<imageName>.txt` is written at the start and rewritten at each phase and at
  the end, including after a cancel or safety stop (the final write needs only the
  destination check, not the controller). Its final status is one of
  `COMPLETED AND VERIFIED`, `ACQUIRED WITH READ ERRORS`, `INTERRUPTED`,
  `STOPPED BY DISK SAFETY CHECK`, `SOURCE READ ERROR` or `FAILED`. If the final report
  cannot be written there (the destination was removed), it goes to `fallbackReportDir` as
  `<imageName>-<UTC time>.txt`, says why, and the result's `fallbackReport` gives its path;
  the copy in the output folder, if it survives, is incomplete. Disk Imager uses
  `X:\Windows\Temp\GeckoFE Reports`, which is lost at shutdown.
- **Source checks.** Before reading a physical source, its hidden areas (HPA/DCO) and health
  (SMART or the NVMe health log) are read with the disk package's read-only commands and
  recorded in the report's *Source Checks* section and the result's `sourceChecks`. An HPA or
  DCO is reported, never removed: only the host-addressable sectors are acquired.
- **Source re-read** (`verifySource`, off by default). After the image is verified, the whole
  source is read again and its hashes compared: *Source Re-read* is `MATCH`, `DIFFERENT`
  (the source changed or reads inconsistently), `NOT COMPLETED` (a read failed; the image is
  still verified) or `NOT COMPARED` (sectors were substituted). Progress phase `Rehashing`.
- **Verify mode** (`"mode":"verify","imagePath":...`). Re-reads an existing RAW or E01 image
  (bypassing the file cache), computes MD5/SHA-1/SHA-256 and compares them with the hashes the
  E01 stores and those in the acquisition report beside it (`<name>.txt`). The result event
  carries `verification`; exit code 0 only when every recorded hash matched. Nothing is written.
- Ctrl+C or closing the console stops like an operator cancel. A killed process writes nothing more.

## Development BitLocker decrypted-partition input

The [BitLocker Unlock application](../bitlocker/README.md) can hand a decrypted
partition to Disk Imager. Optional request field `bitLocker` contains
`offset`, `size`, `fingerprint` (metadata SHA-256), `method` and sensitive `fvek`
(hex). It is private stdin IPC, never a command-line option or report field.
Requests without it retain ordinary whole-disk acquisition behaviour.

The backend validates the metadata fingerprint, geometry and FVEK before output
creation. Physical-disk identity and full inventory guards remain unchanged; output
size, progress, destination capacity and hashes use the partition length instead.
Strict read policy is required; recovery/substitution is rejected for decrypted input.
Before preparing the reader the key is removed from the request structure, and
decoded key bytes are cleared after constructing the sector cipher.

RAW/E01 hold the reconstructed decrypted partition, including relocated boot-sector
remapping and zeroed BitLocker metadata/backup reservations. Reports explicitly
describe these transformations, the partition offset/size and metadata fingerprint.
Read-back and optional source re-read compare this decrypted representation: they
are **not ciphertext or whole-source-disk hash comparisons**. This input remains
development-only and has not completed forensic/WinPE qualification.

## Protocol (version 1)

JSON Lines over stdin/stdout, one object per line (at most 256 KiB). A leading UTF-8
byte-order mark is ignored. Unknown fields or commands fail the run.

The first stdin line is the request:

| Field | Meaning |
|---|---|
| `protocol` | `1` |
| `sourceMode` | `physical`, or `file-test` (needs `--allow-file-source`; skips disk and controller checks) |
| `sourcePath` | `\\.\PhysicalDriveN` matching `source.number`, or a file in file-test mode |
| `source`, `destination` | `number`, `identity`, `model`, `serial`, `size`, `sectorSize` (512 or 4096) |
| `bootDisk` | Boot disk number; must differ from source and destination |
| `inventory` | Physical mode: every approved disk and its access, `[{"Disk":{...},"Access":"read-only"}]` (see the disk package) |
| `outputRoot` | Existing folder on the destination (a drive letter in physical mode) |
| `imageName` | File name stem, up to 80 characters, no reserved names |
| `format` | `RAW` or `E01` |
| `readPolicy` | `strict` or `recovery` |
| `compression`, `segmentSize`, `singleFile` | E01 options; `segmentSize` 0 means 8 GiB |
| `sessionId`, `caseNumber`, `evidenceNumber`, `uniqueDescription`, `examiner` | Required, single line |
| `notes` | Optional, single line (E01 headers cannot hold line breaks) |
| `fallbackReportDir` | Optional absolute folder for the final report when the output folder cannot take it |
| `verifySource` | Optional: re-read the source after verification and compare its hashes |
| `mode`, `imagePath` | `verify` and an absolute image path check an existing image instead (the other fields are ignored) |

Events on stdout:

```json
{"protocol":1,"type":"guard","id":1,"bytes":0,"total":0}
{"protocol":1,"type":"progress","phase":"Acquiring","bytes":4194304,"total":10485760}
{"protocol":1,"type":"result","result":{"state":"CompletedAndVerified", ...}}
```

Commands on stdin: `{"type":"guard-result","id":1,"ok":true}` answers a guard;
`{"type":"cancel"}` stops the acquisition. A failure before acquisition starts produces
an `error` event instead of a result.

| Exit code | Meaning |
|---|---|
| 0 | Completed and verified |
| 1 | Failed |
| 2 | Interrupted by the operator |
| 3 | Verified, but with read errors substituted — needs attention |
| 4 | Stopped by a disk safety check |

## Build and test

```powershell
cd components\Go\imager
go test ./...                     # set EWF_VERIFIER to libewf's ewfverify.exe for independent E01 checks
go build -trimpath -o bin\geckoimager.exe .\cmd\geckoimager
```

The build script builds it with `CGO_ENABLED=0 GOOS=windows GOARCH=amd64 GOAMD64=v1`.
Synthetic runs: `bin\geckoimager.exe --allow-file-source` with a `file-test` request.

## Qualification status

The tests cover round trips, every read-policy path, cancellation and safety stops in
each phase, controller failures, corruption detection, report persistence and uncached
reads. Physical-disk behaviour in WinPE — protection, identities, unplugging, faulty
media, sustained multi-terabyte runs and real 8 GiB segment rollover — must be qualified
on hardware before casework use.
