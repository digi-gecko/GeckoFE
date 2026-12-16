:: Based on bitqueryV2.bat by David Mann @ Control-F.

@echo off
setlocal enabledelayedexpansion
title BitQuery

:: Initialize Native ANSI Escape Color Codes
for /f "tokens=1 delims=#" %%a in ('"prompt #$E# & echo on & for %%b in (1) do rem"') do set "ESC=%%a"
set "RED=!ESC![91m"
set "GREEN=!ESC![92m"
set "YELLOW=!ESC![93m"
set "CYAN=!ESC![96m"
set "RESET=!ESC![0m"

set "MODE=%~1"

:: Force standard Windows system paths to be available in bare-bones WinPE environments
set "PATH=%SystemRoot%\system32;%SystemRoot%;%SystemRoot%\System32\Wbem;%SystemRoot%\System32\WindowsPowerShell\v1.0;%PATH%"
set "SYS32=%SystemRoot%\System32"
set "TOOLS=%~dp0"

:: Handle positional parameters if passed directly via command line (supports numbers or words)
if /i "%MODE%"=="1" set "MODE=tpm"
if /i "%MODE%"=="tpm" set "MODE=tpm"

if /i "%MODE%"=="2" set "MODE=bitlocker"
if /i "%MODE%"=="bitlocker" set "MODE=bitlocker"

if /i "%MODE%"=="3" set "MODE=all"
if /i "%MODE%"=="all" set "MODE=all"

echo !YELLOW!==============================================!RESET!
echo !YELLOW!BitQuery !RESET!
echo Based on bitqueryV2.bat by David Mann
echo !YELLOW!==============================================!RESET!

echo.
echo !RED!==============================================!RESET!
echo !RED!Mount the evidence disk read-only in Disk Tool before proceeding!RESET!
echo !RED!==============================================!RESET!
echo.

:: Interactive menu if no command line argument is provided
:menu
if "%MODE%"=="" (
  echo !CYAN!==============================================!RESET!
  echo Options
  echo !CYAN!==============================================!RESET!
  echo [!GREEN!1!RESET!] View TPM status and details
  echo [!GREEN!2!RESET!] View BitLocker status and protectors
  echo [!GREEN!3!RESET!] Run both checks
  echo !CYAN!==============================================!RESET!
  
  set /p "INPUT=Please type your option [1-3] and press Enter: "
  
  :: Clean up and validate input
  if "!INPUT!"=="" set "INPUT=3"
  
  :: Validate and map numeric choice to appropriate mode
  if "!INPUT!"=="1" (set "MODE=tpm") else if "!INPUT!"=="2" (set "MODE=bitlocker") else if "!INPUT!"=="3" (set "MODE=all") else (
    echo.
    echo !RED!Invalid selection: !INPUT!. Please choose 1, 2, or 3.!RESET!
    timeout /t 2 >nul
    goto :menu
  )
)
echo.
echo Gathering results..... Please wait.
echo.

:: Check for mounted storage arrays before starting BitLocker queries
if /i "%MODE%"=="bitlocker" goto :VerifyDrives
if /i "%MODE%"=="all" goto :VerifyDrives
goto :RunQuery

:VerifyDrives
set "EVIDENCE_DRIVES="
set "DISCOVERY_FAILED=false"
set "SKIPPED_DRIVES="

