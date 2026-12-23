<!--
GeckoFE Help text. Edit this file to change Help; it is built into GeckoFE.Help.exe.

  # Page title {#id}       a page in the Help list (the id is used by the ? buttons; keep it)
  ## Heading               a heading. Every application page needs Description, Instructions and Troubleshooting
  plain text               a paragraph; lines next to each other join up, a blank line starts a new paragraph
  1. text                  a numbered step (the numbers are drawn for you)
  - text                   a bullet
  | Term | Meaning |       a two-column table row
  > Warning: text          an amber warning box; more lines starting with > continue the box
  > Note: text             a blue note box
  > - text                 a bullet inside a warning or note box
  **text**                 bold, for example the lead-in of a troubleshooting bullet
  `text`                   a button, menu item or key, shown highlighted
  {build}                  (About only) this image's version and build record

A line that starts with two spaces continues the step or bullet above it.
A build test checks this file: every page has its parts, and the ? buttons find their pages.
-->

# Disk Tool {#manager}

## Description

This tool controls which disks can be accessed during your GeckoFE session.

When the session starts every disk (except for the GeckoFE USB drive) is automatically set to **offline** and **read-only**.

The tool runs continuously in the background, re-checking disk states every 5 seconds to ensure they remain exactly as you approved.

Nothing changes until you explicitly choose to alter a disk's state. Only mount a disk as **read/write** when you specifically intend to change its contents.

> Warning: **Important forensic restrictions.** 
>This relies on Windows disk settings, not a physical hardware write-blocker. Software that writes to disks directly can bypass it.
> Do not use DiskPart, Windows Disk Management, or Device Manager's Scan for hardware changes. These can override the utility's automated state tracking or alter disk evidence.
> Always follow standard forensic procedures and manually confirm each disk's access state before using it.

## Instructions

1. Boot from the GeckoFE USB using its boot menu. A black menu must then show **Gecko Forensic Environment**: press `Enter`. If that menu does not appear, power off at once: the computer is starting from its own disk.
2. Read the startup warning and press `Continue`.
3. Review the disk table. Check that every expected disk is listed, including the internal disk.
4. If the internal disk is missing, you may need to load the relevant driver file. Follow the steps below in the **Load Driver** section.
5. If you have connected a disk later in the process and it has not yet appeared, click `Refresh` to refresh the disk table.
6. Right-click the destination disk and choose `Mount read/write`. Its data can now be changed and the access text will turn red to denote the **read/write** status.
7. If you need to browse evidence or run BitQuery, right-click the evidence disk and choose `Mount read only`. Acquisition does not need the source to be mounted.
8. Once all the disks are mounted as required, choose `Continue to desktop`.

> Note: Right-click a disk for all the disk actions: `Mount read only`, `Mount read/write`, `Dismount`, `Disk details` and `Re-check disk`. To mount several disks together, select them first (`Ctrl`+click), then right-click one of them and select the required mount option.

## Load Driver

`Load driver` loads an extracted driver: an .INF file with its .cat and .sys files beside it, for 64-bit Windows (x64). It does not open .zip, .cab, .msi or a vendor .exe: extract them first on another computer, as below. Never extract or install anything on the exhibit.

1. Use another computer to find and download the driver for the computer's storage controller.
2. If the download is a .zip, .cab, .msi or .exe, extract it (see **Extracting a driver download** below). Keep each .INF file together with its .cat and .sys files.
3. Save the extracted driver files onto a destination disk.
4. Mount the disk containing the driver files as `read only` within the GeckoFE Disk Tool. Read only is enough to load a driver.
5. Click the `Load driver` button.
6. Select the disk containing the driver files from the drop down, and choose `Search`.
7. Tick the .INF file and choose `Load`. Multiple .INF files can be selected at once.
8. The results window says whether the driver was loaded successfully or encountered errors.
9. If the driver loaded successfully, the disk table will refresh and the internal disk should now be displayed.

> Note: A loaded driver lasts for this session only. To have it every time GeckoFE starts, add it in GeckoFE Builder (step 2, `Add drivers...`) and build a new image: the Builder `Add drivers...` step can open .inf, .zip, .cab and .msi drivers.

## Extracting a driver download

Do this on another computer, never on the exhibit. In the commands, replace `driver.cab/driver.msi/driver.exe` with the driver filename and `C:\Drivers\Unpacked` with an empty destination folder of your choice.

| .zip | Right-click it, choose `Extract All...`, then `Extract`. |
| .cab | In a Command Prompt, navigate to the folder where the .cab file is stored and type: `expand -R driver.cab -F:* C:\Drivers\Unpacked` |
| .msi | In a Command Prompt, navigate to the folder where the .msi file is stored and type: `msiexec /a driver.msi /qb TARGETDIR=C:\Drivers\Unpacked` |
| .exe (Dell) | In a Command Prompt, navigate to the folder where the .exe file is stored and type: `driver.exe /s /e=C:\Drivers\Unpacked` |
| .exe (HP) | `driver.exe /e /f C:\Drivers\Unpacked /s` |
| .exe (Intel) | `driver.exe -extract C:\Drivers\Unpacked` (older packages: `-a -p C:\Drivers\Unpacked`) |
| .exe (Lenovo) | `driver.exe /VERYSILENT /DIR=C:\Drivers\Unpacked /EXTRACT=YES` |
| .exe (others) | Look on the download page for an extract option, or download the driver as a .zip, .cab or .msi instead. |

