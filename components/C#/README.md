# GeckoFE C# applications

One solution, [GeckoFE.sln](GeckoFE.sln), .NET 10 WinForms (`net10.0-windows`), built
for x64 or ARM64 from the same code. Shared settings are in
[Directory.Build.props](Directory.Build.props); warnings are errors; the SDK is pinned by
[components/global.json](../global.json). Every program calls `UiStartup.Run` first,
which makes it system-DPI-aware, and forms are laid out at 96 DPI and scaled by WinForms
(`Ui.Prepare`). Two rules keep every window right at high DPI (checked at 200%):
build each form's controls between `SuspendLayout()` and `ResumeLayout(false)` (without them
WinForms does not scale the controls), and set a window's own size with `Ui.SizeDialog`, or
`Ui.Px` in `OnLoad` (a `ClientSize` or `MinimumSize` set in the constructor is not scaled).

```powershell
dotnet build GeckoFE.sln -c Release
Tests\bin\Release\net10.0-windows\GeckoFE.Tests.exe <geckoimager.exe> <geckodisk.exe>   # x64 builds of both
```

The build script publishes the four WinPE programs self-contained (ReadyToRun) into one folder,
`X:\Tools\GeckoFE`, together with WinPEExplorer: they share one copy of the .NET runtime.
The image no longer needs .NET Framework for these programs; the WinPE NetFx component
remains only because PowerShell (BitQuery, the diagnostics scripts) requires it. The one
package used is Microsoft's `System.Management` (WMI, for TPM and system information).

All disk access goes through [DiskService](Common/Storage/DiskService.cs), a client for
`geckodisk.exe` ([components/Go/disk](../Go/disk/README.md)): inventory, access changes,
drive letters, boot-disk identification, BitLocker scans and the guard (`Verify`) are
implemented once, in Go. Each program keeps one geckodisk process; the BitLocker scanner has
its own, so a slow disk never delays a safety check.

| Project | Output | Role |
|---|---|---|
| `Common` | `GeckoFE.Common.dll` | `DiskService` (geckodisk client), disk model, Disk Tool pipe protocol, display state, battery status, JSON, logging, paths. |
| `DiskTool` | `DiskTool.exe` | The session: disk protection, mounting, drivers, BitLocker, FTK Imager launch, desktop start. |
| `DiskImager` | `DiskImager.exe` | Acquisition front end for geckoimager. |
| `BitLocker` | `GeckoFE.BitLocker.exe` | Development read-only BitLocker unlock, explicit key display/export and decrypted-partition imaging. |
| `Desktop` | `GeckoFE.Desktop.exe` | The desktop shell (replaces WinXShell). |
| `Help` | `GeckoFE.Help.exe` | Help and About pages for each application; no disk access. |
| `Builder` | `GeckoFE Builder.exe` | GeckoFE Builder's build window (runs on the user's Windows PC, not in WinPE; not in the image). |
| `Tests` | `GeckoFE.Tests.exe` | Console test runner (not deployed). |
| `Preview` | `GeckoFE.Preview.exe` | Renders every dialog to PNG at this PC's DPI: `GeckoFE.Preview.exe <folder>` (set Windows to 200% to check high-DPI layout; not deployed). |

The session log for all of them is `X:\Windows\Temp\GeckoFE.log`.

## Disk Tool

- The startup warning ends with **This image**: the build record (`GeckoFE-Build.json`: version,
  when and where built, GeckoFE Builder or not) and any additions (extra drivers, a replacement
  FTK Imager), highlighted when present.
- At startup every non-boot disk is set **offline and read-only**. Disks change only when
  the examiner chooses *Mount read only*, *Mount read/write* (with confirmation) or
  *Dismount*. If a mount fails and the disk cannot be returned to offline/read-only, the
  error says so and acquisition stays blocked.
- Every 5 seconds, and before any tool runs, it checks that the inventory, each disk's
  identity (device-ID hash, or model and serial) and its access state are exactly as
  approved. A change needs Refresh. The boot media alone may be removed once GeckoFE is running
  (WinPE runs from RAM), even during an acquisition. A disk that then takes its place or its number
  is an ordinary protected disk, and the boot media counts as returned only if it carries the boot tag.
- **Shut down**, beside Continue to desktop, is available from the start, even if the disks could
  not be read, and whenever no tool or disk operation is running.
- **Disk checks** (`DiskChecker`): each disk is checked once, in the background, when it
  first appears (at startup, after Refresh or after loading a driver); *Re-check disk* repeats
  it. The **Encryption** column shows BitLocker, LUKS, FileVault/APFS, a disk-encryption boot
  loader or "Possibly encrypted"; **Hidden** shows an HPA or DCO (amber); **Health** shows the
  disk's SMART / NVMe health (amber Warning, red Failing). *Disk details* lists everything per
  partition and suggests the Retry read policy for a damaged disk. Nothing is mounted or
  changed (see [the disk package](../Go/disk/README.md)).