:: Live Win32 partition associations are used because the Storage WMI cache does not see disks
:: brought online or letters assigned by Disk Tool until a rescan.
:: Locked BitLocker volumes are still listed. Internal disks and USB/removable disks are both queried (manage-bde only reads),
:: each labelled; the WinPE system drive X: is excluded.
for /f "tokens=1,2,3*" %%A in ('powershell.exe -NoProfile -Command "$ErrorActionPreference = 'Stop'; try { foreach ($ld in @(Get-CimInstance -ClassName Win32_LogicalDisk -Filter 'DriveType=2 OR DriveType=3')) { $l = [string]$ld.DeviceID; if ($l -notmatch '^[A-WYZ]:$') { continue }; $found = $false; foreach ($p in @(Get-CimAssociatedInstance -InputObject $ld -ResultClassName Win32_DiskPartition)) { foreach ($d in @(Get-CimAssociatedInstance -InputObject $p -ResultClassName Win32_DiskDrive)) { $found = $true; $m = ([string]$d.Model).Trim(); if ($d.InterfaceType -eq 'USB' -or [string]$d.PNPDeviceID -match '^USBSTOR' -or [string]$d.MediaType -match 'Removable|External') { Write-Output ('USB ' + $l + ' ' + $d.Index + ' ' + $m) } else { Write-Output ('OK ' + $l + ' ' + $d.Index + ' ' + $m) } } }; if (-not $found) { Write-Output ('SKIP ' + $l + ' no physical disk partition') } } } catch { [Console]::Error.WriteLine('Disk discovery failed: ' + $_.Exception.Message); Write-Output 'ERROR'; exit 1 }"') do (
  if "%%A"=="ERROR" set "DISCOVERY_FAILED=true"
  if "%%A"=="OK" (
    echo !GREEN!Internal volume %%B found on disk %%C ^(%%D^)!RESET!
    set "EVIDENCE_DRIVES=!EVIDENCE_DRIVES! %%B"
  )
  if "%%A"=="USB" (
    echo !GREEN!USB/removable volume %%B found on disk %%C ^(%%D^)!RESET!
    set "EVIDENCE_DRIVES=!EVIDENCE_DRIVES! %%B"
  )
  if "%%A"=="SKIP" (
    echo !YELLOW!Skipping %%B - %%C %%D!RESET!
    set "SKIPPED_DRIVES=!SKIPPED_DRIVES! %%B"
  )
)

if "!DISCOVERY_FAILED!"=="true" (
  echo.
  echo !RED![CRITICAL ERROR] Cannot verify evidence disks. BitLocker queries were not run.!RESET!
  goto :end
)

if not defined EVIDENCE_DRIVES (
  echo.
  echo !RED!=====================================================================!RESET!
  echo !RED![CRITICAL ERROR] No mounted evidence volumes detected.!RESET!
  echo !RED!=====================================================================!RESET!
  echo The evidence disk ^(internal or USB^) must be !YELLOW!Mounted Read-Only!RESET! in
  echo Disk Tool before you can run BitLocker queries.
  if defined SKIPPED_DRIVES echo  Drive letters skipped:!SKIPPED_DRIVES!
  echo !RED!=====================================================================!RESET!
  echo.
  goto :end
)

:RunQuery
if /i "%MODE%"=="tpm" (call :ShowTPM & goto :end)
if /i "%MODE%"=="bitlocker" (call :ShowBitLocker & goto :end)
if /i "%MODE%"=="all" (
  call :ShowTPM
  echo.
  call :ShowBitLocker
  goto :end
)

echo !RED!Invalid option: %MODE%!RESET!
echo Usage: %~nx0 [1 ^| 2 ^| 3]
goto :end

