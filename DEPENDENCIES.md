# Dependencies

GeckoFE includes third-party software, and building it needs a few tools on the build
computer. Nothing is downloaded during a build.

## Third-party software included

None of this is covered by GeckoFE's Apache licence; each part keeps its owner's terms.

| Software | Owner and terms | Folder | In the image |
|---|---|---|---|
| FTK Imager 4.7.3.81 | Exterro (`ADG_EULA.rtf`, and the `LGPL` folder for its open-source parts) | `components/FTK Imager` | `X:\Tools\FTKImager\FTK Imager` |
| FTK Imager support DLLs: Windows video and audio DLLs, Visual C++ runtimes | Microsoft | `components/FTK Imager support` | Added to the FTK Imager folder |
| Driver packages: storage, platform, touchpad and Microsoft Surface Pro 9 drivers | Each driver's vendor (notices in the packages) | `components/drivers` | Added to the image's driver store |
| `ExplorerFrame.dll` (FTK Imager's folder browser) | Microsoft | `components/shell/System32` | `X:\Windows\System32` |
| TPM PowerShell module (used by BitQuery) | Microsoft | `components/powershell` | The PowerShell modules folder |
| BitQuery (`BitQuery.bat`) | Based on bitqueryV2.bat by David Mann (Control-F); the credit is kept in the script and in Help > About | `components/bitquery` | `X:\Tools\GeckoFE` |
| File Explorer icon (`FileExplorer.ico`) | Microsoft artwork | `components/icons` | `X:\Tools\GeckoFE\App Icons` |
| Open Sans font | The Open Sans Project Authors, SIL Open Font License 1.1 (`OFL.txt`) | `components/fonts` | Registered as the interface font |
| .NET 10 runtime | Microsoft, MIT licence | Restored by the .NET SDK | `X:\Tools\GeckoFE` |
| Windows PE | Microsoft | From the Windows ADK on the build computer | The whole image |

Keep the original notices with any copy. Review each owner's terms before sharing this
repository or the boot media.

## Needed to build

| Tool | Version | Needed for |
|---|---|---|
| Windows ADK: Deployment Tools and the WinPE add-on | **10.1.26100.9457** (September 2026); its base `winpe.wim` must be 10.0.26100.1 | Every build, including with GeckoFE Builder |
| .NET SDK | **10.0.402** or a later 10.0.4xx patch (`components/global.json`) | Building from source |
| Go | **1.24** or newer | Building from source |

The build adds these WinPE optional components (with their en-US packs) from the ADK:
WMI, NetFx, Scripting, PowerShell, DismCmdlets, SecureStartup, StorageWMI and HTA.

## Checked on every build

Every file in the folders above is checked byte for byte against
[components/build/clean-inputs.json](components/build/clean-inputs.json): a missing,
extra or changed file stops the build. To change one on purpose, replace the files, run
`components\build\Update-CleanInputManifest.ps1` and review the change to the manifest.
Files staged into the image also lose the Mark of the Web (the `Zone.Identifier` stream a
download adds), so nothing on the boot media looks downloaded.

Driver packages must stay exactly as their vendor made them: the signed catalog (`.cat`)
covers the INF's bytes, so even a line-ending change breaks the signature
([.gitattributes](.gitattributes) keeps them byte for byte). The build also refuses two
storage drivers that claim the same hardware, because Windows would choose between them
by date rather than version.

## Details

**FTK Imager support DLLs:** Windows `avifil32.dll` 10.0.26100.7309, `msacm32.dll`
10.0.26100.7019, `msvfw32.dll` 10.0.26100.1150 and `rpcrt4.dll` 10.0.18362.1237; Visual C++
`msvcp80`/`msvcr80` 8.0.50727.6195, `msvcp90`/`msvcr90` 9.0.30729.4148,
`msvcp100`/`msvcr100` 10.0.40219.325, and `msvcp140`, `vcruntime140`, `vcruntime140_1` and
`mfc140u` 14.27.29112.0. They are kept apart from FTK Imager so a replacement FTK Imager
(`extras\FTK Imager`) gets them too; a DLL the chosen FTK Imager already has is not replaced.

**Drivers:** storage (Intel RST VMD 19.5.2, Intel AHCI, AMD RAID, Broadcom MegaRAID, UFS,
Realtek card reader), AMD and Intel platform (GPIO, I2C, SPI, UART, PSP), Synaptics and ELAN
touchpads, and for the Microsoft Surface Pro 9 (Intel) the Surface Serial Hub, Battery,
Integration and Type Cover drivers and the Intel Touch Host Controller for its touchscreen,
from Microsoft's SurfacePro9_Win11_22631_26.091.15297.0.msi.

**`ExplorerFrame.dll`:** 10.0.26100.8972, with its en-US MUI.

**TPM module:** `Microsoft.Tpm.Commands.dll` 10.0.26100.1 from the build host's
`C:\Windows\Microsoft.NET\assembly\GAC_64\Microsoft.Tpm.Commands\v4.0_10.0.0.0__31bf3856ad364e35`
(SHA-256 `286F5D85F154E3FB21D670F8A35FC5ADE2087F1E34F3700C1967ECCAC83D9403`). The manifest is
the host's `TrustedPlatformModule.psd1` with one edit, `ModuleToProcess="Microsoft.Tpm.Commands.dll"`,
so the module loads without the GAC. The DLL must reach the image without the Mark of the Web:
.NET Framework refuses a marked assembly (`0x80131515`), and `Get-Tpm` then fails to load in WinPE.
Unzipping a downloaded GeckoFE Builder marks every file, and up to GeckoFE 1.0.1 the mark was copied
into the image; since 1.0.2 the build removes it from every staged file. BitQuery falls back to
WMI (`Win32_Tpm`) if `Get-Tpm` still cannot run. Do not run the module's changing commands on
evidence hardware.

**File Explorer icon:** extracted from the build host's `explorer.exe` (icon 0, 16/32/48/256
pixels; SHA-256 `CBE48961DCEADC9822C4B86481DD782D19065686E3C97D3067E21E8C44468882`). It must
equal `components/WinPEExplorer/src/WinPEExplorer.App/WinPEExplorer.ico`.

**Open Sans:** Regular, Bold, Italic and Bold Italic, from github.com/googlefonts/opensans.
`Segoe UI` is mapped to it, so title bars and message boxes use it too; Segoe UI itself is
Microsoft's and is not included.
