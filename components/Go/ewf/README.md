# GeckoFE EWF library

Go package `geckofe/ewf` writes and verifies physical EWF1 (E01) images in the EnCase 6
layout. It is original code written from the EWF format description, using only the Go
standard library (no CGO, DLLs or external modules).

| File | Contents |
|---|---|
| `layout.go` | File header, section descriptors, the volume record, checksums, zlib, segment names. |
| `header.go` | Building and parsing the `header2` and `header` metadata sections. |
| `writer.go` | The streaming writer: chunks, groups, segments, recovery ranges, final sections. |
| `reader.go` | Opening and validating a segment chain, random-access reads, verification. |

## What it writes

Segment 1: `header2`, `header2`, `header`, `volume`, then chunk groups. Later segments
start with `data` (a copy of the volume record). Each chunk group is a `sectors` section
followed by `table` and its `table2` mirror. The last segment ends with `error2` (only
if sectors were substituted), `digest`, `hash` and `done`; other segments end with `next`.

A group holds up to 16,375 chunks (a full table, as EnCase and libewf write), or fewer
where a segment ends. Its chunks are streamed to the file after the `sectors` descriptor,
which is filled in once the group is complete, so the writer's memory stays small. Images
made before 2026-11-25 used 64-chunk groups: libewf and FTK Imager read them, but X-Ways
reported a 512 GB one as incomplete ("terminating section missing").

- 32 KiB chunks over 512- or 4096-byte sectors; the exact declared source length.
  The error granularity is one chunk.
- Segments `.E01`–`.E99`, then `.EAA`–`.ZZZ`, each within a maximum size (default 8 GiB)
  or a single file. Existing files are never overwritten.
- Compression balanced, fast, best or none; a chunk that would grow is stored raw with
  an Adler-32 checksum.
- Metadata:
  - `header2` (UTF-16LE, three categories: `main`, plus empty `srce` and `sub` as EnCase 6
    writes them) holds the exact values and the acquisition date as Unix time.
  - `header` (ASCII, one category) holds the same values for older tools, with the date
    as local `YYYY M D h m s` and the compression type. Characters outside ASCII appear
    there as `?`.
  - Values must be single line: the tabular format cannot hold tabs or line breaks, so
    they are rejected rather than altered.
- MD5 and SHA-1 in `digest`/`hash` sections; SHA-256 is computed and returned by
  `Writer.Result` (EWF1 cannot store it).
- Zero-substituted sector ranges in `error2` (up to 4096 disjoint ranges, merged when
  adjacent), only through the explicit `WriteRecoveredSectors` call.

## Use

```go
w, err := ewf.NewWriter(ctx, ewf.Options{BasePath: `D:\Case\disk`, Size: size, SectorSize: 512,
    Acquired: started, Metadata: ewf.Metadata{"c": "CASE-001", "e": "Examiner", "ov": "Windows PE"}})
// ... io.Copy(w, source) ...
err = w.Close()                     // writes the final sections; Abort() stops without them
written, err := w.Result()          // hashes of every byte written

r, err := ewf.OpenContext(ctx, w.Paths()[0], ewf.ReadOptions{Open: openUncached})
defer r.Close()
v, err := r.Verify(ctx, &written.Digests, 4)   // decode, check structure and hashes
```

Caller metadata keys: `c` case number, `n` evidence number, `a` description, `e` examiner,
`t` notes, `md` model, `sn` serial number, `l` device label, `av` software, `ov` operating
system. The writer adds the dates, compression type and the empty password field.

`ReadOptions.Open` chooses how segment files are opened; geckoimager supplies an opener that
bypasses the Windows file cache so verification re-reads the disk. Each segment stays
open until `Close`. `Verification.SourceMatched` is true only when the expected digests
match and no sectors were substituted.

The reader accepts the layout this package writes, including images from earlier GeckoFE
versions (a `data` section before `done`, `header2` with one category). It checks every
descriptor, table mirror, checksum and chunk bound; it is not a general reader for every
EnCase or FTK variant.

## Test

```powershell
cd components\Go\ewf
go test ./...
$env:EWF_VERIFIER = 'C:\path\to\ewfverify.exe'   # optional: independent libewf verification
$env:EWF_INFO = 'C:\path\to\ewfinfo.exe'         # optional: libewf metadata inspection
go test ./...
go test -run '^$' -fuzz '^FuzzOpen$' -fuzztime 20s
```

## Interoperability status

The layout follows EnCase 6. Checked on 2026-10-26 with
[Test-E01Interop.ps1](../../build/Test-E01Interop.ps1):

| Tool | Result |
|---|---|
| libewf 20260924 (pyewf, [interop/ewfcheck.py](interop/ewfcheck.py)) | geckoimager images with every compression level, single-file and segmented, 512- and 4096-byte sectors: all data read back equal to the source; stored MD5 and SHA-1 equal to the data; case number, evidence number, description, examiner and notes (Unicode included) as entered. The Go `ewf` and `imager` test suites also pass with it as `EWF_VERIFIER`. |
| The Sleuth Kit 4.15.0 (`img_stat`) | Every image recognised as EWF with the right size, sector size and stored MD5. |
| FTK Imager 4.7 | GeckoFE E01s open and Verify Drive/Image matches the acquisition hashes (boot tests, November 2026); verify each new release. |
| X-Ways | A 512 GB GeckoFE E01 in 8 GiB segments opened with no warning, partitions and BitLocker volume shown (November 2026). |
| EnCase, Magnet AXIOM, Autopsy | Not tested (licensed tools; Autopsy uses The Sleuth Kit and libewf as above). |

Both checked tools use libewf, the reference open-source EWF reader; commercial tools have
their own readers, so check them before relying on them.

`interop/ewfcheck.py` prints ewfverify's `ewfverify: SUCCESS` line, so it can stand in for
`EWF_VERIFIER` (through a `.cmd` shim, as the test script does). The recovery tests' check of
libewf's "read errors during acquiry" list needs the real `ewfinfo` (`EWF_INFO`).
