<#
.SYNOPSIS
Image-building functions shared by Build-GeckoFE.ps1 and the fixture tests in this folder.

.DESCRIPTION
Dot-source this file. Nothing here runs on load. Native tools write only to the build log
($script:BuildLogPath, when set); failures include the tool's last 30 lines of output.
#>

# Components folders whose every file is pinned in clean-inputs.json.
$script:CleanInputRoots = @('startup', 'shell\System32', 'powershell', 'FTK Imager', 'FTK Imager support', 'drivers', 'icons', 'bitquery', 'fonts')

# components\startup files staged into the image; the rest go to Tools\GeckoFE.
$script:StartupFiles = @('Startup.cmd', 'Startup.vbs', 'winpeshl.ini', 'GeckoFE-Unattend.xml', 'startnet.cmd')
$script:System32StartupFiles = @('winpeshl.ini', 'GeckoFE-Unattend.xml', 'startnet.cmd')

# ADK optional components, in dependency order; each is installed with its en-US language pack.
$script:WinPEComponents = @('WMI', 'NetFx', 'Scripting', 'PowerShell', 'DismCmdlets', 'SecureStartup', 'StorageWMI', 'HTA')

# GeckoFE's interface font: Open Sans (SIL Open Font License 1.1, free to redistribute), from
# components\fonts, staged and registered in the image. Segoe UI is Microsoft's and may not be
# redistributed, and the ADK's WinPE has every Segoe UI style except Regular (so requests for it
# fell back to Segoe UI Italic). Instead the image maps "Segoe UI" to Open Sans
# ($script:FontSubstitutes) and drops WinPE's remaining Segoe UI files ($script:ReplacedFonts),
# so title bars, message boxes and other programs (FTK Imager) use Open Sans too.
$script:UiFonts = @(
    @{ File = 'OpenSans-Regular.ttf'; Name = 'Open Sans (TrueType)' },
    @{ File = 'OpenSans-Bold.ttf'; Name = 'Open Sans Bold (TrueType)' },
    @{ File = 'OpenSans-Italic.ttf'; Name = 'Open Sans Italic (TrueType)' },
    @{ File = 'OpenSans-BoldItalic.ttf'; Name = 'Open Sans Bold Italic (TrueType)' }
)
$script:FontSubstitutes = [ordered]@{ 'Segoe UI' = 'Open Sans' }
# WinPE's Segoe UI Bold, Italic and Bold Italic: always removed, so
# every request for Segoe UI goes through the substitute instead of finding one of these styles.
$script:ReplacedFonts = @('segoeui.ttf', 'segoeuib.ttf', 'segoeuii.ttf', 'segoeuiz.ttf')

# Fonts in the ADK's WinPE that nothing in GeckoFE uses, removed to make the image smaller
# Kept: Segoe UI Symbol (symbol fallback), Tahoma and Microsoft Sans Serif (MS Shell Dlg,
# FTK Imager's dialogs), Consolas and Lucida Console (console and hex views), Marlett (window
# buttons) and the Western raster console fonts. WinPEExplorer draws its icons itself, so the
# MDL2 icon font is not needed. Without Segoe UI Emoji, emoji in file names show as boxes.
$script:UnneededFonts = @(
    'seguiemj.ttf',                                              # Segoe UI Emoji (12.6 MB)
    'seguihis.ttf', 'sylfaen.ttf',                               # historic scripts, Armenian/Georgian
    'segoeuil.ttf', 'segoeuisl.ttf', 'seguili.ttf', 'seguisli.ttf',   # Segoe UI Light, Semilight
    'seguisb.ttf', 'seguisbi.ttf', 'seguibl.ttf', 'seguibli.ttf',     # Segoe UI Semibold, Black
    'segmdl2.ttf'                                                # Segoe MDL2 Assets
)
# East Asian code-page raster fonts (Japanese, Korean, Chinese consoles).
$script:UnneededFontPattern = '^(app|vga)(932|936|949|950)\.fon$|^[jhsc](8514|vga)(fix|oem|sys)\.fon$'

# FTK Imager files not staged into the image: langs\ holds only its translations (the English
# interface is built in), about 20 MB per copy. Defender_Exclusion\ holds Exterro's scripts that
# add or remove Microsoft Defender exclusions on an installed Windows: WinPE has no Defender, and
# run from the media on a live system the REMOVE script would clear every Defender exclusion and
# change the machine-wide execution policy. Both were removed from the pinned copy on 2026-11-28;
# they stay excluded because a replacement FTK Imager (extras) can still contain them.
$script:FtkExcluded = @('langs\*', 'Defender_Exclusion\*')

# .NET runtime files no GeckoFE program uses: crash dumps and debugger support (createdump,
# mscordaccore, mscordbi, DiaSymReader), the optional standalone garbage collectors (loaded only
# when DOTNET_GCName names one) and QUIC (HTTP/3; nothing in GeckoFE uses the network).
$script:UnusedRuntimeFiles = @('createdump.exe', 'mscordaccore.dll', 'mscordaccore_*.dll', 'mscordbi.dll',
    'Microsoft.DiaSymReader.Native.*.dll', 'clrgc.dll', 'clrgcexp.dll', 'msquic.dll')

# Files one GeckoFE program starts or reads from X:\Tools\GeckoFE (Common\Paths.cs and the
# startup files). The build fails if any is missing from the bundle.
$script:BundleTargets = @('DiskTool.exe', 'DiskImager.exe', 'GeckoFE.BitLocker.exe', 'GeckoFE.Help.exe', 'GeckoFE.Desktop.exe',
    'WinPEExplorer.exe', 'DisplaySetup.exe', 'geckodisk.exe', 'geckoimager.exe', 'geckobitlocker.exe', 'BitQuery.bat', 'tpm-vendors.json')

# Boot manager files in the media that an English boot menu never uses: the East Asian boot fonts
# (about 25 MB across Boot\ and EFI\Microsoft\Boot\) and every language folder but en-US and en-GB.
$script:UnneededBootFonts = '^(chs|cht|jpn|kor|malgunn?|meiryon?|msjhn?|msyhn?)_boot\.ttf$'
$script:BootLanguages = @('en-us', 'en-gb')

$script:WinPEExplorerPath = 'X:\Tools\GeckoFE\WinPEExplorer.exe'

$script:BuildLogPath = $null

# When this file exists the build stops before its next tool (Build-GeckoFE.ps1 -CancelFile,
# used by GeckoFE Builder). The tool already running finishes: stopping DISM part-way through
# servicing leaves a mount it cannot discard.
$script:CancelFile = $null

function Assert-NotCancelled {
    if ($script:CancelFile -and (Test-Path -LiteralPath $script:CancelFile)) {
        throw 'The build was cancelled.'
    }
}

function Write-BuildLog {
    param([AllowEmptyString()][string]$Text)
    if ($script:BuildLogPath) {
        Add-Content -LiteralPath $script:BuildLogPath -Value $Text -Encoding UTF8
    }
}

<# Runs a native program with its output in the build log; throws with the output tail on failure. #>
function Invoke-Native {
    param(
        [Parameter(Mandatory = $true)][string]$FilePath,
        [string[]]$Arguments = @(),
        [Parameter(Mandatory = $true)][string]$Description,
        # Also return the tool's output lines.
        [switch]$PassThru
    )
    Assert-NotCancelled
    Write-BuildLog ('> ' + $FilePath + ' ' + ($Arguments -join ' '))
    # Windows PowerShell turns native stderr into errors; collect it as text instead.
    $ErrorActionPreference = 'Continue'
    $output = @(& $FilePath @Arguments 2>&1 | ForEach-Object { "$_" })
    $exitCode = $LASTEXITCODE
    $ErrorActionPreference = 'Stop'
    Write-BuildLog ($output -join [Environment]::NewLine)
    if ($exitCode -ne 0) {
        throw "$Description failed with exit code $exitCode.`n" + (($output | Select-Object -Last 30) -join "`n")
    }
    if ($PassThru) { $output }
}

function Invoke-Dism {
    param([Parameter(Mandatory = $true)][string[]]$Arguments)
    Invoke-Native -FilePath 'dism.exe' -Arguments (@('/English') + $Arguments) -Description ('DISM ' + ($Arguments | Where-Object { $_ -like '/*' -and $_ -notlike '/Image:*' } | Select-Object -First 1))
}

function Invoke-CheckedReg {
    param([Parameter(Mandatory = $true)][string[]]$Arguments)
    Invoke-Native -FilePath 'reg.exe' -Arguments $Arguments -Description ("Registry operation '" + ($Arguments -join ' ') + "'")
}

function Get-CleanInputRoots {
    $script:CleanInputRoots
}

