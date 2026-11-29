# GeckoFE — Gecko Forensic Environment for Microsoft Windows Preinstallation Environment (WinPE)

GeckoFE is a WinPE boot environment for digital forensic work. It boots from a USB and by default loads every disk offline and read-only.
The examiner chooses which disks to mount, and acquires disks to RAW or E01 with read-back verification. Disk protection is software-based
(Windows disk attributes), **not a hardware write blocker**.

> [!IMPORTANT]
> A successful build does **not** qualify the image for forensic use. Boot-test every new image before using it on casework.

## Getting GeckoFE

To create GeckoFE boot media you need **GeckoFE Builder**:

1. Download **GeckoFE Builder.zip** from this repository's [Releases](../../releases) and check its SHA-256 against the one in the release notes.
2. Unzip it to a folder on an NTFS drive with at least 15 GB free, for example `C:\GeckoFE Builder`.
3. Install the Windows ADK **10.1.26100.9457** and its WinPE add-on of the same version (Deployment Tools is the only ADK feature needed).
4. Run **GeckoFE Builder.exe**, choose **Yes** at the User Account Control prompt and follow its five steps: Prerequisites, Drivers, FTK Imager, Build, Write to USB.

The `README.md` inside the GeckoFE Builder zip explains each step, adding drivers or a different FTK Imager, and building without the window.

> [!WARNING]
> Boot-test every new stick before using it on evidence.

To build from the source code instead, see [Building](#building).

## Using GeckoFE

1. Start the computer from the GeckoFE USB using the computer's one-time boot menu (often F12). A black menu must then show **Gecko Forensic Environment**; press Enter. If that does not appear, power off at once: the computer is starting from its own disk.
2. In **Disk Tool**, mount the destination disk **read/write**. Evidence disks can be left offline: acquisition works on them as they are.
3. Choose **Continue to desktop** and acquire with **Disk Imager** or FTK Imager.
4. Check the acquisition report beside the image: it must say `COMPLETED AND VERIFIED`.
5. Shut down from the desktop.

**Help** on the desktop explains every tool, loading a missing storage driver, BitLocker and saving diagnostics.

## Repository layout

| Component | Folder | Purpose |
|---|---|---|
| Build script | [Build-GeckoFE.ps1](Build-GeckoFE.ps1), [components/build](components/build/README.md) | Builds and tests everything, creates the image, ISO and GeckoFE Builder. |
| Disk Tool, Disk Imager, BitLocker Unlock, desktop, Help, GeckoFE Builder | [components/C#](components/C%23/README.md) | The Windows programs. |
| geckoimager | [components/Go/imager](components/Go/imager/README.md) | Acquisition engine: RAW and E01 output, hashes, read-back verification. |
| EWF library | [components/Go/ewf](components/Go/ewf/README.md) | E01 writer and verifying reader. |
| geckodisk | [components/Go/disk](components/Go/disk/README.md) | All disk access and the disk protection checks. |
| DisplaySetup | [components/Go/display](components/Go/display/README.md) | Screen resolution and scaling at startup. |
| File Explorer | [components/WinPEExplorer](components/WinPEExplorer/README.md) | File manager with evidence protection and hashing. |
| BitQuery | [components/bitquery](components/bitquery) | Read-only BitLocker and TPM status report (based on bitqueryV2.bat by David Mann). |
| Startup | [components/startup](components/startup/README.md) | Boot sequence (with a diagram of how a session runs). |
| Third-party inputs | [DEPENDENCIES.md](DEPENDENCIES.md) | FTK Imager, drivers, Microsoft components, fonts and icons. |

## Building

On an x64 Windows computer with Windows PowerShell 5.1, the Windows ADK and WinPE add-on
**10.1.26100.9457**, the .NET SDK **10.0.402** (pinned by `components\global.json`) and
Go **1.24 or newer**:

```powershell
# Applications only: build, run every test suite and stage the bundle. No elevation.
.\Build-GeckoFE.ps1 -SkipMedia

# Full image, ISO and boot media, from an Administrator PowerShell.
.\Build-GeckoFE.ps1

# GeckoFE Builder (the folder users build with), add -Zip for the release zip.
.\Publish-GeckoFE.ps1
```

Every build runs all the test suites; none touch a physical disk. See
[components/build](components/build/README.md) for the parameters, steps, tests and the
pinned-input manifest. Never commit evidence, images or casework output to this repository.

## Licensing

GeckoFE's own code is licensed under the [Apache License 2.0](LICENSE); see [NOTICE](NOTICE).
FTK Imager, the drivers, the Microsoft components, the .NET runtime and the fonts are
third-party software with their own terms: see [DEPENDENCIES.md](DEPENDENCIES.md), and
confirm redistribution rights before publishing this repository or the generated media.

GeckoFE is built on Microsoft Windows Preinstallation Environment (WinPE), part of the
Windows Assessment and Deployment Kit (ADK). Thanks to Microsoft for Windows and WinPE.
Microsoft, Windows, Windows PE and BitLocker are trademarks of the Microsoft group of
companies. GeckoFE is not made, endorsed or supported by Microsoft.
