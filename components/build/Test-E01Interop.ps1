#Requires -Version 5.1
<#
.SYNOPSIS
Checks that E01 images written by geckoimager open and verify in tools other than GeckoFE.

.DESCRIPTION
Makes E01 images from a synthetic source with the real geckoimager.exe (file-test mode: no disk is
touched) across every compression level, single-file and segmented output and 512/4096-byte
sectors, then checks each one:
  - libewf (pyewf, through components\Go\ewf\interop\ewfcheck.py): every byte read back,
    MD5/SHA-1/SHA-256 equal to the source and to the hashes stored in the image, and the case
    metadata (case and evidence number, examiner, notes, description) as entered;
  - The Sleuth Kit (img_stat), if -ImgStat is given: it recognises the image as EWF and reports
    the source size, the sector size and the source MD5 as the stored hash.
With -GoTests, also runs the Go ewf and imager tests with ewfcheck.py as their EWF_VERIFIER.

Needs: a Python 3 with pyewf (pip install libewf-python, or the wheel unpacked into a folder
given as -PyewfPath), and geckoimager.exe built (Build-GeckoFE.ps1 -SkipMedia).

.EXAMPLE
.\Test-E01Interop.ps1 -Python C:\Tools\python\python.exe -PyewfPath C:\Tools\pyewf -ImgStat C:\Tools\sleuthkit\bin\img_stat.exe -GoTests
#>
param(
    [Parameter(Mandatory = $true)][string]$Python,
    [string]$PyewfPath,
    [string]$ImgStat,
    [switch]$GoTests,
    [string]$GoExecutable = 'go.exe'
)

$ErrorActionPreference = 'Stop'
$components = Split-Path $PSScriptRoot -Parent
$geckoimager = Join-Path $components 'Go\imager\bin\x64\geckoimager.exe'
$checker = Join-Path $components 'Go\ewf\interop\ewfcheck.py'
if (-not (Test-Path -LiteralPath $geckoimager)) { throw "geckoimager.exe is not built: $geckoimager. Run Build-GeckoFE.ps1 -SkipMedia first." }
if ($PyewfPath) { $env:GECKOFE_PYEWF = [IO.Path]::GetFullPath($PyewfPath) }