- **Load driver** opens one window that searches a drive or folder for every INF (class,
  version and provider shown), keeps the ticked ones across searches, and also takes a typed INF
  path; **Load** loads them with `drvload` for this session only, then one results window lists
  each driver as loaded or failed, with drvload's output.
- The boot disk is identified by the boot source drive, the firmware boot device or the
  per-build boot-media tag; it is never changed.
- Other programs reach it through the named pipe `GeckoFE-Session-v3`
  (`Common/Ipc/IpcProtocol.cs`). Desktop shortcuts start a second instance that forwards
  `--launch ftk` or `--shutdown`.
- During an acquisition Disk Imager holds a *lease*: no disk operation can start,
  and each safety check (`flat-check`) re-verifies identity and access off the UI thread.
- It starts the desktop shell and restarts it if it exits (stopping after five exits in
  a minute).

## Disk Imager

Reads the approved disk state from Disk Tool. Read-only disks are offered as sources
and online writable disks' volumes as destinations. It sends one request to geckoimager and
answers each safety request only after Disk Tool and its own inventory, identity and
destination checks pass. Once a check fails, every later request is refused and the
acquisition ends as a safety stop with the report path. geckoimager's exit codes are listed
in [its README](../Go/imager/README.md).

- **Source checks**: choosing a source shows its hidden areas and health; a damaged disk is
  flagged with a suggestion to use the Retry read policy. The report records both.
- **Source re-read** (tick-box, off by default): after the image is verified the source is read
  again and its hashes compared; anything but MATCH is shown as a warning.
- **Verify image...**: re-reads an existing RAW or E01 and compares it with the hashes the E01
  stores and those in its acquisition report; the result can be saved as a text record.

## BitLocker Unlock (development)

The desktop's **BitLocker Unlock** opens the shared-UI application backed by
`geckobitlocker.exe`. Its executable/window, desktop shortcut and taskbar use
[BitLockerUnlock.ico](../icons/BitLockerUnlock.ico).
Select a read-only source approved in Disk Tool, read metadata, choose
a credential and click **Unlock** or press Enter. Unlock stays disabled
until metadata is valid and the required credential is supplied. Metadata-read
failures appear in the status area; Refresh and Read metadata remain available.
Keys remain hidden; show/export is explicit only.
**Image partition** opens Disk Imager with a fixed source and Strict
read policy. There are no source writes or in-place decryption. If a recovery password is available, **Mount read-only** unlocks the volume through `manage-bde` (`Common/Storage/ManageBde.cs`, refused unless the disk is mounted read-only) for File Explorer and FTK Imager; **Lock drive** closes it. There is no direct FTK virtual
drive integration. It replaces FTK Imager Bitlocker, which is no longer in the image.

Initial support is fully encrypted NTFS/version-2 metadata, AES-CBC or AES-XTS
without Elephant Diffuser. The app rejects unsupported layouts. It is a development build that has not yet been forensically
qualified. See the [backend documentation](../Go/bitlocker/README.md)
for credential/key-chain limits, transformed-image semantics, secret-memory limits
and outstanding qualification. No WIM/ISO changes occur until a media build is run.

## Desktop

