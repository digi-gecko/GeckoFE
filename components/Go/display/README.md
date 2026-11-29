# DisplaySetup — GeckoFE resolution and DPI

`DisplaySetup.exe` runs first in `Startup.cmd`, before any window opens. It is original,
standard-library Go (no CGO, DLLs or third-party modules) and builds for x64 and ARM64.

## Policy (`policy.go`)

- If the screen is wider than 1920 pixels and the driver offers 1920 × (native aspect
  ratio) at 24-bit colour or more — 1080 for 16:9, 1200 for 16:10 — it switches to that
  mode at its highest refresh rate; otherwise it keeps the native mode.
- It then sets the system DPI for the resulting resolution: 25 % steps relative to
  1536 × 864 = 100 %, never below 100 % or above 250 % (1366 × 768 → 100 %,
  1920 × 1080 → 125 %, 2560 × 1440 → 150 %, 2880 × 1800 → 175 %, 3840 × 2160 → 250 %).

Every program started afterwards (the GeckoFE tools, FTK Imager, Notepad, Registry
Editor, Command Prompt) uses that DPI. This is the only copy of the rule: the desktop's
Display settings dialog asks `DisplaySetup /list` for the modes and steps.

## Applying the DPI (`windows.go`)

Windows PE has no DWM, so a DPI change reaches only processes started afterwards. It
writes `LogPixels`/`Win8DpiScaling` for the user, then tries the logical DPI override
(`SPI_SETLOGICALDPIOVERRIDE`) and the display configuration scale
(`DisplayConfigSetDeviceInfo`) in turn. After each, it starts itself with `/report-dpi`
to see what a new process gets. Every step is logged to `X:\Windows\Temp\GeckoFE.log`
under `[Display]`, and the outcome is saved to `X:\Windows\Temp\GeckoFE-Display.json`
(`Mode`, `ModeChanged`, `DpiPercent`, `DpiApplied`, `DpiMethod`, `Message`), which the
GeckoFE windows read to scale themselves if Windows did not take the DPI.

## Command line

| Arguments | Effect |
|---|---|
| (none) | Apply the policy. |
| `/mode WxH` | Use this mode instead of the policy's choice. |
| `/dpi N` | Use N percent instead of the policy's DPI. |
| `/dpi-only` | Keep the current mode; re-apply the DPI (after a display change). |
| `/list` | Print the current mode, offered sizes, DPI steps and last state as JSON. |
| `/report-dpi` | Exit with this process's system DPI. |

Exit codes: 0 applied, 1 the DPI could not be applied, 2 invalid arguments or no display.
It is built as a GUI-subsystem program, so no console window appears.

## Build and test

```powershell
cd components\Go\display
go test ./...
go build -trimpath -ldflags=-H=windowsgui -o bin\DisplaySetup.exe .\cmd\DisplaySetup
```

How reliably Windows PE applies the DPI on each display adapter must be checked on
hardware; the log shows which method worked.
