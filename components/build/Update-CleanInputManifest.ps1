<#
.SYNOPSIS
Records local clean-build inputs after deliberate review of their origin and changes.
.DESCRIPTION
Does not download, stage, delete or license any files. Review third-party
redistribution rights before committing binaries or publishing media.
.PARAMETER WindowsVersion
Requalify against another base winpe.wim version (default: keep the recorded one).
.PARAMETER AdkRelease
Record another tested ADK release (default: keep the recorded one).
#>
param(
    [string]$WindowsVersion,
    [string]$AdkRelease
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'CleanImage.ps1')
$components = Split-Path $PSScriptRoot -Parent
$files = @(
    foreach ($directory in Get-CleanInputRoots) {
        $path = Join-Path $components $directory
        Assert-OrdinaryPath $path
        if (-not (Test-Path -LiteralPath $path -PathType Container)) { throw "Input directory missing: $path" }
        foreach ($item in Get-ChildItem -LiteralPath $path -Recurse -Force | Sort-Object FullName) {
            if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Reparse point in inputs: $($item.FullName)" }
            if (-not $item.PSIsContainer) {
                [ordered]@{
                    Path = $item.FullName.Substring($components.Length + 1)
                    SHA256 = (Get-FileHash -LiteralPath $item.FullName -Algorithm SHA256).Hash
                }
            }
        }
    }
)
# The qualified Windows PE and ADK release are kept unless given (a deliberate requalification).
$previous = Get-QualifiedAdk -Components $components
if (-not $WindowsVersion) { $WindowsVersion = $previous.WindowsVersion }
if (-not $AdkRelease) { $AdkRelease = $previous.AdkRelease }
$manifest = [ordered]@{
    Schema = 1
    WindowsVersion = $WindowsVersion
    AdkRelease = $AdkRelease
    Origin = 'Local GeckoFE inputs preserved from the customised image and supplied application/driver packages; hashes identify bytes, not redistribution permission.'
    Files = $files
}
$manifest | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $PSScriptRoot 'clean-inputs.json') -Encoding UTF8
Write-Host "Recorded $($files.Count) clean-build inputs. Review the manifest diff before sharing."