If `Search` finds no .INF files on the disk, it may hold the file in one of the above types rather than the extracted driver: extract it first, as above.

## Disk table

| Access | **Read-only / offline** is default. **Read-only / mounted** can be browsed but protected from changes. **Read/write / mounted** can be changed and the Access status will be displayed in red. |
| Encryption | BitLocker, LUKS, FileVault/APFS, a disk-encryption boot loader, or Possibly encrypted. |
| Hidden | An HPA or DCO found on the disk, shown in amber. Unknown, also in amber, means the disk supports them but they could not be read (often through a USB dock). n/a means the disk type has none, such as NVMe. |
| Health | SMART or NVMe health. Warning is amber and Failing is red. Unavailable means the disk or its USB adapter does not report it. |

`Disk details` (on the right-click menu) shows the Encryption, Hidden or Health details for each partition. `Re-check disk` runs the checks again on that disk.

## Troubleshooting

> Warning: **The computer switched itself back on after Shut down and started its own operating system.** Some laptops do this while USB devices (a hub, USB sticks or disks) are still connected. It is a firmware setting, which GeckoFE cannot change and which must not be changed on an exhibit.
> After `Shut down`, wait for the screen to go off, then disconnect every USB device and the charger straight away. If it starts again, hold the power button until it turns off, and record it in your notes.

- **The internal disk is not listed:** Follow the steps above in the **Load Driver** section. Drivers load for this session only. If it still does not appear, save GeckoFE.log (see Diagnostics): it lists the storage controllers and the driver each is using.
- **A red Protection check message appears:** A disk changed from what you approved. Read the message, which names the disk, then press `Refresh` and check the disk table before continuing.
- **A disk was connected or disconnected:** The message names the disk. Only the GeckoFE USB may be removed. Check your connections, then press `Refresh` in Disk Tool. Other windows, such as BitLocker Unlock, work again after that.
- **Read-only protection was removed:** A disk became writable. Press `Refresh` to restore protection, and find out what changed it before relying on that disk again.
- **An error about inventory or disk access:** This may be a USB hub or another external device. Remove it, source an alternative, and reboot into GeckoFE.
- **Tools remain locked until every disk can be identified:** The message names the disk. Remove it or resolve the fault, then press `Refresh`.
- **Cannot positively identify boot media:** The error lists each removable disk checked. Check the GeckoFE USB was created by GeckoFE Builder. If a USB identical to the GeckoFE USB is inserted it may cause this error. Once booted into GeckoFE and the disk table has finished loading, the GeckoFE USB can be disconnected and then click `Refresh` to resolve this error.
- **You need to shut down before reaching the desktop:** Choose `Shut down` at the bottom of the window. It works even if the disks could not be read.
- **Health is Unavailable or hidden areas are Not checked on a USB disk:** Many USB adapters do not pass these commands through. This is normal.

# Disk Imager {#imager}

## Description

This tool acquires a whole disk to an E01 or RAW forensic image, generating MD5, SHA-1, and SHA-256 hashes simultaneously.

Once the acquisition completes, the finished image is hashed and must reproduce all three hashes to be verified.

To protect existing evidence, output folders are never overwritten. Any failed or cancelled partial acquisitions are retained on the destination disk.

> Warning: **Important forensic restrictions.**
> Ensure the source disk remains **offline** or **read-only** in Disk Tool throughout the entire process.
> Do not disconnect any drives, hubs, or the power adapter while an acquisition is running. If a disk state changes mid-process, Disk Imager will immediately halt to protect evidence integrity.

## Instructions

1. Open Disk Tool, check the hidden areas and health information for the evidence source disk; the report records them too.
>Note: You do not need to mount the source disk in Disk Tool before acquiring it. Disk Imager can read offline read-only disks directly.

  2.  In Disk Tool mount the destination disk as `read/write`. 
2. Open Disk Imager and fill in the five required case details: **Case Number**, **Evidence Number**, **Unique Description**, **Examiner**, and **Image Name**. Notes are optional.
3. Select the source disk from the list.
4. Select the output volume. (A folder using the **Image Name** will be created there automatically).
5. Choose the format: **E01** is a compressed forensic format that can be split into segments; **RAW** is a single uncompressed file.
6. Leave the Read Policy set to **Strict** unless the source disk has known bad sectors.
7. Tick `Source re-read` if you want the source disk read a second time afterwards to confirm it did not change during acquisition. Note that this will double the total acquisition time.
8. Ensure the computer's charger is connected, then click `Acquire`.
9. When the acquisition finishes, check the completion window (see **Completion window** below). The report file records the same **Final Status** and hashes.

## Completion window