:ShowTPM
echo.
echo !GREEN!===== TPM Information =====!RESET!
echo.
:: Get-Tpm first. Where it cannot run (its module fails to load on some machines in WinPE) the same
:: details are read from WMI's Win32_Tpm instead. Only Win32_Tpm's read-only Is* queries are called.
"%SYS32%\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -Command "try { (Get-Tpm -ErrorAction Stop | Format-List * | Out-String).Trim() } catch { $why = $_.Exception.Message; try { $t = @(Get-CimInstance -Namespace 'root\cimv2\security\microsofttpm' -ClassName Win32_Tpm -ErrorAction Stop)[0]; function Ask([string]$Method, [string]$Initial) { try { $r = Invoke-CimMethod -InputObject $t -MethodName $Method -ErrorAction Stop; if ($r.ReturnValue -eq 0) { return [bool]$r.$Method } } catch { }; if ($Initial) { return $t.$Initial }; $null }; if ($null -eq $t) { $o = [pscustomobject][ordered]@{ TpmPresent = $false } } else { $o = [pscustomobject][ordered]@{ TpmPresent = $true; TpmReady = Ask 'IsReady' ''; TpmEnabled = Ask 'IsEnabled' 'IsEnabled_InitialValue'; TpmActivated = Ask 'IsActivated' 'IsActivated_InitialValue'; TpmOwned = Ask 'IsOwned' 'IsOwned_InitialValue'; ManufacturerId = $t.ManufacturerId; ManufacturerIdTxt = $t.ManufacturerIdTxt; ManufacturerVersion = $t.ManufacturerVersion; ManufacturerVersionFull20 = $t.ManufacturerVersionFull20; ManufacturerVersionInfo = $t.ManufacturerVersionInfo; SpecVersion = $t.SpecVersion; PhysicalPresenceVersionInfo = $t.PhysicalPresenceVersionInfo } }; [Console]::WriteLine($env:YELLOW + 'Get-Tpm could not run, so these details come from WMI (Win32_Tpm) instead.' + $env:RESET); [Console]::WriteLine('Get-Tpm error: ' + $why); [Console]::WriteLine(''); ($o | Format-List * | Out-String).Trim() } catch { [Console]::Error.WriteLine('Get-Tpm failed: ' + $why); [Console]::Error.WriteLine('WMI fallback failed: ' + $_.Exception.Message); exit 1 } }"
if errorlevel 1 echo !RED![ERROR] Could not query the system TPM. See the error above.!RESET!
set "TPM_SUMMARY="
:: The TPM type comes from tpm-vendors.json, beside this script; Disk Tool reads the same file.
for /f "delims=" %%T in ('powershell.exe -NoProfile -Command "$ErrorActionPreference = 'Stop'; try { $t = @(Get-CimInstance -Namespace 'root\cimv2\security\microsofttpm' -ClassName Win32_Tpm)[0]; if ($null -eq $t) { 'Not present' } else { $b = [BitConverter]::GetBytes([uint32]$t.ManufacturerId); [Array]::Reverse($b); $id = (-join ($b | Where-Object { $_ -ge 32 -and $_ -le 126 } | ForEach-Object { [char]$_ })).Trim(); if (-not $id) { $id = ([string]$t.ManufacturerIdTxt).Trim() }; $type = 'Unknown type'; try { $v = Get-Content -LiteralPath ($env:TOOLS + 'tpm-vendors.json') -Raw | ConvertFrom-Json; if (@($v.Discrete.PSObject.Properties.Name) -contains $id) { $type = 'Discrete' } elseif (@($v.Firmware.PSObject.Properties.Name) -contains $id) { $type = 'Firmware' } } catch { }; $spec = ([string]$t.SpecVersion).Split(',')[0].Trim(); $ver = ([string]$t.ManufacturerVersion).Trim(); $s = $type; if ($spec) { $s += ' ' + $spec }; if ($id) { $s += ' (' + $id; if ($ver) { $s += ' ' + $ver }; $s += ')' }; $s } } catch { 'Unavailable: ' + $_.Exception.Message }"') do if not defined TPM_SUMMARY set "TPM_SUMMARY=%%T"
if not defined TPM_SUMMARY set "TPM_SUMMARY=Could not be determined"
echo.
echo Detected TPM Type: !CYAN!!TPM_SUMMARY!!RESET!
goto :eof

:ShowBitLocker
echo !GREEN!===== BitLocker Status =====!RESET!
echo.
for %%D in (!EVIDENCE_DRIVES!) do call :ShowDriveBitLocker "%%D"
goto :eof

:ShowDriveBitLocker
echo !YELLOW!--- BitLocker status for Drive %~1 ---!RESET!
"%SYS32%\manage-bde.exe" -status %~1
if errorlevel 1 (
  echo !RED![ERROR] Could not query BitLocker status for %~1. See the error above.!RESET!
  goto :eof
)
echo !YELLOW!--- BitLocker Key Protectors for Drive %~1 ---!RESET!
"%SYS32%\manage-bde.exe" -protectors -get %~1
if errorlevel 1 echo !RED![ERROR] Could not query BitLocker protectors for %~1. See the error above.!RESET!
goto :eof

:end
echo.
set "CONTINUE_INPUT="
set /p "CONTINUE_INPUT=Return to the menu? [Y/N]: "
if /i "!CONTINUE_INPUT!"=="Y" (
  set "MODE="
  set "INPUT="
  echo.
  goto :menu
)
if /i "!CONTINUE_INPUT!"=="N" exit
if "!CONTINUE_INPUT!"=="" exit
echo !RED!Invalid selection: !CONTINUE_INPUT!. Please type Y or N.!RESET!
goto :end
