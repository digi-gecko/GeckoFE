#Requires -Version 5.1
<#
.SYNOPSIS
Builds and tests the GeckoFE applications and, unless -SkipMedia is given, creates fresh ADK-based
WinPE boot media and an ISO from them.

.DESCRIPTION
Steps (a -SkipMedia build stops after step 3):
  1. Preflight      Check parameters, tools, the ADK, every pinned input in clean-inputs.json and
                    any additions (-AdditionsFolder).
  2. Applications   Build geckoimager, geckodisk, geckobitlocker and DisplaySetup (Go) and the C# and WinPEExplorer applications, then run their tests and the image-script fixture tests.
  3. Bundle         Publish every .NET program (sharing one .NET runtime) and the Go tools into the
                    X:\Tools\GeckoFE bundle, leave out the .NET runtime files no program uses,
                    check that every program one program starts is
                    there and every binary targets -Architecture, and write bundle.json (every
                    file's SHA-256) so the bundle can be shipped prebuilt.
     With -AppBundle, steps 2 and 3 are one step that verifies the prebuilt bundle instead.
  4. Workspace      Create a fresh ADK workspace with copype and mount its boot.wim.
  5. Customise      Stage files, inject drivers, add WinPE components and apply offline registry settings.
  6. Media          Save the image, create the ISO and put the media folder and ISO at the repository root
                    (in GeckoFE Builder, the folder above engine\), keeping the
                    previous pair under backups\ beside this script.
The console shows one line per step; every tool's output is written to the build log.
A successful build does not qualify the image for forensic use: boot-test it on the intended hardware.

.PARAMETER Architecture
x64 (default) or arm64: the processor the applications are built for. Only x64 media can be
built so far, so an arm64 build needs -SkipMedia.

.PARAMETER SkipMedia
Builds, tests and bundles the applications only. Needs no ADK and no elevation.

.PARAMETER AppBundle
A prebuilt application bundle (a folder with bundle.json, from a GeckoFE release) to build the
media from, instead of compiling. Needs no Go or .NET SDK. Every file is checked against
bundle.json first. In GeckoFE Builder (Publish-GeckoFE.ps1) its engine\app-bundle\ is used by default.

.PARAMETER AdditionsFolder
The additions: drivers\ (extra driver packages, each INF with its CAT and SYS files),
FTK Imager\ (a replacement for the bundled FTK Imager). They are checked,
added to the image and listed in its build record (GeckoFE-Build.json). In GeckoFE Builder its
extras\ folder is used by default.

.PARAMETER TraceLoads
Builds a trace image, NOT for evidence: every .NET program records the .NET files it loads in
X:\Windows\Temp\GeckoFE-LoadTrace\, and the startup warning says it is a trace build. All .NET
runtime files are kept. Copy that folder off after using every program, then save its lines in
components\build\dotnet-traced.txt so later builds keep what the programs loaded.

.PARAMETER SkipTests
Skips the Go, C#, WinPEExplorer and image-script (components\build) test suites in step 2.

.PARAMETER CleanOutputPath
Workspace for a full build. It must not exist yet; the default is a new folder under build\.
It is deleted after successful publication.

.PARAMETER GoExecutable
Go 1.24 or newer: a command name or full path. Defaults to go.exe on PATH, then Program Files\Go.

.PARAMETER CancelFile
A file whose appearance cancels the build (GeckoFE Builder's Cancel). The tool running at that
moment finishes, nothing further starts, and the mounted image is discarded as on any failure.
#>
param(
    [ValidateSet('x64', 'arm64')][string]$Architecture = 'x64',
    [switch]$SkipMedia,
    [string]$AppBundle,
    [string]$AdditionsFolder,
    [switch]$TraceLoads,
    [switch]$SkipTests,
    [string]$CleanOutputPath,
    [string]$GoExecutable = 'go.exe',
    [string]$CancelFile
)

$ErrorActionPreference = 'Stop'

$root = $PSScriptRoot
# Where media\ and the ISO are published; backups\ is always beside this script.
$outputRoot = $root
# GeckoFE Builder has a prebuilt app-bundle\ and no sources: build from its bundle and extras\ folder.
# In GeckoFE Builder this script is in engine\; extras\, media\ and the ISO are in the folder above it.
$builderBundle = Join-Path $root 'app-bundle'
$isBuilder = (Test-Path -LiteralPath (Join-Path $builderBundle 'bundle.json')) -and -not (Test-Path -LiteralPath (Join-Path $root 'components\C#'))
if ($isBuilder) {
    if ($SkipMedia) { throw 'This is GeckoFE Builder: its applications are already built. Run it without -SkipMedia to build the boot media.' }
    $outputRoot = Split-Path -Parent $root
    if (-not $AppBundle) { $AppBundle = $builderBundle }
    if (-not $AdditionsFolder -and (Test-Path -LiteralPath (Join-Path $outputRoot 'extras') -PathType Container)) { $AdditionsFolder = Join-Path $outputRoot 'extras' }
}

if ($Architecture -ne 'x64' -and -not $SkipMedia) {
    throw 'Only x64 media can be built so far (the ADK paths, drivers and FTK Imager are x64). Add -SkipMedia to build the arm64 applications.'
}
if ($CleanOutputPath -and $SkipMedia) { throw 'CleanOutputPath cannot be combined with SkipMedia.' }
if (($AppBundle -or $AdditionsFolder) -and $SkipMedia) { throw '-AppBundle and -AdditionsFolder apply to building media; they cannot be combined with -SkipMedia.' }
if ($TraceLoads -and $AppBundle) { throw '-TraceLoads compiles the applications with the trace hook; it cannot use a prebuilt -AppBundle.' }
if ($AppBundle) { $AppBundle = [IO.Path]::GetFullPath($AppBundle).TrimEnd('\') }
$runtime = "win-$Architecture"
$machine = @{ x64 = 0x8664; arm64 = 0xAA64 }[$Architecture]

$components = Join-Path $root 'components'
. (Join-Path $components 'build\CleanImage.ps1')
# CleanImage.ps1 resets $script:CancelFile, which is this parameter: apply the one given.
$script:CancelFile = $PSBoundParameters['CancelFile']

$stamp = (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + [guid]::NewGuid().ToString('N').Substring(0, 8)
$workspace = $null
if (-not $SkipMedia) {
    if (-not $CleanOutputPath) { $CleanOutputPath = Join-Path $root "build\clean-$stamp" }
    if ($CleanOutputPath -notmatch '^[A-Za-z]:\\' -or $CleanOutputPath -match '["%!\r\n&|<>^]') {
        throw 'CleanOutputPath must be an absolute local path without command-shell metacharacters.'
    }
    $workspace = [IO.Path]::GetFullPath($CleanOutputPath).TrimEnd('\')
    if (Test-Path -LiteralPath $workspace) { throw "Clean workspace already exists; refusing reuse: $workspace" }
    # copype mounts boot.wim with DISM inside the workspace, which needs NTFS: on exFAT, FAT32 or ReFS
    # the mount reports success but copype cannot read its files ("Unable to copy boot file").
    $workspaceDrive = [IO.Path]::GetPathRoot($workspace)
    $workspaceFormat = $null
    try { $workspaceFormat = ([IO.DriveInfo]$workspaceDrive).DriveFormat } catch { }
    if (-not $workspaceFormat) { $workspaceFormat = 'not a readable drive' }
    if ($workspaceFormat -ne 'NTFS') {
        throw "The build workspace must be on an NTFS drive; $workspaceDrive is $workspaceFormat. Move GeckoFE Builder (or give -CleanOutputPath) to C: or another NTFS drive."
    }
}

function Get-AdkRoot {
    foreach ($key in @('HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows Kits\Installed Roots', 'HKLM:\SOFTWARE\Microsoft\Windows Kits\Installed Roots')) {
        $kits = (Get-ItemProperty -LiteralPath $key -Name KitsRoot10 -ErrorAction SilentlyContinue).KitsRoot10
        if ($kits -and (Test-Path -LiteralPath (Join-Path $kits 'Assessment and Deployment Kit'))) {
            return Join-Path $kits 'Assessment and Deployment Kit'
        }
    }
    'C:\Program Files (x86)\Windows Kits\10\Assessment and Deployment Kit'
}

<# The installed WinPE add-on's release (for example 10.1.26100.9457), for the build record. #>
function Get-AdkRelease {
    $entries = Get-ItemProperty -Path 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*', 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*' -ErrorAction SilentlyContinue
    $addOn = $entries | Where-Object { $_.DisplayName -like 'Windows Assessment and Deployment Kit Windows Preinstallation Environment*' } | Select-Object -First 1
    if ($addOn) { [string]$addOn.DisplayVersion } else { 'unknown' }
}

$adk = Get-AdkRoot
$csharp = Join-Path $components 'C#'
$explorer = Join-Path $components 'WinPEExplorer'
$imager = Join-Path $components 'Go\imager'
$displayModule = Join-Path $components 'Go\display'
$diskModule = Join-Path $components 'Go\disk'
$bitLockerModule = Join-Path $components 'Go\bitlocker'
$paths = [ordered]@{
    Solution          = Join-Path $csharp 'GeckoFE.sln'
    ExplorerTests     = Join-Path $explorer 'tests\WinPEExplorer.Tests\WinPEExplorer.Tests.csproj'
    CreateDeployment  = Join-Path $explorer 'Scripts\Create-Deployment.ps1'
    GoModule          = Join-Path $imager 'go.mod'
    # Go tools for the target, and x64 copies for this build host to run the tests with.
    Geckoimager          = Join-Path $imager "bin\$Architecture\geckoimager.exe"
    DisplaySetup      = Join-Path $displayModule "bin\$Architecture\DisplaySetup.exe"
    Geckodisk            = Join-Path $diskModule "bin\$Architecture\geckodisk.exe"
    Geckobitlocker       = Join-Path $bitLockerModule "bin\$Architecture\geckobitlocker.exe"
    TestGeckoimager      = Join-Path $imager 'bin\x64\geckoimager.exe'
    TestGeckodisk        = Join-Path $diskModule 'bin\x64\geckodisk.exe'
    CSharpTests       = Join-Path $csharp 'Tests\bin\Release\net10.0-windows\GeckoFE.Tests.exe'
    LoadTrace         = Join-Path $csharp 'LoadTrace\bin\Release\net10.0-windows\GeckoFE.LoadTrace.exe'
    DotNetTraces      = Join-Path $components 'build\dotnet-traced.txt'
    BitQuery          = Join-Path $components 'bitquery\BitQuery.bat'
    Icons             = Join-Path $components 'icons'
    Drivers           = Join-Path $components 'drivers'
    Bundle            = Join-Path $root "build\app-bundle-$Architecture"
    Log               = Join-Path $root "build\logs\GeckoFE-$Architecture-build-$stamp.log"
    CopyPE            = Join-Path $adk 'Windows Preinstallation Environment\copype.cmd'
    MakeMedia         = Join-Path $adk 'Windows Preinstallation Environment\MakeWinPEMedia.cmd'
    Components        = Join-Path $adk 'Windows Preinstallation Environment\amd64\WinPE_OCs'
    BaseWim           = Join-Path $adk 'Windows Preinstallation Environment\amd64\en-us\winpe.wim'
    AdkEnvironment    = Join-Path $adk 'Deployment Tools\DandISetEnv.bat'
    Oscdimg           = Join-Path $adk 'Deployment Tools\amd64\Oscdimg'
}
$requiredIcons = @('DiskTool.ico', 'DiskImager.ico', 'BitLockerUnlock.ico', 'FTKImager.ico', 'FileExplorer.ico', 'Shutdown.ico', 'BitQuery.ico', 'Help.ico', 'HelpCircle.ico', 'GeckoFEDesktop.ico')
$qualified = Get-QualifiedAdk -Components $components
$qualifiedWinPEVersion = $qualified.WindowsVersion
# The GeckoFE version, from the C# projects' shared settings (absent in GeckoFE Builder, where the
# prebuilt bundle's bundle.json carries it).
$geckofeVersion = $null
$versionProps = Join-Path $csharp 'Directory.Build.props'
if (Test-Path -LiteralPath $versionProps) { $geckofeVersion = ([xml](Get-Content -LiteralPath $versionProps -Raw)).Project.PropertyGroup.Version }

# The GeckoFE .NET programs; WinPEExplorer joins them in X:\Tools\GeckoFE from its own solution.
$applications = @('DiskTool\DiskTool.csproj', 'DiskImager\DiskImager.csproj', 'Desktop\GeckoFE.Desktop.csproj', 'BitLocker\GeckoFE.BitLocker.csproj', 'Help\GeckoFE.Help.csproj')

<#
Fails unless a PE file runs on the given machine type (default: the target's). Native code must
match it; a managed assembly may also be architecture-neutral IL, which is marked i386.
#>
function Assert-TargetImage {
    param([Parameter(Mandatory = $true)][string]$Path, [int]$Machine = $machine)
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { throw "Binary is missing: $Path" }
    $stream = [IO.File]::OpenRead($Path)
    try {
        $reader = [IO.BinaryReader]::new($stream)
        $stream.Position = 0x3c
        $peOffset = $reader.ReadInt32()
        if ($peOffset -lt 0 -or $peOffset -gt ($stream.Length - 256)) { throw "Invalid PE header: $Path" }
        $stream.Position = $peOffset
        if ($reader.ReadUInt32() -ne 0x00004550) { throw "Invalid PE header: $Path" }
        $fileMachine = $reader.ReadUInt16()
        $stream.Position = $peOffset + 24
        $magic = $reader.ReadUInt16()
        # The CLI (managed code) header is data directory 14; where it sits depends on PE32 or PE32+.
        $stream.Position = $peOffset + 24 + $(if ($magic -eq 0x20b) { 224 } else { 208 })
        $managed = $reader.ReadUInt32() -ne 0
        if ($fileMachine -ne $Machine -and -not ($managed -and $fileMachine -eq 0x14c)) {
            throw ('Wrong processor type (machine 0x{0:x4}, expected 0x{1:x4}): {2}' -f $fileMachine, $Machine, $Path)
        }
    }
    finally { $stream.Dispose() }
}

function Resolve-Go {
    $command = Get-Command -Name $GoExecutable -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $command -and $GoExecutable -eq 'go.exe') {
        $installed = Join-Path ($env:ProgramW6432, $env:ProgramFiles | Where-Object { $_ } | Select-Object -First 1) 'Go\bin\go.exe'
        $command = Get-Command -Name $installed -CommandType Application -ErrorAction SilentlyContinue
    }
    if (-not $command) {
        throw "Go compiler '$GoExecutable' was not found. Install Go 1.24 or newer, or pass -GoExecutable with its full path."
    }
    $command.Source
}

<# Runs Go with a fixed, reproducible environment and restores the caller's afterwards. #>
function Invoke-Go {
    param([string]$Go, [string]$Directory, [string[]]$Arguments, [string]$Description, [string]$Arch = 'amd64')
    $settings = @{ CGO_ENABLED = '0'; GOOS = 'windows'; GOARCH = $Arch; GOAMD64 = 'v1'; GOARM64 = 'v8.0'; GOFLAGS = ''; GOWORK = 'off' }
    $saved = @{}
    foreach ($name in $settings.Keys) {
        $saved[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
        [Environment]::SetEnvironmentVariable($name, $settings[$name], 'Process')
    }
    Push-Location -LiteralPath $Directory
    try { Invoke-Native -FilePath $Go -Arguments $Arguments -Description $Description }
    finally {
        Pop-Location
        foreach ($name in $saved.Keys) { [Environment]::SetEnvironmentVariable($name, $saved[$name], 'Process') }
    }
}

$totalSteps = if ($SkipMedia) { 3 } elseif ($AppBundle) { 5 } else { 6 }
$stepNumber = 0
$buildTimer = [Diagnostics.Stopwatch]::StartNew()
$stepTimer = $null

function Start-Step {
    param([string]$Title)
    Assert-NotCancelled
    $script:stepNumber++
    $script:stepTimer = [Diagnostics.Stopwatch]::StartNew()
    Write-Host ("[{0}/{1}] {2}" -f $script:stepNumber, $totalSteps, $Title)
    Write-BuildLog ''
    Write-BuildLog ("==== [{0}/{1}] {2} ({3})" -f $script:stepNumber, $totalSteps, $Title, (Get-Date -Format 's'))
}

function Complete-Step {
    param([string]$Result)
    Write-Host ("      {0} ({1:N0} s)" -f $Result, $script:stepTimer.Elapsed.TotalSeconds)
    Write-BuildLog "Result: $Result"
}

New-Item -ItemType Directory -Path (Split-Path $paths.Log -Parent) -Force | Out-Null
$script:BuildLogPath = $paths.Log
Write-BuildLog "GeckoFE $Architecture build $stamp; SkipMedia=$SkipMedia SkipTests=$SkipTests; ADK $adk"
Write-Host "GeckoFE $Architecture build - log: $($paths.Log)"

$mount = $null
$mounted = $false
$buildFailed = $false
$published = $null
try {
    Start-Step 'Preflight checks'
    if (-not $AppBundle) {
        # Compiling the applications needs the SDKs and sources; a prebuilt bundle needs neither.
        $go = Resolve-Go
        if (-not (Get-Command dotnet.exe -ErrorAction SilentlyContinue)) { throw 'The .NET SDK (dotnet.exe) is not on PATH.' }
        foreach ($path in @($paths.Solution, $paths.ExplorerTests, $paths.CreateDeployment, $paths.GoModule, $paths.BitQuery) +
            @($requiredIcons | ForEach-Object { Join-Path $paths.Icons $_ })) {
            if (-not (Test-Path -LiteralPath $path)) { throw "Required build input is missing: $path" }
        }
        foreach ($icon in Get-ChildItem -LiteralPath $paths.Icons -Filter '*.ico' -File) {
            $bytes = [IO.File]::ReadAllBytes($icon.FullName)
            if ($bytes.Length -lt 6 -or [BitConverter]::ToUInt16($bytes, 4) -lt 2) { throw "Icon does not contain multiple sizes: $($icon.FullName)" }
        }
    }
    $additions = Get-Additions -AdditionsFolder $AdditionsFolder
    $driverSources = @($paths.Drivers) + @(if ($additions.Drivers) { $additions.Drivers })
    $inputCount = 0
    if (-not $SkipMedia) {
        $principal = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
        if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
            throw $(if ($isBuilder) { 'Building media needs an administrator PowerShell: right-click Start, choose Terminal (Admin), and run the build again (see README.md).' }
                else { 'Building media services a WIM and needs an elevated PowerShell. Run as Administrator, or use -SkipMedia.' })
        }
        foreach ($name in @('CopyPE', 'MakeMedia', 'BaseWim', 'AdkEnvironment', 'Components')) {
            if (-not (Test-Path -LiteralPath $paths[$name])) { throw "Windows ADK component is missing: $($paths[$name])" }
        }
        foreach ($component in $script:WinPEComponents) {
            foreach ($cab in @("WinPE-$component.cab", "en-us\WinPE-${component}_en-us.cab")) {
                if (-not (Test-Path -LiteralPath (Join-Path $paths.Components $cab))) { throw "ADK optional component is missing: $cab" }
            }
        }
        $baseVersion = [string](Get-WindowsImage -ImagePath $paths.BaseWim -Index 1).Version
        $adkRelease = Get-AdkRelease
        if ($baseVersion -ne $qualifiedWinPEVersion) {
            throw "Inputs are qualified against ADK WinPE $qualifiedWinPEVersion, not $baseVersion. Use the matching ADK or deliberately requalify."
        }
        Assert-OrdinaryPath $workspace
        $inputCount = Assert-CleanInputs -Components $components
        foreach ($shared in Assert-NoConflictingStorageDrivers -Source $driverSources) {
            Write-BuildLog "Note: driver packages share a non-storage hardware ID: $shared"
        }
    }
    $additionsSummary = @(
        if ($additions.DriverPackages.Count) { "$($additions.DriverPackages.Count) extra driver package" + $(if ($additions.DriverPackages.Count -eq 1) { '' } else { 's' }) }
        if ($additions.FtkImager) { "replacement FTK Imager $($additions.FtkImager.Version)" }
    ) -join '; '
    Complete-Step ($(if ($SkipMedia) { 'tools found' } else { "$inputCount pinned inputs verified; ADK $adkRelease$(if ($adkRelease -ne $qualified.AdkRelease) { " (tested: $($qualified.AdkRelease))" }), WinPE $baseVersion" }) +
        $(if ($additionsSummary) { "; $additionsSummary" } else { '' }))

    if ($AppBundle) {
        Start-Step 'Verifying the prebuilt application bundle'
        $bundleManifest = Assert-AppBundle -Bundle $AppBundle -Architecture $Architecture
        Assert-BundleTargets -Bundle $AppBundle -Icons $requiredIcons
        $bundle = $paths.Bundle
        if (Test-Path -LiteralPath $bundle) { Remove-Item -LiteralPath $bundle -Recurse -Force }
        $bundleFiles = Copy-VerifiedTree -Source $AppBundle -Destination $bundle
        Remove-Item -LiteralPath (Join-Path $bundle 'BootMedia.id') -ErrorAction SilentlyContinue
        # A per-build tag: Disk Tool finds the boot medium by matching this GUID on it.
        $bootMediaId = [guid]::NewGuid().ToString()
        Set-Content -LiteralPath (Join-Path $bundle 'BootMedia.id') -Value $bootMediaId -Encoding ASCII
        Complete-Step ("GeckoFE {0} for {1}; {2} files match bundle.json; .NET {3}" -f $bundleManifest.Version, $Architecture, $bundleFiles, $bundleManifest.DotNet)
    }
    else {
        Start-Step ('Building applications' + $(if ($SkipTests) { '' } else { ' and running tests' }))
        $goTools = @(
            @{ Module = $imager; Output = 'geckoimager.exe'; Package = '.\cmd\geckoimager'; Linker = '' },
            @{ Module = $diskModule; Output = 'geckodisk.exe'; Package = '.\cmd\geckodisk'; Linker = '' },
            @{ Module = $bitLockerModule; Output = 'geckobitlocker.exe'; Package = '.\cmd\geckobitlocker'; Linker = '' },
            # A GUI-subsystem exe, so no console window opens when the desktop runs it.
            @{ Module = $displayModule; Output = 'DisplaySetup.exe'; Package = '.\cmd\DisplaySetup'; Linker = ' -H=windowsgui' }
        )
        # -s -w leave out the symbol table and DWARF debug data (about a quarter of each exe). A
        # panic still names the function and line: those come from the runtime's own tables.
        $goLinker = '-s -w'
        $hostCopies = @(if ($Architecture -ne 'x64' -and -not $SkipTests) { 'x64' })
        foreach ($tool in $goTools) {
            foreach ($arch in @($Architecture) + $hostCopies) {
                $output = Join-Path $tool.Module "bin\$arch\$($tool.Output)"
                Invoke-Go -Go $go -Directory $tool.Module -Arch (@{ x64 = 'amd64'; arm64 = 'arm64' }[$arch]) -Description "Go build of $($tool.Output) ($arch)" `
                    -Arguments @('build', '-trimpath', "-ldflags=$goLinker$($tool.Linker)", '-o', $output, $tool.Package)
            }
        }
        if ($Architecture -eq 'x64') {
            Invoke-Native -FilePath $paths.Geckoimager -Arguments @('--version') -Description 'geckoimager startup check'
        }
        Invoke-Native -FilePath 'dotnet.exe' -Arguments @('build', $paths.Solution, '-c', 'Release', '--nologo', '-v', 'minimal') -Description 'C# build'
        $testSummary = 'tests skipped'
        if (-not $SkipTests) {
            # The tests run on this x64 host, whatever the target.
            Invoke-Go -Go $go -Directory (Join-Path $components 'Go\ewf') -Arguments @('test', '-short', './...') -Description 'Go ewf tests'
            Invoke-Go -Go $go -Directory $imager -Arguments @('test', '-short', './...') -Description 'Go imager tests'
            Invoke-Go -Go $go -Directory $diskModule -Arguments @('test', './...') -Description 'Go disk tests'
            Invoke-Go -Go $go -Directory $bitLockerModule -Arguments @('test', './...') -Description 'Go BitLocker tests'
            Invoke-Go -Go $go -Directory $displayModule -Arguments @('test', './...') -Description 'Go display tests'
            Invoke-Native -FilePath $paths.CSharpTests -Arguments @($paths.TestGeckoimager, $paths.TestGeckodisk) -Description 'C# tests'
            Invoke-Native -FilePath 'dotnet.exe' -Arguments @('build', $paths.ExplorerTests, '-c', 'Release', '--nologo', '-v', 'minimal') -Description 'WinPEExplorer test build'
            Invoke-Native -FilePath (Join-Path $explorer 'tests\WinPEExplorer.Tests\bin\Release\net10.0-windows\WinPEExplorer.Tests.exe') -Description 'WinPEExplorer tests'
            # The image-script fixture tests: synthetic folders and a private HKCU key, no DISM or
            # elevation. Each runs in its own process because it dot-sources CleanImage.ps1.
            foreach ($fixtureTest in @('Test-CleanImage.ps1', 'Test-TimeZone.ps1')) {
                Invoke-Native -FilePath 'powershell.exe' -Arguments @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $components "build\$fixtureTest")) -Description $fixtureTest
            }
            $testSummary = 'all tests passed'
        }
        Complete-Step "geckoimager, geckodisk, geckobitlocker, DisplaySetup and the C# applications built for $Architecture; $testSummary"

        Start-Step 'Assembling the application bundle'
        $bundle = $paths.Bundle
        if (Test-Path -LiteralPath $bundle) { Remove-Item -LiteralPath $bundle -Recurse -Force }
        New-Item -ItemType Directory -Path (Join-Path $bundle 'App Icons') -Force | Out-Null
        # Every .NET program is published self-contained into the same folder, so the image holds
        # one copy of the .NET runtime. ReadyToRun precompiles them for a fast start.
        foreach ($project in @($applications) + @(if ($TraceLoads) { 'LoadTrace\GeckoFE.LoadTrace.csproj' })) {
            Invoke-Native -FilePath 'dotnet.exe' -Description "Publish $(Split-Path $project -Leaf)" -Arguments @('publish', (Join-Path $csharp $project),
                '-c', 'Release', '-r', $runtime, '--self-contained', '-p:PublishReadyToRun=true', '--nologo', '-v', 'minimal', '-o', $bundle)
        }
        $explorerArtifact = Join-Path $explorer "artifacts\geckofe\$stamp"
        $explorerPackage = & $paths.CreateDeployment -ArtifactDirectory "artifacts\geckofe\$stamp" -Runtime $runtime
        foreach ($file in Get-ChildItem -LiteralPath $explorerPackage -Recurse -File) {
            $relative = $file.FullName.Substring($explorerPackage.Length).TrimStart('\')
            $target = Join-Path $bundle $relative
            if (Test-Path -LiteralPath $target) {
                # A shared runtime file must be identical, or the two solutions used different SDKs.
                if ((Get-FileHash -LiteralPath $target).Hash -ne (Get-FileHash -LiteralPath $file.FullName).Hash) {
                    throw "WinPEExplorer and the GeckoFE programs disagree on a shared file: $relative. Build both with the SDK pinned in components\global.json."
                }
                continue
            }
            New-Item -ItemType Directory -Path (Split-Path $target -Parent) -Force | Out-Null
            Copy-Item -LiteralPath $file.FullName -Destination $target
        }
        Remove-Item -LiteralPath $explorerArtifact -Recurse -Force
        Get-ChildItem -LiteralPath $bundle -Recurse -Filter '*.pdb' -File | Remove-Item -Force
        $unused = Remove-BundleRuntimeFiles -Bundle $bundle -Names $script:UnusedRuntimeFiles
        Write-BuildLog ("Unused .NET runtime files removed: {0} ({1:N1} MB)" -f $unused.Count, ($unused.Bytes / 1MB))
        $dotNetSummary = 'all .NET runtime files kept'
        if (-not $TraceLoads) {
            # The runtime files no program can reach, by reference or in a saved load trace.
            $keepList = Join-Path $root "build\dotnet-keep-$Architecture.json"
            Invoke-Native -FilePath $paths.LoadTrace -Description '.NET keep-list' -Arguments (@('keep-list', $bundle, $keepList) +
                @(if (Test-Path -LiteralPath $paths.DotNetTraces) { $paths.DotNetTraces }))
            $unreached = @((Get-Content -LiteralPath $keepList -Raw | ConvertFrom-Json).Remove)
            $trimmedDotNet = if ($unreached.Count) { Remove-BundleRuntimeFiles -Bundle $bundle -Names $unreached } else { [pscustomobject]@{ Count = 0; Bytes = 0 } }
            Write-BuildLog ("Unreachable .NET runtime files removed: {0} ({1:N1} MB): {2}" -f $trimmedDotNet.Count, ($trimmedDotNet.Bytes / 1MB), ($unreached -join ', '))
            $dotNetSummary = '{0} unused .NET files left out ({1:N0} MB)' -f ($unused.Count + $trimmedDotNet.Count), (($unused.Bytes + $trimmedDotNet.Bytes) / 1MB)
        }
        Copy-Item -LiteralPath $paths.Geckoimager, $paths.Geckodisk, $paths.Geckobitlocker, $paths.DisplaySetup, $paths.BitQuery -Destination $bundle
        # The Apache 2.0 licence and notice travel with the binaries (licence section 4).
        Copy-Item -LiteralPath (Join-Path $root 'LICENSE'), (Join-Path $root 'NOTICE') -Destination $bundle
        Copy-Item -Path (Join-Path $paths.Icons '*.ico') -Destination (Join-Path $bundle 'App Icons')
        # A per-build tag: Disk Tool finds the boot medium by matching this GUID on it.
        $bootMediaId = [guid]::NewGuid().ToString()
        Set-Content -LiteralPath (Join-Path $bundle 'BootMedia.id') -Value $bootMediaId -Encoding ASCII
        Assert-BundleTargets -Bundle $bundle -Icons $requiredIcons
        $frameworks = @(Get-ChildItem -LiteralPath $bundle -Filter '*.runtimeconfig.json' -File | ForEach-Object {
            (Get-Content -LiteralPath $_.FullName -Raw | ConvertFrom-Json).runtimeOptions.includedFrameworks | ForEach-Object { "$($_.name) $($_.version)" }
        } | Sort-Object -Unique)
        if (@($frameworks | ForEach-Object { $_.Split(' ')[1] } | Sort-Object -Unique).Count -ne 1) {
            throw "The .NET programs were published against different runtimes: $($frameworks -join '; ')"
        }
        $binaries = @(Get-ChildItem -LiteralPath $bundle -Recurse -File | Where-Object { $_.Extension -in '.exe', '.dll' })
        foreach ($binary in $binaries) { Assert-TargetImage -Path $binary.FullName }
        $files = @(Get-ChildItem -LiteralPath $bundle -Recurse -File)
        # So this bundle can be shipped prebuilt and checked by a GeckoFE Builder build (-AppBundle).
        $dotNet = $frameworks[0].Split(' ')[1]
        Write-BundleManifest -Bundle $bundle -Version $geckofeVersion -Architecture $Architecture -DotNet $dotNet
        $bundleManifest = [pscustomobject]@{ Version = $geckofeVersion; DotNet = $dotNet }
        Complete-Step ("{0} files, {1:N0} MB; {2} binaries confirmed for {3}; .NET {4}; {5}{6}" -f $files.Count, (($files | Measure-Object Length -Sum).Sum / 1MB),
            $binaries.Count, $Architecture, $dotNet, $dotNetSummary, $(if ($TraceLoads) { '; TRACE BUILD (not for evidence)' } else { '' }))
    }

    if ($SkipMedia) {
        Write-Host ("Applications built in {0:N0} s. Bundle: {1}" -f $buildTimer.Elapsed.TotalSeconds, $bundle)
        return
    }

    Start-Step 'Creating a fresh ADK workspace'
    New-Item -ItemType Directory -Path (Split-Path $workspace -Parent) -Force | Out-Null
    Invoke-Native -FilePath $env:ComSpec -Arguments @('/d', '/s', '/c', "call `"$($paths.AdkEnvironment)`" >nul && call `"$($paths.CopyPE)`" amd64 `"$workspace`"") -Description 'copype'
    $media = Join-Path $workspace 'media'
    $wim = Join-Path $media 'sources\boot.wim'
    $mount = Join-Path $workspace 'mount'
    Copy-Item -LiteralPath (Join-Path $components 'build\clean-inputs.json') -Destination (Join-Path $workspace 'clean-inputs.json')
    Write-BuildLog ('Base WIM SHA-256: ' + (Get-FileHash -LiteralPath $paths.BaseWim).Hash)
    Invoke-Dism -Arguments @('/Mount-Image', "/ImageFile:$wim", '/Index:1', "/MountDir:$mount")
    $mounted = $true
    Complete-Step "workspace $workspace; boot.wim mounted"

    Start-Step 'Customising the image'
    $staged = Install-CleanLayout -Components $components -Mount $mount -AppBundle $bundle `
        -FtkImager $additions.FtkImager.Folder
    Assert-TargetImage -Path (Join-Path $mount 'Windows\System32\ExplorerFrame.dll')
    $fontCount = Install-ImageFonts -Components $components -Mount $mount
    $trimmed = Remove-UnneededFonts -Mount $mount
    Add-CleanDrivers -Source $driverSources -Mount $mount -Staging $workspace
    Invoke-Dism -Arguments @("/Image:$mount", '/Get-Drivers', '/Format:Table')
    $drivers = Assert-CleanDrivers -Source $driverSources -Mount $mount
    $packages = Install-WinPEComponents -Mount $mount -ComponentDirectory $paths.Components
    $cleaned = Optimize-CleanImage -Mount $mount
    Set-CleanRegistry -Mount $mount
    # Who built this image, from what, and how it differs from a standard GeckoFE release.
    $buildRecord = [ordered]@{
        Schema = 1; GeckoFE = $bundleManifest.Version; Architecture = $Architecture; DotNet = $bundleManifest.DotNet
        Built = (Get-Date).ToString('yyyy-MM-ddTHH:mm:ssK'); BuildComputer = $env:COMPUTERNAME; BuildId = $stamp
        Adk = $adkRelease; WinPE = $baseVersion
        AppBundle = [ordered]@{ Source = $(if ($AppBundle) { 'prebuilt' } else { 'compiled' }); SHA256 = (Get-FileHash -LiteralPath (Join-Path $bundle 'bundle.json')).Hash }
        StandardInputs = [ordered]@{ Files = $inputCount; SHA256 = (Get-FileHash -LiteralPath (Join-Path $components 'build\clean-inputs.json')).Hash }
        # From the bundle itself, so a prebuilt trace bundle is marked too.
        TraceLoads = Test-Path -LiteralPath (Join-Path $bundle 'GeckoFE.LoadTrace.dll')
        Additions = [ordered]@{
            Customised = [bool]($additions.DriverPackages.Count -or $additions.FtkImager)
            Drivers = @($additions.DriverPackages); FtkImager = $additions.FtkImager
        }
    }
    $buildRecordJson = $buildRecord | ConvertTo-Json -Depth 6
    Set-Content -LiteralPath (Join-Path $mount 'Tools\GeckoFE\GeckoFE-Build.json') -Value $buildRecordJson -Encoding UTF8
    Write-BuildLog ("Image size before commit (raw):`r`n  " + ((Get-ImageSizeReport -Mount $mount) -join "`r`n  "))
    Complete-Step ("$staged files staged and verified; $fontCount fonts added, {0} unneeded removed ({1:N1} MB); $drivers driver packages; $packages component packages; {2}; registry configured" -f
        $trimmed.Count, ($trimmed.Bytes / 1MB), $(if ($cleaned) { 'component store cleaned' } else { 'component cleanup not supported' }))

    Start-Step 'Saving the image and creating the ISO and media folder'
    Invoke-Dism -Arguments @('/Unmount-Image', "/MountDir:$mount", '/Commit')
    $mounted = $false
    $wimSize = Compress-CleanWim -Wim $wim
    $bootTrim = Remove-UnneededBootFiles -Media $media
    $bootMenus = Set-CleanBootMenu -Media $media
    Set-Content -LiteralPath (Join-Path $media 'GeckoFE-BootMedia.id') -Value $bootMediaId -Encoding ASCII
    Set-Content -LiteralPath (Join-Path $media 'GeckoFE-Build.json') -Value $buildRecordJson -Encoding UTF8
    $iso = Join-Path $workspace 'GeckoFE_x64.iso'
    $previousPath = $env:Path
    try {
        $env:Path = "$($paths.Oscdimg);$env:Path"
        Invoke-Native -FilePath $paths.MakeMedia -Arguments @('/ISO', $workspace, $iso) -Description 'MakeWinPEMedia'
    }
    finally { $env:Path = $previousPath }
    if (-not (Test-Path -LiteralPath $iso -PathType Leaf) -or (Get-Item -LiteralPath $iso).Length -eq 0) {
        throw "MakeWinPEMedia did not create the ISO: $iso"
    }
    foreach ($image in @(Get-WindowsImage -Mounted)) {
        if ([IO.Path]::GetFullPath($image.ImagePath).StartsWith((Join-Path $outputRoot 'media') + '\', [StringComparison]::OrdinalIgnoreCase)) {
            throw "Cannot replace the media folder while its boot image is mounted: $($image.ImagePath)"
        }
    }
    $published = Publish-CleanMedia -Workspace $workspace -DestinationRoot $outputRoot -BackupRoot (Join-Path $root 'backups')
    Complete-Step ("boot.wim {0:N0} MB after export (was {1:N0} MB); {2} unused boot files removed ({3:N1} MB); GeckoFE boot menu in {4} boot stores; ISO {5:N0} MB; media and ISO saved in {6}" -f
        ($wimSize.After / 1MB), ($wimSize.Before / 1MB), $bootTrim.Count, ($bootTrim.Bytes / 1MB), $bootMenus, ((Get-Item -LiteralPath $published.Iso).Length / 1MB), $outputRoot)
}
catch {
    Write-BuildLog ("FAILED: " + $_.Exception.Message + [Environment]::NewLine + $_.ScriptStackTrace)
    Write-Host ''
    Write-Host "Build failed: $($_.Exception.Message)" -ForegroundColor Red
    Write-Host "Full log: $($paths.Log)"
    if ($workspace -and (Test-Path -LiteralPath $workspace)) { Write-Host "Workspace kept for inspection: $workspace" }
    # Reported once above; exit (after the finally block) instead of re-printing the error record.
    $buildFailed = $true
}
finally {
    # Clean-up runs even when the build was cancelled.
    $script:CancelFile = $null
    if ($mounted) {
        # Never leave a mounted image behind, including after Ctrl+C. DISM can refuse while it is
        # still releasing files from the step that just ended (0xC1420117), so retry briefly.
        $discarded = $false
        for ($attempt = 1; $attempt -le 4 -and -not $discarded; $attempt++) {
            # A hive still loaded from the image keeps the mount busy.
            try { foreach ($hive in @(Dismount-MountHives -Mount $mount)) { Write-BuildLog "Unloaded hive left loaded from the image: $hive" } }
            catch { Write-BuildLog "Hive check failed: $($_.Exception.Message)" }
            try {
                Invoke-Dism -Arguments @('/Unmount-Image', "/MountDir:$mount", '/Discard')
                $discarded = $true
            }
            catch {
                Write-BuildLog "Discard attempt $attempt failed: $($_.Exception.Message)"
                if ($attempt -lt 4) { Start-Sleep -Seconds 10 }
            }
        }
        if (-not $discarded) { Write-Warning "Could not discard the mounted image at $mount. Run: dism /Unmount-Image /MountDir:`"$mount`" /Discard" }
        try { Invoke-Dism -Arguments @('/Cleanup-Mountpoints') }
        catch { Write-Warning "DISM mount-point cleanup failed: $($_.Exception.Message)" }
    }
}

if ($buildFailed) { exit 1 }

# The workspace is a copy of what was just published.
Remove-Item -LiteralPath $workspace -Recurse -Force
Write-Host ''
Write-Host ("Build complete in {0:mm\:ss}." -f $buildTimer.Elapsed)
Write-Host "  Media:   $($published.Media)"
Write-Host "  ISO:     $($published.Iso)"
Write-Host "  SHA-256: $($published.IsoSha256)"
if ($published.PreviousSaved) { Write-Host "  Previous media and ISO: $($published.Backup)" }
if ($additionsSummary) { Write-Host "  Additions: $additionsSummary (recorded in GeckoFE-Build.json on the media)." }
Write-Host '  Boot-test the image on the intended hardware before forensic use.'
