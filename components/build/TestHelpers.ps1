<# Assertions shared by the fixture tests in this folder. Dot-source after CleanImage.ps1. #>

function Assert-Test {
    param([bool]$Condition, [string]$Message)
    if (-not $Condition) { throw $Message }
}

function Assert-Rejected {
    param([scriptblock]$Action, [string]$Message)
    $failed = $false
    try { & $Action | Out-Null } catch { $failed = $true; Write-Host "Expected rejection: $($_.Exception.Message)" }
    if (-not $failed) { throw $Message }
}