When an acquisition finishes, a window opens with the result. Read it before you close it.

1. Check the heading. 
    **COMPLETED AND VERIFIED** in green means the image was read back from the destination disk and all three hashes match.
    An amber heading with a warning icon needs attention, and the completion window will give an explanation for the warning beneath.
3. Check the details: **Image**, **Report**, **Source** (disk number, model, serial and capacity), **Size**, **Source re-read** (if ticked) and **Time taken**.
4. Check the hashes. The acquisition hashes were calculated while reading the source. The verification hashes come from re-reading the image, and each should say `MATCH`.
5. If required, choose `Copy` to copy everything in the window, then `Close`.

> Note: The report file holds the same result and hashes. The window completion window does not open when an acquisition is cancelled or stopped: check the status line and the report.

## Report Final Status

| COMPLETED AND VERIFIED | The image was successfully read back and all three hashes match. |
| ACQUIRED WITH READ ERRORS | The Retry policy encountered unreadable sectors and replaced them with zeros. Every affected sector is listed in the report. |
| INTERRUPTED - NOT VERIFIED | The acquisition was manually cancelled before completion. |
| STOPPED BY DISK SAFETY CHECK - NOT VERIFIED | A connected disk changed state or disconnected during the acquisition. The resulting image is not verified. |
| SOURCE READ ERROR - NOT VERIFIED | The **Strict** policy stopped at the first sector it could not read. Start a new acquisition with **Retry** policy selected. |
| FAILED - NOT VERIFIED | The acquisition failed for another reason, for example the destination disk became full or the source disk disconnected. The report records the error. |

## Verify image

The `Verify image` function re-reads an existing RAW or E01 file and compares its calculated hashes against the hashes stored inside the E01 metadata and the accompanying report. The verification result can be saved as a separate text record.

## BitLocker decrypted partition

This mode acquires the unlocked BitLocker partition as decrypted data, so the image can be opened and examined in other forensic tools.

It opens only from BitLocker Unlock, and the window title changes to **Disk Imager - BitLocker decrypted partition**. The source is fixed to the unlocked partition and the Read Policy is fixed to **Strict**. Everything else works as a normal acquisition.

> Warning: **Important forensic restrictions.**
> The image is of the decrypted partition only, not the whole encrypted disk. Its hashes describe the decrypted data and will not match an image of the physical disk.
> In the image, the boot sectors are remapped and the BitLocker information areas are zeroed, so it is a readable copy of the partition, not an exact copy of the sectors on the disk.
> Acquire and keep a separate image of the encrypted physical disk when your procedures require it, ideally before unlocking.

1. Image the encrypted physical disk first in Disk Imager or FTK Imager (if your procedures require it).
2. In Disk Tool, mount the destination disk as `read/write`. Leave the evidence disk **read-only**.
3. In BitLocker Unlock, unlock the partition (see **BitLocker Unlock**).
4. Choose `Image partition`. Disk Imager opens in **Disk Imager - BitLocker decrypted partition** mode with the unlocked partition selected.
5. Fill in the case details and **Image Name**, choose the output volume and format, then click `Acquire`.
6. Check the completion window. Its **Source** line ends with **(BitLocker decrypted partition)**.
7. To browse the files, open the completed image in FTK Imager.
8. When you have finished, return to BitLocker Unlock and choose `Forget keys`.

> Note: If the evidence disk is disconnected or changes state during the acquisition, it stops, as in a normal acquisition.

## Troubleshooting

- **The `Acquire` button is greyed out:** Make sure all five required metadata fields are filled in, and that you have selected both a valid source disk and a read/write output volume.
- **An error states the output folder or file already exists:** Choose a different **Image Name**. Existing output folders are never overwritten to prevent accidental data loss.
- **No read-only source disks are listed, or you cannot select an output disk:** Return to Disk Tool, confirm the source disk is set to read-only and the destination is mounted `read/write`, then click `Refresh` in Disk Imager.
- **The acquisition stopped due to a disk safety check:** A connected disk changed state or disconnected. Read the on-screen warning and check the report. If the destination disk was lost, the report is automatically saved to `X:\Windows\Temp\GeckoFE Reports`—copy it to another drive before shutting down.
- **The source disk disconnected during the acquisition:** Check the cable, any USB hub and the charger, reconnect the disk, press `Refresh`, and start a new acquisition. The partial image is kept but not verified.
- **The acquisition stops immediately at a read error:** The **Strict** read policy halts at the very first bad sector. If the source disk is damaged, start a new acquisition using the **Retry** policy.
- **The hashes do not match an earlier image of the same disk:** The disk contents changed between acquisitions (for example, if it was previously mounted in standard Windows). Alternatively, check the physical exhibit label, as two identical disk models can occasionally report the same serial number.
- **Health is Unavailable or Hidden Areas is Not checked in the report:** This is normal when imaging through many USB docks or adapters, as they often do not pass SMART or HPA/DCO commands through. The report accurately records which checks could and could not be performed.

# BitLocker Unlock {#bitlocker}

## Description

