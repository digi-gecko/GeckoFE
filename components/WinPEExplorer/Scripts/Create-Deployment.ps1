<#
.SYNOPSIS
Publishes WinPEExplorer as a self-contained folder for the GeckoFE image. The GeckoFE build
merges it into X:\Tools\GeckoFE, where it shares one .NET runtime with the GeckoFE programs.

.PARAMETER ArtifactDirectory
New folder, relative to the WinPEExplorer workspace, that receives the "deployment" output.
It must not already exist.

.PARAMETER Runtime
win-x64 (default) or win-arm64.

.OUTPUTS
The full path of the deployment folder. dotnet output goes to the success stream only on failure.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string] $ArtifactDirectory,

    [ValidateSet('win-x64', 'win-arm64')]
    [string] $Runtime = 'win-x64'
)

$ErrorActionPreference = 'Stop'
$workspaceRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..')).TrimEnd('\', '/')
$artifactRoot = [IO.Path]::GetFullPath((Join-Path $workspaceRoot $ArtifactDirectory)).TrimEnd('\', '/')
$deploymentRoot = Join-Path $artifactRoot 'deployment'

if (-not $artifactRoot.StartsWith($workspaceRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'The artifact directory must be inside the WinPEExplorer workspace.'
}
if (Test-Path -LiteralPath $artifactRoot) {
    throw "The artifact directory already exists and will not be overwritten: $artifactRoot"
}

New-Item -ItemType Directory -Path $artifactRoot | Out-Null
$project = Join-Path $workspaceRoot 'src\WinPEExplorer.App\WinPEExplorer.App.csproj'
$output = & dotnet.exe publish $project --nologo --verbosity quiet --configuration Release --runtime $Runtime --self-contained true `
    -p:PublishSingleFile=false -p:PublishTrimmed=false -p:PublishReadyToRun=true --output $deploymentRoot 2>&1
if ($LASTEXITCODE -ne 0) {
    throw "WinPEExplorer publish failed with exit code ${LASTEXITCODE}:`n$($output -join "`n")"
}
if (-not (Test-Path -LiteralPath (Join-Path $deploymentRoot 'WinPEExplorer.exe') -PathType Leaf)) {
    throw "The publish output does not contain WinPEExplorer.exe: $deploymentRoot"
}

$deploymentRoot