A full-screen desktop that stays behind all windows, showing the GeckoFE wallpaper
(`wallpaper.jpg` for 16:9, `wallpaper-16x10.jpg` for 16:10, scaled to fill) and the GeckoFE shortcuts
(`Desktop/Shortcuts.cs`), and a taskbar with **Shut down** and **Screenshot** at the left
(Screenshot, or the Print Screen key, saves the whole screen as a PNG in `GeckoFE Screenshots\`
on the writable destination, asking which if there are several, and logs its time and SHA-256
in `screenshots.txt` there; with no destination it saves to X: and warns it is lost at shutdown) (Disk Tool
asks for confirmation, then ends the session safely) and a button per open window;
known programs (FTK Imager, File Explorer, the GeckoFE tools) show their GeckoFE icon. The
tray shows the battery and the clock as `HH:mm:ss GMT|BST` over `dd/MM/yyyy`. Right-click the desktop for
**Display settings**, **System information** (make, model, serial numbers, firmware, processor, the machine clock
against UTC and this image's build record; can be saved to a file) and **Keyboard layout** (switched through `wpeutil
SetKeyboardLayout`; the current one is ticked). The wallpaper appears when the desktop
starts (after the first Continue to desktop). Win+E opens File Explorer. With no Explorer in WinPE, the taskbar
reserves its strip by setting the work area, and minimised windows are hidden until
restored from it. Programs started from the shell are brought to the front (restored if
they open minimised). If the display changes, the shell re-applies the DPI and restarts.

## GeckoFE Builder

Ships at the root of GeckoFE Builder (`Publish-GeckoFE.ps1` publishes it as one self-contained
file) and asks for administrator rights. It is a five-step wizard (Prerequisites, Drivers, FTK Imager,
Build, Write to USB) with Back and Next; Next on Build needs a build made since the last
change, and each result (BUILD COMPLETE or FAILED, USB DISK WRITTEN or WRITING FAILED) is shown
in the page (`ResultBlock`). It:

- on start, checks that every GeckoFE Builder file is present (each pinned input in `clean-inputs.json`
  except FTK Imager's translations, and each file in `engine\app-bundle\bundle.json`) and that its folder's
  path is one the build accepts; otherwise it stops with "Files are missing, so GeckoFE cannot
  be built. Re-download the latest distribution from GitHub." and the missing files;
- checks the prerequisites (each missing one has a Resolved button that re-runs it, except
  administrator rights, which needs the Builder reopened): administrator rights, the ADK Deployment Tools and WinPE add-on (the
  WinPE version is read from `winpe.wim`'s own metadata; it must be 10.0.26100.1), and free
  space ("Free disk space (minimum 15 GB required): 672 GB available");
- manages `extras\`: drivers are chosen with the shared INF picker (`Common\Drivers`; in the Builder,
  one Browse... opens the Windows Open dialog: a folder is chosen by opening it and pressing Open with
  the suggested name "Use this folder" (or picking an .inf in it); a .zip, .cab or .msi download is unpacked into a temporary folder (`DriverArchive`: .NET, `expand.exe`, `msiexec /a`;
  a vendor .exe is never run, its extract commands are shown instead), and Search lists the INF files), checked
  with the build's rules (catalogue beside the INF, an NTamd64 section) and copied as whole
  package folders into `extras\drivers\`; FTK Imager replacements are copied into
  `extras\FTK Imager`;
- runs `engine\Build-GeckoFE.ps1` hidden, with its own `-CleanOutputPath`, and turns its
  console lines (`BuildOutput`) into a step list, progress and the published paths and SHA-256;
- on Cancel stops the build and does what the script's own clean-up would have done: unloads
  `HKLM\GeckoFE_*` hives, discards the mounted image, cleans DISM mount points and deletes the
  workspace;
- **Write to USB** (once `media\` exists): lists only USB disks (`MSFT_Disk` BusType 7) that are
  neither the boot/system disk nor the disk GeckoFE Builder is on, and needs a tick and a confirmation. It
  re-checks the disk's number, serial and size, then DiskPart makes one FAT32 partition (at most
  32 GB, Windows' FAT32 format limit; on GPT the largest partition is used, as DiskPart may add a
  Microsoft Reserved one) and the media is copied and every file's SHA-256 compared. **Partition
  scheme**: GPT (default) boots UEFI computers, including Microsoft Surface, which would not boot
  the MBR layout; MBR makes the partition active and `bootsect /nt60` adds BIOS boot code, for
  legacy-BIOS computers (UEFI boots either from `\EFI\Boot`);
- reads the qualified WinPE version and tested ADK release from its `clean-inputs.json`,
  the same values the build script enforces.

GeckoFE Builder keeps everything the build uses in `engine\` (the build script, `components\`,
`app-bundle\`, and after a build `build\` and `backups\`); `extras\`, `media\` and the ISO are
in the GeckoFE Builder folder beside `GeckoFE Builder.exe`. Its log is `engine\build\logs\GeckoFE-Builder.log`.
`--builder <folder>` runs it against another GeckoFE Builder folder (for testing).

## DisplaySetup

DisplaySetup is now Go; see [its README](../Go/display/README.md). The desktop's Display
settings dialog gets its modes and DPI steps from `DisplaySetup /list`, and the GeckoFE
windows read the DPI it chose from `X:WindowsTempGeckoFE-Display.json`.

## GeckoFE Help

`GeckoFE.Help.exe [section]` shows a page for each application, with About and Contact. The text is in
[HelpText.md](Help/HelpText.md), built into the program; the file explains its markup (steps, bullets,
two-column tables, Warning and Note boxes, **bold** and `controls`), and a test checks it. [HelpPage.cs](Help/HelpPage.cs)
draws each page with WinForms text drawing only, capped at a comfortable line length. A second start switches the open window to that section. It touches
no disks, so it can stay open during an acquisition. `HelpAccess.Attach(form, section)` (Common/Ui) adds the
small ? at a window's top right and F1; give that window's top text a right margin of `HelpAccess.TextMargin`.