This tool unlocks a BitLocker-encrypted partition with a credential you already hold, such as the recovery password, user password, .BEK key file, VMK or FVEK.

Nothing is written to the disk: the partition is read as a decrypted, read-only view. Keys stay hidden unless you choose `Show keys` or `Export keys`. No keys or credentials are ever written to GeckoFE.log.

> Note: **Supported:**
> - NTFS partitions created by Windows 7 or later whose encryption has finished
> - AES-CBC or AES-XTS encryption
> - Used-space-only encryption (experimental - only volumes with valid EOW descriptors and maps and empty relocation logs)
> **Unsupported:**
> - Encryption still in progress
> - Damaged BitLocker information
> - Older Vista-era layouts
> - The Elephant Diffuser encryption method

> Warning: **Important forensic restrictions.**
> Set the evidence disk to **Mount read-only** in Disk Tool before you start, and keep it read-only throughout.
> `Mount read-only` asks Windows to unlock the volume. It stays read-only only because Disk Tool holds the disk read-only.
> Acquire and keep a separate image of the encrypted physical disk when your procedures require it.

## Instructions

1. In Disk Tool, leave the evidence disk **read-only**.
2. Open BitLocker Unlock and choose the disk. If it is not listed, click `Refresh disks`.
3. Choose `Read metadata`, then choose the partition. The status line says when the metadata has been validated.
4. Choose the credential type (see **Credential types** below), then enter the credential.
5. Choose `Unlock`, or press `Enter`. The status line says **Unlocked**.
6. Image the partition (see **Image the decrypted partition**), browse its files (see **Browse the files**), or both.
7. When you have finished, choose `Lock drive` if it is mounted, then `Forget keys`.

## Credential types

| Recovery password (48 digits) | The 48-digit BitLocker recovery key. |
| User password | The BitLocker password set for the drive. |
| VMK (hex) | The volume master key, in hexadecimal. |
| FVEK (hex) | The full-volume encryption key, in hexadecimal. It unlocks the partition for imaging only: it cannot recover the other keys, so `Mount read-only` is not offered. |
| .BEK startup key | A BitLocker startup key file, chosen with `Browse .BEK...` beside the box. |
| Suspended / clear key | For a volume whose protection is suspended. No credential is needed. |

## Image the decrypted partition

Choose `Image partition...`and disk Imager will open with the unlocked partition selected. See **BitLocker decrypted partition** on the Disk Imager page for the steps and what the image contains.

## Browse the files

1. In Disk Tool, right-click the evidence disk and choose `Mount read only`.
2. In BitLocker Unlock, choose `Mount read-only` and confirm. The drive can be browsed in File Explorer, and FTK Imager can add it as a **Logical Drive**.
3. When you have finished, close any File Explorer and FTK Imager windows using the drive, then choose `Lock drive`. If you close BitLocker Unlock while the drive is mounted, it offers to lock it.

> Note: `Mount read-only` is shown only when a recovery password is available, so not after an FVEK unlock. In that case, image the decrypted partition and open the image in FTK Imager.

## Keys

- `Show keys...` asks before showing the keys, because the screen might be seen by others or captured in screenshots.
- `Export keys...` saves the keys unencrypted to a new text file. It never overwrites an existing file.
- `Forget keys` stops the BitLocker Unlock window using the keys. Copies can stay in memory until shutdown, which clears them.

## Troubleshooting

> Warning: **An exported key file holds unencrypted keys.** Treat it as sensitive case material.

> Warning: **A mounted drive is only as safe as Disk Tool's read-only setting.** Do not mount the evidence disk read/write while it is unlocked.

- **Credential did not authenticate any matching protector:** The credential is wrong, or is not for this volume. Check it, and check the credential type selected.
- **No approved read-only evidence disks:** Set the disk to read-only in Disk Tool, then click `Refresh disks`.
- **Cannot unlock the selected partition:** The status line says why, and the partition list shows **cannot be unlocked**. Volumes outside the supported list are refused on purpose, and nothing has been changed on the disk. Acquire the physical disk with Disk Imager instead and record the reason in your notes. The reasons are:
  **encryption or decryption has not finished** (record the state; the percentage changes whenever that Windows runs), **an older encryption method** (Elephant Diffuser), **a BitLocker type or format GeckoFE has not been qualified for**, **the three copies of the BitLocker information do not match**, or **the BitLocker information is damaged or inconsistent**. For the last three, save GeckoFE.log for the maintainer: the **(Detail: ...)** at the end names the exact check.
- **A tool or disk operation is running:** Another operation, such as an acquisition, is using the disk. Try again when it has finished.
- **Image partition and the key buttons are not shown:** They appear once a volume is unlocked.
- **Browse .BEK is not shown:** It appears only when the credential type is `.BEK startup key`.
- **Mount read-only is not shown:** No recovery password is available, for example after an FVEK unlock. Use `Image partition`, then open the image in FTK Imager.
- **Mount read-only says to mount the disk:** In Disk Tool, right-click the disk and choose `Mount read only` first, so it has a drive letter.
- **Lock drive says the drive is still in use:** Close File Explorer windows and FTK Imager evidence using the drive, then choose `Lock drive` again.
- **The window will not close:** A read-only operation is running. Wait for it to finish (it has a two-minute limit).