function Assert-OrdinaryPath {
    param([Parameter(Mandatory = $true)][string]$Path)
    $current = [IO.Path]::GetFullPath($Path)
    while ($current) {
        if (Test-Path -LiteralPath $current) {
            if ((Get-Item -LiteralPath $current -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
                throw "Reparse-point build paths are unsupported: $current"
            }
        }
        $parent = Split-Path -Path $current -Parent
        if ($parent -eq $current) { break }
        $current = $parent
    }
}

<#
The base Windows PE version the inputs are qualified against (the build refuses any other) and
the ADK release they were tested with, from clean-inputs.json. GeckoFE Builder reads the same file.
#>
function Get-QualifiedAdk {
    param([Parameter(Mandatory = $true)][string]$Components)
    $manifest = Get-Content -LiteralPath (Join-Path $Components 'build\clean-inputs.json') -Raw | ConvertFrom-Json
    if ($manifest.WindowsVersion -notmatch '^\d+\.\d+\.\d+\.\d+$' -or $manifest.AdkRelease -notmatch '^\d+\.\d+\.\d+\.\d+$') {
        throw 'clean-inputs.json does not record the qualified WindowsVersion and AdkRelease.'
    }
    [pscustomobject]@{ WindowsVersion = [string]$manifest.WindowsVersion; AdkRelease = [string]$manifest.AdkRelease }
}

<# Verifies every pinned input against clean-inputs.json and returns the number of files checked. #>
function Assert-CleanInputs {
    param([Parameter(Mandatory = $true)][string]$Components)
    $manifestPath = Join-Path $Components 'build\clean-inputs.json'
    $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
    if ($manifest.Schema -ne 1 -or $manifest.WindowsVersion -notmatch '^\d+\.\d+\.\d+\.\d+$') {
        throw "Unsupported clean input manifest: $manifestPath"
    }
    $actual = @{}
    foreach ($directory in Get-CleanInputRoots) {
        $path = Join-Path $Components $directory
        Assert-OrdinaryPath $path
        if (-not (Test-Path -LiteralPath $path -PathType Container)) {
            throw "Required clean-build input directory missing: $path"
        }
        foreach ($item in Get-ChildItem -LiteralPath $path -Recurse -Force) {
            if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
                throw "Reparse point in clean-build inputs: $($item.FullName)"
            }
            if (-not $item.PSIsContainer) {
                $actual[$item.FullName.Substring($Components.TrimEnd('\').Length + 1)] = $item.FullName
            }
        }
    }
    $seen = @{}
    $skipped = @{}
    foreach ($file in $manifest.Files) {
        if ($seen.ContainsKey($file.Path) -or $skipped.ContainsKey($file.Path)) { throw "Duplicate clean-build input: $($file.Path)" }
        # A pinned file that is never staged into the image (FtkExcluded: FTK Imager's translations
        # and Defender exclusion scripts) may be
        # absent, as in GeckoFE Builder; when present it must still match its pin.
        if (-not $actual.ContainsKey($file.Path) -and @($script:FtkExcluded | Where-Object { $file.Path -like "FTK Imager\$_" }).Count) {
            $skipped[$file.Path] = $true
            continue
        }
        if (-not $actual.ContainsKey($file.Path)) {
            throw "Missing clean-build input: $($file.Path)"
        }
        $seen[$file.Path] = $true
        if ((Get-FileHash -LiteralPath $actual[$file.Path] -Algorithm SHA256).Hash -ne $file.SHA256) {
            throw "Clean-build input hash differs: $($file.Path). Review the change and deliberately refresh clean-inputs.json."
        }
    }
    if ($actual.Count -ne $seen.Count) {
        $unrecorded = @($actual.Keys | Where-Object { -not $seen.ContainsKey($_) } | Select-Object -First 5)
        throw "Unrecorded clean-build files detected (for example $($unrecorded -join ', ')). Review additions and deliberately refresh clean-inputs.json."
    }
    $seen.Count
}

<#
Copies a tree, verifying each file's SHA-256 after copying; returns the number of files.
Files whose path relative to Source matches an -Exclude wildcard are not copied.
#>
<#
Removes the Mark of the Web (the Zone.Identifier stream Windows adds to downloaded files, and that
unzipping a downloaded GeckoFE Builder passes to every file) from a file staged into the image.
Copy-Item keeps the stream and the WIM stores it, so a marked file would still look downloaded in WinPE.
.NET Framework then refuses to load a marked assembly (0x80131515), which stopped the TPM module
loading. Nothing on GeckoFE media should be marked as downloaded.
#>
function Clear-DownloadMark {
    param([Parameter(Mandatory = $true)][string]$Path)
    if (Get-Item -LiteralPath $Path -Stream 'Zone.Identifier' -ErrorAction SilentlyContinue) {
        Remove-Item -LiteralPath $Path -Stream 'Zone.Identifier' -Force
        if (Get-Item -LiteralPath $Path -Stream 'Zone.Identifier' -ErrorAction SilentlyContinue) {
            throw "The download mark could not be removed from a staged file: $Path"
        }
    }
}

function Copy-VerifiedTree {
    param(
        [Parameter(Mandatory = $true)][string]$Source,
        [Parameter(Mandatory = $true)][string]$Destination,
        [string[]]$Exclude = @()
    )
    Assert-OrdinaryPath $Destination
    New-Item -ItemType Directory -Path $Destination -Force | Out-Null
    $count = 0
    foreach ($file in Get-ChildItem -LiteralPath $Source -Recurse -File -Force) {
        $relative = $file.FullName.Substring($Source.TrimEnd('\').Length + 1)
        if (@($Exclude | Where-Object { $relative -like $_ }).Count) { continue }
        $target = Join-Path $Destination $relative
        Assert-OrdinaryPath $file.FullName
        Assert-OrdinaryPath $target
        New-Item -ItemType Directory -Path (Split-Path $target -Parent) -Force | Out-Null
        Copy-Item -LiteralPath $file.FullName -Destination $target -Force
        Clear-DownloadMark -Path $target
        if ((Get-FileHash -LiteralPath $file.FullName).Hash -ne (Get-FileHash -LiteralPath $target).Hash) {
            throw "Staged clean-build input differs: $target"
        }
        $count++
    }
    $count
}

<#
Moves completed media and ISO into DestinationRoot, keeping the previous pair under
<BackupRoot>\media-<id> (default DestinationRoot\backups; GeckoFE Builder keeps it in engine\),
with rollback if promotion fails. Returns the published locations.
#>
function Publish-CleanMedia {
    param(
        [Parameter(Mandatory = $true)][string]$Workspace,
        [Parameter(Mandatory = $true)][string]$DestinationRoot,
        [string]$BackupRoot
    )
    $Workspace = [IO.Path]::GetFullPath($Workspace).TrimEnd('\')
    $DestinationRoot = [IO.Path]::GetFullPath($DestinationRoot).TrimEnd('\')
    if (-not $BackupRoot) { $BackupRoot = Join-Path $DestinationRoot 'backups' }
    $BackupRoot = [IO.Path]::GetFullPath($BackupRoot).TrimEnd('\')
    # The previous pair is moved, not copied, into the backups: both must be on one volume.
    if (-not [string]::Equals([IO.Path]::GetPathRoot($BackupRoot), [IO.Path]::GetPathRoot($DestinationRoot), [StringComparison]::OrdinalIgnoreCase)) {
        throw "The backups folder must be on the same drive as the published media: $BackupRoot"
    }
    # The workspace is deleted after a build; backups inside it would go with it.
    if ($BackupRoot -eq $Workspace -or $BackupRoot.StartsWith($Workspace + '\', [StringComparison]::OrdinalIgnoreCase)) {
        throw "The backups folder must be outside the build workspace: $BackupRoot"
    }
    Assert-OrdinaryPath $Workspace
    Assert-OrdinaryPath $DestinationRoot
    if ($Workspace -eq $DestinationRoot -or $DestinationRoot.StartsWith($Workspace + '\', [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Published outputs must be outside the build workspace.'
    }
    $sourceMedia = Join-Path $Workspace 'media'
    $sourceIso = Join-Path $Workspace 'GeckoFE_x64.iso'
    foreach ($file in @((Join-Path $sourceMedia 'sources\boot.wim'), (Join-Path $sourceMedia 'GeckoFE-BootMedia.id'),
        (Join-Path $Workspace 'clean-inputs.json'), $sourceIso)) {
        Assert-OrdinaryPath $file
        if (-not (Test-Path -LiteralPath $file -PathType Leaf) -or (Get-Item -LiteralPath $file).Length -eq 0) {
            throw "Required completed build output is missing or empty: $file"
        }
    }
    $mediaTarget = Join-Path $DestinationRoot 'media'
    $isoTarget = Join-Path $DestinationRoot 'GeckoFE_x64.iso'
    foreach ($reserved in @($mediaTarget, $BackupRoot)) {
        if ($Workspace -eq $reserved -or $Workspace.StartsWith($reserved + '\', [StringComparison]::OrdinalIgnoreCase)) {
            throw "Build workspace cannot be inside the published media or backup directories: $Workspace"
        }
    }
    foreach ($target in @($mediaTarget, $isoTarget)) { Assert-OrdinaryPath $target }
    if ((Test-Path -LiteralPath $mediaTarget) -and -not (Test-Path -LiteralPath $mediaTarget -PathType Container)) {
        throw "Published media target is not a directory: $mediaTarget"
    }
    if ((Test-Path -LiteralPath $isoTarget) -and -not (Test-Path -LiteralPath $isoTarget -PathType Leaf)) {
        throw "Published ISO target is not a file: $isoTarget"
    }
    $lock = $null
    $preparedMedia = $null
    $preparedIso = $null
    $mediaSaved = $false
    $isoSaved = $false
    $mediaPublished = $false
    $isoPublished = $false
    $backup = $null
    try {
        $lock = [IO.File]::Open((Join-Path $DestinationRoot '.GeckoFE-publish.lock'),
            [IO.FileMode]::OpenOrCreate, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
        $id = (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + [guid]::NewGuid().ToString('N').Substring(0, 8)
        $preparedMedia = Join-Path $DestinationRoot ('.GeckoFE-media-' + $id)
        $preparedIso = Join-Path $DestinationRoot ('.GeckoFE-iso-' + $id + '.iso')
        $copied = Copy-VerifiedTree -Source $sourceMedia -Destination $preparedMedia
        if (@(Get-ChildItem -LiteralPath $sourceMedia -Recurse -File -Force).Count -ne $copied) {
            throw 'Published media staging file count differs from the completed build.'
        }
        Copy-Item -LiteralPath $sourceIso -Destination $preparedIso
        $isoHash = (Get-FileHash -LiteralPath $sourceIso -Algorithm SHA256).Hash
        if ((Get-FileHash -LiteralPath $preparedIso -Algorithm SHA256).Hash -ne $isoHash) {
            throw 'Published ISO staging SHA-256 differs from the completed build.'
        }
        $backup = Join-Path $BackupRoot ('media-' + $id)
        Assert-OrdinaryPath $backup
        New-Item -ItemType Directory -Path $backup -ErrorAction Stop | Out-Null
        Copy-Item -LiteralPath (Join-Path $Workspace 'clean-inputs.json') -Destination (Join-Path $backup 'clean-inputs.json')
        if (Test-Path -LiteralPath $mediaTarget) {
            Move-Item -LiteralPath $mediaTarget -Destination (Join-Path $backup 'media') -ErrorAction Stop
            $mediaSaved = $true
        }
        if (Test-Path -LiteralPath $isoTarget) {
            Move-Item -LiteralPath $isoTarget -Destination (Join-Path $backup 'GeckoFE_x64.iso') -ErrorAction Stop
            $isoSaved = $true
        }
        Move-Item -LiteralPath $preparedMedia -Destination $mediaTarget -ErrorAction Stop
        $mediaPublished = $true
        Move-Item -LiteralPath $preparedIso -Destination $isoTarget -ErrorAction Stop
        $isoPublished = $true
        [pscustomobject]@{ Media = $mediaTarget; Iso = $isoTarget; IsoSha256 = $isoHash; Backup = $backup; PreviousSaved = $mediaSaved -or $isoSaved }
    }
    catch {
        $failure = $_
        try {
            if ($isoPublished) { Move-Item -LiteralPath $isoTarget -Destination $preparedIso -ErrorAction Stop }
            if ($mediaPublished) { Move-Item -LiteralPath $mediaTarget -Destination $preparedMedia -ErrorAction Stop }
            if ($isoSaved) { Move-Item -LiteralPath (Join-Path $backup 'GeckoFE_x64.iso') -Destination $isoTarget -ErrorAction Stop }
            if ($mediaSaved) { Move-Item -LiteralPath (Join-Path $backup 'media') -Destination $mediaTarget -ErrorAction Stop }
        }
        catch {
            throw "Media publication failed: $($failure.Exception.Message). Rollback also failed: $($_.Exception.Message). Preserve $backup, $preparedMedia and $preparedIso for recovery."
        }
        throw $failure
    }
    finally {
        if ($null -ne $lock) { $lock.Dispose() }
        if ($preparedMedia -and (Test-Path -LiteralPath $preparedMedia)) {
            Write-Warning "Unpublished media retained for inspection: $preparedMedia"
        }
        if ($preparedIso -and (Test-Path -LiteralPath $preparedIso)) {
            Write-Warning "Unpublished ISO retained for inspection: $preparedIso"
        }
    }
}

<#
Stages the pinned inputs and the GeckoFE application bundle (every GeckoFE program, WinPEExplorer
and their shared .NET runtime) into a mounted image. Returns the number of files copied.
#>
function Install-CleanLayout {
    param(
        [Parameter(Mandatory = $true)][string]$Components,
        [Parameter(Mandatory = $true)][string]$Mount,
        [string]$AppBundle,
        # The replacement FTK Imager folder in extras\ (see Get-Additions); the bundled one otherwise.
        [string]$FtkImager
    )
    $count = 0
    foreach ($pair in @(
        @((Join-Path $Components 'shell\System32'), 'Windows\System32', @()),
        @((Join-Path $Components 'powershell'), 'Windows\System32\WindowsPowerShell\v1.0\Modules', @()),
        @($(if ($FtkImager) { $FtkImager } else { Join-Path $Components 'FTK Imager' }), 'Tools\FTKImager\FTK Imager', $script:FtkExcluded)
    )) {
        $count += Copy-VerifiedTree -Source $pair[0] -Destination (Join-Path $Mount $pair[1]) -Exclude $pair[2]
    }
    # Windows DLLs that FTK Imager needs and WinPE lacks (components\FTK Imager support). They are
    # added to whichever FTK Imager is staged, bundled or a replacement, but never over a file of the same
    # name that the chosen FTK Imager has itself.
    $count += (Install-FtkSupport -Components $Components -FtkFolder (Join-Path $Mount 'Tools\FTKImager\FTK Imager')).Count
    $tools = Join-Path $Mount 'Tools\GeckoFE'
    if ($AppBundle) {
        $count += Copy-VerifiedTree -Source $AppBundle -Destination $tools
    }
    New-Item -ItemType Directory -Path $tools -Force | Out-Null
    foreach ($name in $script:StartupFiles) {
        $destination = Join-Path $tools $name
        if ($name -in $script:System32StartupFiles) {
            $destination = Join-Path $Mount ('Windows\System32\' + $name)
        }
        $source = Join-Path $Components ('startup\' + $name)
        Copy-Item -LiteralPath $source -Destination $destination -Force
        Clear-DownloadMark -Path $destination
        if ((Get-FileHash -LiteralPath $source).Hash -ne (Get-FileHash -LiteralPath $destination).Hash) {
            throw "Startup file staging verification failed: $destination"
        }
        $count++
    }
    $count
}

<#
Copies each DLL in components\FTK Imager support into the staged FTK Imager folder unless that
folder already has a file of the same name (hash-verified). Returns the names added.
#>
function Install-FtkSupport {
    param(
        [Parameter(Mandatory = $true)][string]$Components,
        [Parameter(Mandatory = $true)][string]$FtkFolder
    )
    $added = @()
    foreach ($dll in Get-ChildItem -LiteralPath (Join-Path $Components 'FTK Imager support') -Filter '*.dll' -File | Sort-Object Name) {
        $target = Join-Path $FtkFolder $dll.Name
        if (Test-Path -LiteralPath $target) {
            continue
        }
        Copy-Item -LiteralPath $dll.FullName -Destination $target
        Clear-DownloadMark -Path $target
        if ((Get-FileHash -LiteralPath $dll.FullName).Hash -ne (Get-FileHash -LiteralPath $target).Hash) {
            throw "FTK Imager support file staging verification failed: $target"
        }
        $added += $dll.Name
    }
    ,$added
}

<# The fonts the build adds to the image: Open Sans (from components\fonts). Courier New is not
added: FTK Imager's hex and text viewer works without it (boot tests, 2026). #>
function Get-ImageFonts {
    @($script:UiFonts)
}

<# Copies the added fonts into the image (hash-verified); Set-CleanRegistry registers them. Returns the count. #>
function Install-ImageFonts {
    param([Parameter(Mandatory = $true)][string]$Components, [Parameter(Mandatory = $true)][string]$Mount)
    $imageFonts = Join-Path $Mount 'Windows\Fonts'
    New-Item -ItemType Directory -Path $imageFonts -Force | Out-Null
    $fonts = @(Get-ImageFonts)
    foreach ($font in $fonts) {
        $source = Join-Path $Components ('fonts\' + $font.File)
        if (-not (Test-Path -LiteralPath $source -PathType Leaf)) { throw "Font missing from GeckoFE Builder: $source" }
        $target = Join-Path $imageFonts $font.File
        Copy-Item -LiteralPath $source -Destination $target -Force
        Clear-DownloadMark -Path $target
        if ((Get-FileHash -LiteralPath $source).Hash -ne (Get-FileHash -LiteralPath $target).Hash) {
            throw "Font verification failed in the staged image: $target"
        }
    }
    # The SIL Open Font License travels with the fonts (licence condition 2).
    $tools = Join-Path $Mount 'Tools\GeckoFE'
    New-Item -ItemType Directory -Path $tools -Force | Out-Null
    $licence = Join-Path $tools 'OpenSans-OFL.txt'
    Copy-Item -LiteralPath (Join-Path $Components 'fonts\OFL.txt') -Destination $licence -Force
    Clear-DownloadMark -Path $licence
    if ((Get-FileHash -LiteralPath (Join-Path $Components 'fonts\OFL.txt')).Hash -ne (Get-FileHash -LiteralPath $licence).Hash) {
        throw "Font licence verification failed in the staged image: $licence"
    }
    $fonts.Count
}

<# True for a font file in Windows\Fonts that GeckoFE does not need ($script:UnneededFonts). #>
function Test-UnneededFont {
    param([Parameter(Mandatory = $true)][string]$File)
    $name = [IO.Path]::GetFileName($File)
    ($script:UnneededFonts -contains $name) -or ($name -match $script:UnneededFontPattern)
}

<#
Deletes WinPE's Segoe UI files ($script:ReplacedFonts) and the unneeded fonts from a mounted
image; returns how many files and bytes were removed.
#>
function Remove-UnneededFonts {
    param([Parameter(Mandatory = $true)][string]$Mount)
    $removed = @(Get-ChildItem -LiteralPath (Join-Path $Mount 'Windows\Fonts') -File |
        Where-Object { ($script:ReplacedFonts -contains $_.Name) -or (Test-UnneededFont $_.Name) })
    $bytes = ($removed | Measure-Object Length -Sum).Sum
    foreach ($font in $removed) {
        try { [IO.File]::Delete($font.FullName) }
        catch [UnauthorizedAccessException] {
            # A mounted WinPE's own files belong to TrustedInstaller: Administrators must take
            # ownership and full control before they can delete one.
            Invoke-Native -FilePath 'takeown.exe' -Arguments @('/F', $font.FullName, '/A') -Description "Taking ownership of $($font.Name)"
            Invoke-Native -FilePath 'icacls.exe' -Arguments @($font.FullName, '/grant', '*S-1-5-32-544:F') -Description "Granting Administrators access to $($font.Name)"
            [IO.File]::SetAttributes($font.FullName, [IO.FileAttributes]::Normal)
            [IO.File]::Delete($font.FullName)
        }
        if (Test-Path -LiteralPath $font.FullName) { throw "Font could not be removed from the image: $($font.FullName)" }
        Write-BuildLog "Removed font: $($font.Name) ($($font.Length) bytes)"
    }
    [pscustomobject]@{ Count = $removed.Count; Bytes = [long]$bytes }
}

<#
Removes the boot manager's East Asian fonts and its other-language folders from the media
(copype's media\, before the ISO is made); returns how many files and bytes went.
#>
function Remove-UnneededBootFiles {
    param([Parameter(Mandatory = $true)][string]$Media)
    $removed = @()
    foreach ($folder in @('', 'Boot', 'EFI\Boot', 'EFI\Microsoft\Boot')) {
        $path = Join-Path $Media $folder
        if (-not (Test-Path -LiteralPath $path -PathType Container)) { continue }
        # Language folders are named like en-us or sr-latn-rs; only those hold boot manager messages.
        $removed += @(Get-ChildItem -LiteralPath $path -Directory | Where-Object { $_.Name -match '^[a-z]{2}(-[a-z]{2,4})?-[a-z]{2}$' -and $script:BootLanguages -notcontains $_.Name.ToLowerInvariant() })
        $fonts = Join-Path $path 'Fonts'
        if (Test-Path -LiteralPath $fonts) { $removed += @(Get-ChildItem -LiteralPath $fonts -File | Where-Object { $_.Name -match $script:UnneededBootFonts }) }
    }
    $files = 0
    $bytes = 0L
    foreach ($item in $removed) {
        foreach ($file in @(if ($item.PSIsContainer) { Get-ChildItem -LiteralPath $item.FullName -Recurse -File -Force } else { $item })) {
            $files++
            $bytes += $file.Length
        }
        Remove-Item -LiteralPath $item.FullName -Recurse -Force
        Write-BuildLog "Removed from media: $($item.FullName.Substring($Media.TrimEnd('\').Length + 1))"
    }
    [pscustomobject]@{ Count = $files; Bytes = $bytes }
}

<#
The one entry in the GeckoFE boot menu. The menu is in the media's own boot stores, so it appears
only when the computer really started from the GeckoFE media; a computer that started from its own
disk shows no GeckoFE menu, and the examiner powers off before its Windows touches the exhibit.
#>
$script:BootMenuEntry = 'Gecko Forensic Environment'

<#
Splits bcdedit /enum output into entries, each an ordered table of element name (lower case) to its
values; a list such as displayorder continues on indented lines. An entry starts at a heading
underlined with dashes. Element names are not translated by bcdedit; headings are, so they are unused.
#>
function ConvertFrom-BcdEnum {
    param([Parameter(Mandatory = $true)][AllowEmptyString()][AllowEmptyCollection()][string[]]$Lines)
    $entries = @()
    $entry = $null
    $element = $null
    for ($i = 0; $i -lt $Lines.Count; $i++) {
        $line = $Lines[$i].TrimEnd()
        if ($line -and $i + 1 -lt $Lines.Count -and $Lines[$i + 1].Trim() -match '^-+$') {
            $entry = [ordered]@{}
            $entries += , $entry
            $element = $null
            $i++
            continue
        }
        if (-not $line -or $null -eq $entry) { continue }
        if ($line -match '^(\S+)\s+(\S.*)$') {
            $element = $Matches[1].ToLowerInvariant()
            $entry[$element] = @($Matches[2].Trim())
        }
        elseif ($line -match '^\s+(\S.*)$' -and $element) {
            $entry[$element] = @($entry[$element]) + $Matches[1].Trim()
        }
    }
    # Callers wrap the result in @(): dictionaries are not unrolled, so each entry stays whole.
    $entries
}

<#
Throws unless a boot store (its ConvertFrom-BcdEnum entries) holds the GeckoFE boot menu: the boot
manager shows the menu, with no timeout (it waits for Enter), no tools, no F8 advanced options and no F10
options editor, and lists exactly one entry, named $script:BootMenuEntry, in the black text menu (boot menu
policy Legacy). The blue graphical menu (Standard) was tried, but WinPE media always get the text menu
(Surface, build 2026-11-10-6). F8 and F10 are read by the boot manager from its own entry ({bootmgr},
inheriting {globalsettings}), so advancedoptions off on the boot entry alone left F8 working.
#>
function Assert-CleanBootMenu {
    param(
        [Parameter(Mandatory = $true)][AllowEmptyCollection()][object[]]$Entries,
        [Parameter(Mandatory = $true)][string]$Store
    )
    $managers = @($Entries | Where-Object { @($_['identifier']) -contains '{bootmgr}' })
    if ($managers.Count -ne 1) { throw "The boot store has no boot manager entry: $Store" }
    $manager = $managers[0]
    $order = @($manager['displayorder'])
    if ($order.Count -ne 1) { throw "The boot menu must list exactly one entry; $Store lists $($order.Count): $($order -join ', ')" }
    if (@($manager['default']) -notcontains $order[0]) { throw "The boot menu's only entry is not the default in $Store." }
    if (@($manager['displaybootmenu']) -notcontains 'Yes') { throw "The boot menu is not shown (displaybootmenu) in $Store." }
    if ($manager.Contains('timeout')) { throw "The boot menu has a timeout ($($manager['timeout'])) in $Store; it must wait for Enter." }
    if ($manager.Contains('toolsdisplayorder')) { throw "The boot menu lists tools ($($manager['toolsdisplayorder'] -join ', ')) in $Store." }
    if (@($manager['advancedoptions']) -notcontains 'No') { throw "The boot manager in $Store still offers the F8 advanced options (advancedoptions)." }
    if (@($manager['optionsedit']) -notcontains 'No') { throw "The boot manager in $Store still offers the F10 boot options editor (optionsedit)." }
    foreach ($global in @($Entries | Where-Object { @($_['identifier']) -contains '{globalsettings}' })) {
        if (@($global['advancedoptions']) -notcontains 'No' -or @($global['optionsedit']) -notcontains 'No') { throw "The global settings in $Store still allow F8 or F10 (advancedoptions, optionsedit)." }
    }
    $loaders = @($Entries | Where-Object { @($_['identifier']) -contains $order[0] })
    if ($loaders.Count -ne 1) { throw "The boot menu's entry $($order[0]) is missing from $Store." }
    $loader = $loaders[0]
    if (@($loader['description']) -notcontains $script:BootMenuEntry) { throw "The boot entry in $Store is named '$($loader['description'])', not '$script:BootMenuEntry'." }
    if (@($loader['bootmenupolicy']) -notcontains 'Legacy') { throw "The boot entry in $Store does not use the black text boot menu (bootmenupolicy Legacy)." }
    if (@($loader['advancedoptions']) -notcontains 'No') { throw "The boot entry in $Store still offers the F8 advanced options (advancedoptions)." }
}

function Invoke-BcdEdit {
    param([Parameter(Mandatory = $true)][string]$Store, [Parameter(Mandatory = $true)][string[]]$Arguments)
    Invoke-Native -FilePath 'bcdedit.exe' -Arguments (@('/store', $Store) + $Arguments) -Description "bcdedit $($Arguments -join ' ') on $Store" -PassThru
}

<#
Gives the media's boot stores the GeckoFE boot menu (see Assert-CleanBootMenu) and checks the
result: EFI\Microsoft\Boot\BCD (UEFI) always, and Boot\BCD (legacy BIOS) when the media has the BIOS
boot manager. The ISO and the Builder's USB sticks boot from these stores. Needs elevation.
Returns the number of stores set.
#>
function Set-CleanBootMenu {
    param([Parameter(Mandatory = $true)][string]$Media)
    $stores = @(Join-Path $Media 'EFI\Microsoft\Boot\BCD')
    if (Test-Path -LiteralPath (Join-Path $Media 'bootmgr') -PathType Leaf) { $stores += Join-Path $Media 'Boot\BCD' }
    foreach ($store in $stores) {
        if (-not (Test-Path -LiteralPath $store -PathType Leaf)) { throw "The media has no boot store: $store" }
        Invoke-BcdEdit -Store $store -Arguments @('/set', '{default}', 'description', $script:BootMenuEntry) | Out-Null
        Invoke-BcdEdit -Store $store -Arguments @('/set', '{default}', 'bootmenupolicy', 'Legacy') | Out-Null
        Invoke-BcdEdit -Store $store -Arguments @('/set', '{bootmgr}', 'displaybootmenu', 'yes') | Out-Null
        Invoke-BcdEdit -Store $store -Arguments @('/displayorder', '{default}') | Out-Null
        $entries = @(ConvertFrom-BcdEnum -Lines @(Invoke-BcdEdit -Store $store -Arguments @('/enum', 'all')))
        $manager = @($entries | Where-Object { @($_['identifier']) -contains '{bootmgr}' })
        # No F8 advanced options (Safe Mode, debugging, driver signature enforcement off) and no F10 options
        # editor: GeckoFE has no use for them. The boot manager reads both from its own entry, which inherits
        # {globalsettings} (Microsoft's Unbranded Boot settings); the boot entry gets them too.
        $targets = @('{bootmgr}', '{default}') + @($entries | Where-Object { @($_['identifier']) -contains '{globalsettings}' } | ForEach-Object { '{globalsettings}' })
        foreach ($target in $targets) {
            foreach ($value in 'advancedoptions', 'optionsedit') { Invoke-BcdEdit -Store $store -Arguments @('/set', $target, $value, 'false') | Out-Null }
        }
        # No timeout: the menu waits for the examiner. No tools: Windows Memory Diagnostic is not offered.
        foreach ($value in 'timeout', 'toolsdisplayorder') {
            if ($manager.Count -and $manager[0].Contains($value)) { Invoke-BcdEdit -Store $store -Arguments @('/deletevalue', '{bootmgr}', $value) | Out-Null }
        }
        Assert-CleanBootMenu -Entries @(ConvertFrom-BcdEnum -Lines @(Invoke-BcdEdit -Store $store -Arguments @('/enum', 'all'))) -Store $store
        Write-BuildLog "Boot menu set: $store"
    }
    $stores.Count
}

<# Reads the Class and hardware IDs an INF declares. #>
function Get-InfDeclaration {
    param([Parameter(Mandatory = $true)][string]$Path)
    $text = Get-Content -LiteralPath $Path -Raw
    $class = if ($text -match '(?im)^\s*Class\s*=\s*([^\s;]+)') { $Matches[1] } else { '' }
    $ids = @([regex]::Matches($text, '(?im)^[^;\r\n=]*=[^;\r\n]*?,\s*((?:PCI|ACPI|HID|USB|SCSI|HDAUDIO|ROOT|SWC|INTELAUDIO)\\[^\s,;]+)') |
        ForEach-Object { $_.Groups[1].Value.ToUpperInvariant() } | Sort-Object -Unique)
    [pscustomobject]@{ Class = $class; HardwareIds = $ids }
}

<#
Fails when two different storage-controller packages claim one hardware ID: Windows then binds
by INF date rather than version, so the wrong one can win (the cause of missing VMD disks).
Returns the shared IDs of other classes, which are logged only.
#>
function Assert-NoConflictingStorageDrivers {
    # The standard driver folder, and the extra drivers if any: conflicts are checked across all.
    param([Parameter(Mandatory = $true)][string[]]$Source)
    $owners = @{}
    $classes = @{}
    foreach ($inf in Get-ChildItem -LiteralPath $Source -Recurse -File -Filter '*.inf') {
        $hash = (Get-FileHash -LiteralPath $inf.FullName).Hash
        $declaration = Get-InfDeclaration -Path $inf.FullName
        $classes[$hash] = $declaration.Class
        foreach ($id in $declaration.HardwareIds) {
            if (-not $owners.ContainsKey($id)) { $owners[$id] = @{} }
            $owners[$id][$hash] = $inf.FullName
        }
    }
    $shared = @()
    foreach ($id in $owners.Keys) {
        if ($owners[$id].Count -lt 2) { continue }
        $packages = @($owners[$id].Values)
        if (@($owners[$id].Keys | Where-Object { $classes[$_] -in @('SCSIAdapter', 'HDC') }).Count -ge 2) {
            throw "Two storage driver packages claim $id; Windows would choose by INF date. Keep one: $($packages -join '; ')"
        }
        $shared += "$id ($($packages -join '; '))"
    }
    $shared
}

<# Verifies the image holds exactly the source driver packages (standard and extra); returns how many. #>
<#
Driver packages copied from Windows' own driver store: they have no .cat of their own, because Windows
signs them in its system catalogues. DISM accepts such a boot-critical driver only while the build PC's
Windows still holds the catalogue for that exact version, which a Windows update or clean-up can remove
(2026-11-26: storufs 10.0.26100.9549 refused as unsigned). Only these named packages are allowed
without a .cat, and only when every .sys in them carries a valid embedded Microsoft Windows signature.
#>
$script:InboxDriverCopies = @('storufs.inf')

<#
Verifies a file's own embedded Authenticode signature and returns its signer's subject. Unlike
Get-AuthenticodeSignature, this ignores the build PC's system catalogues: where they hold the file's
hash, Get-AuthenticodeSignature reports the catalogue signature instead (2026-11-27: storufs.sys on a
newer home PC reported type Catalog, while the work PC reported its embedded Authenticode signature).
WinVerifyTrust given only the file checks the embedded signature; no revocation lookup (offline).
#>
function Get-EmbeddedSigner {
    param([Parameter(Mandatory = $true)][string]$Path)
    if (-not ('GeckoFE.EmbeddedSignature' -as [type])) {
        Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
namespace GeckoFE {
    public static class EmbeddedSignature {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct FileInfo { public uint Size; public string Path; public IntPtr Handle; public IntPtr Subject; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct TrustData {
            public uint Size; public IntPtr Policy; public IntPtr SipData; public uint UiChoice; public uint Revocation;
            public uint UnionChoice; public IntPtr File; public uint StateAction; public IntPtr State; public IntPtr Url;
            public uint ProvFlags; public uint UiContext; public IntPtr SignatureSettings;
        }
        [DllImport("wintrust.dll", CharSet = CharSet.Unicode)]
        private static extern int WinVerifyTrust(IntPtr window, ref Guid action, ref TrustData data);
        // 0 when the file's embedded signature is valid (catalogues are not consulted).
        public static int Verify(string path) {
            Guid action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE"); // WINTRUST_ACTION_GENERIC_VERIFY_V2
            FileInfo file = new FileInfo { Size = (uint)Marshal.SizeOf(typeof(FileInfo)), Path = path };
            IntPtr filePointer = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(FileInfo)));
            try {
                Marshal.StructureToPtr(file, filePointer, false);
                TrustData data = new TrustData {
                    Size = (uint)Marshal.SizeOf(typeof(TrustData)), UiChoice = 2, Revocation = 0, UnionChoice = 1,
                    File = filePointer, StateAction = 1, ProvFlags = 0x1000 | 0x10
                }; // WTD_UI_NONE, WTD_REVOKE_NONE, WTD_CHOICE_FILE, WTD_STATEACTION_VERIFY, WTD_CACHE_ONLY_URL_RETRIEVAL | WTD_REVOCATION_CHECK_NONE
                int result = WinVerifyTrust(new IntPtr(-1), ref action, ref data);
                data.StateAction = 2; // WTD_STATEACTION_CLOSE
                WinVerifyTrust(new IntPtr(-1), ref action, ref data);
                return result;
            }
            finally { Marshal.DestroyStructure(filePointer, typeof(FileInfo)); Marshal.FreeHGlobal(filePointer); }
        }
    }
}
'@
    }
    $result = [GeckoFE.EmbeddedSignature]::Verify($Path)
    if ($result -ne 0) { return [pscustomobject]@{ Valid = $false; Status = ('0x{0:X8}' -f $result); Subject = $null } }
    # The signer of the embedded signature (CreateFromSignedFile reads only the file's own signature).
    $signer = [Security.Cryptography.X509Certificates.X509Certificate]::CreateFromSignedFile($Path)
    [pscustomobject]@{ Valid = $true; Status = 'Valid'; Subject = $signer.Subject }
}

<# The catalogue-less packages under Source (their INF paths), each checked as above; throws for any other. #>
function Get-InboxDriverCopies {
    param([Parameter(Mandatory = $true)][string]$Source)
    foreach ($inf in Get-ChildItem -LiteralPath $Source -Recurse -File -Filter '*.inf') {
        if (Get-ChildItem -LiteralPath $inf.DirectoryName -File -Filter '*.cat') { continue }
        if ($inf.Name -notin $script:InboxDriverCopies) {
            throw "Driver package without a signature catalogue (.cat): $($inf.FullName)"
        }
        $binaries = @(Get-ChildItem -LiteralPath $inf.DirectoryName -File -Filter '*.sys')
        if (-not $binaries.Count) { throw "Windows driver copy has no .sys file: $($inf.FullName)" }
        foreach ($sys in $binaries) {
            $signature = Get-EmbeddedSigner -Path $sys.FullName
            if (-not $signature.Valid -or $signature.Subject -notmatch '^CN=Microsoft Windows,') {
                throw "Windows driver copy $($sys.FullName) does not carry a valid embedded Microsoft Windows signature (embedded signature $($signature.Status), signer $($signature.Subject))."
            }
        }
        $inf.FullName
    }
}

<#
Adds each source's driver packages to the mounted image. A Windows driver copy (Get-InboxDriverCopies)
is added on its own with /ForceUnsigned; everything else must pass DISM's signature check as usual.
#>
function Add-CleanDrivers {
    param(
        [Parameter(Mandatory = $true)][string[]]$Source,
        [Parameter(Mandatory = $true)][string]$Mount,
        [Parameter(Mandatory = $true)][string]$Staging
    )
    $index = 0
    foreach ($folder in $Source) {
        $inbox = @(Get-InboxDriverCopies -Source $folder)
        if (-not $inbox.Count) {
            Invoke-Dism -Arguments @("/Image:$Mount", '/Add-Driver', "/Driver:$folder", '/Recurse')
            continue
        }
        $copy = Join-Path $Staging ('drivers-' + $index++)
        Copy-Item -LiteralPath $folder -Destination $copy -Recurse
        $root = (Resolve-Path -LiteralPath $folder).Path.TrimEnd('\')
        foreach ($inf in $inbox) {
            $package = Split-Path -Parent $inf
            if ($package.TrimEnd('\') -eq $root) { throw "A Windows driver copy must be in its own folder: $inf" }
            Remove-Item -LiteralPath (Join-Path $copy $package.Substring($root.Length + 1)) -Recurse -Force
        }
        Invoke-Dism -Arguments @("/Image:$Mount", '/Add-Driver', "/Driver:$copy", '/Recurse')
        Remove-Item -LiteralPath $copy -Recurse -Force
        foreach ($inf in $inbox) {
            Write-BuildLog "Windows driver copy (no .cat; embedded Microsoft Windows signature checked): $inf"
            Invoke-Dism -Arguments @("/Image:$Mount", '/Add-Driver', "/Driver:$inf", '/ForceUnsigned')
        }
    }
}

function Assert-CleanDrivers {
    param(
        [Parameter(Mandatory = $true)][string[]]$Source,
        [Parameter(Mandatory = $true)][string]$Mount
    )
    $expected = @{}
    foreach ($inf in Get-ChildItem -LiteralPath $Source -Recurse -File -Filter '*.inf') {
        $expected[(Get-FileHash -LiteralPath $inf.FullName).Hash] = $inf.FullName
    }
    if (-not $expected.Count) { throw 'The clean build requires the declared driver packages; no INFs were found.' }
    $actual = @{}
    foreach ($driver in Get-WindowsDriver -Path $Mount) {
        $hash = (Get-FileHash -LiteralPath $driver.OriginalFileName).Hash
        if (-not $expected.ContainsKey($hash)) {
            throw "Unexpected third-party driver in clean image: $($driver.Driver)"
        }
        $actual[$hash] = $true
    }
    foreach ($hash in $expected.Keys) {
        if (-not $actual.ContainsKey($hash)) { throw "Declared driver not installed in clean image: $($expected[$hash])" }
    }
    $actual.Count
}

<#
Writes bundle.json into an application bundle: its version, processor and the SHA-256 of every file,
so a prebuilt bundle can be checked before GeckoFE Builder builds media from it. BootMedia.id is per build
and not listed.
#>
function Write-BundleManifest {
    param(
        [Parameter(Mandatory = $true)][string]$Bundle,
        [Parameter(Mandatory = $true)][string]$Version,
        [Parameter(Mandatory = $true)][string]$Architecture,
        [Parameter(Mandatory = $true)][string]$DotNet
    )
    $files = foreach ($file in Get-ChildItem -LiteralPath $Bundle -Recurse -File | Sort-Object FullName) {
        $relative = $file.FullName.Substring($Bundle.TrimEnd('\').Length + 1)
        if ($relative -in @('bundle.json', 'BootMedia.id')) { continue }
        [ordered]@{ Path = $relative; SHA256 = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash }
    }
    $manifest = [ordered]@{ Schema = 1; Version = $Version; Architecture = $Architecture; DotNet = $DotNet; Files = @($files) }
    $manifest | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $Bundle 'bundle.json') -Encoding UTF8
}

<#
Deletes .NET runtime files from a published bundle and from every program's .deps.json (the .NET
host refuses to start a program whose deps file lists a missing file). Only files the deps files
list under the runtime pack are touched, so a GeckoFE or WinPEExplorer assembly is never removed.
Names may use wildcards. Returns the number of files and bytes removed.
#>
function Remove-BundleRuntimeFiles {
    param(
        [Parameter(Mandatory = $true)][string]$Bundle,
        [Parameter(Mandatory = $true)][string[]]$Names
    )
    $isNamed = { param($file) foreach ($name in $Names) { if ($file -like $name) { return $true } }; $false }
    $removed = @{}
    foreach ($depsFile in Get-ChildItem -LiteralPath $Bundle -Filter '*.deps.json' -File) {
        $deps = Get-Content -LiteralPath $depsFile.FullName -Raw | ConvertFrom-Json
        $changed = $false
        foreach ($target in $deps.targets.PSObject.Properties) {
            foreach ($package in $target.Value.PSObject.Properties | Where-Object { $_.Name -like 'runtimepack.*' }) {
                foreach ($kind in 'runtime', 'native') {
                    $assets = $package.Value.$kind
                    if (-not $assets) { continue }
                    foreach ($asset in @($assets.PSObject.Properties | Where-Object { & $isNamed ([IO.Path]::GetFileName($_.Name)) })) {
                        $assets.PSObject.Properties.Remove($asset.Name)
                        $removed[[IO.Path]::GetFileName($asset.Name)] = $true
                        $changed = $true
                    }
                }
            }
        }
        if ($changed) {
            [IO.File]::WriteAllText($depsFile.FullName, ($deps | ConvertTo-Json -Depth 32), [Text.UTF8Encoding]::new($false))
        }
    }
    $bytes = 0
    foreach ($name in $removed.Keys) {
        $path = Join-Path $Bundle $name
        if (Test-Path -LiteralPath $path -PathType Leaf) {
            $bytes += (Get-Item -LiteralPath $path).Length
            Remove-Item -LiteralPath $path -Force
        }
    }
    [pscustomobject]@{ Count = $removed.Count; Bytes = $bytes }
}

<#
Fails unless every program and file that one GeckoFE program starts or reads is in the bundle
($script:BundleTargets), so a broken link is caught at build time, not at boot.
#>
function Assert-BundleTargets {
    param(
        [Parameter(Mandatory = $true)][string]$Bundle,
        [string[]]$Icons = @()
    )
    $missing = @(@($script:BundleTargets) + @($Icons | ForEach-Object { "App Icons\$_" }) |
        Where-Object { -not (Test-Path -LiteralPath (Join-Path $Bundle $_) -PathType Leaf) })
    if ($missing.Count) { throw "The app bundle lacks files other programs start or read: $($missing -join ', ')" }
}

<#
Verifies a prebuilt application bundle against its bundle.json: the processor, and exactly the
listed files with their hashes (nothing added, missing or changed). Returns the manifest.
#>
function Assert-AppBundle {
    param(
        [Parameter(Mandatory = $true)][string]$Bundle,
        [Parameter(Mandatory = $true)][string]$Architecture
    )
    $manifestPath = Join-Path $Bundle 'bundle.json'
    if (-not (Test-Path -LiteralPath $manifestPath -PathType Leaf)) { throw "The app bundle has no bundle.json: $Bundle" }
    $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
    if ($manifest.Schema -ne 1) { throw "Unsupported app bundle manifest: $manifestPath" }
    if ($manifest.Architecture -ne $Architecture) { throw "The app bundle is for $($manifest.Architecture), not $Architecture." }
    $listed = @{}
    foreach ($file in $manifest.Files) {
        $path = Join-Path $Bundle $file.Path
        if ($listed.ContainsKey($file.Path) -or -not (Test-Path -LiteralPath $path -PathType Leaf)) {
            throw "App bundle file missing or listed twice: $($file.Path)"
        }
        if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $file.SHA256) { throw "App bundle file has been changed: $($file.Path)" }
        $listed[$file.Path] = $true
    }
    foreach ($file in Get-ChildItem -LiteralPath $Bundle -Recurse -File) {
        $relative = $file.FullName.Substring($Bundle.TrimEnd('\').Length + 1)
        if ($relative -notin @('bundle.json', 'BootMedia.id') -and -not $listed.ContainsKey($relative)) {
            throw "Unlisted file in the app bundle: $relative"
        }
    }
    $manifest
}

<# The processor a Windows program is built for (its PE machine field), or $null if it is not one. #>
function Get-PeMachine {
    param([Parameter(Mandatory = $true)][string]$Path)
    $head = New-Object byte[] 4096
    $stream = [IO.File]::OpenRead($Path)
    try { $read = $stream.Read($head, 0, $head.Length) }
    finally { $stream.Dispose() }
    if ($read -lt 0x40 -or $head[0] -ne 0x4D -or $head[1] -ne 0x5A) { return $null }
    $pe = [BitConverter]::ToInt32($head, 0x3C)
    if ($pe -lt 0x40 -or $pe -gt $read - 6 -or [BitConverter]::ToUInt32($head, $pe) -ne 0x00004550) { return $null }
    [int][BitConverter]::ToUInt16($head, $pe + 4)
}

<#
Checks the additions: drivers\ (extra driver packages) and FTK Imager\ (a replacement for the
bundled FTK Imager). Each driver INF must name a catalogue file that is
present, declare an x64 (NTamd64) models section and use files beside it; the FTK folder must
hold a 64-bit FTK Imager.exe. Returns what was found, for the build and its build record.
#>
function Get-Additions {
    param([string]$AdditionsFolder)
    $additions = [ordered]@{ Folder = $null; Drivers = $null; DriverPackages = @(); FtkImager = $null }
    if (-not $AdditionsFolder) { return [pscustomobject]$additions }
    if (-not (Test-Path -LiteralPath $AdditionsFolder -PathType Container)) { throw "The extras folder does not exist: $AdditionsFolder" }
    $additions.Folder = [IO.Path]::GetFullPath($AdditionsFolder).TrimEnd('\')
    Assert-OrdinaryPath $additions.Folder
    $drivers = Join-Path $additions.Folder 'drivers'
    $infs = @(if (Test-Path -LiteralPath $drivers -PathType Container) { Get-ChildItem -LiteralPath $drivers -Recurse -File -Filter '*.inf' | Where-Object Extension -eq '.inf' })
    if ($infs.Count) {
        $additions.Drivers = $drivers
        $additions.DriverPackages = @(foreach ($inf in $infs) {
            $text = Get-Content -LiteralPath $inf.FullName -Raw
            # The platform first, so a 32-bit driver is refused as 32-bit, not as missing its catalogue.
            if ($text -notmatch '(?i)NTamd64') { throw "Extra driver $($inf.FullName) is not for x64 (no NTamd64 section)." }
            # The catalogue for x64: CatalogFile.NTamd64, else CatalogFile.NT (every NT platform), else CatalogFile.
            $catalog = $null
            foreach ($key in @('CatalogFile\.NTamd64', 'CatalogFile\.NT', 'CatalogFile')) {
                if ($text -match "(?im)^\s*$key\s*=\s*([^\s;]+)") { $catalog = $Matches[1]; break }
            }
            if (-not $catalog -or -not (Test-Path -LiteralPath (Join-Path $inf.DirectoryName $catalog) -PathType Leaf)) {
                throw "Extra driver $($inf.FullName) has no signature catalogue beside it. Keep each INF with its CAT and SYS files."
            }
            $version = if ($text -match '(?im)^\s*DriverVer\s*=\s*([^;\r\n]+)') { $Matches[1].Trim() } else { '' }
            [ordered]@{
                Inf = $inf.FullName.Substring($additions.Folder.Length + 1); Class = (Get-InfDeclaration -Path $inf.FullName).Class
                DriverVer = $version; SHA256 = (Get-FileHash -LiteralPath $inf.FullName -Algorithm SHA256).Hash
            }
        })
    }
    foreach ($ftk in @(@{ Key = 'FtkImager'; Folder = 'FTK Imager' })) {
        $path = Join-Path $additions.Folder $ftk.Folder
        if (-not (Test-Path -LiteralPath $path -PathType Container)) { continue }
        $exe = Join-Path $path 'FTK Imager.exe'
        if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) { throw "The extras $($ftk.Folder) folder has no FTK Imager.exe: $path" }
        # GeckoFE is 64-bit WinPE, which has no WOW64: a 32-bit FTK Imager fails to start there with
        # "side-by-side configuration is incorrect" (FTK Imager 3.3.0.5, 2026-11-25).
        $machine = Get-PeMachine -Path $exe
        if ($machine -ne 0x8664) {
            $kind = switch ($machine) { $null { 'not a Windows program' } 0x014C { 'a 32-bit (x86) program' } 0xAA64 { 'an ARM64 program' } default { 'not an x64 program (machine 0x{0:X4})' -f $machine } }
            throw "The FTK Imager.exe in extras\$($ftk.Folder) is $kind; GeckoFE runs 64-bit Windows PE, which cannot run it. Use a 64-bit (x64) FTK Imager, or remove the folder to use the standard one: $exe"
        }
        $additions[$ftk.Key] = [ordered]@{
            Folder = $path; Version = [string](Get-Item -LiteralPath $exe).VersionInfo.FileVersion
            SHA256 = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash
        }
    }
    [pscustomobject]$additions
}

<#
Unloads every registry hive loaded from a file inside a mount directory (from Windows' hivelist):
GeckoFE's own and DISM's, which DISM leaves loaded if it is stopped part-way. A loaded hive keeps
the mount busy, so the image cannot be discarded until it is unloaded. Returns the names unloaded.
#>
function Dismount-MountHives {
    param([Parameter(Mandatory = $true)][string]$Mount)
    $inside = ([IO.Path]::GetFullPath($Mount).Substring(2).TrimEnd('\')) + '\'
    $list = Get-ItemProperty -LiteralPath 'HKLM:\SYSTEM\CurrentControlSet\Control\hivelist'
    foreach ($entry in $list.PSObject.Properties) {
        $name, $file = $entry.Name, [string]$entry.Value
        if ($name -notlike '\REGISTRY\MACHINE\*' -or $file -notlike '\Device\*') { continue }
        $path = $file.Substring($file.IndexOf('\', '\Device\'.Length))
        if ($path.StartsWith($inside, [StringComparison]::OrdinalIgnoreCase)) {
            $hive = $name.Substring('\REGISTRY\MACHINE\'.Length)
            try { Invoke-CheckedReg -Arguments @('unload', "HKLM\$hive"); $hive }
            catch { Write-BuildLog "Could not unload $hive : $($_.Exception.Message)" }
        }
    }
}

<# Loads an offline hive under HKLM, runs Body with the hive's key name, and always unloads it. #>
function Use-OfflineHive {
    param(
        [Parameter(Mandatory = $true)][string]$HivePath,
        [Parameter(Mandatory = $true)][scriptblock]$Body
    )
    $name = 'GeckoFE_' + [guid]::NewGuid().ToString('N')
    Invoke-CheckedReg -Arguments @('load', "HKLM\$name", $HivePath)
    $failed = $true
    try {
        & $Body $name
        $failed = $false
    }
    finally {
        try {
            Invoke-CheckedReg -Arguments @('unload', "HKLM\$name")
        }
        catch {
            # Never let an unload failure hide the error that caused it.
            if ($failed) { Write-Warning "Offline hive $HivePath could not be unloaded after an earlier failure: $($_.Exception.Message)" }
            else { throw }
        }
    }
}

<# Sets one registry value and reads it back. #>
function Set-VerifiedValue {
    param(
        [Parameter(Mandatory = $true)][Microsoft.Win32.RegistryKey]$Key,
        [Parameter(Mandatory = $true)][AllowEmptyString()][string]$Name,
        [Parameter(Mandatory = $true)]$Value,
        [Parameter(Mandatory = $true)][Microsoft.Win32.RegistryValueKind]$Kind
    )
    $Key.SetValue($Name, $Value, $Kind)
    $actual = $Key.GetValue($Name, $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
    if ($Key.GetValueKind($Name) -ne $Kind -or "$actual" -ne "$Value") {
        throw "Offline registry read-back failed: $($Key.Name)\$Name"
    }
}

function Set-FolderBrowseRegistration {
    param([Parameter(Mandatory = $true)][Microsoft.Win32.RegistryKey]$SoftwareKey)
    $classPath = 'Classes\CLSID\{AE054212-3535-4430-83ED-D501AA6680E6}'
    $classKey = $null
    $serverKey = $null
    try {
        $classKey = $SoftwareKey.CreateSubKey($classPath)
        $classKey.SetValue('', 'Shell Name Space ListView', [Microsoft.Win32.RegistryValueKind]::String)
        $serverKey = $classKey.CreateSubKey('InProcServer32')
        $serverKey.SetValue('', '%SystemRoot%\system32\explorerframe.dll', [Microsoft.Win32.RegistryValueKind]::ExpandString)
        $serverKey.SetValue('ThreadingModel', 'Apartment', [Microsoft.Win32.RegistryValueKind]::String)
        if ($classKey.GetValue('') -ne 'Shell Name Space ListView' -or
            $serverKey.GetValue('', $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames) -ne '%SystemRoot%\system32\explorerframe.dll' -or
            $serverKey.GetValueKind('') -ne [Microsoft.Win32.RegistryValueKind]::ExpandString -or
            $serverKey.GetValue('ThreadingModel') -ne 'Apartment') {
            throw 'Offline folder-browse tree control registration read-back failed.'
        }
    }
    finally {
        if ($null -ne $serverKey) { $serverKey.Dispose() }
        if ($null -ne $classKey) { $classKey.Dispose() }
    }
}

function Set-WinPETextAssociations {
    param([Parameter(Mandatory = $true)][Microsoft.Win32.RegistryKey]$SoftwareKey)
    foreach ($extension in @('.txt', '.log', '.json', '.xml', '.ini', '.csv', '.md')) {
        $key = $SoftwareKey.CreateSubKey("Classes\$extension")
        try { $key.SetValue('', 'GeckoFE.TextDocument', [Microsoft.Win32.RegistryValueKind]::String) }
        finally { $key.Dispose() }
    }
    $key = $SoftwareKey.CreateSubKey('Classes\GeckoFE.TextDocument\DefaultIcon')
    try { $key.SetValue('', '"%SystemRoot%\System32\notepad.exe",0', [Microsoft.Win32.RegistryValueKind]::ExpandString) }
    finally { $key.Dispose() }
    $key = $SoftwareKey.CreateSubKey('Classes\GeckoFE.TextDocument\shell\open\command')
    try { Set-VerifiedValue -Key $key -Name '' -Value '"%SystemRoot%\System32\notepad.exe" "%1"' -Kind ExpandString }
    finally { $key.Dispose() }
}

<#
Opens folders and drives in WinPEExplorer. Windows PE has no explorer.exe, so a program that
opens a folder (for example FTK Imager's "open containing folder") would otherwise fail.
#>
function Set-FolderAssociations {
    param([Parameter(Mandatory = $true)][Microsoft.Win32.RegistryKey]$SoftwareKey)
    foreach ($class in @('Folder', 'Directory', 'Drive')) {
        $shell = $SoftwareKey.CreateSubKey("Classes\$class\shell")
        try { $shell.SetValue('', 'open', [Microsoft.Win32.RegistryValueKind]::String) }
        finally { $shell.Dispose() }
        $command = $SoftwareKey.CreateSubKey("Classes\$class\shell\open\command")
        try {
            # A DelegateExecute handler would route the verb back to the absent Explorer.
            $command.DeleteValue('DelegateExecute', $false)
            Set-VerifiedValue -Key $command -Name '' -Value ('"' + $script:WinPEExplorerPath + '" "%1"') -Kind String
        }
        finally { $command.Dispose() }
    }
}

function Assert-FtkViewerRuntime {
    param(
        [Parameter(Mandatory = $true)][string]$Mount,
        [Parameter(Mandatory = $true)][Microsoft.Win32.RegistryKey]$SoftwareKey
    )
    foreach ($server in @(
        @{ Name = 'WebBrowser'; ClassId = '{8856F961-340A-11D0-A96B-00C04FD705A2}'; File = 'ieframe.dll' },
        @{ Name = 'HTMLDocument'; ClassId = '{25336920-03F9-11CF-8FD0-00AA00686F13}'; File = 'mshtml.dll' }
    )) {
        $path = Join-Path $Mount ('Windows\System32\' + $server.File)
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
            throw "FTK viewer runtime file missing after WinPE-HTA servicing: $path"
        }
        $key = $SoftwareKey.OpenSubKey(('Classes\CLSID\' + $server.ClassId + '\InprocServer32'))
        try {
            if ($null -eq $key) {
                throw "FTK viewer $($server.Name) registration missing after WinPE-HTA servicing."
            }
            $value = $key.GetValue('', $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
            if ($value -notin @("X:\Windows\System32\$($server.File)", "%SystemRoot%\System32\$($server.File)") -or
                ($value -like '%*' -and $key.GetValueKind('') -ne [Microsoft.Win32.RegistryValueKind]::ExpandString) -or
                $key.GetValue('ThreadingModel') -ne 'Apartment') {
                throw "FTK viewer $($server.Name) registration does not target the WinPE runtime: $value"
            }
        }
        finally { if ($null -ne $key) { $key.Dispose() } }
    }
}

function Set-WinPETimeZone {
    param(
        [Parameter(Mandatory = $true)][Microsoft.Win32.RegistryKey]$SystemKey,
        [Parameter(Mandatory = $true)][Microsoft.Win32.RegistryKey]$SoftwareKey,
        [Parameter(Mandatory = $true)][string]$ControlSet
    )
    $definition = $null
    $settings = $null
    try {
        $definition = $SoftwareKey.OpenSubKey('Microsoft\Windows NT\CurrentVersion\Time Zones\GMT Standard Time')
        if ($null -eq $definition) { throw 'Offline UK time-zone definition is missing.' }
        $rules = $definition.GetValue('TZI')
        if ($rules -isnot [byte[]] -or $rules.Length -ne 44) {
            throw 'Offline UK time-zone definition has an invalid TZI value.'
        }
        $settings = $SystemKey.OpenSubKey("$ControlSet\Control\TimeZoneInformation", $true)
        if ($null -eq $settings) { throw "Offline time-zone settings missing: $ControlSet" }
        $settings.SetValue('TimeZoneKeyName', 'GMT Standard Time', [Microsoft.Win32.RegistryValueKind]::String)
        foreach ($field in @(
            @{ Name = 'Bias'; Offset = 0 },
            @{ Name = 'StandardBias'; Offset = 4 },
            @{ Name = 'DaylightBias'; Offset = 8 }
        )) {
            $settings.SetValue($field.Name, [BitConverter]::ToInt32($rules, $field.Offset), [Microsoft.Win32.RegistryValueKind]::DWord)
        }
        $settings.SetValue('StandardStart', [byte[]]$rules[12..27], [Microsoft.Win32.RegistryValueKind]::Binary)
        $settings.SetValue('DaylightStart', [byte[]]$rules[28..43], [Microsoft.Win32.RegistryValueKind]::Binary)
        foreach ($name in @('DynamicDaylightTimeDisabled', 'DisableAutoDaylightTimeSet')) {
            $settings.SetValue($name, 0, [Microsoft.Win32.RegistryValueKind]::DWord)
            if ($settings.GetValueKind($name) -ne [Microsoft.Win32.RegistryValueKind]::DWord -or
                [int]$settings.GetValue($name, -1) -ne 0) {
                throw "Offline daylight-saving configuration read-back failed: $ControlSet\$name"
            }
        }
    }
    finally {
        if ($null -ne $settings) { $settings.Dispose() }
        if ($null -ne $definition) { $definition.Dispose() }
    }
    Assert-WinPETimeZone -SystemKey $SystemKey -SoftwareKey $SoftwareKey -ControlSet $ControlSet
}

function Assert-WinPETimeZone {
    param(
        [Parameter(Mandatory = $true)][Microsoft.Win32.RegistryKey]$SystemKey,
        [Parameter(Mandatory = $true)][Microsoft.Win32.RegistryKey]$SoftwareKey,
        [Parameter(Mandatory = $true)][string]$ControlSet
    )
    $definition = $null
    $settings = $null
    try {
        $definition = $SoftwareKey.OpenSubKey('Microsoft\Windows NT\CurrentVersion\Time Zones\GMT Standard Time')
        if ($null -eq $definition) { throw 'Offline UK time-zone definition is missing.' }
        $rules = $definition.GetValue('TZI')
        if ($rules -isnot [byte[]] -or $rules.Length -ne 44) {
            throw 'Offline UK time-zone definition has an invalid TZI value.'
        }
        $settings = $SystemKey.OpenSubKey("$ControlSet\Control\TimeZoneInformation")
        if ($null -eq $settings) { throw "Offline time-zone settings missing: $ControlSet" }
        $id = $settings.GetValue('TimeZoneKeyName', '')
        $dynamicDisabled = $settings.GetValue('DynamicDaylightTimeDisabled', 0)
        $autoDisabled = $settings.GetValue('DisableAutoDaylightTimeSet', 0)
        if (($id -ne '' -and $id -ne 'GMT Standard Time') -or
            [int]$dynamicDisabled -ne 0 -or [int]$autoDisabled -ne 0) {
            throw "Offline UK time-zone verification failed in ${ControlSet}: ID='$id'; DynamicDaylightTimeDisabled='$dynamicDisabled'; DisableAutoDaylightTimeSet='$autoDisabled'. Require UK time with automatic daylight saving."
        }
        foreach ($field in @(
            @{ Name = 'Bias'; Offset = 0 },
            @{ Name = 'StandardBias'; Offset = 4 },
            @{ Name = 'DaylightBias'; Offset = 8 }
        )) {
            $actual = $settings.GetValue($field.Name, $null)
            $expected = [BitConverter]::ToInt32($rules, $field.Offset)
            if ($null -eq $actual -or $settings.GetValueKind($field.Name) -ne [Microsoft.Win32.RegistryValueKind]::DWord -or
                [int]$actual -ne $expected) {
                throw "Offline UK time-zone verification failed in ${ControlSet}: $($field.Name)='$actual', expected '$expected'."
            }
        }
        foreach ($field in @(
            @{ Name = 'StandardStart'; Offset = 12 },
            @{ Name = 'DaylightStart'; Offset = 28 }
        )) {
            $actual = $settings.GetValue($field.Name, $null)
            if ($actual -isnot [byte[]] -or $actual.Length -ne 16 -or
                [Convert]::ToBase64String($actual) -ne [Convert]::ToBase64String($rules, $field.Offset, 16)) {
                throw "Offline UK time-zone verification failed in ${ControlSet}: $($field.Name) does not match GMT Standard Time."
            }
        }
    }
    finally {
        if ($null -ne $settings) { $settings.Dispose() }
        if ($null -ne $definition) { $definition.Dispose() }
    }
}

<#
Applies every offline registry setting, loading each hive exactly once:
SYSTEM with SOFTWARE (disk protection, UK time zone, FTK viewer checks, folder-browse control,
file and folder associations, the added fonts and the Segoe UI to Open Sans substitute), then DEFAULT and the default user profile
(UK regional settings, 96-DPI baseline, no window animation).
#>
function Set-CleanRegistry {
    param(
        [Parameter(Mandatory = $true)][string]$Mount
    )
    $config = Join-Path $Mount 'Windows\System32\config'
    Use-OfflineHive -HivePath (Join-Path $config 'SYSTEM') -Body {
        param($systemName)
        Use-OfflineHive -HivePath (Join-Path $config 'SOFTWARE') -Body {
            param($softwareName)
            $systemKey = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey($systemName, $true)
            $softwareKey = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey($softwareName, $true)
            try {
                if ($null -eq $systemKey -or $null -eq $softwareKey) { throw 'Offline SYSTEM or SOFTWARE hive could not be opened.' }
                foreach ($controlSet in Get-ActiveControlSets -SystemKey $systemKey) {
                    # Keep new disks offline and volumes unmounted until Disk Tool decides.
                    foreach ($setting in @(@('Services\partmgr\Parameters', 'SanPolicy', 3), @('Services\mountmgr', 'NoAutoMount', 1))) {
                        $key = $systemKey.CreateSubKey("$controlSet\$($setting[0])")
                        try { Set-VerifiedValue -Key $key -Name $setting[1] -Value $setting[2] -Kind DWord }
                        finally { $key.Dispose() }
                    }
                    Set-WinPETimeZone -SystemKey $systemKey -SoftwareKey $softwareKey -ControlSet $controlSet
                }
                Assert-FtkViewerRuntime -Mount $Mount -SoftwareKey $softwareKey
                Set-FolderBrowseRegistration -SoftwareKey $softwareKey
                Set-WinPETextAssociations -SoftwareKey $softwareKey
                Set-FolderAssociations -SoftwareKey $softwareKey
                $fonts = $softwareKey.CreateSubKey('Microsoft\Windows NT\CurrentVersion\Fonts')
                try {
                    foreach ($font in Get-ImageFonts) { Set-VerifiedValue -Key $fonts -Name $font.Name -Value $font.File -Kind String }
                    foreach ($name in @($fonts.GetValueNames())) {
                        $file = [string]$fonts.GetValue($name)
                        # The fonts Remove-UnneededFonts deleted are unregistered too.
                        if (($script:ReplacedFonts -contains $file) -or (Test-UnneededFont $file)) { $fonts.DeleteValue($name) }
                    }
                }
                finally { $fonts.Dispose() }
                # "Segoe UI" (the Windows UI font, asked for by title bars, message boxes and
                # other programs) is drawn with Open Sans.
                $substitutes = $softwareKey.CreateSubKey('Microsoft\Windows NT\CurrentVersion\FontSubstitutes')
                try {
                    foreach ($entry in $script:FontSubstitutes.GetEnumerator()) { Set-VerifiedValue -Key $substitutes -Name $entry.Key -Value $entry.Value -Kind String }
                }
                finally { $substitutes.Dispose() }
            }
            finally {
                if ($null -ne $softwareKey) { $softwareKey.Dispose() }
                if ($null -ne $systemKey) { $systemKey.Dispose() }
            }
        }
    }
    $international = [ordered]@{
        iCountry = '44'; iDate = '1'; iFirstDayOfWeek = '0'; iFirstWeekOfYear = '2'
        iMeasure = '0'; iNegCurr = '1'; iPaperSize = '9'; iTime = '1'; iTLZero = '1'
        Locale = '00000809'; LocaleName = 'en-GB'; sCurrency = [string][char]0x00a3
        sLanguage = 'ENG'; sLongDate = 'dd MMMM yyyy'; sShortDate = 'dd/MM/yyyy'
        sShortTime = 'HH:mm'; sTimeFormat = 'HH:mm:ss'
    }
    foreach ($relative in @('Windows\System32\config\DEFAULT', 'Users\Default\NTUSER.DAT')) {
        Use-OfflineHive -HivePath (Join-Path $Mount $relative) -Body {
            param($userName)
            $user = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey($userName, $true)
            try {
                $key = $user.CreateSubKey('Control Panel\International')
                try { foreach ($name in $international.Keys) { Set-VerifiedValue -Key $key -Name $name -Value $international[$name] -Kind String } }
                finally { $key.Dispose() }
                $key = $user.CreateSubKey('Control Panel\International\Geo')
                try {
                    Set-VerifiedValue -Key $key -Name 'Name' -Value 'GB' -Kind String
                    Set-VerifiedValue -Key $key -Name 'Nation' -Value '242' -Kind String
                }
                finally { $key.Dispose() }
                $key = $user.CreateSubKey('Keyboard Layout\Preload')
                try { Set-VerifiedValue -Key $key -Name '1' -Value '00000809' -Kind String }
                finally { $key.Dispose() }
                # DisplaySetup raises the DPI at boot from this 96-DPI baseline.
                $key = $user.CreateSubKey('Control Panel\Desktop')
                try {
                    Set-VerifiedValue -Key $key -Name 'LogPixels' -Value 96 -Kind DWord
                    Set-VerifiedValue -Key $key -Name 'Win8DpiScaling' -Value 1 -Kind DWord
                    Set-VerifiedValue -Key $key -Name 'DragFullWindows' -Value '0' -Kind String
                }
                finally { $key.Dispose() }
                $key = $user.CreateSubKey('Control Panel\Desktop\WindowMetrics')
                try { Set-VerifiedValue -Key $key -Name 'MinAnimate' -Value '0' -Kind String }
                finally { $key.Dispose() }
            }
            finally { $user.Dispose() }
        }
    }
}

<#
The raw size of the main parts of a mounted image, one "area: N MB" line each, so the effect of
a size change can be measured. Hard-linked files (WinSxS shares many with System32) count once
for each path, so the parts add up to more than the image holds.
#>
function Get-ImageSizeReport {
    param([Parameter(Mandatory = $true)][string]$Mount)
    $size = {
        param($path)
        if (-not (Test-Path -LiteralPath $path)) { return 0 }
        $sum = (Get-ChildItem -LiteralPath $path -Recurse -File -Force -ErrorAction SilentlyContinue | Measure-Object Length -Sum).Sum
        if ($sum) { [long]$sum } else { 0 }
    }
    $areas = [ordered]@{
        'Tools\GeckoFE' = 'Tools\GeckoFE'; 'Tools\FTKImager' = 'Tools\FTKImager'
        'Drivers (DriverStore)' = 'Windows\System32\DriverStore'; 'Fonts' = 'Windows\Fonts'
        '.NET Framework (NetFx)' = 'Windows\Microsoft.NET'; 'PowerShell' = 'Windows\System32\WindowsPowerShell'
        'Component store (WinSxS)' = 'Windows\WinSxS'
    }
    $measured = 0
    $lines = foreach ($area in $areas.Keys) {
        $bytes = & $size (Join-Path $Mount $areas[$area])
        if ($areas[$area] -like 'Windows\*') { $measured += $bytes }
        '{0}: {1:N1} MB' -f $area, ($bytes / 1MB)
    }
    $windows = & $size (Join-Path $Mount 'Windows')
    @($lines) + ('Rest of Windows: {0:N1} MB' -f ([math]::Max(0, $windows - $measured) / 1MB))
}

<#
Removes superseded component copies from the mounted image (DISM component cleanup with
ResetBase), so the optional components do not keep spare files. Returns $true if DISM did it;
a WinPE that does not support it is left as it is.
#>
function Optimize-CleanImage {
    param([Parameter(Mandatory = $true)][string]$Mount)
    try {
        Invoke-Dism -Arguments @("/Image:$Mount", '/Cleanup-Image', '/StartComponentCleanup', '/ResetBase')
        $true
    }
    catch {
        Write-BuildLog "Component cleanup skipped: $($_.Exception.Message)"
        $false
    }
}

<#
Re-exports a committed WIM with maximum compression. Committing a mounted image only appends to
the WIM, so deleted and replaced files still take space until it is exported. Returns the sizes.
#>
function Compress-CleanWim {
    param([Parameter(Mandatory = $true)][string]$Wim)
    $before = (Get-Item -LiteralPath $Wim).Length
    $exported = "$Wim.export"
    if (Test-Path -LiteralPath $exported) { Remove-Item -LiteralPath $exported -Force }
    Invoke-Dism -Arguments @('/Export-Image', "/SourceImageFile:$Wim", '/SourceIndex:1', "/DestinationImageFile:$exported", '/Compress:max')
    [IO.File]::Delete($Wim)
    [IO.File]::Move($exported, $Wim)
    [pscustomobject]@{ Before = $before; After = (Get-Item -LiteralPath $Wim).Length }
}

<# The current and default control sets of an offline SYSTEM hive (usually one). #>
function Get-ActiveControlSets {
    param([Parameter(Mandatory = $true)][Microsoft.Win32.RegistryKey]$SystemKey)
    $select = $SystemKey.OpenSubKey('Select')
    try {
        if ($null -eq $select) { throw 'Offline SYSTEM Select key missing.' }
        $numbers = @([int]$select.GetValue('Current', 0), [int]$select.GetValue('Default', 0))
    }
    finally { if ($null -ne $select) { $select.Dispose() } }
    if (@($numbers | Where-Object { $_ -lt 1 -or $_ -gt 999 }).Count) { throw 'Invalid offline SYSTEM control set selection.' }
    $numbers | Select-Object -Unique | ForEach-Object { 'ControlSet{0:D3}' -f $_ }
}

<# Installs each ADK optional component and its en-US pack unless already present; returns the package count. #>
function Install-WinPEComponents {
    param(
        [Parameter(Mandatory = $true)][string]$Mount,
        [Parameter(Mandatory = $true)][string]$ComponentDirectory
    )
    $installed = @(Get-WindowsPackage -Path $Mount)
    $required = @()
    foreach ($component in $script:WinPEComponents) {
        foreach ($language in @('', 'en-US')) {
            $cab = Join-Path $ComponentDirectory ("WinPE-$component.cab")
            if ($language) { $cab = Join-Path $ComponentDirectory ("en-us\WinPE-${component}_en-us.cab") }
            $pattern = '^WinPE-' + [regex]::Escape($component) + '-Package~[^~]+~amd64~' + $language + '~'
            $required += $pattern
            if (-not @($installed | Where-Object { $_.PackageName -match $pattern -and $_.PackageState -eq 'Installed' }).Count) {
                if (-not (Test-Path -LiteralPath $cab -PathType Leaf)) { throw "Required WinPE component missing: $cab" }
                Invoke-Dism -Arguments @("/Image:$Mount", '/Add-Package', "/PackagePath:$cab", '/NoRestart')
            }
        }
    }
    $installed = @(Get-WindowsPackage -Path $Mount)
    foreach ($pattern in $required) {
        if (-not @($installed | Where-Object { $_.PackageName -match $pattern -and $_.PackageState -eq 'Installed' }).Count) {
            throw "WinPE component did not reach Installed state: $pattern"
        }
    }
    Write-BuildLog (($installed | ForEach-Object { "$($_.PackageName) $($_.PackageState)" }) -join [Environment]::NewLine)
    $required.Count
}