$work = Join-Path ([IO.Path]::GetTempPath()) ('GeckoFE-E01-interop-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work | Out-Null
$failures = 0
try {
    # A source with random, zero and repeating regions, so stored and compressed chunks both occur.
    $random = [Random]::new(20261026)
    $source = Join-Path $work 'source.bin'
    $bytes = New-Object byte[] (12MB + 4096)
    $random.NextBytes($bytes)
    [Array]::Clear($bytes, 2MB, 1MB)
    for ($i = 5MB; $i -lt 6MB; $i++) { $bytes[$i] = [byte]($i % 7) }
    [IO.File]::WriteAllBytes($source, $bytes)
    $expected = @{}
    foreach ($algorithm in 'MD5', 'SHA1', 'SHA256') { $expected[$algorithm] = (Get-FileHash -LiteralPath $source -Algorithm $algorithm).Hash.ToLowerInvariant() }

    $variants = foreach ($compression in 'none', 'fast', 'balanced', 'best') {
        [pscustomobject]@{ Compression = $compression; Single = $false; Sector = 512 }
        [pscustomobject]@{ Compression = $compression; Single = $true; Sector = 512 }
    }
    $variants = @($variants) + [pscustomobject]@{ Compression = 'balanced'; Single = $false; Sector = 4096 }

    $rows = foreach ($variant in $variants) {
        $name = 'interop-{0}-{1}-{2}' -f $variant.Compression, $(if ($variant.Single) { 'single' } else { 'segmented' }), $variant.Sector
        $request = [ordered]@{
            protocol = 1; sourceMode = 'file-test'; sourcePath = $source
            source = [ordered]@{ number = 0; identity = ''; model = 'Synthetic source'; serial = 'SYN-001'; size = $bytes.Length; sectorSize = $variant.Sector }
            outputRoot = $work; imageName = $name; format = 'E01'; readPolicy = 'strict'
            compression = $variant.Compression; segmentSize = 4MB; singleFile = $variant.Single
            sessionId = 'interop-session'; caseNumber = 'CASE-2026-042'; evidenceNumber = 'ITEM-7'
            uniqueDescription = 'Interop test - not evidence'; examiner = 'Interop Examiner'; notes = 'Unicode: é Ω'
        }
        $start = [Diagnostics.ProcessStartInfo]::new($geckoimager, '--allow-file-source')
        $start.UseShellExecute = $false
        $start.RedirectStandardInput = $true
        $start.RedirectStandardOutput = $true
        $start.RedirectStandardError = $true
        $start.StandardOutputEncoding = [Text.Encoding]::UTF8
        $process = [Diagnostics.Process]::Start($start)
        $stdin = [IO.StreamWriter]::new($process.StandardInput.BaseStream, [Text.UTF8Encoding]::new($false))
        $stdin.WriteLine(($request | ConvertTo-Json -Compress -Depth 4))
        $stdin.Flush()
        $events = $process.StandardOutput.ReadToEnd()
        $stdin.Dispose()
        $process.WaitForExit()
        $result = ($events -split "`n" | Where-Object { $_ -match '"type":"result"' } | Select-Object -Last 1 | ConvertFrom-Json).result
        $row = [ordered]@{ Image = $name; Segments = 0; libewf = 'FAIL'; Metadata = '-'; SleuthKit = '-'; Detail = '' }
        if ($process.ExitCode -ne 0 -or -not $result -or -not $result.verified) {
            $row.Detail = "geckoimager exit $($process.ExitCode): $($result.error)"
        }
        else {
            $first = $result.files[0]
            $row.Segments = @($result.files).Count
            $output = & $Python -I $checker --json --expect-md5 $expected.MD5 --expect-sha1 $expected.SHA1 --expect-sha256 $expected.SHA256 $first 2>&1
            $check = $null
            try { $check = ($output | Out-String) | ConvertFrom-Json } catch { $row.Detail = ($output | Out-String).Trim() }
            if ($check) {
                $ok = $LASTEXITCODE -eq 0 -and $check.media_size -eq $bytes.Length -and $check.bytes_per_sector -eq $variant.Sector -and $check.segments -eq $row.Segments
                $row.libewf = $(if ($ok) { 'OK' } else { 'FAIL' })
                if (-not $ok) { $row.Detail = (@($check.problems) + "size $($check.media_size), sector $($check.bytes_per_sector), segments $($check.segments)") -join '; ' }
                $h = $check.headers
                $metadataOk = $h.case_number -eq $request.caseNumber -and $h.evidence_number -eq $request.evidenceNumber -and
                    $h.examiner_name -eq $request.examiner -and $h.notes -eq $request.notes -and $h.description -eq $request.uniqueDescription
                $row.Metadata = $(if ($metadataOk) { 'OK' } else { 'FAIL' })
                if (-not $metadataOk) { $row.Detail += " headers: $($h | ConvertTo-Json -Compress)" }
            }
            if ($ImgStat) {
                $stat = (& $ImgStat -i ewf $first 2>&1 | Out-String)
                $statOk = $LASTEXITCODE -eq 0 -and $stat -match '(?im)^Image Type:\s*ewf' -and $stat -match "(?im)^Size of data in bytes:\s*$($bytes.Length)\b" -and
                    $stat -match "(?im)^MD5 hash of data:\s*$($expected.MD5)\b" -and $stat -match "(?im)^Sector size:\s*$($variant.Sector)\b"
                $row.SleuthKit = $(if ($statOk) { 'OK' } else { 'FAIL' })
                if (-not $statOk) { $row.Detail += " img_stat: $($stat.Trim())" }
            }
        }
        if ($row.libewf -ne 'OK' -or $row.Metadata -ne 'OK' -or $row.SleuthKit -eq 'FAIL') { $script:failures++ }
        [pscustomobject]$row
    }
    $rows | Format-Table -AutoSize -Wrap | Out-String -Width 200 | Write-Host
    $version = & $Python -I -c "import os, sys; p = os.environ.get('GECKOFE_PYEWF'); p and sys.path.insert(0, p); import pyewf; print(pyewf.get_version())"
    Write-Host "libewf (pyewf) $version$(if ($ImgStat) { '; ' + ((& $ImgStat -V) -join ' ') })"

    if ($GoTests) {
        # ewfcheck.py as the Go tests' EWF_VERIFIER, through a .cmd shim (exec needs an executable).
        $shim = Join-Path $work 'ewfverify.cmd'
        Set-Content -LiteralPath $shim -Encoding ASCII -Value "@`"$Python`" -I `"$checker`" %*"
        $env:EWF_VERIFIER = $shim
        foreach ($module in 'ewf', 'imager') {
            Push-Location (Join-Path $components "Go\$module")
            try {
                $goOutput = & $GoExecutable test -count=1 ./... 2>&1 | Out-String
                if ($LASTEXITCODE -ne 0) { $failures++; Write-Host "Go $module tests with libewf verification FAILED:`n$goOutput" }
                else { Write-Host "Go $module tests passed with libewf verifying every image they write." }
            }
            finally { Pop-Location; Remove-Item Env:EWF_VERIFIER -ErrorAction SilentlyContinue }
        }
    }
}
finally {
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
}
if ($failures) { Write-Host "$failures check(s) failed." -ForegroundColor Red; exit 1 }
Write-Host 'PASS: every image opened, hashed and showed its case details correctly in the other tools.'
