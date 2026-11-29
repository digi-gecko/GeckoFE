# Startup files

| File | Staged to | Role |
|---|---|---|
| `winpeshl.ini` | `X:\Windows\System32` | Replaces the default WinPE shell: runs `wpeinit` with `GeckoFE-Unattend.xml`, then `Startup.vbs`. |
| `GeckoFE-Unattend.xml` | `X:\Windows\System32` | Turns networking off. |
| `startnet.cmd` | `X:\Windows\System32` | Does nothing; `winpeshl.ini` takes precedence and this prevents the default command prompt start. |
| `Startup.vbs` | `X:\Tools\GeckoFE` | Runs `Startup.cmd` hidden; if it ever ends, shows a blocking warning that acquisition is not authorised. |
| `Startup.cmd` | `X:\Tools\GeckoFE` | DisplaySetup, power plan (never sleep, hibernate or turn the disk or display off, on mains or battery; the active plan is logged), UK keyboard, boot information log (`X:\Windows\Temp\GeckoFE-BootInfo.log`), then Disk Tool for the rest of the session. |

## How a session runs

```text
winpeshl.ini
  └─ wpeinit (network disabled by GeckoFE-Unattend.xml)
  └─ Startup.vbs ─ Startup.cmd
        1. DisplaySetup         resolution (1920 wide where offered) and one system DPI
        2. power plan, UK keyboard, boot information log
        3. Disk Tool  ── runs for the whole session ──────────────────────────┐
              startup warning, battery warnings                               │
              lists disks; every disk offline + read-only until mounted       │
              BitLocker scan of each new disk                                 │
              "Continue to desktop" ─► GeckoFE desktop shell (GeckoFE.Desktop)│
                                         desktop icons, taskbar, UK clock     │
                                         ├─ Disk Imager ─► geckoimager.exe    │
                                         ├─ FTK Imager (via the manager)      │
                                         ├─ File Explorer (WinPEExplorer)     │
                                         └─ BitQuery, Command Prompt, ...     │
              protection re-checked every 5 s and throughout acquisitions ◄───┘
```

Windows policy in the image (`SanPolicy=3`, `NoAutoMount=1`) keeps new disks offline
and unmounted; Disk Tool changes a disk's access only when the examiner
asks, and refuses acquisition if anything changes unexpectedly. This is software
write protection through Windows disk attributes, **not a hardware write blocker**.

For diagnosis, Disk Tool writes a hardware report to `X:\Windows\Temp\GeckoFE.log` at startup and
after Load driver: the computer and clock, power, the disks, storage controllers with their bound
drivers, and devices with problems. Help's Diagnostics page tells the examiner how to save the log.

These files are pinned inputs; after editing one, refresh the manifest as described in
[the build notes](../build/README.md).