# BitQuery {#bitquery}

## Description

This tool reports the computer's TPM details, the BitLocker status and key protectors of every read-only mounted volume. It uses Windows' own `manage-bde` and TPM commands, and reads the TPM details from WMI if the TPM command cannot run. It only reads the information and does not make any changes.

Use it before BitLocker Unlock to see which volumes are encrypted, whether encryption has finished, and which protectors (such as a recovery password, TPM or password) the volume has, so you know which credential you need.

> Warning: **Important forensic restrictions.**
> BitQuery can only see volumes that have a drive letter, so the evidence disk must be mounted **read-only** in Disk Tool first. Never mount it read/write for BitQuery.
> If a volume is already unlocked, its protector list can show the 48-digit recovery password on screen. Treat the window as sensitive and take care with screenshots.

## Instructions

1. In Disk Tool, right-click the evidence disk and choose `Mount read only`. This can be the internal disk, a USB stick or both. (The TPM check does not need the drive to be mounted read only).
2. Open BitQuery from the desktop.
3. Type `1` for the TPM, `2` for BitLocker, or `3` for both, and press `Enter`.
4. BitQuery lists each volume it found, labelled **Internal volume** or **USB/removable volume**, with its disk number and model.
5. Read the results (see **Reading the results** below). Record what you need in your notes, or take a screenshot.
6. At the end, type `Y` to return to the menu and run more options, or type `N` to close.

## Reading the results

| Volume type | In GeckoFE every evidence volume shows as **[Data Volume]**, including a computer's internal Windows drive. |
| Lock Status | **Locked** or **Unlocked**. While a volume is locked, Windows cannot read some details, so **Size**, **Conversion Status**, **Percentage Encrypted** and **Protection Status** show **Unknown**. This is normal. |
| Conversion Status | Shown once unlocked. **Fully Encrypted** or **Used Space Only Encrypted** can be unlocked by BitLocker Unlock. **Encryption in Progress** or **Decryption in Progress** cannot, and BitLocker Unlock refuses them at `Read metadata`. |
| Encryption Method | The cipher. A locked volume may show only the key size, such as **AES 128**; once unlocked it shows the full method, such as **XTS-AES 128**. |
| Protection Status | Shown once unlocked. **Protection On**, or **Protection Off** if BitLocker is suspended (choose `Suspended / clear key` in BitLocker Unlock). |
| Key Protectors | What can unlock the volume: **Numerical Password** (the 48-digit recovery password), **Password**, **TPM**, **External Key** (a .BEK file) and so on. Each has an **ID**, which helps find the right recovery key in your records, and a **Backup type**, such as Saved to file or Microsoft account backup, which shows where the owner kept it. |
| Detected TPM Type | Discrete (a separate chip) or Firmware (built into the processor), with the vendor and version. |

## Troubleshooting

- **No mounted evidence volumes detected:** Mount the evidence disk read-only in Disk Tool, then type `Y` and run the check again.
- **Cannot verify evidence disks. BitLocker queries were not run:** BitQuery could not read the disk list. Close it, press `Refresh` in Disk Tool, then open BitQuery again.
- **A drive is skipped:** It has no physical disk behind it, such as a network or RAM drive. X: (the GeckoFE boot drive) is never queried.
- **Could not query BitLocker status for a drive:** Read the `manage-bde` message above it. The volume may not be BitLocker, or the disk may have been disconnected.
- **Get-Tpm could not run, so these details come from WMI (Win32_Tpm) instead:** BitQuery read the same TPM details from WMI because Windows' TPM command did not run. The results are still valid; the `Get-Tpm error` line below the note shows why the command failed. **TpmReady** may be blank if the TPM did not answer that question. If the error says the module **could not be loaded**, the boot media was probably built with GeckoFE 1.0.1 or earlier from a downloaded GeckoFE Builder; build new media with the latest GeckoFE Builder.
- **Could not query the system TPM:** Both `Get-Tpm` and the WMI check failed; the two errors are shown above it. The computer may have no TPM, or it is turned off in the firmware. This does not affect the BitLocker check.
- **Detected TPM Type shows Unknown type:** The vendor is not on GeckoFE's list. The vendor and version are still shown. Check the computer's documentation to confirm the type.

# FTK Imager {#ftk}

## Description

Exterro's FTK Imager version 4.7.3.81 is included in GeckoFE as standard.

Use FTK Imager to acquire an image of a disk or to preview evidence. It is an alternative to Disk Imager: use whichever your procedures call for.

GeckoFE starts FTK Imager under Disk Tool's protection. While it is open, disk access is locked: Disk Tool cannot mount or dismount any disks, and BitLocker Unlock cannot mount or lock a drive.

> Warning: **Important forensic restrictions.**
> FTK Imager can write only to disks you mounted **read/write** in Disk Tool. Evidence disks stay **read-only** throughout.
> If a disk is removed or its protection changes while FTK Imager is open, GeckoFE closes FTK Imager automatically to protect the evidence.

