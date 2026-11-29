# Building the GeckoFE image

[Build-GeckoFE.ps1](../../Build-GeckoFE.ps1) at the repository root drives the
build; [CleanImage.ps1](CleanImage.ps1) holds the image functions it uses, which the
fixture tests in this folder exercise without servicing a real image.

## Usage

```powershell
.\Build-GeckoFE.ps1 -SkipMedia      # applications, tests and bundle only; no elevation, no ADK
.\Build-GeckoFE.ps1                 # full image (Administrator PowerShell)
```

| Parameter | Meaning |
|---|---|
| `-SkipMedia` | Stop after building, testing and bundling the applications. |
| `-SkipTests` | Skip the Go, C# and WinPEExplorer test suites. |
| `-CleanOutputPath <path>` | Workspace for a full build. It must not exist; the default is `build\clean-<id>`. Deleted after successful publication. |
| `-GoExecutable <path>` | Go compiler to use; default `go.exe` on PATH, then `Program Files\Go\bin\go.exe`. |
| `-AppBundle <folder>` | Use a prebuilt application bundle instead of compiling: no Go or .NET SDK needed. The folder must match its `bundle.json` exactly (see *Building with additions*). Not with `-SkipMedia`. |
| `-AdditionsFolder <folder>` | Add extra drivers and a replacement FTK Imager (see *Building with additions*). Not with `-SkipMedia`. |

If script execution is blocked, run it as
`powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Build-GeckoFE.ps1`.

## Steps

