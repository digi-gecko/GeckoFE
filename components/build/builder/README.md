# GeckoFE Builder

GeckoFE Builder builds a customisable GeckoFE bootable USB/ISO.

GeckoFE will deploy with FTK Imager 4.7.3.81, the GeckoFE programs (Disk Tool, Disk Imager, BitLocker Unlock, File Explorer, BitQuery and Help) and a curated set of standard drivers and startup files.

During the build process you may add additional drivers and/or a different FTK Imager version.

> **Boot-test every new image before using it on evidence.**

# Building a GeckoFE Image

## Build Prerequisites

1. A Windows 10 or 11 PC with a minimum of 15 GB of free disk space, on an **NTFS** drive (such as C:). Windows cannot build the image on an exFAT or FAT32 drive, which many external drives and USB sticks use.

2. User account with administrative permissions.

3. The Windows ADK, version %ADK_RELEASE%, and its WinPE add-on of the **same** version.

   > Download them both from <https://learn.microsoft.com/windows-hardware/get-started/adk-install>.
   > If the download page suggests a newer version, use the "previous versions" list to get the correct version.
   > GeckoFE is tested with version %ADK_RELEASE% only; the build checks the version and refuses any other version.
   > During the ADK installation you only need to tick **Deployment Tools** and can accept just the default options for the WinPE add-on.

4. PowerShell (built into Windows), if building manually.

## Building with GeckoFE Builder

1. Unzip GeckoFE Builder to a folder, for example `C:\GeckoFE Builder`.

2. Run **GeckoFE Builder.exe** and choose **Yes**, if prompted by User Account Control.

   > GeckoFE Builder checks on launch that none of its files are missing and raises an error if any are. Every file's hash is verified again when the build starts.

3. GeckoFE first checks that all the build prerequisites are present before proceeding. Click **Next >** to continue.

   > Fix any missing prerequisites as required and click its **Recheck** button (the circular arrow) to run that check again.

4. Additional drivers can be added to the built GeckoFE image.

   To add drivers, press **Add drivers...**, then **Browse...**, and either:
   - open the folder the drivers are in and press **Open** with the suggested name "Use this folder"; or
   - choose a `.zip`, `.cab` or `.msi` driver download: it is unpacked for you, nothing is installed.

   Each driver must be:
   - extracted (an `.inf` file with its `.cat` and `.sys` files beside it), or in a supported download format: `.zip`, `.cab` or `.msi`;
   - for 64-bit Windows (x64);
   - signed: the `.inf` must name a `.cat` file that is beside it.

   For vendor executable (`.exe`) installers, GeckoFE Builder does not run the executable; these must first be unpacked/extracted before being added to GeckoFE. The builder shows the unpacking/extraction command for vendors including Dell, HP, Intel and Lenovo. Once unpacked/extracted, the driver can be added using **Browse...** and selecting the unpacked/extracted folder.

   Press **Search**, tick the INF files you wish to add, then press **Add**. They are copied into the `extras\drivers` folder and preserved for later builds. A driver that does not meet the rules above is not added, and a message says why.

   > The build stops if two storage drivers (standard or extra) claim the same hardware ID, because Windows would then choose between them by date. Keep only one of them.

   > To remove a driver, select it in the table and click **Remove**.

   > Drivers can also be temporarily loaded into a running GeckoFE using the Disk Tool's **Load driver** option, but they only persist until GeckoFE is shut down.

5. GeckoFE deploys with FTK Imager 4.7.3.81. To use a different FTK Imager version:

   1. Install that version of FTK Imager on this computer (or any Windows computer) with its normal installer. GeckoFE Builder cannot use the installer `.exe` itself: it never runs installers.
   2. Click **Choose folder...** and select the folder FTK Imager was installed to, the one containing `FTK Imager.exe`. Depending on the version, this is `C:\Program Files\AccessData\FTK Imager` or `C:\Program Files\Exterro\FTK Imager`.

   GeckoFE Builder copies it into the `extras` folder and keeps it for later builds. You can uninstall FTK Imager from this computer afterwards if you wish.

   > Click **Use default** to reset FTK Imager back to the provided version.

   > The replacement must be a 64-bit (x64) FTK Imager. GeckoFE runs 64-bit Windows PE, which cannot run 32-bit programs, so GeckoFE Builder refuses a 32-bit one (such as FTK Imager 3.3).

6. Pressing **Build** starts the build process. This can take several minutes to complete depending on the selections made in previous steps. The build process can be cancelled using **Cancel**, which discards the partly built image.

7. Once the build finishes GeckoFE will display:
   - the ISO name and file location;
   - the ISO SHA-256 value (**Copy SHA-256** copies it).

   > The ISO and `media` folder are saved in the GeckoFE Builder folder. Previous builds are kept in `engine\backups\`.

8. Press **Next >** to write the bootable image to a USB disk.

   - The USB disk must be a minimum of 1 GB, and all its contents will be erased.
   - GeckoFE Builder verifies every written file against the build by its SHA-256.

### Build Failures

Should the build fail, review the log files stored in `engine\build\logs\` by clicking **Open log**. Contact the maintainer for support in diagnosing the issue.

## Manual Build

> Requires PowerShell

1. Unzip GeckoFE Builder to a folder, for example `C:\GeckoFE Builder`.

2. (Optional) Copy drivers and/or FTK Imager into `extras\`.

   > Put each driver in its own folder under `extras\drivers\`.

   Each driver must be:
   - extracted (an `.inf` file with its `.cat` and `.sys` files beside it); the build does not unpack `.zip`, `.cab` or `.msi` files, so extract them first;
   - for 64-bit Windows (x64);
   - signed: the `.inf` must name a `.cat` file that is beside it.

   Vendor executable (`.exe`) installers must first be unpacked/extracted. Once unpacked/extracted, the driver can be copied into the folder.

   The build stops if two storage drivers (standard or extra) claim the same hardware ID. Keep only one of them.

   > A replacement FTK Imager must be in `extras\FTK Imager\`, with `FTK Imager.exe` directly inside it, and be 64-bit (x64); the build stops on a 32-bit one. Install FTK Imager first, then copy the contents of its installed folder (for example `C:\Program Files\AccessData\FTK Imager`).

3. Open an elevated **Terminal** (right-click the Start button and choose **Terminal (Admin)**).

4. Run:

   ```powershell
   cd "C:\GeckoFE Builder\engine"
   powershell -NoProfile -ExecutionPolicy Bypass -File .\Build-GeckoFE.ps1
   ```

   > The build script, and everything it uses, is in the `engine` folder. Leave its contents as they are.

5. The build writes `GeckoFE_x64.iso` and the `media\` folder in the GeckoFE Builder folder (logs are in `engine\build\logs\`, previous builds in `engine\backups\`). To write it to a USB disk, open GeckoFE Builder and, on the Build step, press **Next >** to write the existing build without building again.

## Starting from the USB

When you start a computer from the USB disk, a black menu must show **Gecko Forensic Environment**. Press Enter; it waits until you do.

> **If that menu does not appear, power off at once:** the computer is starting from its own
> disk, which changes the evidence.

## Build Log

Every GeckoFE image contains a `GeckoFE-Build.json` (on the USB root and inside the image). The log lists when and where it was built and every addition with its version and SHA-256 hash.
