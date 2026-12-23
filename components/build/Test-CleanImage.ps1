param()
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'CleanImage.ps1')
. (Join-Path $PSScriptRoot 'TestHelpers.ps1')

$components = Split-Path $PSScriptRoot -Parent
$root = Split-Path $components -Parent
foreach ($path in @((Join-Path $root 'Build-GeckoFE.ps1'), (Join-Path $root 'Publish-GeckoFE.ps1'),
    (Join-Path $components 'WinPEExplorer\Scripts\Create-Deployment.ps1')) +
    @(Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.ps1' -File | Select-Object -ExpandProperty FullName)) {
    $tokens = $null; $errors = $null
    [Management.Automation.Language.Parser]::ParseFile($path, [ref]$tokens, [ref]$errors) | Out-Null
    Assert-Test ($errors.Count -eq 0) "PowerShell syntax error in $path : $errors"
}
Assert-Test ((Assert-CleanInputs -Components $components) -gt 0) 'No pinned inputs were verified.'
$startup = Get-Content -LiteralPath (Join-Path $components 'startup\Startup.cmd') -Raw
Assert-Test ($startup.IndexOf('DisplaySetup.exe') -ge 0 -and $startup.IndexOf('DisplaySetup.exe') -lt $startup.IndexOf('DiskTool.exe')) 'DisplaySetup must run before any GeckoFE window opens.'
foreach ($script in @($script:StartupFiles | ForEach-Object { Join-Path $components "startup\$_" })) {
    Assert-Test (-not (Select-String -LiteralPath $script -Pattern 'WinXShell|DesktopShortcuts' -Quiet)) "Startup file still refers to the removed WinXShell desktop: $script"
}
# The .NET load-trace hook reaches an image only through -TraceLoads, and GeckoFE Builder refuses it.
$buildScript = Get-Content -LiteralPath (Join-Path $root 'Build-GeckoFE.ps1') -Raw
Assert-Test ($buildScript -match "if \(\`$TraceLoads\) \{ 'LoadTrace\\GeckoFE\.LoadTrace\.csproj' \}" -and
    ([regex]::Match($buildScript, '\$applications = @\([^)]*\)').Value -notmatch 'LoadTrace')) 'The load-trace hook could reach a standard image.'
Assert-Test ((Get-Content -LiteralPath (Join-Path $root 'Publish-GeckoFE.ps1') -Raw) -match "GeckoFE\.LoadTrace\.dll'\)\) \{\s*throw") 'GeckoFE Builder would accept a trace bundle.'
Assert-Test ($startup -match 'if exist "%TOOLS%\\GeckoFE\.LoadTrace\.dll" set "DOTNET_STARTUP_HOOKS=') 'Startup.cmd sets the trace hook without checking for it.'
Assert-Test ((Get-FileHash -LiteralPath (Join-Path $components 'icons\FileExplorer.ico')).Hash -eq
    (Get-FileHash -LiteralPath (Join-Path $components 'WinPEExplorer\src\WinPEExplorer.App\WinPEExplorer.ico')).Hash) 'Desktop and embedded File Explorer artwork differ.'
$temporary = Join-Path ([IO.Path]::GetTempPath()) ('GeckoFE-clean-tests-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $temporary | Out-Null
try {
    $fixture = Join-Path $temporary 'inputs'
    foreach ($directory in Get-CleanInputRoots) {
        $path = Join-Path $fixture $directory
        New-Item -ItemType Directory -Path $path -Force | Out-Null
        [IO.File]::WriteAllText((Join-Path $path 'fixture.dat'), $directory)
    }
    foreach ($name in $script:StartupFiles) {
        [IO.File]::WriteAllText((Join-Path $fixture ('startup\' + $name)), $name)
    }
    [IO.File]::WriteAllText((Join-Path $fixture 'FTK Imager support\msvfw32.dll'), 'support dll')
    New-Item -ItemType Directory -Path (Join-Path $fixture 'FTK Imager\langs') -Force | Out-Null
    [IO.File]::WriteAllText((Join-Path $fixture 'FTK Imager\langs\deu_FTKI.dll'), 'translation')
    New-Item -ItemType Directory -Path (Join-Path $fixture 'shell\System32\en-US') -Force | Out-Null
    foreach ($relative in @('ExplorerFrame.dll', 'en-US\ExplorerFrame.dll.mui')) {
        [IO.File]::WriteAllText((Join-Path $fixture ('shell\System32\' + $relative)), $relative)
    }
    $moduleFixture = Join-Path $fixture 'powershell\TrustedPlatformModule'
    New-Item -ItemType Directory -Path $moduleFixture -Force | Out-Null
    foreach ($name in @('TrustedPlatformModule.psd1', 'Microsoft.Tpm.Commands.dll')) {
        [IO.File]::WriteAllText((Join-Path $moduleFixture $name), $name)
    }
    New-Item -ItemType Directory -Path (Join-Path $fixture 'build') | Out-Null
    $files = @(foreach ($directory in Get-CleanInputRoots) {
        foreach ($file in Get-ChildItem -LiteralPath (Join-Path $fixture $directory) -Recurse -File) {
            @{ Path = $file.FullName.Substring($fixture.Length + 1); SHA256 = (Get-FileHash -LiteralPath $file.FullName).Hash }
        }
    })
    @{ Schema = 1; WindowsVersion = '10.0.26100.1'; Files = $files } |
        ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $fixture 'build\clean-inputs.json') -Encoding UTF8
    Assert-CleanInputs $fixture | Out-Null
    $manifestPath = Join-Path $fixture 'build\clean-inputs.json'
    $originalManifest = [IO.File]::ReadAllText($manifestPath)
    $duplicateManifest = $originalManifest | ConvertFrom-Json
    $duplicateManifest.Files = @($duplicateManifest.Files) + @($duplicateManifest.Files[0])
    $duplicateManifest | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $manifestPath -Encoding UTF8
    Assert-Rejected { Assert-CleanInputs $fixture } 'Duplicate manifest entry was accepted.'
    [IO.File]::WriteAllText($manifestPath, $originalManifest)
    $testFile = Join-Path $fixture 'bitquery\fixture.dat'
    [IO.File]::WriteAllText($testFile, 'changed')
    Assert-Rejected { Assert-CleanInputs $fixture } 'Changed input was accepted.'
    [IO.File]::WriteAllText($testFile, 'bitquery')
    $extra = Join-Path $fixture 'bitquery\extra.dat'
    [IO.File]::WriteAllText($extra, 'extra')
    Assert-Rejected { Assert-CleanInputs $fixture } 'Unrecorded input was accepted.'
    Remove-Item -LiteralPath $extra
    Remove-Item -LiteralPath $testFile
    Assert-Rejected { Assert-CleanInputs $fixture } 'Missing input was accepted.'
    [IO.File]::WriteAllText($testFile, 'bitquery')
    # FTK Imager's translations are never staged: GeckoFE Builder may leave them out, but not change them.
    $translation = Join-Path $fixture 'FTK Imager\langs\deu_FTKI.dll'
    [IO.File]::WriteAllText($translation, 'changed')
    Assert-Rejected { Assert-CleanInputs $fixture } 'A changed FTK Imager translation was accepted.'
    Remove-Item -LiteralPath $translation
    Assert-CleanInputs $fixture | Out-Null
    [IO.File]::WriteAllText($translation, 'translation')
    # The bundle holds every .NET program (WinPEExplorer included), their one runtime and the Go tools.
    $bundleFixture = Join-Path $temporary 'app-bundle'
    foreach ($relative in @('DiskTool.exe', 'GeckoFE.Desktop.exe', 'WinPEExplorer.exe', 'WinPEExplorer.dll', 'coreclr.dll',
        'System.Windows.Forms.dll', 'geckodisk.exe', 'BootMedia.id', 'App Icons\Shutdown.ico')) {
        $path = Join-Path $bundleFixture $relative
        New-Item -ItemType Directory -Path (Split-Path $path -Parent) -Force | Out-Null
        [IO.File]::WriteAllText($path, $relative)
    }
    # Inputs unzipped from a downloaded GeckoFE Builder carry the Mark of the Web; nothing staged may keep it.
    function Set-DownloadMark([string]$Path) { Set-Content -LiteralPath $Path -Stream 'Zone.Identifier' -Value "[ZoneTransfer]`r`nZoneId=3" }
    function Test-DownloadMark([string]$Path) { [bool](Get-Item -LiteralPath $Path -Stream 'Zone.Identifier' -ErrorAction SilentlyContinue) }
    $markedInputs = @(Get-ChildItem -LiteralPath $fixture, $bundleFixture -Recurse -File)
    foreach ($file in $markedInputs) { Set-DownloadMark $file.FullName }
    Assert-Test (Test-DownloadMark (Join-Path $fixture 'powershell\TrustedPlatformModule\Microsoft.Tpm.Commands.dll')) 'The fixture inputs could not be marked as downloaded.'
    $mountFixture = Join-Path $temporary 'mount'
    New-Item -ItemType Directory -Path (Join-Path $mountFixture 'Windows\System32') -Force | Out-Null
    $stagedCount = Install-CleanLayout -Components $fixture -Mount $mountFixture -AppBundle $bundleFixture
    Assert-Test ($stagedCount -gt 0) 'Install-CleanLayout reported no staged files.'
    $stillMarked = @(Get-ChildItem -LiteralPath $mountFixture -Recurse -File | Where-Object { Test-DownloadMark $_.FullName })
    Assert-Test (-not $stillMarked.Count) "Staged files kept the download mark: $(@($stillMarked | ForEach-Object Name) -join ', ')"
    Assert-Test (-not @($markedInputs | Where-Object { -not (Test-DownloadMark $_.FullName) }).Count) 'Staging removed the download mark from the inputs themselves.'
    Assert-Test ([IO.File]::ReadAllText((Join-Path $mountFixture 'Tools\FTKImager\FTK Imager\msvfw32.dll')) -eq 'support dll') 'The FTK Imager support DLL was not added to the bundled FTK Imager.'
    Assert-Test ([IO.File]::ReadAllText((Join-Path $mountFixture 'Tools\FTKImager\FTK Imager\fixture.dat')) -eq 'FTK Imager') 'A non-DLL file from FTK Imager support was staged over FTK Imager.'
    Assert-Test (-not (Test-Path -LiteralPath (Join-Path $mountFixture 'Tools\Shell'))) 'The removed WinXShell directory was staged.'
    Assert-Test (-not (Test-Path -LiteralPath (Join-Path $mountFixture 'Tools\WinPEExplorer'))) 'WinPEExplorer was staged with its own runtime copy.'
    foreach ($relative in @('Tools\GeckoFE\DiskTool.exe', 'Tools\GeckoFE\GeckoFE.Desktop.exe', 'Tools\GeckoFE\BootMedia.id',
        'Tools\GeckoFE\App Icons\Shutdown.ico', 'Tools\GeckoFE\WinPEExplorer.exe', 'Tools\GeckoFE\geckodisk.exe',
        'Windows\System32\ExplorerFrame.dll', 'Windows\System32\en-US\ExplorerFrame.dll.mui',
        'Windows\System32\WindowsPowerShell\v1.0\Modules\TrustedPlatformModule\TrustedPlatformModule.psd1',
        'Windows\System32\WindowsPowerShell\v1.0\Modules\TrustedPlatformModule\Microsoft.Tpm.Commands.dll',
        'Tools\FTKImager\FTK Imager\fixture.dat',
        'Tools\GeckoFE\Startup.cmd', 'Windows\System32\winpeshl.ini',
        'Windows\System32\GeckoFE-Unattend.xml', 'Windows\System32\startnet.cmd')) {
        Assert-Test (Test-Path -LiteralPath (Join-Path $mountFixture $relative) -PathType Leaf) "Missing staged file: $relative"
    }
    foreach ($file in Get-ChildItem -LiteralPath $bundleFixture -Recurse -File) {
        $relative = $file.FullName.Substring($bundleFixture.Length + 1)
        $staged = Join-Path $mountFixture ('Tools\GeckoFE\' + $relative)
        Assert-Test ((Get-FileHash -LiteralPath $file.FullName).Hash -eq (Get-FileHash -LiteralPath $staged).Hash) "Application bundle bytes changed: $relative"
    }
    foreach ($file in Get-ChildItem -LiteralPath $moduleFixture -Recurse -File) {
        $staged = Join-Path $mountFixture ('Windows\System32\WindowsPowerShell\v1.0\Modules\TrustedPlatformModule\' + $file.Name)
        Assert-Test ((Get-FileHash -LiteralPath $file.FullName).Hash -eq (Get-FileHash -LiteralPath $staged).Hash) "TPM module staging changed bytes: $($file.Name)"
    }
    # Open Sans (four styles, from components\fonts) is added, and "Segoe UI" is mapped to it;
    # nothing is copied from the build host's fonts (not Segoe UI, not Courier New).
    $fontMount = Join-Path $temporary 'font-mount'
    Assert-Test ((Install-ImageFonts -Components $components -Mount $fontMount) -eq 4) 'Expected the four Open Sans styles by default.'
    foreach ($style in 'Regular', 'Bold', 'Italic', 'BoldItalic') {
        $stagedFont = Join-Path $fontMount "Windows\Fonts\OpenSans-$style.ttf"
        Assert-Test ((Test-Path -LiteralPath $stagedFont -PathType Leaf) -and
            (Get-FileHash -LiteralPath $stagedFont).Hash -eq (Get-FileHash -LiteralPath (Join-Path $components "fonts\OpenSans-$style.ttf")).Hash) "Open Sans $style was not staged from components."
    }
    Assert-Test (-not (Test-Path -LiteralPath (Join-Path $fontMount 'Windows\Fonts\segoeui.ttf'))) 'Segoe UI was copied from the build host.'
    Assert-Test (-not (Test-Path -LiteralPath (Join-Path $fontMount 'Windows\Fonts\cour.ttf'))) 'Courier New was copied from the build host.'
    Assert-Test ((Get-ImageFonts).Name -contains 'Open Sans (TrueType)') 'Open Sans is not registered.'
    Assert-Test ($script:FontSubstitutes['Segoe UI'] -eq 'Open Sans') 'Segoe UI is not mapped to Open Sans.'
    Assert-Test (Test-Path -LiteralPath (Join-Path $fontMount 'Tools\GeckoFE\OpenSans-OFL.txt') -PathType Leaf) "Open Sans's licence was not staged with the fonts."
    # Unneeded fonts go; every font GeckoFE or FTK Imager uses, and every font the build adds, stays.
    foreach ($kept in @('OpenSans-Regular.ttf', 'OpenSans-Bold.ttf', 'seguisym.ttf', 'tahoma.ttf', 'tahomabd.ttf', 'micross.ttf',
        'consola.ttf', 'lucon.ttf', 'marlett.ttf', 'vgaoem.fon', 'vgasys.fon', 'vgafix.fon', 'cga80850.fon', 'cour.ttf')) {
        Assert-Test (-not (Test-UnneededFont $kept)) "A needed font would be removed: $kept"
    }
    foreach ($removed in @('seguiemj.ttf', 'seguisb.ttf', 'segoeuil.ttf', 'segmdl2.ttf', 'app932.fon', 'vga950.fon', 'jvgasys.fon', 'h8514fix.fon', 'svgafix.fon', 'c8514oem.fon')) {
        Assert-Test (Test-UnneededFont $removed) "An unneeded font would be kept: $removed"
    }
    foreach ($file in @('seguiemj.ttf', 'app936.fon', 'tahoma.ttf', 'segoeuib.ttf', 'segoeuii.ttf')) { [IO.File]::WriteAllText((Join-Path $fontMount "Windows\Fonts\$file"), 'font') }
    # A cancel request stops the build before its next tool starts, never during one.
    $script:CancelFile = Join-Path $temporary 'cancel.flag'
    Invoke-Native -FilePath $env:ComSpec -Arguments @('/c', 'exit 0') -Description 'Before cancel'
    [IO.File]::WriteAllText($script:CancelFile, 'cancel')
    Assert-Rejected { Invoke-Native -FilePath $env:ComSpec -Arguments @('/c', 'exit 0') -Description 'After cancel' } 'A tool started after the build was cancelled.'
    $script:CancelFile = $null
    # Only hives loaded from inside the mount are unloaded: none here, and the system's are untouched.
    Assert-Test (@(Dismount-MountHives -Mount (Join-Path $temporary 'mount')).Count -eq 0) 'A hive outside the mount was unloaded.'

    # FTK Imager's translations and Defender exclusion scripts are not staged; the boot manager keeps only English fonts and messages.
    $ftkSource = Join-Path $temporary 'ftk-source'
    New-Item -ItemType Directory -Path (Join-Path $ftkSource 'langs'), (Join-Path $ftkSource 'help'), (Join-Path $ftkSource 'Defender_Exclusion') -Force | Out-Null
    foreach ($file in 'FTK Imager.exe', 'langs\deu_FTKI.dll', 'help\FTK.chm', 'Defender_Exclusion\DefenderExclusions_Bulk_REMOVE.ps1') { [IO.File]::WriteAllText((Join-Path $ftkSource $file), $file) }
    $ftkCopy = Join-Path $temporary 'ftk-copy'
    Assert-Test ((Copy-VerifiedTree -Source $ftkSource -Destination $ftkCopy -Exclude $script:FtkExcluded) -eq 2 -and
        -not (Test-Path -LiteralPath (Join-Path $ftkCopy 'langs')) -and (Test-Path -LiteralPath (Join-Path $ftkCopy 'help\FTK.chm'))) 'FTK Imager translations were staged.'
    Assert-Test (-not (Test-Path -LiteralPath (Join-Path $ftkCopy 'Defender_Exclusion'))) 'FTK Imager Defender exclusion scripts were staged.'
    $bootMedia = Join-Path $temporary 'boot-media'
    foreach ($folder in 'en-us', 'de-de', 'sr-latn-rs', 'sources', 'Boot\en-gb', 'Boot\zh-cn', 'Boot\Fonts', 'Boot\Resources', 'EFI\Microsoft\Boot\Fonts', 'EFI\Boot\ja-jp') {
        New-Item -ItemType Directory -Path (Join-Path $bootMedia $folder) -Force | Out-Null
        [IO.File]::WriteAllText((Join-Path $bootMedia "$folder\file.mui"), 'x')
    }
    foreach ($font in 'Boot\Fonts\chs_boot.ttf', 'Boot\Fonts\wgl4_boot.ttf', 'Boot\Fonts\segoe_slboot.ttf', 'EFI\Microsoft\Boot\Fonts\meiryon_boot.ttf', 'EFI\Microsoft\Boot\Fonts\segmono_boot.ttf') {
        [IO.File]::WriteAllText((Join-Path $bootMedia $font), 'font')
    }
    $bootTrim = Remove-UnneededBootFiles -Media $bootMedia
    $left = @(Get-ChildItem -LiteralPath $bootMedia -Recurse -File | ForEach-Object { $_.FullName.Substring($bootMedia.Length + 1) }) | Sort-Object
    Assert-Test ($bootTrim.Count -eq 6 -and (($left -join ',') -eq (@('Boot\en-gb\file.mui', 'Boot\Fonts\file.mui', 'Boot\Fonts\segoe_slboot.ttf', 'Boot\Fonts\wgl4_boot.ttf',
        'Boot\Resources\file.mui', 'EFI\Microsoft\Boot\Fonts\file.mui', 'EFI\Microsoft\Boot\Fonts\segmono_boot.ttf', 'en-us\file.mui', 'sources\file.mui') | Sort-Object) -join ',')) "Boot files trimmed wrongly: $($left -join ', ')"
    # Boot menu: bcdedit /enum all output as WinPE media gives it (translated headings are ignored).
    $bcdStock = @(
        'Gestionnaire de demarrage Windows', '--------------------------------',
        'identifier              {bootmgr}', 'description             Windows Boot Manager', 'locale                  en-US',
        'inherit                 {globalsettings}', 'default                 {default}', 'displayorder            {default}',
        'toolsdisplayorder       {memdiag}', 'timeout                 30', '',
        'Windows Boot Loader', '-------------------',
        'identifier              {default}', 'device                  ramdisk=[boot]\sources\boot.wim,{7619dcc8-fafe-11d9-b411-000476eba25f}',
        'path                    \windows\system32\boot\winload.efi', 'description             Windows Setup', 'osdevice                ramdisk=[boot]\sources\boot.wim,{7619dcc8-fafe-11d9-b411-000476eba25f}',
        'systemroot              \windows', 'detecthal               Yes', 'winpe                   Yes', '',
        'Windows Memory Tester', '---------------------',
        'identifier              {memdiag}', 'description             Windows Memory Diagnostic', '')
    $bcdEntries = @(ConvertFrom-BcdEnum -Lines $bcdStock)
    Assert-Test ($bcdEntries.Count -eq 3 -and $bcdEntries[0]['timeout'] -contains '30' -and $bcdEntries[1]['description'] -contains 'Windows Setup') 'bcdedit output was not parsed into its entries.'
    $multi = @(ConvertFrom-BcdEnum -Lines @('Windows Boot Manager', '---', 'identifier              {bootmgr}', 'displayorder            {default}', '                        {11111111-2222-3333-4444-555555555555}'))
    Assert-Test (@($multi[0]['displayorder']).Count -eq 2) 'A displayorder list on several lines was not read whole.'
    Assert-Rejected { Assert-CleanBootMenu -Entries $bcdEntries -Store 'stock' } 'The stock WinPE boot store passed as the GeckoFE boot menu.'
    # The same store after Set-CleanBootMenu, built from its parts so that each fault changes one entry.
    $bcdManager = @('identifier              {bootmgr}', 'description             Windows Boot Manager', 'locale                  en-US',
        'inherit                 {globalsettings}', 'default                 {default}', 'displayorder            {default}',
        'displaybootmenu         Yes', 'advancedoptions         No', 'optionsedit             No')
    $bcdLoader = @('identifier              {default}', 'device                  ramdisk=[boot]\sources\boot.wim,{7619dcc8-fafe-11d9-b411-000476eba25f}',
        'path                    \windows\system32\boot\winload.efi', "description             $script:BootMenuEntry",
        'systemroot              \windows', 'detecthal               Yes', 'winpe                   Yes', 'bootmenupolicy          Legacy',
        'advancedoptions         No', 'optionsedit             No')
    $bcdGlobal = @('identifier              {globalsettings}', 'locale                  en-US', 'advancedoptions         No', 'optionsedit             No')
    $bcdMenu = { param([string[]]$Manager = $bcdManager, [string[]]$Loader = $bcdLoader, [string[]]$Global = $bcdGlobal)
        @(@('Windows Boot Manager', '--------------------') + $Manager + '' + @('Windows Boot Loader', '-------------------') + $Loader + '' +
            @('Global Settings', '---------------') + $Global + '' + @('Windows Memory Tester', '---------------------', 'identifier              {memdiag}', ''))
    }
    $without = { param([string[]]$Lines, [string]$Element) @($Lines | Where-Object { $_ -notlike "$Element *" }) }
    Assert-CleanBootMenu -Entries @(ConvertFrom-BcdEnum -Lines (& $bcdMenu)) -Store 'good'
    Assert-CleanBootMenu -Entries @(ConvertFrom-BcdEnum -Lines (& $bcdMenu -Global @())) -Store 'good, no global settings entry'
    foreach ($fault in @(
        @{ Name = 'a timeout'; Lines = & $bcdMenu -Manager ($bcdManager + 'timeout                 30') },
        @{ Name = 'a tools entry'; Lines = & $bcdMenu -Manager ($bcdManager + 'toolsdisplayorder       {memdiag}') },
        @{ Name = 'a second entry'; Lines = & $bcdMenu -Manager @($bcdManager | ForEach-Object { $_; if ($_ -like 'displayorder *') { '                        {11111111-2222-3333-4444-555555555555}' } }) },
        @{ Name = 'no menu'; Lines = & $bcdMenu -Manager (& $without $bcdManager 'displaybootmenu') },
        @{ Name = 'no menu policy'; Lines = & $bcdMenu -Loader (& $without $bcdLoader 'bootmenupolicy') },
        @{ Name = 'the blue graphical menu'; Lines = & $bcdMenu -Loader ($bcdLoader -replace '^bootmenupolicy\s+Legacy$', 'bootmenupolicy          Standard') },
        @{ Name = 'F8 in the boot manager'; Lines = & $bcdMenu -Manager (& $without $bcdManager 'advancedoptions') },
        @{ Name = 'F10 in the boot manager'; Lines = & $bcdMenu -Manager (& $without $bcdManager 'optionsedit') },
        @{ Name = 'F8 in the global settings'; Lines = & $bcdMenu -Global ($bcdGlobal -replace '^advancedoptions\s+No$', 'advancedoptions         Yes') },
        @{ Name = 'F8 in the boot entry'; Lines = & $bcdMenu -Loader (& $without $bcdLoader 'advancedoptions') },
        @{ Name = 'the stock name'; Lines = & $bcdMenu -Loader ($bcdLoader -replace [regex]::Escape($script:BootMenuEntry), 'Windows Setup') })) {
        $lines = @($fault.Lines)
        Assert-Rejected { Assert-CleanBootMenu -Entries @(ConvertFrom-BcdEnum -Lines $lines) -Store $fault.Name } "A boot menu with $($fault.Name) passed."
    }
    $noStore = Join-Path $temporary 'no-boot-store'
    New-Item -ItemType Directory -Path $noStore | Out-Null
    Assert-Rejected { Set-CleanBootMenu -Media $noStore } 'Media without a boot store passed.'
    # WinPE's Segoe UI files and the unneeded fonts go; needed fonts (Tahoma) and Open Sans stay.
    $trim = Remove-UnneededFonts -Mount $fontMount
    Assert-Test ($trim.Count -eq 4 -and -not (Test-Path -LiteralPath (Join-Path $fontMount 'Windows\Fonts\segoeuib.ttf')) -and (Test-Path -LiteralPath (Join-Path $fontMount 'Windows\Fonts\tahoma.ttf')) -and
        (Test-Path -LiteralPath (Join-Path $fontMount 'Windows\Fonts\OpenSans-Regular.ttf')) -and -not (Test-Path -LiteralPath (Join-Path $fontMount 'Windows\Fonts\seguiemj.ttf'))) 'Unneeded fonts were not removed exactly.'
    # Fonts and their licence from a downloaded GeckoFE Builder are staged unmarked too.
    $markedFonts = Join-Path $temporary 'marked-fonts'
    Copy-Item -LiteralPath (Join-Path $components 'fonts') -Destination (Join-Path $markedFonts 'fonts') -Recurse
    foreach ($file in Get-ChildItem -LiteralPath $markedFonts -Recurse -File) { Set-DownloadMark $file.FullName }
    $markedFontMount = Join-Path $temporary 'marked-font-mount'
    Install-ImageFonts -Components $markedFonts -Mount $markedFontMount | Out-Null
    Assert-Test (-not @(Get-ChildItem -LiteralPath $markedFontMount -Recurse -File | Where-Object { Test-DownloadMark $_.FullName }).Count) 'Staged fonts or their licence kept the download mark.'
    # The real TPM module, marked as downloaded: .NET Framework refuses the marked DLL (as in WinPE, where
    # Get-Tpm failed), and the module check below must still load it once staged.
    $markedModules = Join-Path $temporary 'marked-modules'
    Copy-Item -LiteralPath (Join-Path $components 'powershell') -Destination $markedModules -Recurse
    foreach ($file in Get-ChildItem -LiteralPath $markedModules -Recurse -File) { Set-DownloadMark $file.FullName }
    $markedDll = (Join-Path $markedModules 'TrustedPlatformModule\Microsoft.Tpm.Commands.dll').Replace("'", "''")
    $refused = & (Join-Path $PSHOME 'powershell.exe') -NoProfile -NonInteractive -Command ("try { [Reflection.Assembly]::LoadFrom('" + $markedDll + "') | Out-Null; 'loaded' } catch { `$_.Exception.InnerException.HResult.ToString('X') }")
    Assert-Test ($refused -eq '80131515') "A marked TPM module was not refused by .NET Framework (got $refused); the staging check below would prove nothing."
    $nativeModules = Join-Path $temporary 'native-modules'
    Copy-VerifiedTree -Source $markedModules -Destination $nativeModules | Out-Null
    $moduleCheck = {
        param([string]$ModuleRoot)
        $ErrorActionPreference = 'Stop'
        if (-not [Environment]::Is64BitProcess) { throw 'TPM module validation requires x64 Windows PowerShell.' }
        Import-Module Microsoft.PowerShell.Management, Microsoft.PowerShell.Utility, Microsoft.PowerShell.Security -ErrorAction Stop
        $env:PSModulePath = $ModuleRoot
        $PSModuleAutoLoadingPreference = 'All'
        $expected = Join-Path $ModuleRoot 'TrustedPlatformModule\Microsoft.Tpm.Commands.dll'
        $command = Get-Command Get-Tpm -ErrorAction Stop
        if ($command.CommandType -ne 'Cmdlet' -or $command.ModuleName -ne 'TrustedPlatformModule' -or
            $command.DLL -ne $expected -or $command.ImplementingType.Assembly.Location -ne $expected) {
            throw 'Get-Tpm did not auto-load the staged native Microsoft assembly.'
        }
        $manifest = Import-PowerShellDataFile (Join-Path $ModuleRoot 'TrustedPlatformModule\TrustedPlatformModule.psd1')
        foreach ($name in $manifest.CmdletsToExport) {
            $export = Get-Command -Name $name -Module TrustedPlatformModule -ErrorAction Stop
            if ($export.DLL -ne $expected) { throw "TPM export did not load from staged assembly: $name" }
        }
        $signature = Get-AuthenticodeSignature -LiteralPath $expected
        if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notlike '*O=Microsoft Corporation*') {
            throw 'Staged TPM assembly does not have a valid Microsoft signature.'
        }
        Write-Host 'PASS: native Get-Tpm auto-loading, staged assembly origin, all original exports and Microsoft signature. No TPM command invoked.'
    }
    $escapedModules = $nativeModules.Replace("'", "''")
    & (Join-Path $PSHOME 'powershell.exe') -NoProfile -NonInteractive -Command ("& { " + $moduleCheck.ToString() + " } '" + $escapedModules + "'")
    Assert-Test ($LASTEXITCODE -eq 0) 'Staged native TPM module validation failed.'
    Assert-Test (-not (Test-Path -LiteralPath (Join-Path $mountFixture 'Tools\GeckoFE\ewfacquirestream.exe'))) 'Clean layout staged legacy acquisition.'

    $publishWorkspace = Join-Path $temporary 'completed-build'
    $publishRoot = Join-Path $temporary 'published'
    foreach ($path in @((Join-Path $publishWorkspace 'media\sources'), (Join-Path $publishWorkspace 'media\EFI\Boot'),
        (Join-Path $publishRoot 'media\sources'))) {
        New-Item -ItemType Directory -Path $path -Force | Out-Null
    }
    foreach ($pair in @(
        @('media\sources\boot.wim', 'fresh-wim'),
        @('media\EFI\Boot\bootx64.efi', 'fresh-efi'),
        @('media\GeckoFE-BootMedia.id', 'fresh-id'),
        @('GeckoFE_x64.iso', 'fresh-iso'),
        @('clean-inputs.json', 'fresh-inputs')
    )) { [IO.File]::WriteAllText((Join-Path $publishWorkspace $pair[0]), $pair[1]) }
    [IO.File]::WriteAllText((Join-Path $publishRoot 'media\sources\boot.wim'), 'old-wim')
    [IO.File]::WriteAllText((Join-Path $publishRoot 'media\stale-file.txt'), 'old-only')
    [IO.File]::WriteAllText((Join-Path $publishRoot 'GeckoFE_x64.iso'), 'old-iso')
    $publication = Publish-CleanMedia -Workspace $publishWorkspace -DestinationRoot $publishRoot
    Assert-Test ($publication.PreviousSaved -and $publication.Iso -eq (Join-Path $publishRoot 'GeckoFE_x64.iso') -and $publication.IsoSha256.Length -eq 64) 'Publication result is incomplete.'
    Assert-Test ([IO.File]::ReadAllText((Join-Path $publishRoot 'media\sources\boot.wim')) -eq 'fresh-wim') 'Fresh WIM was not published.'
    Assert-Test ([IO.File]::ReadAllText((Join-Path $publishRoot 'GeckoFE_x64.iso')) -eq 'fresh-iso') 'Fresh ISO was not published.'
    Assert-Test ([IO.File]::ReadAllText((Join-Path $publishRoot 'media\EFI\Boot\bootx64.efi')) -eq 'fresh-efi') 'Matching EFI tree was not published.'
    Assert-Test (-not (Test-Path -LiteralPath (Join-Path $publishRoot 'media\stale-file.txt'))) 'Stale media files survived publication.'
    $saved = @(Get-ChildItem -LiteralPath (Join-Path $publishRoot 'backups') -Directory)
    Assert-Test ($saved.Count -eq 1) 'Previous outputs backup was not created.'
    Assert-Test ([IO.File]::ReadAllText((Join-Path $saved[0].FullName 'media\sources\boot.wim')) -eq 'old-wim') 'Previous WIM was not preserved.'
    Assert-Test ([IO.File]::ReadAllText((Join-Path $saved[0].FullName 'GeckoFE_x64.iso')) -eq 'old-iso') 'Previous ISO was not preserved.'
    Assert-Rejected { Publish-CleanMedia -Workspace $publishWorkspace -DestinationRoot $publishWorkspace } 'Workspace publication onto itself was accepted.'
    $publishLock = [IO.File]::Open((Join-Path $publishRoot '.GeckoFE-publish.lock'), 'Open', 'ReadWrite', 'None')
    try {
        Assert-Rejected { Publish-CleanMedia -Workspace $publishWorkspace -DestinationRoot $publishRoot } 'Concurrent publication lock was ignored.'
    }
    finally { $publishLock.Dispose() }
    $script:publicationFailureInjected = $false
    function Move-Item {
        [CmdletBinding()]
        param([string]$LiteralPath, [string]$Destination)
        if (-not $script:publicationFailureInjected -and
            (Split-Path $LiteralPath -Leaf) -like '.GeckoFE-iso-*.iso' -and
            (Split-Path $Destination -Leaf) -eq 'GeckoFE_x64.iso') {
            $script:publicationFailureInjected = $true
            throw 'Synthetic ISO promotion failure.'
        }
        Microsoft.PowerShell.Management\Move-Item -LiteralPath $LiteralPath -Destination $Destination -ErrorAction Stop
    }
    try {
        [IO.File]::WriteAllText((Join-Path $publishWorkspace 'media\sources\boot.wim'), 'next-wim')
        [IO.File]::WriteAllText((Join-Path $publishWorkspace 'GeckoFE_x64.iso'), 'next-iso')
        Assert-Rejected { Publish-CleanMedia -Workspace $publishWorkspace -DestinationRoot $publishRoot } 'ISO promotion failure was ignored.'
    }
    finally { Remove-Item Function:\Move-Item }
    Assert-Test $script:publicationFailureInjected 'Promotion failure fixture was not exercised.'
    Assert-Test ([IO.File]::ReadAllText((Join-Path $publishRoot 'media\sources\boot.wim')) -eq 'fresh-wim') 'WIM was not rolled back after ISO promotion failure.'
    Assert-Test ([IO.File]::ReadAllText((Join-Path $publishRoot 'GeckoFE_x64.iso')) -eq 'fresh-iso') 'ISO was not rolled back after promotion failure.'
    Remove-Item -LiteralPath (Join-Path $publishWorkspace 'media\sources\boot.wim')
    Assert-Rejected { Publish-CleanMedia -Workspace $publishWorkspace -DestinationRoot $publishRoot } 'Incomplete build output was published.'
    Assert-Test ([IO.File]::ReadAllText((Join-Path $publishRoot 'GeckoFE_x64.iso')) -eq 'fresh-iso') 'Incomplete build changed the existing ISO.'
    [IO.File]::WriteAllText((Join-Path $publishWorkspace 'media\sources\boot.wim'), 'next-wim')
    $emptyPublishRoot = Join-Path $temporary 'first-publication'
    New-Item -ItemType Directory -Path $emptyPublishRoot | Out-Null
    Publish-CleanMedia -Workspace $publishWorkspace -DestinationRoot $emptyPublishRoot | Out-Null
    Assert-Test ([IO.File]::ReadAllText((Join-Path $emptyPublishRoot 'media\sources\boot.wim')) -eq 'next-wim') 'First-time WIM publication failed.'
    Assert-Test ([IO.File]::ReadAllText((Join-Path $emptyPublishRoot 'GeckoFE_x64.iso')) -eq 'next-iso') 'First-time ISO publication failed.'
    # GeckoFE Builder publishes into its own folder and keeps the backups in engine\.
    $engineBackups = Join-Path $emptyPublishRoot 'engine\backups'
    $besideMedia = @(Get-ChildItem -LiteralPath (Join-Path $emptyPublishRoot 'backups') -Force).Count
    $builderPublication = Publish-CleanMedia -Workspace $publishWorkspace -DestinationRoot $emptyPublishRoot -BackupRoot $engineBackups
    Assert-Test ($builderPublication.PreviousSaved -and $builderPublication.Backup.StartsWith($engineBackups + '\')) "Backups were not kept in the chosen folder: $($builderPublication.Backup)"
    Assert-Test ([IO.File]::ReadAllText((Join-Path $builderPublication.Backup 'media\sources\boot.wim')) -eq 'next-wim') 'Previous WIM was not preserved in the chosen backups folder.'
    Assert-Test (@(Get-ChildItem -LiteralPath (Join-Path $emptyPublishRoot 'backups') -Force).Count -eq $besideMedia) 'A backup was made beside the media although another folder was chosen.'
    Assert-Rejected { Publish-CleanMedia -Workspace $publishWorkspace -DestinationRoot $emptyPublishRoot -BackupRoot (Join-Path $publishWorkspace 'media\backups') } 'A backups folder inside the workspace media was accepted.'
    Write-Host 'PASS: full media/EFI/identity publication, prior output backups (beside the media or in a chosen folder), no stale merge, exclusive lock, incomplete-output rejection, first publication and previous-pair rollback after an injected ISO promotion failure.'

    $registryFixture = 'Software\GeckoFE-FolderBrowse-Test-' + [guid]::NewGuid().ToString('N')
    $softwareKey = $null
    $classKey = $null
    $serverKey = $null
    try {
        $softwareKey = [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey($registryFixture)
        Set-FolderBrowseRegistration -SoftwareKey $softwareKey
        Set-FolderBrowseRegistration -SoftwareKey $softwareKey
        $classKey = $softwareKey.OpenSubKey('Classes\CLSID')
        Assert-Test ($classKey.SubKeyCount -eq 1) 'Folder-browse fix registered unrelated shell classes.'
        $serverKey = $classKey.OpenSubKey('{AE054212-3535-4430-83ED-D501AA6680E6}\InProcServer32')
        Assert-Test ($null -ne $serverKey) 'Folder-browse tree class is missing.'
        Assert-Test ($serverKey.GetValue('', $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames) -eq '%SystemRoot%\system32\explorerframe.dll') 'Tree control path expanded to the build host.'
        Assert-Test ($serverKey.GetValueKind('') -eq [Microsoft.Win32.RegistryValueKind]::ExpandString) 'Tree control path is not expandable.'
        Assert-Test ($serverKey.GetValue('ThreadingModel') -eq 'Apartment') 'Tree control threading model differs.'
        Set-WinPETextAssociations -SoftwareKey $softwareKey
        Set-WinPETextAssociations -SoftwareKey $softwareKey
        foreach ($extension in @('.txt', '.log', '.json', '.xml', '.ini', '.csv', '.md')) {
            $textKey = $softwareKey.OpenSubKey("Classes\$extension")
            try { Assert-Test ($textKey.GetValue('') -eq 'GeckoFE.TextDocument') "Notepad association missing for $extension" }
            finally { $textKey.Dispose() }
        }
        $textKey = $softwareKey.OpenSubKey('Classes\GeckoFE.TextDocument\shell\open\command')
        try {
            Assert-Test ($textKey.GetValue('', $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames) -eq '"%SystemRoot%\System32\notepad.exe" "%1"') 'Notepad command must quote file paths without expanding the host root.'
            Assert-Test ($textKey.GetValueKind('') -eq [Microsoft.Win32.RegistryValueKind]::ExpandString) 'Notepad command is not expandable.'
        }
        finally { $textKey.Dispose() }
        $folderKey = $softwareKey.CreateSubKey('Classes\Folder\shell\open\command')
        try { $folderKey.SetValue('DelegateExecute', '{11dbb47c-a525-400b-9e80-a54615a090c0}') }
        finally { $folderKey.Dispose() }
        Set-FolderAssociations -SoftwareKey $softwareKey
        Set-FolderAssociations -SoftwareKey $softwareKey
        foreach ($class in @('Folder', 'Directory', 'Drive')) {
            $folderKey = $softwareKey.OpenSubKey("Classes\$class\shell\open\command")
            try {
                Assert-Test ($folderKey.GetValue('') -eq '"X:\Tools\GeckoFE\WinPEExplorer.exe" "%1"') "$class does not open in WinPEExplorer."
                Assert-Test ($null -eq $folderKey.GetValue('DelegateExecute')) "$class still delegates to the absent Explorer."
            }
            finally { $folderKey.Dispose() }
        }
    }
    finally {
        if ($null -ne $serverKey) { $serverKey.Dispose() }
        if ($null -ne $classKey) { $classKey.Dispose() }
        if ($null -ne $softwareKey) { $softwareKey.Dispose() }
        [Microsoft.Win32.Registry]::CurrentUser.DeleteSubKeyTree($registryFixture, $false)
    }

    $registryFixture = 'Software\GeckoFE-FtkViewer-Test-' + [guid]::NewGuid().ToString('N')
    $softwareKey = $null
    try {
        $softwareKey = [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey($registryFixture)
        foreach ($server in @(
            @{ ClassId = '{8856F961-340A-11D0-A96B-00C04FD705A2}'; File = 'ieframe.dll' },
            @{ ClassId = '{25336920-03F9-11CF-8FD0-00AA00686F13}'; File = 'mshtml.dll' }
        )) {
            [IO.File]::WriteAllText((Join-Path $mountFixture ('Windows\System32\' + $server.File)), 'fixture')
            $key = $softwareKey.CreateSubKey(('Classes\CLSID\' + $server.ClassId + '\InprocServer32'))
            try {
                $key.SetValue('', ('X:\Windows\System32\' + $server.File))
                $key.SetValue('ThreadingModel', 'Apartment')
            }
            finally { $key.Dispose() }
        }
        Assert-FtkViewerRuntime -Mount $mountFixture -SoftwareKey $softwareKey
        $serverPath = 'Classes\CLSID\{8856F961-340A-11D0-A96B-00C04FD705A2}\InprocServer32'
        $key = $softwareKey.OpenSubKey($serverPath, $true)
        try {
            $key.SetValue('', '%SystemRoot%\System32\ieframe.dll', [Microsoft.Win32.RegistryValueKind]::ExpandString)
            Assert-FtkViewerRuntime -Mount $mountFixture -SoftwareKey $softwareKey
            $key.SetValue('', '%SystemRoot%\System32\ieframe.dll', [Microsoft.Win32.RegistryValueKind]::String)
            Assert-Rejected { Assert-FtkViewerRuntime -Mount $mountFixture -SoftwareKey $softwareKey } 'Unexpandable runtime path accepted.'
            $key.SetValue('', 'C:\Windows\System32\ieframe.dll')
            Assert-Rejected { Assert-FtkViewerRuntime -Mount $mountFixture -SoftwareKey $softwareKey } 'Build-host COM path accepted.'
            Assert-Test ($key.GetValue('') -eq 'C:\Windows\System32\ieframe.dll') 'Runtime validation mutated the registry.'
            $key.SetValue('', 'X:\Windows\System32\ieframe.dll')
            $key.SetValue('ThreadingModel', 'Both')
            Assert-Rejected { Assert-FtkViewerRuntime -Mount $mountFixture -SoftwareKey $softwareKey } 'Incorrect browser threading model accepted.'
            $key.SetValue('ThreadingModel', 'Apartment')
        }
        finally { $key.Dispose() }
        Remove-Item -LiteralPath (Join-Path $mountFixture 'Windows\System32\mshtml.dll')
        Assert-Rejected { Assert-FtkViewerRuntime -Mount $mountFixture -SoftwareKey $softwareKey } 'Missing MSHTML runtime accepted.'
        [IO.File]::WriteAllText((Join-Path $mountFixture 'Windows\System32\mshtml.dll'), 'fixture')
        $softwareKey.DeleteSubKeyTree($serverPath)
        Assert-Rejected { Assert-FtkViewerRuntime -Mount $mountFixture -SoftwareKey $softwareKey } 'Missing browser COM registration accepted.'
    }
    finally {
        if ($null -ne $softwareKey) { $softwareKey.Dispose() }
        [Microsoft.Win32.Registry]::CurrentUser.DeleteSubKeyTree($registryFixture, $false)
    }

    foreach ($arguments in @(
        @{ SkipMedia = $true; CleanOutputPath = (Join-Path $temporary 'unused') },
        @{ CleanOutputPath = $fixture },
        @{ CleanOutputPath = 'relative-path' },
        @{ CleanOutputPath = 'C:\bad&path' }
    )) {
        Assert-Rejected { & (Join-Path $root 'Build-GeckoFE.ps1') @arguments } 'Unsafe or contradictory clean-build arguments were accepted.'
    }

    # GeckoFE Builder (engine\ with a prebuilt app-bundle\ and no sources) is recognised: it cannot build applications only.
    $builderFixture = Join-Path $temporary 'GeckoFE Builder\engine'
    New-Item -ItemType Directory -Path (Join-Path $builderFixture 'app-bundle'), (Join-Path $builderFixture 'components\build') -Force | Out-Null
    Copy-Item -LiteralPath (Join-Path $root 'Build-GeckoFE.ps1') -Destination $builderFixture
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'CleanImage.ps1') -Destination (Join-Path $builderFixture 'components\build')
    Set-Content -LiteralPath (Join-Path $builderFixture 'app-bundle\bundle.json') -Value '{"Schema":1}'
    $builderMessage = $null
    try { & (Join-Path $builderFixture 'Build-GeckoFE.ps1') -SkipMedia } catch { $builderMessage = $_.Exception.Message }
    Assert-Test ($builderMessage -like '*GeckoFE Builder*') "GeckoFE Builder was not recognised: $builderMessage"
    foreach ($file in @('README.md')) {
        Assert-Test (Test-Path -LiteralPath (Join-Path $PSScriptRoot "builder\$file") -PathType Leaf) "GeckoFE Builder template missing: $file"
    }

    $junction = Join-Path $temporary 'junction'
    & $env:ComSpec /d /c "mklink /J `"$junction`" `"$fixture`"" | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Could not create test junction.' }
    try {
        Assert-Rejected { Assert-OrdinaryPath $junction } 'Junction path was accepted.'
    }
    finally { [IO.Directory]::Delete($junction) }

    $componentFixture = Join-Path $temporary 'OCs'
    New-Item -ItemType Directory -Path (Join-Path $componentFixture 'en-us') -Force | Out-Null
    $script:packages = @()
    $script:added = @()
    foreach ($component in @('WMI', 'NetFx', 'Scripting', 'PowerShell', 'DismCmdlets', 'SecureStartup', 'StorageWMI', 'HTA')) {
        foreach ($language in @('', 'en-US')) {
            $name = "WinPE-$component.cab"
            if ($language) { $name = "en-us\WinPE-${component}_en-us.cab" }
            [IO.File]::WriteAllText((Join-Path $componentFixture $name), 'fixture')
        }
    }
    function Get-WindowsPackage { param($Path) $script:packages }
    function Invoke-Dism {
        param([string[]]$Arguments)
        $cab = ($Arguments | Where-Object { $_ -like '/PackagePath:*' }).Substring(13)
        $component = [IO.Path]::GetFileNameWithoutExtension($cab) -replace '_en-us$', ''
        $language = ''
        if ($cab -like '*_en-us.cab') { $language = 'en-US' }
        $script:added += "$component/$language"
        $script:packages += [pscustomobject]@{ PackageName = "$component-Package~31bf3856ad364e35~amd64~$language~10.0.26100.1"; PackageState = 'Installed' }
    }
    Assert-Test ((Install-WinPEComponents -Mount $mountFixture -ComponentDirectory $componentFixture) -eq 16) 'Expected sixteen required packages.'
    Assert-Test ($script:added.Count -eq 16) 'Expected eight base/language component pairs including HTA.'
    Assert-Test ($script:added[0] -eq 'WinPE-WMI/' -and $script:added[6] -eq 'WinPE-PowerShell/' -and $script:added[8] -eq 'WinPE-DismCmdlets/') 'Component dependency order differs.'
    Assert-Test ($script:added[14] -eq 'WinPE-HTA/' -and $script:added[15] -eq 'WinPE-HTA/en-US') 'HTA must be installed with its language package after Scripting.'
    $script:added = @()
    Install-WinPEComponents -Mount $mountFixture -ComponentDirectory $componentFixture | Out-Null
    Assert-Test ($script:added.Count -eq 0) 'Installed packages were unnecessarily reinjected.'
    $script:packages = @($script:packages | Where-Object { $_.PackageName -notlike 'WinPE-DismCmdlets-*' })
    Install-WinPEComponents -Mount $mountFixture -ComponentDirectory $componentFixture | Out-Null
    Assert-Test ($script:added.Count -eq 2) 'Existing PowerShell masked a missing component.'
    $script:packages = @($script:packages | Where-Object { $_.PackageName -notlike 'WinPE-HTA-*' })
    $script:added = @()
    Remove-Item -LiteralPath (Join-Path $componentFixture 'en-us\WinPE-HTA_en-us.cab')
    Assert-Rejected { Install-WinPEComponents -Mount $mountFixture -ComponentDirectory $componentFixture } 'Missing HTA language CAB silently accepted.'
    [IO.File]::WriteAllText((Join-Path $componentFixture 'en-us\WinPE-HTA_en-us.cab'), 'fixture')
    Install-WinPEComponents -Mount $mountFixture -ComponentDirectory $componentFixture | Out-Null
    Assert-Test ($script:added.Count -eq 2) 'Incomplete HTA installation was not repaired independently.'
    $script:added = @()
    $script:packages = @($script:packages | Where-Object { $_.PackageName -notlike 'WinPE-HTA-*' })
    Remove-Item -LiteralPath (Join-Path $componentFixture 'WinPE-HTA.cab')
    Assert-Rejected { Install-WinPEComponents -Mount $mountFixture -ComponentDirectory $componentFixture } 'Missing HTA base CAB silently accepted.'
    [IO.File]::WriteAllText((Join-Path $componentFixture 'WinPE-HTA.cab'), 'fixture')
    function Invoke-Dism { param([string[]]$Arguments) }
    Assert-Rejected { Install-WinPEComponents -Mount $mountFixture -ComponentDirectory $componentFixture } 'Uninstalled HTA package passed final verification.'
    $script:packages = @()
    Remove-Item -LiteralPath (Join-Path $componentFixture 'WinPE-WMI.cab')
    Assert-Rejected { Install-WinPEComponents -Mount $mountFixture -ComponentDirectory $componentFixture } 'Missing CAB silently accepted.'
    [IO.File]::WriteAllText((Join-Path $componentFixture 'WinPE-WMI.cab'), 'fixture')
    function Invoke-Dism { param([string[]]$Arguments) }
    Assert-Rejected { Install-WinPEComponents -Mount $mountFixture -ComponentDirectory $componentFixture } 'Uninstalled package passed final verification.'

    $driver = Join-Path $fixture 'drivers\one.inf'
    [IO.File]::WriteAllText($driver, 'driver fixture')
    $script:driverPath = $driver
    function Get-WindowsDriver { param($Path) [pscustomobject]@{ OriginalFileName = $script:driverPath; Driver = 'oem0.inf' } }
    Assert-CleanDrivers -Source (Join-Path $fixture 'drivers') -Mount $mountFixture | Out-Null
    Copy-Item -LiteralPath $driver -Destination (Join-Path $fixture 'drivers\duplicate.inf')
    Assert-CleanDrivers -Source (Join-Path $fixture 'drivers') -Mount $mountFixture | Out-Null
    $script:driverPath = Join-Path $temporary 'unexpected.inf'
    [IO.File]::WriteAllText($script:driverPath, 'unexpected')
    Assert-Rejected { Assert-CleanDrivers -Source (Join-Path $fixture 'drivers') -Mount $mountFixture } 'Unexpected driver accepted.'
    function Get-WindowsDriver { param($Path) }
    Assert-Rejected { Assert-CleanDrivers -Source (Join-Path $fixture 'drivers') -Mount $mountFixture } 'Missing installed driver accepted.'

    # Windows driver copies (no .cat): only storufs, only with its embedded Microsoft signature, added alone with /ForceUnsigned.
    $realStorufs = Get-ChildItem -LiteralPath (Join-Path $components 'drivers') -Directory -Filter 'storufs.inf_amd64_*' | Select-Object -First 1
    Assert-Test ($null -ne $realStorufs) 'The pinned storufs package is missing.'
    Assert-Test (@(Get-InboxDriverCopies -Source (Join-Path $components 'drivers')).Count -eq 1) 'The pinned drivers should hold exactly one Windows driver copy (storufs).'
    $inboxFixture = Join-Path $temporary 'inbox-drivers'
    New-Item -ItemType Directory -Force -Path (Join-Path $inboxFixture 'vendor') | Out-Null
    foreach ($name in 'vendor.inf', 'vendor.cat', 'vendor.sys') { [IO.File]::WriteAllText((Join-Path $inboxFixture "vendor\$name"), 'fixture') }
    Copy-Item -LiteralPath $realStorufs.FullName -Destination (Join-Path $inboxFixture 'storufs') -Recurse
    $script:dismCalls = New-Object System.Collections.Generic.List[string]
    function Invoke-Dism { param([string[]]$Arguments) $script:dismCalls.Add($Arguments -join ' ') }
    $stagingFixture = Join-Path $temporary 'inbox-staging'
    New-Item -ItemType Directory -Force -Path $stagingFixture | Out-Null
    Add-CleanDrivers -Source $inboxFixture -Mount $mountFixture -Staging $stagingFixture
    Assert-Test ($script:dismCalls.Count -eq 2) "Expected two DISM calls for a source with a Windows driver copy, got $($script:dismCalls.Count)."
    Assert-Test ($script:dismCalls[0] -like '*/Recurse' -and $script:dismCalls[0] -notlike '*ForceUnsigned*') 'The signed packages were not added with the normal check.'
    Assert-Test ($script:dismCalls[1] -like '*storufs.inf /ForceUnsigned') 'storufs was not added on its own with /ForceUnsigned.'
    Assert-Test (-not (Get-ChildItem -LiteralPath $stagingFixture)) 'The staging copy of the drivers was left behind.'
    $script:dismCalls.Clear()
    Add-CleanDrivers -Source (Join-Path $inboxFixture 'vendor') -Mount $mountFixture -Staging $stagingFixture
    Assert-Test ($script:dismCalls.Count -eq 1 -and $script:dismCalls[0] -notlike '*ForceUnsigned*') 'A source without Windows driver copies was not added in one normal call.'
    [IO.File]::WriteAllText((Join-Path $inboxFixture 'storufs\storufs.sys'), 'not signed')
    Assert-Rejected { Get-InboxDriverCopies -Source $inboxFixture } 'A Windows driver copy without a valid Microsoft signature was accepted.'
    # Signed only in this PC's catalogues (no embedded signature): Get-AuthenticodeSignature calls it
    # valid, but WinPE has no such catalogue, so it must be refused (2026-11-27). Found on the build PC.
    $catalogOnly = Get-ChildItem -LiteralPath (Join-Path $env:SystemRoot 'System32') -Filter '*.dll' -File | Select-Object -First 800 | Where-Object {
        $_.Length -lt 2MB -and (Get-AuthenticodeSignature -LiteralPath $_.FullName).Status -eq 'Valid' -and -not (Get-EmbeddedSigner -Path $_.FullName).Valid
    } | Select-Object -First 1
    if ($catalogOnly) {
        Copy-Item -LiteralPath $catalogOnly.FullName -Destination (Join-Path $inboxFixture 'storufs\storufs.sys') -Force
        Assert-Rejected { Get-InboxDriverCopies -Source $inboxFixture } "A Windows driver copy signed only in the build PC's catalogues ($($catalogOnly.Name)) was accepted."
    }
    Remove-Item -LiteralPath (Join-Path $inboxFixture 'storufs') -Recurse -Force
    Remove-Item -LiteralPath (Join-Path $inboxFixture 'vendor\vendor.cat')
    Assert-Rejected { Get-InboxDriverCopies -Source $inboxFixture } 'A driver without a catalogue that is not a known Windows copy was accepted.'
    function Invoke-Dism { param([string[]]$Arguments) }

    $conflicts = Join-Path $temporary 'driver-conflicts'
    foreach ($package in @(
        @('vmd-a', 'SCSIAdapter', '18.7.6'), @('vmd-b', 'SCSIAdapter', '19.5.1'), @('gpio-a', 'System', '1'), @('gpio-b', 'System', '2')
    )) {
        $id = if ($package[1] -eq 'SCSIAdapter') { 'PCI\VEN_8086&DEV_9A0B' } else { 'ACPI\INTC105F' }
        New-Item -ItemType Directory -Path (Join-Path $conflicts $package[0]) -Force | Out-Null
        [IO.File]::WriteAllText((Join-Path $conflicts "$($package[0])\driver.inf"),
            "[Version]`r`nClass=$($package[1])`r`nDriverVer=01/01/2026,$($package[2])`r`n[Models]`r`n%Device% = Install, $id`r`n")
    }
    Assert-Rejected { Assert-NoConflictingStorageDrivers -Source $conflicts } 'Two storage drivers claiming one controller were accepted.'
    Remove-Item -LiteralPath (Join-Path $conflicts 'vmd-a') -Recurse
    $shared = @(Assert-NoConflictingStorageDrivers -Source $conflicts)
    Assert-Test ($shared.Count -eq 1 -and $shared[0] -like 'ACPI\INTC105F*') 'A shared non-storage hardware ID was not reported.'
    $sharedReal = @(Assert-NoConflictingStorageDrivers -Source (Join-Path $components 'drivers'))
    Write-Host "Real driver set: no storage conflicts; $($sharedReal.Count) shared non-storage ID(s)."

    # A prebuilt app bundle is used only if it matches its bundle.json exactly, for the right processor.
    $prebuilt = Join-Path $temporary 'prebuilt-bundle'
    foreach ($relative in @('DiskTool.exe', 'App Icons\Shutdown.ico')) {
        New-Item -ItemType Directory -Path (Split-Path (Join-Path $prebuilt $relative) -Parent) -Force | Out-Null
        [IO.File]::WriteAllText((Join-Path $prebuilt $relative), $relative)
    }
    [IO.File]::WriteAllText((Join-Path $prebuilt 'BootMedia.id'), [guid]::NewGuid().ToString())
    Write-BundleManifest -Bundle $prebuilt -Version '1.0' -Architecture 'x64' -DotNet '10.0.13'
    $manifest = Assert-AppBundle -Bundle $prebuilt -Architecture 'x64'
    Assert-Test ($manifest.Version -eq '1.0' -and @($manifest.Files).Count -eq 2) 'A valid prebuilt bundle was not accepted, or BootMedia.id was listed.'
    Assert-Rejected { Assert-AppBundle -Bundle $prebuilt -Architecture 'arm64' } 'A bundle for the wrong processor was accepted.'
    [IO.File]::WriteAllText((Join-Path $prebuilt 'DiskTool.exe'), 'changed')
    Assert-Rejected { Assert-AppBundle -Bundle $prebuilt -Architecture 'x64' } 'A changed bundle file was accepted.'
    [IO.File]::WriteAllText((Join-Path $prebuilt 'DiskTool.exe'), 'DiskTool.exe')
    [IO.File]::WriteAllText((Join-Path $prebuilt 'extra.dll'), 'extra')
    Assert-Rejected { Assert-AppBundle -Bundle $prebuilt -Architecture 'x64' } 'An unlisted bundle file was accepted.'
    Remove-Item -LiteralPath (Join-Path $prebuilt 'extra.dll'), (Join-Path $prebuilt 'App Icons\Shutdown.ico')
    Assert-Rejected { Assert-AppBundle -Bundle $prebuilt -Architecture 'x64' } 'A bundle with a missing file was accepted.'
    Remove-Item -LiteralPath (Join-Path $prebuilt 'bundle.json')
    Assert-Rejected { Assert-AppBundle -Bundle $prebuilt -Architecture 'x64' } 'A bundle without bundle.json was accepted.'

    # Every file one program starts or reads must be in the bundle.
    $linked = Join-Path $temporary 'linked-bundle'
    foreach ($relative in @($script:BundleTargets) + 'App Icons\Help.ico') {
        New-Item -ItemType Directory -Path (Split-Path (Join-Path $linked $relative) -Parent) -Force | Out-Null
        [IO.File]::WriteAllText((Join-Path $linked $relative), $relative)
    }
    Assert-BundleTargets -Bundle $linked -Icons @('Help.ico')
    Remove-Item -LiteralPath (Join-Path $linked 'GeckoFE.Help.exe')
    Assert-Rejected { Assert-BundleTargets -Bundle $linked } 'A bundle without GeckoFE.Help.exe passed the link check.'
    [IO.File]::WriteAllText((Join-Path $linked 'GeckoFE.Help.exe'), 'help')
    Assert-Rejected { Assert-BundleTargets -Bundle $linked -Icons @('Help.ico', 'DiskTool.ico') } 'A bundle without a required icon passed the link check.'

    # Unused runtime files leave the bundle and its deps files; program assemblies never do.
    $trimmed = Join-Path $temporary 'trimmed-bundle'
    New-Item -ItemType Directory -Path $trimmed -Force | Out-Null
    foreach ($name in 'msquic.dll', 'mscordbi.dll', 'coreclr.dll', 'msquicky.dll') { [IO.File]::WriteAllText((Join-Path $trimmed $name), $name) }
    $deps = '{"targets":{".NETCoreApp,Version=v10.0/win-x64":{"DiskTool/1.0":{"runtime":{"msquicky.dll":{}}},' +
        '"runtimepack.Microsoft.NETCore.App.Runtime.win-x64/10.0.15":{"runtime":{"System.Net.Quic.dll":{}},"native":{"msquic.dll":{},"mscordbi.dll":{},"coreclr.dll":{}}}}}}'
    [IO.File]::WriteAllText((Join-Path $trimmed 'DiskTool.deps.json'), $deps)
    $result = Remove-BundleRuntimeFiles -Bundle $trimmed -Names @('msquic*.dll', 'mscordbi.dll')
    $after = Get-Content -LiteralPath (Join-Path $trimmed 'DiskTool.deps.json') -Raw | ConvertFrom-Json
    $native = $after.targets.'.NETCoreApp,Version=v10.0/win-x64'.'runtimepack.Microsoft.NETCore.App.Runtime.win-x64/10.0.15'.native
    Assert-Test ($result.Count -eq 2 -and -not (Test-Path (Join-Path $trimmed 'msquic.dll')) -and -not (Test-Path (Join-Path $trimmed 'mscordbi.dll')) -and
        @($native.PSObject.Properties.Name) -join ',' -eq 'coreclr.dll') 'Unused runtime files were not removed from the bundle and its deps file.'
    Assert-Test ((Test-Path (Join-Path $trimmed 'msquicky.dll')) -and (Test-Path (Join-Path $trimmed 'coreclr.dll'))) 'A program assembly or a used runtime file was removed.'

    # The size report measures each part of the image and what is left of Windows.
    $sized = Join-Path $temporary 'sized-image'
    foreach ($file in @(@('Tools\GeckoFE\a.dll', 3MB), @('Windows\Fonts\f.ttf', 1MB), @('Windows\System32\x.dll', 2MB))) {
        New-Item -ItemType Directory -Path (Split-Path (Join-Path $sized $file[0]) -Parent) -Force | Out-Null
        [IO.File]::WriteAllBytes((Join-Path $sized $file[0]), [byte[]]::new($file[1]))
    }
    $report = @(Get-ImageSizeReport -Mount $sized)
    Assert-Test (($report -contains 'Tools\GeckoFE: 3.0 MB') -and ($report -contains 'Fonts: 1.0 MB') -and ($report -contains 'Tools\FTKImager: 0.0 MB') -and
        ($report[-1] -eq 'Rest of Windows: 2.0 MB')) "The image size report is wrong: $($report -join '; ')"

    # Additions: drivers must be complete x64 packages; an FTK replacement must hold FTK Imager.exe.
    Assert-Test ($null -eq (Get-Additions).Folder) 'No extras folder should mean no additions.'
    $extrasFixture = Join-Path $temporary 'extras'
    $extrasPackage = Join-Path $extrasFixture 'drivers\vendor-raid'
    New-Item -ItemType Directory -Path $extrasPackage -Force | Out-Null
    $extrasInf = "[Version]`r`nClass=SCSIAdapter`r`nCatalogFile=raid.cat`r`nDriverVer=02/02/2026,2.0`r`n[Manufacturer]`r`n%V%=Models,NTamd64`r`n[Models.NTamd64]`r`n%Device% = Install, PCI\VEN_1234&DEV_5678`r`n"
    [IO.File]::WriteAllText((Join-Path $extrasPackage 'raid.inf'), $extrasInf)
    Assert-Rejected { Get-Additions -AdditionsFolder $extrasFixture } 'A extra driver without its catalogue was accepted.'
    [IO.File]::WriteAllText((Join-Path $extrasPackage 'raid.cat'), 'catalogue')
    $additionsInputs = Get-Additions -AdditionsFolder $extrasFixture
    Assert-Test ($additionsInputs.DriverPackages.Count -eq 1 -and $additionsInputs.DriverPackages[0].Class -eq 'SCSIAdapter' -and $additionsInputs.DriverPackages[0].DriverVer -like '*2.0') 'The extra driver package was not recorded.'
    [IO.File]::WriteAllText((Join-Path $extrasPackage 'raid.inf'), $extrasInf.Replace('NTamd64', 'NTarm64'))
    Assert-Rejected { Get-Additions -AdditionsFolder $extrasFixture } 'A extra driver without an x64 section was accepted.'
    # CatalogFile.NT names the catalogue for every NT platform, x64 included.
    [IO.File]::WriteAllText((Join-Path $extrasPackage 'raid.inf'), $extrasInf.Replace('CatalogFile=', 'CatalogFile.NT='))
    Assert-Test ((Get-Additions -AdditionsFolder $extrasFixture).DriverPackages.Count -eq 1) 'An x64 driver naming its catalogue as CatalogFile.NT was refused.'
    # A 32-bit driver is refused as not x64, even when its catalogue is present (rt640x86.inf, 2026-11-26).
    [IO.File]::WriteAllText((Join-Path $extrasPackage 'raid.inf'), $extrasInf.Replace('CatalogFile=', 'CatalogFile.NT=').Replace('NTamd64', 'NTx86'))
    $refusal = $null
    try { Get-Additions -AdditionsFolder $extrasFixture | Out-Null } catch { $refusal = $_.Exception.Message }
    Assert-Test ($refusal -like '*not for x64*') "A 32-bit extra driver was not refused as 32-bit: $refusal"
    [IO.File]::WriteAllText((Join-Path $extrasPackage 'raid.inf'), $extrasInf.Replace('PCI\VEN_1234&DEV_5678', 'PCI\VEN_8086&DEV_9A0B'))
    Assert-Rejected { Assert-NoConflictingStorageDrivers -Source @($conflicts, (Join-Path $extrasFixture 'drivers')) } 'An extra storage driver conflicting with a standard one was accepted.'
    New-Item -ItemType Directory -Path (Join-Path $extrasFixture 'FTK Imager') -Force | Out-Null
    Assert-Rejected { Get-Additions -AdditionsFolder $extrasFixture } 'A replacement FTK Imager folder without FTK Imager.exe was accepted.'
    # The replacement must be a 64-bit program: GeckoFE is 64-bit WinPE, with no WOW64
    # (FTK Imager 3.3.0.5, 32-bit, failed to start on 2026-11-25).
    $fakeProgram = {
        param([int]$Machine, [string]$Marker)
        $program = New-Object byte[] (0x80 + $Marker.Length)
        $program[0] = 0x4D; $program[1] = 0x5A
        [BitConverter]::GetBytes([int]0x40).CopyTo($program, 0x3C)
        [byte[]](0x50, 0x45, 0, 0) | ForEach-Object -Begin { $i = 0x40 } -Process { $program[$i++] = $_ }
        [BitConverter]::GetBytes([uint16]$Machine).CopyTo($program, 0x44)
        [Text.Encoding]::ASCII.GetBytes($Marker).CopyTo($program, 0x80)
        , $program
    }
    $ftkExe = Join-Path $extrasFixture 'FTK Imager\FTK Imager.exe'
    [IO.File]::WriteAllText($ftkExe, 'replacement ftk')
    Assert-Rejected { Get-Additions -AdditionsFolder $extrasFixture } 'A replacement FTK Imager.exe that is not a program was accepted.'
    [IO.File]::WriteAllBytes($ftkExe, (& $fakeProgram 0x014C 'x86 ftk'))
    Assert-Rejected { Get-Additions -AdditionsFolder $extrasFixture } 'A 32-bit replacement FTK Imager was accepted.'
    $replacementFtk = & $fakeProgram 0x8664 'replacement ftk'
    [IO.File]::WriteAllBytes($ftkExe, $replacementFtk)
    $additionsInputs = Get-Additions -AdditionsFolder $extrasFixture
    Assert-Test ($null -ne $additionsInputs.FtkImager) 'The replacement FTK Imager was not recorded.'
    $extrasMount = Join-Path $temporary 'extras-mount'
    New-Item -ItemType Directory -Path (Join-Path $extrasMount 'Windows\System32') -Force | Out-Null
    Install-CleanLayout -Components $fixture -Mount $extrasMount -AppBundle $bundleFixture -FtkImager $additionsInputs.FtkImager.Folder | Out-Null
    Assert-Test ([Convert]::ToBase64String([IO.File]::ReadAllBytes((Join-Path $extrasMount 'Tools\FTKImager\FTK Imager\FTK Imager.exe'))) -eq [Convert]::ToBase64String($replacementFtk)) 'The replacement FTK Imager did not replace the bundled one.'
    Assert-Test (-not (Test-Path -LiteralPath (Join-Path $extrasMount 'Tools\FTKImager\FTK Imager\fixture.dat'))) 'The bundled FTK Imager was mixed into the replacement.'
    Assert-Test ([IO.File]::ReadAllText((Join-Path $extrasMount 'Tools\FTKImager\FTK Imager\msvfw32.dll')) -eq 'support dll') 'The FTK Imager support DLL was not added to the replacement FTK Imager.'
    # A replacement FTK Imager that has its own copy of a support DLL keeps its own.
    [IO.File]::WriteAllText((Join-Path $extrasFixture 'FTK Imager\msvfw32.dll'), 'replacement own dll')
    $ownMount = Join-Path $temporary 'extras-own-mount'
    New-Item -ItemType Directory -Path (Join-Path $ownMount 'Windows\System32') -Force | Out-Null
    Install-CleanLayout -Components $fixture -Mount $ownMount -AppBundle $bundleFixture -FtkImager $additionsInputs.FtkImager.Folder | Out-Null
    Assert-Test ([IO.File]::ReadAllText((Join-Path $ownMount 'Tools\FTKImager\FTK Imager\msvfw32.dll')) -eq 'replacement own dll') 'A support DLL replaced the replacement FTK Imager''s own copy.'
    Assert-Test (-not (Test-Path -LiteralPath (Join-Path $extrasMount 'Tools\FTKImager\FTK Imager Bitlocker'))) 'FTK Imager Bitlocker is no longer part of the image, but was installed.'

    # WinPE may not decode PNG icon frames below 256 px: a Help.ico made only of them was the likely reason Help did not start.
    foreach ($iconFile in Get-ChildItem -LiteralPath (Join-Path $components 'icons') -Filter '*.ico') {
        $iconBytes = [IO.File]::ReadAllBytes($iconFile.FullName)
        for ($frame = 0; $frame -lt [BitConverter]::ToUInt16($iconBytes, 4); $frame++) {
            $entry = 6 + 16 * $frame
            $start = [BitConverter]::ToUInt32($iconBytes, $entry + 12)
            Assert-Test ($iconBytes[$entry] -eq 0 -or $iconBytes[$start] -ne 0x89) "$($iconFile.Name) has a PNG frame below 256 pixels, which WinPE may not load."
        }
    }

    # BitQuery's TPM line, run against simulated TPMs: the script's own command and the real vendor list.
    $bitQueryText = Get-Content -LiteralPath (Join-Path $components 'bitquery\BitQuery.bat') -Raw
    Assert-Test ($bitQueryText -match '(?m)powershell\.exe -NoProfile -Command "(\$ErrorActionPreference = .+root\\cimv2\\security.+)"''\) do if not defined TPM_SUMMARY') 'BitQuery''s TPM command was not found.'
    $tpmCommand = $Matches[1]
    $savedTools = $env:TOOLS
    function Get-SimulatedTpmLine {
        param([uint32]$Id, [string]$Folder, [bool]$NoTpm = $false)
        $env:TOOLS = $Folder.TrimEnd('\') + '\'
        $tpm = if ($NoTpm) { '' } else { "[pscustomobject]@{ ManufacturerId = [uint32]$Id; ManufacturerIdTxt = ''; ManufacturerVersion = '6.4.1.400'; SpecVersion = '2.0, 0, 1.59' }" }
        & ([scriptblock]::Create("function Get-CimInstance { $tpm }; $tpmCommand"))
    }
    try {
        $vendorFolder = Join-Path $components 'bitquery'
        Assert-Test ((Get-SimulatedTpmLine -Id 1297303124 -Folder $vendorFolder) -eq 'Firmware 2.0 (MSFT 6.4.1.400)') 'BitQuery did not report a Microsoft TPM as firmware.'
        Assert-Test ((Get-SimulatedTpmLine -Id 0x49465800 -Folder $vendorFolder) -eq 'Discrete 2.0 (IFX 6.4.1.400)') 'BitQuery did not report an Infineon TPM as discrete.'
        Assert-Test ((Get-SimulatedTpmLine -Id 0x41424344 -Folder $vendorFolder) -eq 'Unknown type 2.0 (ABCD 6.4.1.400)') 'BitQuery guessed the type of an unlisted vendor.'
        Assert-Test ((Get-SimulatedTpmLine -Id 0 -Folder $vendorFolder -NoTpm $true) -eq 'Not present') 'BitQuery did not report a missing TPM.'
        Assert-Test ((Get-SimulatedTpmLine -Id 1297303124 -Folder $temporary) -eq 'Unknown type 2.0 (MSFT 6.4.1.400)') 'BitQuery guessed the type without the vendor list.'
    }
    finally {
        $env:TOOLS = $savedTools
    }

    # BitQuery's TPM details: Get-Tpm when it runs, Win32_Tpm when it cannot. Run in a child process, as
    # BitQuery runs it, against simulated commands, because the command ends with exit 1 when both fail.
    Assert-Test ($bitQueryText -match '(?m)powershell\.exe" -NoProfile -Command "(try \{ \(Get-Tpm .+)"\r?$') 'BitQuery''s Get-Tpm command was not found.'
    $tpmDetailsCommand = $Matches[1]
    function Invoke-SimulatedTpmDetails {
        param([string]$Simulation)
        # BitQuery's failure messages go to stderr; Windows PowerShell would make them terminating errors here.
        $ErrorActionPreference = 'Continue'
        $script = Join-Path $temporary 'bitquery-tpm-details.ps1'
        Set-Content -LiteralPath $script -Value ($Simulation + '; ' + $tpmDetailsCommand) -Encoding UTF8
        $output = & (Join-Path $PSHOME 'powershell.exe') -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $script 2>&1 | ForEach-Object { "$_" }
        [pscustomobject]@{ Text = ($output -join "`n"); ExitCode = $LASTEXITCODE }
    }
    $noGetTpm = "function Get-Tpm { throw 'module could not be loaded' }"
    $simulatedTpm = "function Get-CimInstance { [pscustomobject]@{ ManufacturerId = [uint32]1297303124; ManufacturerIdTxt = 'MSFT'; ManufacturerVersion = '6.4.1.400'; SpecVersion = '2.0, 0, 1.59'; IsEnabled_InitialValue = `$true; IsActivated_InitialValue = `$true; IsOwned_InitialValue = `$false } }"
    $answers = "function Invoke-CimMethod { param(`$InputObject, `$MethodName, `$ErrorAction) `$r = [pscustomobject]@{ ReturnValue = [uint32]0 }; `$r | Add-Member -NotePropertyName `$MethodName -NotePropertyValue (`$MethodName -ne 'IsOwned'); `$r }"
    $result = Invoke-SimulatedTpmDetails "function Get-Tpm { [pscustomobject]@{ TpmPresent = `$true; TpmReady = `$true } }; function Get-CimInstance { throw 'WMI was queried' }"
    Assert-Test ($result.ExitCode -eq 0 -and $result.Text -match 'TpmReady\s+: True' -and $result.Text -notmatch 'WMI') 'BitQuery did not show Get-Tpm''s details when Get-Tpm runs.'
    $result = Invoke-SimulatedTpmDetails "$noGetTpm; $simulatedTpm; $answers"
    Assert-Test ($result.ExitCode -eq 0 -and $result.Text -match 'come from WMI' -and $result.Text -match 'module could not be loaded' -and
        $result.Text -match 'TpmPresent\s+: True' -and $result.Text -match 'TpmReady\s+: True' -and $result.Text -match 'TpmOwned\s+: False' -and
        $result.Text -match 'ManufacturerIdTxt\s+: MSFT' -and $result.Text -match 'SpecVersion\s+: 2\.0, 0, 1\.59') 'BitQuery did not fall back to Win32_Tpm when Get-Tpm failed.'
    $result = Invoke-SimulatedTpmDetails "$noGetTpm; $simulatedTpm; function Invoke-CimMethod { throw 'method failed' }"
    Assert-Test ($result.ExitCode -eq 0 -and $result.Text -match 'TpmReady\s+:\s*(\n|$)' -and $result.Text -match 'TpmEnabled\s+: True' -and $result.Text -match 'TpmOwned\s+: False') 'BitQuery''s WMI fallback did not use the initial values when the TPM queries failed.'
    $result = Invoke-SimulatedTpmDetails "$noGetTpm; function Get-CimInstance { }"
    Assert-Test ($result.ExitCode -eq 0 -and $result.Text -match 'TpmPresent\s+: False') 'BitQuery''s WMI fallback did not report a missing TPM.'
    $result = Invoke-SimulatedTpmDetails "$noGetTpm; function Get-CimInstance { throw 'no WMI' }"
    Assert-Test ($result.ExitCode -eq 1 -and $result.Text -match 'Get-Tpm failed: module could not be loaded' -and $result.Text -match 'WMI fallback failed: no WMI') 'BitQuery did not report both TPM failures.'

    Assert-Rejected { Invoke-CheckedReg -Arguments @('query', ('HKCU\GeckoFE_Missing_Test_' + [guid]::NewGuid().ToString('N'))) } 'Native registry failure was ignored.'
    Write-Host 'PASS: syntax, startup order, no WinXShell references, real pinned inputs, input tamper/add/remove/duplicates, application bundle and Explorer runtime layout/hashes, native TPM module staging/auto-loading/exports/signature, folder-browse COM registration, text and folder associations, FTK viewer runtime guards, publication and rollback, build argument guards, junction rejection, component ordering/idempotence/missing/failure checks including HTA, driver hash coverage, storage-driver conflict detection (including extra drivers), prebuilt bundle verification, extra driver and FTK Imager checks (a replacement must be 64-bit), GeckoFE Builder detection, cancel requests, unneeded-font, FTK translation and boot-file removal, boot menu parsing and checks (timeout, tools, extra entry, menu off, no policy, blue menu, F8 and F10 in the boot manager, global settings and boot entry, wrong name, missing store), bundle link check, unused .NET runtime file removal, image size report, load-trace hook kept out of standard images and GeckoFE Builder, FTK translations optional in GeckoFE Builder, and registry error propagation.'
    Write-Host 'No real DISM servicing or offline registry mutation was performed by these fixture tests.'
}
finally {
    # Only this test run's uniquely created fixture tree, never a media workspace.
    Remove-Item -LiteralPath $temporary -Recurse -Force
}
exit 0