| # | Step | What happens |
|---|---|---|
| 1 | Preflight | Finds Go and dotnet; for a full build also checks elevation, the ADK and its optional components, that the base `winpe.wim` is 10.0.26100.1, every pinned input, and that no two storage drivers claim one hardware ID. |
| 2 | Applications | Builds `geckoimager.exe`, `geckodisk.exe` and `DisplaySetup.exe` (Go, `CGO_ENABLED=0`) and the C# solution; then runs every test suite on the build host. |
| 3 | Bundle | Publishes the C# programs and WinPEExplorer self-contained (ReadyToRun) for `win-x64` into `build\app-bundle-x64` — everything that becomes `X:\Tools\GeckoFE`, with one shared .NET runtime (a shared file that differs between the two solutions stops the build) — adds the Go tools, BitQuery and icons, writes a new boot-media GUID to `BootMedia.id`, and checks every `.exe`/`.dll` is x64 (managed IL may be neutral). |
| 4 | Workspace | Runs `copype amd64` into the workspace and mounts its `boot.wim`. |
| 5 | Customise | Stages the bundle, startup files, FTK Imager (without its `langs\` translations, about 20 MB per copy; the English interface is built in), ExplorerFrame and the TPM module (each file hash-verified), installs the Open Sans interface font, removes WinPE's Segoe UI files and the other fonts nothing uses, injects and verifies the drivers, installs the optional components, cleans the component store (`/StartComponentCleanup /ResetBase`), applies the offline registry settings, and writes the build record `X:\Tools\GeckoFE\GeckoFE-Build.json`. |
| 6 | Media | Commits the image and re-exports `boot.wim` with maximum compression (a commit only appends, so removed files still take space until exported), removes the boot manager's East Asian fonts and other-language folders from the media (about 33 MB; English stays), sets the GeckoFE boot menu in both boot stores (`Set-CleanBootMenu`: one entry, "Gecko Forensic Environment", in the black text boot menu, no timeout, no tools, and F8 advanced options and the F10 options editor turned off, checked after it is set), writes `GeckoFE-BootMedia.id` and `GeckoFE-Build.json` to the media root, creates the ISO with `MakeWinPEMedia`, and publishes `media\` and `GeckoFE_x64.iso`. |

With `-AppBundle`, steps 2 and 3 become one step that verifies the prebuilt bundle against
its `bundle.json`, copies it and writes a new `BootMedia.id`.

Each step prints one line with its result and duration; all tool output goes to
`build\logs\GeckoFE-x64-build-<id>.log`. On failure the console shows the error and the
failing tool's last 30 output lines, keeps the workspace for inspection, and — whatever
stopped the build, including Ctrl+C — discards a mounted image.

## Building with additions

An image with additions (extra drivers, another FTK Imager version) is built from a
prebuilt bundle and an extras folder, without compiling anything:

```powershell
.\Build-GeckoFE.ps1 -AppBundle .\app-bundle -AdditionsFolder .\extras
```

- **Prebuilt bundle.** Every bundle build writes `bundle.json` (version, architecture, .NET
  version and the SHA-256 of every file except `BootMedia.id`, which is new for each image).
  `-AppBundle` refuses a bundle with a changed, missing or unlisted file, or one built for
  another processor.
- **Extras folder.** Each part is optional:

  | Folder | Use |
  |---|---|
  | `extras\drivers\` | Driver packages added after the standard ones. Each INF needs its catalogue (`CatalogFile`) beside it and an `NTamd64` section; the storage-conflict check covers standard and extra drivers together. |
  | `extras\FTK Imager\` | Replaces the bundled FTK Imager; must contain `FTK Imager.exe`. |

  Extras files are checked but not pinned; the build record lists each one with its hash.
- **GeckoFE Builder.** `.\Publish-GeckoFE.ps1 [-Zip] [-SkipBuild]` builds and tests the
  applications, publishes GeckoFE Builder (one self-contained file), verifies the inputs and
  bundle, and assembles `release\GeckoFE Builder\`: `GeckoFE Builder.exe` (the
  window users build with; see [the C# README](../C%23/README.md)), the README from
  [builder](builder) for staff (it also explains the `extras` folder), the licence files, an
  empty `extras\drivers\`, and `engine\` with everything the build uses: the build script,
  `components\build\` (`CleanImage.ps1`, `clean-inputs.json`), the pinned input folders and
  `app-bundle\` (without `BootMedia.id`). It then re-verifies the assembled GeckoFE Builder; a failure
  removes it. In GeckoFE Builder (an `app-bundle\bundle.json` beside the script and no `components\C#`)
  the build script uses `app-bundle\` and the `extras\` folder above `engine\` by default, so it runs with no
  options, and `-SkipMedia` is refused. It publishes `media\` and the ISO in the GeckoFE Builder folder,
  above `engine\`; its logs, workspace and backups stay in `engine\`.
- **Build record.** `GeckoFE-Build.json` (in `X:\Tools\GeckoFE` and on the media root) records
  the GeckoFE and .NET versions, build time, computer and ID, WinPE version, whether the bundle
  was prebuilt or compiled and its hash, the standard inputs' hash, and the additions.

## Offline registry settings

`Set-CleanRegistry` loads each hive once and reads every value back:

- **SYSTEM**: `SanPolicy=3` (new disks offline) and `NoAutoMount=1` in the current and
  default control sets; UK time zone (`GMT Standard Time`) with automatic daylight saving.
- **SOFTWARE**: FTK viewer runtime checks; ExplorerFrame folder-browse control; text
  files open in Notepad; folders and drives open in WinPEExplorer (there is no
  `explorer.exe`); registration of Open Sans, and `Segoe UI` mapped to Open Sans in `FontSubstitutes`.
- **DEFAULT and the default user**: UK regional formats and keyboard; a 96-DPI baseline
  that DisplaySetup raises at boot; no window animation.

## Publication

`Publish-CleanMedia` stages copies next to the published outputs, verifies them, moves
the existing `media\` and ISO into `backups\media-<id>\` (with the inputs manifest), then
promotes the new pair; if promotion fails, the previous pair is restored. A lock file
prevents concurrent publication. The whole `media\` folder is replaced, so never keep
other files in it. Backups are not deleted automatically.

## Pinned inputs and line endings

`clean-inputs.json` records the SHA-256 of every file under the input folders listed in
`CleanImage.ps1` (`$script:CleanInputRoots`). Refresh it only after reviewing a deliberate
change:

```powershell
.\components\build\Update-CleanInputManifest.ps1
git diff components/build/clean-inputs.json
```

The manifest also records the qualified base `winpe.wim` version (`WindowsVersion`, which the
build insists on) and the ADK release it was tested with (`AdkRelease`, shown and recorded);
GeckoFE Builder reads both from its own copy. Requalifying against another ADK is
`Update-CleanInputManifest.ps1 -WindowsVersion <winpe.wim version> -AdkRelease <release>`.

The hashes are of the files as checked out. [.gitattributes](../../.gitattributes) keeps
project scripts CRLF and stores vendor folders byte for byte, so a fresh clone produces
the same bytes.

## Fixture tests

```powershell
.\components\build\Test-CleanImage.ps1          # inputs, staging, registry, publication, drivers
.\components\build\Test-TimeZone.ps1            # offline UK time-zone provisioning
```

Every build runs both in step 2, after the Go, C# and WinPEExplorer tests (`-SkipTests`
skips them). They use synthetic folders and a private `HKCU` key; they do not run DISM, load hives or
open disks. `Test-CleanImage.ps1` also verifies the real pinned inputs and the staged
TPM module's Microsoft signature.

### E01 compatibility with other tools

```powershell
.\components\build\Test-E01Interop.ps1 -Python <python.exe> [-PyewfPath <folder>] [-ImgStat <img_stat.exe>] [-GoTests]
```

Makes E01 images with the real `geckoimager.exe` (file-test mode) for every compression level,
single-file and segmented, 512- and 4096-byte sectors, and checks each with libewf
([interop/ewfcheck.py](../Go/ewf/interop/ewfcheck.py): every byte, the source and stored MD5,
SHA-1 and SHA-256, the case metadata) and, with `-ImgStat`, The Sleuth Kit. `-GoTests` also runs
the Go ewf and imager tests with libewf verifying every image they write. Python needs pyewf:
`pip install libewf-python`, or the wheel's contents in a folder passed as `-PyewfPath` (the
Python "embeddable" zip from python.org works without installing anything). Sleuth Kit's
Windows zip provides `img_stat.exe`.

## After building

Boot-test the image on the target hardware before casework: disk protection and boot
media identification, the display scaling, Disk Imager RAW and E01 acquisitions
(including a cancelled one), FTK Imager's hex/text viewer, WinPEExplorer on evidence
and destination volumes, and the storage diagnostics on each machine model.
