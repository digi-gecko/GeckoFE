#Requires -Version 5.1
<#
.SYNOPSIS
Produces GeckoFE Builder: everything a user needs to build their own boot media with only the
Windows ADK installed (no Go, no .NET SDK, no sources).

.DESCRIPTION
1. Builds and tests the applications (Build-GeckoFE.ps1 -SkipMedia) unless -SkipBuild.
2. Publishes GeckoFE Builder (components\C#\Builder) as one self-contained file.
3. Verifies every pinned input against clean-inputs.json and the app bundle against bundle.json.
4. Assembles release\GeckoFE Builder\:
     GeckoFE Builder.exe                   the window users build with
     README.md, DEPENDENCIES.md, LICENSE (Apache 2.0), NOTICE
     extras\                               where the user adds drivers or a replacement FTK Imager
     engine\Build-GeckoFE.ps1          the build script (it detects GeckoFE Builder and uses the folders below)
     engine\app-bundle\                    the prebuilt applications, with bundle.json
     engine\components\build\              CleanImage.ps1 and clean-inputs.json
     engine\components\<pinned inputs>     standard drivers, FTK Imager, startup files, icons, ...
   A build adds engine\build\ (logs, workspace) and engine\backups\, and publishes media\ and
   GeckoFE_x64.iso in the GeckoFE Builder folder.
   and checks the assembled GeckoFE Builder the way a build will.
5. With -Zip, also writes GeckoFE Builder as a .zip beside it and prints its SHA-256.

.PARAMETER OutputPath
Folder to create GeckoFE Builder in; default release\ at the repository root. The GeckoFE Builder folder itself must
not exist yet.

.PARAMETER SkipBuild
Use the existing build\app-bundle-x64 instead of building and testing first.

.PARAMETER Zip
Also create GeckoFE Builder.zip.
#>
param(
    [string]$OutputPath,
    [switch]$SkipBuild,
    [switch]$Zip
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$components = Join-Path $root 'components'
. (Join-Path $components 'build\CleanImage.ps1')
if (-not $OutputPath) { $OutputPath = Join-Path $root 'release' }
$OutputPath = [IO.Path]::GetFullPath($OutputPath).TrimEnd('\')
$bundle = Join-Path $root 'build\app-bundle-x64'
$timer = [Diagnostics.Stopwatch]::StartNew()

if (-not $SkipBuild) {
    Write-Host 'Building and testing the applications (Build-GeckoFE.ps1 -SkipMedia)...'
    # A separate process: the build script ends with exit on failure.
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'Build-GeckoFE.ps1') -SkipMedia
    if ($LASTEXITCODE -ne 0) { throw 'The application build failed; GeckoFE Builder was not made.' }
}

Write-Host 'Publishing GeckoFE Builder...'
$builderOutput = Join-Path $root 'build\builder'
if (Test-Path -LiteralPath $builderOutput) { Remove-Item -LiteralPath $builderOutput -Recurse -Force }
# One self-contained file: the user's PC needs no .NET runtime to run it.
& dotnet.exe publish (Join-Path $components 'C#\Builder\GeckoFE.Builder.csproj') -c Release -r win-x64 --self-contained `
    -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none `
    --nologo -v quiet -o $builderOutput
if ($LASTEXITCODE -ne 0) { throw 'GeckoFE Builder.exe could not be published; GeckoFE Builder was not made.' }
$builder = Join-Path $builderOutput 'GeckoFE.Builder.exe'
if (-not (Test-Path -LiteralPath $builder -PathType Leaf)) { throw "GeckoFE Builder was not published: $builder" }

Write-Host 'Verifying the inputs and the app bundle...'
$inputCount = Assert-CleanInputs -Components $components
$qualified = Get-QualifiedAdk -Components $components
$manifest = Assert-AppBundle -Bundle $bundle -Architecture 'x64'
if (-not $manifest.Version) { throw "The app bundle's bundle.json has no version: $bundle" }
if (Test-Path -LiteralPath (Join-Path $bundle 'GeckoFE.LoadTrace.dll')) {
    throw 'The app bundle is a -TraceLoads build (not for evidence). Rebuild it without -TraceLoads, or run this script without -SkipBuild.'
}
Assert-BundleTargets -Bundle $bundle

$name = 'GeckoFE Builder'
$builderFolder = Join-Path $OutputPath $name
if (Test-Path -LiteralPath $builderFolder) { throw "The GeckoFE Builder folder already exists; remove it or choose another -OutputPath: $builderFolder" }
$zipPath = "$builderFolder.zip"
if ($Zip -and (Test-Path -LiteralPath $zipPath)) { throw "The GeckoFE Builder zip already exists: $zipPath" }
New-Item -ItemType Directory -Path $OutputPath -Force | Out-Null
Assert-OrdinaryPath $OutputPath

try {
    Write-Host "Assembling $builderFolder ..."
    # Users see the builder, the README and extras\; everything the build uses is in engine\.
    $engine = Join-Path $builderFolder 'engine'
    New-Item -ItemType Directory -Path (Join-Path $engine 'components\build') -Force | Out-Null
    $files = 0
    foreach ($script in @('LICENSE', 'NOTICE')) {
        Copy-Item -LiteralPath (Join-Path $root $script) -Destination $builderFolder
        $files++
    }
    # DEPENDENCIES.md names the repository's components\ folder; in GeckoFE Builder it is engine\components\.
    $dependencies = [IO.File]::ReadAllText((Join-Path $root 'DEPENDENCIES.md'))
    # Each path keeps its own separator: components/FTK -> engine/components/FTK, components\fonts -> engine\components\fonts.
    $dependencies = [regex]::Replace($dependencies, '(?<![\w\\/.-])components(?=([\\/]))', 'engine$1components')
    $title = $dependencies.IndexOf("`n") + 1
    $dependencies = $dependencies.Insert($title, "`r`n> This copy is in GeckoFE Builder, where the build inputs are in ``engine\components\``. " +
        "Notes about building from source (``Update-CleanInputManifest.ps1``, ``.gitattributes``, the .NET and Go tools) refer to the GeckoFE source repository.`r`n")
    [IO.File]::WriteAllText((Join-Path $builderFolder 'DEPENDENCIES.md'), $dependencies, [Text.UTF8Encoding]::new($false))
    $files++
    Copy-Item -LiteralPath (Join-Path $root 'Build-GeckoFE.ps1') -Destination $engine
    $files++
    foreach ($file in @('CleanImage.ps1', 'clean-inputs.json')) {
        Copy-Item -LiteralPath (Join-Path $components "build\$file") -Destination (Join-Path $engine 'components\build')
        $files++
    }
    foreach ($folder in Get-CleanInputRoots) {
        # FTK Imager's translations and Defender exclusion scripts are never staged into the image, so GeckoFE Builder leaves them out too.
        $exclude = @(if ($folder -eq 'FTK Imager') { $script:FtkExcluded })
        $files += Copy-VerifiedTree -Source (Join-Path $components $folder) -Destination (Join-Path $engine "components\$folder") -Exclude $exclude
    }
    $files += Copy-VerifiedTree -Source $bundle -Destination (Join-Path $engine 'app-bundle')
    # Each build writes its own boot-media tag; GeckoFE Builder carries none.
    $tag = Join-Path $engine 'app-bundle\BootMedia.id'
    if (Test-Path -LiteralPath $tag) { Remove-Item -LiteralPath $tag; $files-- }
    New-Item -ItemType Directory -Path (Join-Path $builderFolder 'extras\drivers') -Force | Out-Null
    $templates = Join-Path $components 'build\builder'
    # The README names the ADK the build accepts, from the same clean-inputs.json the build reads.
    $readme = [IO.File]::ReadAllText((Join-Path $templates 'README.md')).Replace('%ADK_RELEASE%', $qualified.AdkRelease).Replace('%WINPE_VERSION%', $qualified.WindowsVersion)
    [IO.File]::WriteAllText((Join-Path $builderFolder 'README.md'), $readme, [Text.UTF8Encoding]::new($false))
    $files += 1
    # The window users build with; it runs engine\Build-GeckoFE.ps1.
    Copy-Item -LiteralPath $builder -Destination (Join-Path $builderFolder 'GeckoFE Builder.exe')
    $files++

    Write-Host 'Checking the assembled GeckoFE Builder the way a build will...'
    $builderInputs = Assert-CleanInputs -Components (Join-Path $engine 'components')
    # Every pinned input but the FtkExcluded files (translations, Defender scripts), which GeckoFE Builder leaves out.
    $unstaged = @(Get-ChildItem -LiteralPath (Join-Path $components 'FTK Imager') -Recurse -File | Where-Object {
            $relative = $_.FullName.Substring((Join-Path $components 'FTK Imager').Length + 1)
            @($script:FtkExcluded | Where-Object { $relative -like $_ }).Count }).Count
    if ($builderInputs -ne $inputCount - $unstaged) { throw "The assembled GeckoFE Builder has $builderInputs pinned inputs; the source has $inputCount, $unstaged of them left out." }
    Assert-AppBundle -Bundle (Join-Path $engine 'app-bundle') -Architecture 'x64' | Out-Null
    $errors = $null
    [Management.Automation.Language.Parser]::ParseFile((Join-Path $engine 'Build-GeckoFE.ps1'), [ref]$null, [ref]$errors) | Out-Null
    if ($errors) { throw "The assembled build script does not parse: $($errors[0].Message)" }
    if (Test-Path -LiteralPath (Join-Path $engine 'components\C#')) { throw 'The assembled GeckoFE Builder contains sources; the build script would not detect it.' }

    $size = (Get-ChildItem -LiteralPath $builderFolder -Recurse -File | Measure-Object Length -Sum).Sum
    $zipHash = $null
    if ($Zip) {
        Write-Host 'Writing the zip...'
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        [IO.Compression.ZipFile]::CreateFromDirectory($builderFolder, $zipPath, [IO.Compression.CompressionLevel]::Optimal, $true)
        $zipHash = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash
    }
}
catch {
    # Never leave a half-made GeckoFE Builder that could be mistaken for a complete one.
    if (Test-Path -LiteralPath $builderFolder) { Remove-Item -LiteralPath $builderFolder -Recurse -Force }
    if ($Zip -and (Test-Path -LiteralPath $zipPath)) { Remove-Item -LiteralPath $zipPath -Force }
    throw
}

Write-Host ''
Write-Host ("GeckoFE Builder ready in {0:mm\:ss}." -f $timer.Elapsed)
Write-Host "  Folder:  $builderFolder"
# FTK Imager's translations and Defender scripts were removed from the repository on 2026-11-28, so
# normally none are left out; the note shows only if such files come back.
$leftOut = if ($unstaged) { " ($unstaged FTK Imager translation or Defender script files not carried)" } else { '' }
Write-Host ("  Content: GeckoFE {0}, .NET {1}; {2} files, {3:N0} MB; {4} pinned inputs verified{5}" -f $manifest.Version, $manifest.DotNet, $files, ($size / 1MB), $builderInputs, $leftOut)
if ($zipHash) {
    Write-Host "  Zip:     $zipPath"
    Write-Host "  SHA-256: $zipHash"
}
Write-Host "  GeckoFE Builder needs the Windows ADK $($qualified.AdkRelease) and its WinPE add-on (WinPE $($qualified.WindowsVersion)); see its README.md."