## Instructions

1. In Disk Tool, mount the destination disk **read/write**: FTK Imager saves images and exported files only there.
2. Leave the evidence disk **offline and read-only** to image the whole disk. Mount it **read-only** only if you want to work with one of its volumes (a **Logical Drive**).
3. For a BitLocker drive, unlock it and choose `Mount read-only` in BitLocker Unlock first.
4. Open FTK Imager from the desktop. Disk Tool's status line says **Forensic tool is open. Close it before changing disk access.**
5. Acquire an image or preview evidence (see below).
6. Close FTK Imager before changing any disk access. Disk Tool's status line then says **FTK Imager closed. Keep its own verification reports.**

## Acquire an image

1. Choose `File` > `Create Disk Image...`.
2. Choose **Physical Drive** for the whole disk (or **Logical Drive** for one mounted volume), select the evidence disk and choose `Finish`.
3. Under **Image Destination(s)** choose `Add...`, select the image type (**E01** is the usual choice; **Raw (dd)**, **SMART** and **AFF** are also offered) and choose `Next`.
4. Enter the **Evidence Item Information** (case number, evidence number, unique description, examiner and notes) and choose `Next`.
5. `Browse...` to a folder on the destination disk, enter the **Image Filename**, set the fragment size and compression if needed, and choose `Finish`.
6. Tick **Verify images after they are created**, then choose `Start`.
7. When it finishes, check the verification results. FTK Imager saves a text report with the hashes beside the image: keep it with the image.

## Preview evidence

1. Choose `File` > `Add Evidence Item...` and add a **Physical Drive**, a **Logical Drive** or an **Image File**.
2. Browse it in the **Evidence Tree**. To copy files out, right-click them and choose `Export Files...`, then choose a folder on the destination disk.

> Note: A disk connected while FTK Imager is open is allowed: Windows brings it in offline and read-only. Close FTK Imager and press `Refresh` in Disk Tool to list it.

## Troubleshooting

- **FTK Imager cannot save the image or exported files:** The destination disk is not mounted read/write. Close FTK Imager, mount the destination disk **read/write** in Disk Tool, then reopen FTK Imager.
- **FTK Imager cannot open while Disk Imager is acquiring or verifying:** Wait until that has finished.
- **FTK Imager cannot open while another tool or disk operation is running:** Wait for it to finish, then try again.
- **A tool or disk operation is running, or mount, dismount or Lock drive is refused:** FTK Imager is open and disk access is locked, so Disk Tool, Disk Imager and BitLocker Unlock wait. Close FTK Imager, then try again.
- **A disk was connected while it was open:** It arrives offline and read-only. When FTK Imager closes, Disk Tool says to press `Refresh`. To use the disk as a destination, mount it read/write, then reopen FTK Imager.
- **FTK Imager closes with a protection warning:** A disk was removed, or a disk's protection changed, while it was open. Read Disk Tool's status line, press `Refresh`, then reopen FTK Imager.
- **Tool exited with code:** FTK Imager closed with an error. Check any report it was writing, then reopen it.

# File Explorer {#explorer}

## Description

File Explorer is GeckoFE's file manager. Use it to:

- browse evidence;
- copy files to a destination disk;
- calculate and check MD5, SHA-1, SHA-256 and SHA-512 hashes, and save them as a manifest.

What you can do on a drive depends on how it is mounted in Disk Tool:

- **Read-only** (evidence): you can browse, copy files from it and hash them, but nothing on it can be changed. The window shows **READ-ONLY VOLUME**.
- **Read/write** (destination, and X:\, the GeckoFE drive): everything is allowed.
- If File Explorer cannot tell how a drive is mounted, it treats it as read-only evidence.

> Warning: **Important forensic restrictions.**
> This protection is File Explorer's own: other programs are not limited by it. The evidence disk itself is protected by Disk Tool keeping it read-only.
> Programs and scripts never run from evidence; they run only from X:\ (the GeckoFE drive).
> `Delete permanently` skips the Recycle Bin: files deleted on a destination disk cannot be recovered here.

## Instructions

1. In Disk Tool, mount the evidence disk `read only` and the destination disk `read/write`.
2. Open File Explorer from the desktop, or press `Win`+`E`. **This PC** lists the mounted drives; read-only drives are marked **read-only**.
3. Browse the evidence. Text files open in Notepad.
4. To copy files, select them (`Ctrl`+`A` selects all), choose `Copy`, open the destination folder and choose `Paste`. Or right-click and choose `Copy to...`. Leave `Verify copies` ticked in the `...` menu so each copy is checked.
5. To hash files, select them, right-click and choose `Hashing` > `Calculate hashes...`. In the results, choose `Export manifest...` to save the hashes to the destination disk, or `Copy`.
6. To check a file against a known hash, right-click it and choose `Hashing` > `Verify hash...`.
7. To check files against a saved manifest, right-click in the folder and choose `Hashing` > `Verify hash manifest...`, then pick the .json or .csv manifest.

