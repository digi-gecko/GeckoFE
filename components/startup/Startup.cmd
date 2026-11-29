@echo off
rem GeckoFE session start, run hidden by Startup.vbs.
rem Exit codes: 21 = Disk Tool missing, 22 = it closed (the session should end only by shutdown).
set "TOOLS=X:\Tools\GeckoFE"
set "BOOTLOG=X:\Windows\Temp\GeckoFE-BootInfo.log"

rem 1. Resolution and DPI first, so every window (including Disk Tool) opens at the final scale.
if exist "%TOOLS%\DisplaySetup.exe" "%TOOLS%\DisplaySetup.exe"

rem 2. High performance power plan; never sleep, hibernate or turn the disk or display off, on mains or battery.
powercfg /setactive 8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c >nul 2>&1
powercfg /change disk-timeout-ac 0 >nul 2>&1
powercfg /change standby-timeout-ac 0 >nul 2>&1
powercfg /change monitor-timeout-ac 0 >nul 2>&1
powercfg /change hibernate-timeout-ac 0 >nul 2>&1
powercfg /change disk-timeout-dc 0 >nul 2>&1
powercfg /change standby-timeout-dc 0 >nul 2>&1
powercfg /change monitor-timeout-dc 0 >nul 2>&1
powercfg /change hibernate-timeout-dc 0 >nul 2>&1

rem 3. UK keyboard; record the boot environment.
wpeutil SetKeyboardLayout 0809:00000809 >nul 2>&1
wpeutil UpdateBootInfo >"%BOOTLOG%" 2>&1
powercfg /getactivescheme >>"%BOOTLOG%" 2>&1

rem Windows folder pickers, such as FTK Imager's Browse For Folder, list nothing without the profile's Desktop folder, which WinPE lacks.
if not exist "%USERPROFILE%\Desktop\" mkdir "%USERPROFILE%\Desktop" >nul 2>&1

rem Only a -TraceLoads image has the trace hook: every .NET program started from here records what it loads.
if exist "%TOOLS%\GeckoFE.LoadTrace.dll" set "DOTNET_STARTUP_HOOKS=%TOOLS%\GeckoFE.LoadTrace.dll"

rem 4. Disk Tool protects the disks, then starts the desktop. It runs for the whole session.
if not exist "%TOOLS%\DiskTool.exe" (
  echo Disk Tool is missing.>>"%BOOTLOG%"
  exit /b 21
)
"%TOOLS%\DiskTool.exe"
exit /b 22
