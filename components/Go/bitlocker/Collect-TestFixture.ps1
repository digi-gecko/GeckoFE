<#
.SYNOPSIS
Reads bounded samples from an explicitly identified disposable BitLocker test disk.
.DESCRIPTION
Does not unlock, mount, encrypt, format, change protection or write to the source.
Run elevated. Output contains test-volume metadata and possibly plaintext samples;
keep it local and never use this collector against case evidence.
#>
param(
    [Parameter(Mandatory = $true)][int]$DiskNumber,
    [Parameter(Mandatory = $true)][string]$ExpectedFriendlyName,
    [Parameter(Mandatory = $true)][long]$ExpectedDiskSize,
    [Parameter(Mandatory = $true)][int]$PartitionNumber,
    [Parameter(Mandatory = $true)][string]$OutputDirectory,
    [Parameter(Mandatory = $true)][switch]$DisposableTestData
)
$ErrorActionPreference = 'Stop'
if (-not $DisposableTestData) { throw 'Explicit disposable-test-data confirmation is required.' }
if (Test-Path -LiteralPath $OutputDirectory) { throw 'Output directory already exists; refusing to overwrite it.' }
if ($OutputDirectory -notmatch '^[A-Za-z]:\\') { throw 'OutputDirectory must be an absolute local path.' }
$disk = Get-Disk -Number $DiskNumber
if ($disk.IsBoot -or $disk.IsSystem -or $disk.FriendlyName -ne $ExpectedFriendlyName -or $disk.Size -ne $ExpectedDiskSize) {
    throw 'Disk is a host/boot disk or does not match the explicitly identified disposable test disk.'
}
$partition = Get-Partition -DiskNumber $DiskNumber -PartitionNumber $PartitionNumber
if ($partition.Size -lt 1MB -or $partition.Offset -lt 0) { throw 'Invalid test partition geometry.' }
if ($partition.DriveLetter -and $OutputDirectory.Substring(0, 1) -eq [string]$partition.DriveLetter) {
    throw 'The output cannot be on the test partition.'
}
$outputParent = Split-Path -Path ([IO.Path]::GetFullPath($OutputDirectory)) -Parent
if (-not (Test-Path -LiteralPath $outputParent -PathType Container)) { throw 'The output parent directory must already exist.' }
$outputVolume = Get-Volume -FilePath $outputParent
$outputPartitions = @(Get-Partition -Volume $outputVolume)
if ($outputPartitions.Count -ne 1 -or $outputPartitions[0].DiskNumber -eq $DiskNumber) {
    throw 'Output must map exclusively to a different physical disk.'
}
$source = $null
$logical = $null
function Read-Sample {
    param([IO.Stream]$Stream, [long]$Offset, [int]$Length, [string]$Label = 'physical source')
    if ($Stream.Seek($Offset, [IO.SeekOrigin]::Begin) -ne $Offset) { throw 'Source seek failed.' }
    $buffer = New-Object byte[] $Length
    $read = 0
    while ($read -lt $Length) {
        $count = $Stream.Read($buffer, $read, $Length - $read)
        if ($count -eq 0) { throw "$Label ended after $read of $Length requested bytes at offset $Offset." }
        $read += $count
    }
    return ,$buffer
}
try {
    $source = [IO.File]::Open("\\.\PhysicalDrive$DiskNumber", [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::ReadWrite)
    $boot = Read-Sample $source $partition.Offset 512
    if ([Text.Encoding]::ASCII.GetString($boot, 3, 8) -ne '-FVE-FS-') { throw 'The selected partition is not a recognised BitLocker test volume.' }
    $sectorSize = [BitConverter]::ToUInt16($boot, 11)
    if ($sectorSize -ne 512 -and $sectorSize -ne 4096) { throw 'Unsupported logical sector size.' }
    $ranges = [Collections.Generic.List[object]]::new()
    $ranges.Add(@{ Offset = [long]0; Length = 1MB })
    $usedOnlyGuid = [byte[]](0x3b, 0x4d, 0xa8, 0x92, 0x80, 0xdd, 0x0e, 0x4d, 0x9e, 0x4e, 0xb1, 0xe3, 0x28, 0x4e, 0xae, 0xd8)
    $isUsedSpaceOnly = $true
    for ($i = 0; $i -lt $usedOnlyGuid.Length; $i++) {
        if ($boot[160 + $i] -ne $usedOnlyGuid[$i]) { $isUsedSpaceOnly = $false; break }
    }
    if ($isUsedSpaceOnly) {
        $descriptorLocations = @(
            [long][BitConverter]::ToUInt64($boot, 200),
            [long][BitConverter]::ToUInt64($boot, 208)
        )
        if ($descriptorLocations[0] -eq 0 -or $descriptorLocations[1] -eq 0 -or
            $descriptorLocations[0] -eq $descriptorLocations[1]) {
            throw 'Used-space-only EOW descriptor locations are missing or duplicated.'
        }
        for ($descriptorIndex = 0; $descriptorIndex -lt $descriptorLocations.Count; $descriptorIndex++) {
            $descriptorOffset = $descriptorLocations[$descriptorIndex]
            if ($descriptorOffset -lt $sectorSize -or $descriptorOffset -gt $partition.Size - 4096 -or
                ($descriptorOffset % $sectorSize) -ne 0) {
                throw 'Used-space-only EOW descriptor is outside the test partition or unaligned.'
            }
            $descriptor = Read-Sample $source ($partition.Offset + $descriptorOffset) 4096
            if ([Text.Encoding]::ASCII.GetString($descriptor, 0, 8) -ne "FVE-EOW`0" -or
                [BitConverter]::ToUInt16($descriptor, 8) -ne 56) {
                throw 'Unsupported or damaged used-space-only EOW descriptor.'
            }
            $ranges.Add(@{ Offset = $descriptorOffset; Length = 4096 })
            if ($descriptorIndex -ne 0) { continue }
            $mapCount = [BitConverter]::ToUInt32($descriptor, 32)
            $dataSize = [BitConverter]::ToUInt16($descriptor, 10)
            if ($mapCount -lt 1 -or $mapCount -gt 64 -or 56 + 8 * $mapCount -gt $dataSize -or $dataSize -gt 4096) {
                throw 'Invalid used-space-only EOW descriptor map list.'
            }
            $physicalSectorSize = [BitConverter]::ToUInt32($descriptor, 16)
            if ($physicalSectorSize -ne 512 -and $physicalSectorSize -ne 4096) {
                throw 'Unsupported used-space-only EOW physical-sector size.'
            }
            for ($mapIndex = 0; $mapIndex -lt $mapCount; $mapIndex++) {
                $mapOffset = [long][BitConverter]::ToUInt64($descriptor, 56 + 8 * $mapIndex)
                if ($mapOffset -lt $sectorSize -or $mapOffset -gt $partition.Size - 60 -or
                    ($mapOffset % $physicalSectorSize) -ne 0) {
                    throw 'Used-space-only EOW map is outside the test partition or unaligned.'
                }
                $mapHeader = Read-Sample $source ($partition.Offset + $mapOffset) 60
                if ([Text.Encoding]::ASCII.GetString($mapHeader, 0, 10) -ne "FVE-EOWBM`0" -or
                    [BitConverter]::ToUInt16($mapHeader, 10) -ne 60) {
                    throw 'Unsupported or damaged used-space-only EOW map.'
                }
                $mapLength = [int][BitConverter]::ToUInt32($mapHeader, 12)
                if ($mapLength -lt 60 -or $mapLength -gt 64MB -or $mapOffset -gt $partition.Size - $mapLength) {
                    throw 'Invalid used-space-only EOW map size.'
                }
                $ranges.Add(@{ Offset = $mapOffset; Length = $mapLength })
                $logOffset = [long][BitConverter]::ToUInt64($mapHeader, 36)
                $logLength = [long][BitConverter]::ToUInt32($descriptor, 24)
                if ($logOffset -ne 0) {
                    $logLength += ($physicalSectorSize - ($logLength % $physicalSectorSize)) % $physicalSectorSize
                    if ($logLength -le 0 -or $logLength -gt 64MB -or
                        $logOffset -gt $partition.Size - $logLength -or
                        ($logOffset % $physicalSectorSize) -ne 0) {
                        throw 'Invalid used-space-only EOW relocation-log range.'
                    }
                    $ranges.Add(@{ Offset = $logOffset; Length = [int]$logLength })
                }
            }
        }
    }
    for ($i = 0; $i -lt 3; $i++) {
        $offset = [long][BitConverter]::ToUInt64($boot, 176 + 8 * $i)
        if ($offset -lt 512 -or $offset -gt $partition.Size - 64KB) { throw 'Metadata offset is outside the test partition.' }
        $metadata = Read-Sample $source ($partition.Offset + $offset) 64KB
        if ([Text.Encoding]::ASCII.GetString($metadata, 0, 8) -ne '-FVE-FS-' -or [BitConverter]::ToUInt16($metadata, 10) -ne 2) {
            throw 'Collector currently requires version-2 BitLocker metadata.'
        }
        $ranges.Add(@{ Offset = $offset; Length = 64KB })
        $headerOffset = [long][BitConverter]::ToUInt64($metadata, 56)
        $headerLength = [long][BitConverter]::ToUInt32($metadata, 28) * $sectorSize
        if ($headerLength -lt $sectorSize -or $headerLength -gt 16MB -or
            $headerOffset -lt $sectorSize -or $headerOffset -gt $partition.Size - $headerLength) {
            throw 'Invalid or unsupported relocated boot-sector range.'
        }
        $ranges.Add(@{ Offset = $headerOffset; Length = [int]$headerLength })
    }
    foreach ($offset in @([long]1MB, [long]16MB, [long]64MB, [long]($partition.Size - 64KB))) {
        $offset -= $offset % $sectorSize
        if ($offset -gt 0 -and $offset -le $partition.Size - 64KB) {
            $ranges.Add(@{ Offset = $offset; Length = 64KB })
        }
    }
    $plainAvailable = $false
    if ($partition.DriveLetter) {
        $volume = Get-CimInstance -Namespace 'root\CIMV2\Security\MicrosoftVolumeEncryption' -ClassName 'Win32_EncryptableVolume' -Filter "DriveLetter='$($partition.DriveLetter):'"
        if ($null -eq $volume) { throw 'Windows did not identify the test partition as a BitLocker volume.' }
        $lock = Invoke-CimMethod -InputObject $volume -MethodName 'GetLockStatus'
        if ($lock.ReturnValue -ne 0) { throw "Windows could not query test-volume lock status (code $($lock.ReturnValue))." }
        if ($lock.LockStatus -eq 0) {
            $logical = [IO.File]::Open("\\.\$($partition.DriveLetter):", [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::ReadWrite)
            if (-not ('GeckoFE.BitLockerFixture.Native' -as [type])) {
                Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
namespace GeckoFE.BitLockerFixture {
    public static class Native {
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(SafeFileHandle handle, uint code,
            IntPtr input, uint inputSize, IntPtr output, uint outputSize,
            out uint returned, IntPtr overlapped);
        public static void EnableExtendedReads(SafeFileHandle handle) {
            uint returned;
            // FSCTL_ALLOW_EXTENDED_DASD_IO affects this read-only handle's bounds, not disk protection.
            if (!DeviceIoControl(handle, 0x00090083, IntPtr.Zero, 0, IntPtr.Zero, 0, out returned, IntPtr.Zero)) {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Cannot enable extended Windows reference reads");
            }
        }
    }
}
'@
            }
            [GeckoFE.BitLockerFixture.Native]::EnableExtendedReads($logical.SafeFileHandle)
            $logicalBoot = Read-Sample $logical 0 $sectorSize 'Windows plaintext volume'
            $signature = [Text.Encoding]::ASCII.GetString($logicalBoot, 3, 8)
            $plainAvailable = $signature -eq 'NTFS    '
            if ($plainAvailable) {
                if ([BitConverter]::ToUInt16($logicalBoot, 11) -ne $sectorSize) { throw 'Windows plaintext sector geometry differs.' }
                $sectorsPerCluster = [int]$logicalBoot[13]
                if ($sectorsPerCluster -lt 1 -or ($sectorsPerCluster -band ($sectorsPerCluster - 1)) -ne 0) {
                    throw 'Unsupported NTFS cluster geometry in Windows reference.'
                }
                $clusterBytes = [long]$sectorSize * $sectorsPerCluster
                $mftCluster = [BitConverter]::ToUInt64($logicalBoot, 48)
                if ($mftCluster -gt [Math]::Floor($partition.Size / $clusterBytes)) { throw 'Windows reference MFT lies outside the partition.' }
                $mftOffset = [long]$mftCluster * $clusterBytes
                $mftLength = [int][Math]::Min([long]64KB, [long]($partition.Size - $mftOffset))
                if ($mftLength -lt $sectorSize) { throw 'Windows reference MFT range is truncated.' }
                $ranges.Add(@{ Offset = $mftOffset; Length = $mftLength })
            }
            elseif ($signature -ne '-FVE-FS-') { throw 'Windows returned neither an NTFS plaintext view nor the encrypted BitLocker boot record.' }
        }
        elseif ($lock.LockStatus -ne 1) { throw 'Windows returned an unknown BitLocker lock status.' }
    }
    if (-not $plainAvailable) {
        Write-Warning 'No Windows-decrypted reference is available. These samples can test credential authentication, but not independent decrypted-stream equality.'
    }
    New-Item -ItemType Directory -Path $OutputDirectory | Out-Null
    $index = [Collections.Generic.List[object]]::new()
    $n = 0
    foreach ($range in $ranges) {
        $offset = [long]$range.Offset
        $length = [int]$range.Length
        $file = '{0:D2}-encrypted.bin' -f $n
        $sample = Read-Sample $source ($partition.Offset + $offset) $length
        [IO.File]::WriteAllBytes((Join-Path $OutputDirectory $file), $sample)
        $plainFile = $null
        if ($plainAvailable) {
            $plainFile = '{0:D2}-windows-plaintext.bin' -f $n
            [IO.File]::WriteAllBytes((Join-Path $OutputDirectory $plainFile), (Read-Sample $logical $offset $length 'Windows plaintext volume'))
        }
        $index.Add([ordered]@{ Offset = $offset; Length = $length; File = $file; PlainFile = $plainFile })
        $n++
    }
    $after = Get-Disk -Number $DiskNumber
    $afterPartition = Get-Partition -DiskNumber $DiskNumber -PartitionNumber $PartitionNumber
    if ($after.UniqueId -ne $disk.UniqueId -or $after.Size -ne $disk.Size -or $after.IsBoot -or $after.IsSystem -or
        $afterPartition.Offset -ne $partition.Offset -or $afterPartition.Size -ne $partition.Size) {
        throw 'Test source identity or geometry changed during sampling; collected data must not be used.'
    }
    [ordered]@{
        Schema = 1
        DisposableTestData = $true
        PartitionSize = [long]$partition.Size
        PartitionOffset = [long]$partition.Offset
        SectorSize = $sectorSize
        UsedSpaceOnly = $isUsedSpaceOnly
        WindowsPlaintextAvailable = $plainAvailable
        Samples = $index.ToArray()
    } | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $OutputDirectory 'fixture.json') -Encoding UTF8
    Write-Host "Collected $n bounded read-only samples into $OutputDirectory"
    Write-Host "Windows plaintext reference available: $plainAvailable"
    Write-Host 'No credential was read or saved. The source was opened read-only; no disk state was changed.'
}
finally {
    if ($logical) { $logical.Dispose() }
    if ($source) { $source.Dispose() }
}