## What you can do on each volume

| Read-only (evidence) volume | Browse, copy from, hash and verify. Create, rename, delete, paste, move from, export a manifest, open files in other programs and drag files out are all blocked. |
| Writable volume (destination, X:\) | Everything, including `Move to...`, `Rename` and `Delete permanently`. |

> Note: MD5 and SHA-1 are included for interoperability with other forensic tools. Prefer SHA-256 or SHA-512 when you verify integrity.

## Troubleshooting

- **A drive is missing:** Mount it in Disk Tool, then choose `Refresh` in the `...` menu.
- **A drive shows BitLocker encrypted (locked, read-only):** It needs unlocking. Unlock it and choose `Mount read-only` in BitLocker Unlock to browse its files.
- **A create, rename, delete or paste is blocked:** The volume is read-only, as intended. Copy the files to a writable destination instead.
- **Open blocked, or a program won't run:** Programs and scripts run only from X:\, never from evidence, and files on evidence open only as text in Notepad.
- **Some folders were skipped while hashing:** They could not be read, for example because of permissions. The results list each one skipped.
- **A manifest file cannot be exported:** Export it to a writable destination, not to the evidence volume.

# Desktop {#desktop}

## Description

The GeckoFE desktop holds a shortcut for each program, and a taskbar with `Shut down`, `Screenshot`, a button for each open window, the battery and the clock. The clock shows UK time, labelled GMT or BST.

Right-click the desktop for `Display settings...`, `System information...` and `Keyboard layout`.

> Warning: **Important forensic restrictions.**
> Always use `Shut down` on the taskbar to end the session. It asks for confirmation and finishes safely.
> Some laptops switch themselves back on after shutting down while USB devices or the charger are connected. When the screen goes off, disconnect them at once. Never change an exhibit's firmware settings to stop this.
> Keep the charger connected during acquisitions. GeckoFE warns you if it is disconnected or the battery runs low.

## Instructions

1. Double-click a shortcut to open a program. Each open window gets a button on the taskbar.
2. To record what is on screen, press `Screenshot` on the taskbar or the `Print Screen` key. If more than one writable destination is mounted, choose which one to save to.
3. To record the computer's details, right-click the desktop, choose `System information...`, then `Save to file...` to save it to the destination disk.
4. If text is too small or too large, right-click the desktop and choose `Display settings...`.
5. If the keyboard types the wrong characters, right-click the desktop and choose `Keyboard layout`, then select the right layout.
6. When you have finished, choose `Shut down` on the taskbar, confirm, then disconnect the USB devices and the charger as soon as the screen goes off.

## Programs

| Disk Tool | Controls disk access. See **Disk Tool**. |
| Disk Imager | Acquires a disk to a verified E01 or RAW image. |
| BitLocker Unlock | Unlocks a BitLocker partition with a known credential. |
| BitQuery | Reports the TPM and BitLocker status of mounted volumes. |
| File Explorer | Browses, copies and hashes files. Also opens with `Win`+`E`. |
| FTK Imager | Acquire a disk, previews evidence and opens images. |
| Command Prompt, Notepad, Registry Editor | Windows tools, for advanced use. They are not restricted by File Explorer's protection, so take care with evidence. |
| Help | This Help window. Also opens from the ? button or `F1` in each GeckoFE window. |

## Screenshots and system information

Screenshots are saved as PNG files in a **GeckoFE Screenshots** folder on the destination disk. Each one is listed with its time and SHA-256 hash in **screenshots.txt** in the same folder.

System information records the computer's manufacturer, model and serial number, the baseboard, firmware and processor, the GeckoFE build, and the computer's clock beside UTC.

## Troubleshooting

> Warning: **The computer switched itself back on after Shut down.** Disconnect the USB devices and the charger as soon as the screen goes off, and do not change the exhibit's firmware settings. If it starts again, hold the power button until it turns off, and record it in your notes. See Disk Tool troubleshooting.

- **A screenshot warns it was saved to X::** No writable destination is mounted, and X: is lost at shutdown. Copy the screenshot to a destination before shutting down, or mount a destination read/write in Disk Tool first.
- **Shut down is refused:** Finish the current tool or disk operation first.
- **The clock looks wrong:** Open `System information...`, which shows the computer's clock beside UTC. Record any difference in your notes. Do not change the exhibit's clock.
- **A charger disconnected or low battery warning appears:** Connect the charger. Loss of power interrupts an acquisition. The warning changes to **AC power is now connected** when it is plugged in.
- **The display looks wrong after changing it:** Right-click the desktop, choose `Display settings...` and pick **Automatic (GeckoFE choice)**.

# Diagnostics {#diagnostics}

## Description

If something goes wrong, the diagnostics files show what happened and why. GeckoFE writes them to **X:\Windows\Temp** during the session. To send them for help, copy them to a destination disk before you shut down (see Instructions).

The main file is **GeckoFE.log**. It records:

- **The session:** startup, the disks found and their checks, every disk action, driver loads and their results, BitLocker Unlock actions, and any errors.
- **A hardware report**, written at startup and after `Load driver`: the computer and its firmware, the clock and time zone, power and battery, the disks as Windows sees them, the storage controllers and the driver each is using, and any device with a problem. This shows why an internal disk is missing or a device does not work.

> Warning: **Important forensic restrictions.**
> The files are kept on the GeckoFE drive (X:), which is cleared at shutdown. If there was a problem, copy them **before** you shut down.
> Copy them only to a destination disk mounted **read/write**, never to an evidence disk.
> The log never records BitLocker keys, passwords or file contents, but it does name disk models, serial numbers and device IDs. Keep it with your case notes.

## Instructions

1. In Disk Tool, right-click a destination disk and choose `Mount read/write`.
2. Choose `Continue to desktop`, then open File Explorer.
3. Type `X:\Windows\Temp` in the address bar and press `Enter`.
4. Select **GeckoFE.log** and the other files whose names start with GeckoFE (see the table below), then choose `Copy`.
5. Open the destination disk, make a folder (for example **GeckoFE Diagnostics**) and choose `Paste`.
6. Send the files to the GeckoFE creator and maintainer (see **Contact**) with a short description of the problem and, if you can, photos or screenshots of the screen.

## Files to save

| GeckoFE.log | The session log and hardware report. Always save this one. |
| GeckoFE-BootInfo.log | How the computer started GeckoFE (UEFI or legacy BIOS, and the boot device), recorded by Windows at startup. |
| GeckoFE-Display.json | The display mode and scaling GeckoFE chose. |
| GeckoFE Reports (folder) | Present only if a destination disk was lost during an acquisition: the acquisition reports saved in its place. Copy it as well. |

## Troubleshooting

- **Disk Tool stops with an error before the desktop can be opened:** Photograph the message and the Disk Tool window. The log cannot be saved without the desktop.
- **No writable disk to save to:** Mount a destination disk read/write first. Anything left on X: is lost at shutdown.
- **File Explorer cannot find the folder:** Type `X:\Windows\Temp` exactly. X: is the GeckoFE boot drive, listed as **Boot (X:)**.
- **A file is missing from the list:** Not every file is written in every session. Save the ones that are there.

# About {#about}

## GeckoFE

**GeckoFE — Gecko Forensic Environment for Microsoft Windows Preinstallation Environment (WinPE)**

GeckoFE is a forensic boot environment. It starts a computer from USB with every disk offline and read-only, so evidence can be examined, unlocked and acquired without changing it.

{build}

> Note: Record the version and build line above in your notes for each examination, so the exact image you used can be identified later. **System information** on the desktop shows the same build line and can save it to a file.

## Reading the build line

| Version and built | The GeckoFE release, when the image was built and on which computer. **(GeckoFE Builder)** means it was built with GeckoFE Builder. |
| Windows ADK | The Microsoft Windows Assessment and Deployment Kit the image was built with. |
| Additions | **none (standard GeckoFE image)**, or the extra drivers or FTK Imager version added in GeckoFE Builder. Anything listed here is not part of the standard image. |

## Use on casework

> Warning: **Validation is your responsibility.**
> GeckoFE does not by itself qualify an image or a process for forensic use. Validate it on the hardware and under the procedures you rely on, and record the version you used.

## Licence

Copyright 2026 digi-gecko. GeckoFE's own code is licensed under the Apache License 2.0, and is provided as is, without warranty of any kind. The licence and notice are in `X:\Tools\GeckoFE` as LICENSE and NOTICE.

## Third-party software

The image also contains third-party software that is not covered by GeckoFE's licence and remains under its owners' terms:

- FTK Imager (Exterro).
- Microsoft Windows PE components, ExplorerFrame and the TPM PowerShell module.
- The .NET runtime (Microsoft, MIT licence).
- Vendor driver packages and Microsoft fonts.
- Open Sans, the interface font (The Open Sans Project Authors, SIL Open Font License 1.1; the licence is in `X:\Tools\GeckoFE` as OpenSans-OFL.txt).
- BitQuery is based on bitqueryV2.bat by David Mann.

## Microsoft Windows

GeckoFE is built on Microsoft Windows Preinstallation Environment (WinPE), part of the Windows Assessment and Deployment Kit (ADK). Thanks to Microsoft for Windows and WinPE.

Microsoft, Windows, Windows PE and BitLocker are trademarks of the Microsoft group of companies. GeckoFE is not made, endorsed or supported by Microsoft.

# Contact {#contact}

## GeckoFE creator and maintainer

For problems, questions or suggestions about GeckoFE, contact its creator and maintainer on Discord: **digi_gecko**.

1. Describe the problem: what you were doing, what you expected, and what happened.
2. Include the computer's make and model, and the GeckoFE version from **About**.
3. Attach GeckoFE.log and the other diagnostic files (see **Diagnostics**), and photos or screenshots of any message.

> Warning: **Never send case material.** Do not send evidence, images, BitLocker keys, recovery passwords or exported key files. Check that screenshots and photos show no case details.
