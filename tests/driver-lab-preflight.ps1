# Read-only Driver Store preflight. Run from the repository after build.ps1.
[CmdletBinding()]param([string]$ApplicationPath = (Join-Path (Split-Path $PSScriptRoot) 'build\WindowsSetupManager.exe'))
$ErrorActionPreference = 'Stop'

$null = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $ApplicationPath))
$candidates = [Wsm.DriverNative]::List()
Write-Output ("Compatible signed staged alternatives: " + $candidates.Count)
if ($candidates.Count -eq 0) {
    Write-Output 'No eligible alternatives on this machine. Package-selection preflight not exercised.'
    return
}
foreach ($candidate in $candidates) {
$active = [Wsm.DriverNative]::GetActive($candidate.Instance)
if ($active.Hash -ne $candidate.CurrentHash -or $active.Inf -ne $candidate.CurrentInf -or $active.ProblemCode -ne 0) {
    throw 'Active device or package changed since enumeration.'
}
[Wsm.DriverNative]::Validate($candidate, $false)
function Assert-Rejected([bool]$reverse) {
    try { [Wsm.DriverNative]::Validate($candidate, $reverse) }
    catch {
        if ($_.Exception.GetBaseException() -is [InvalidOperationException]) { return }
        throw
    }
    throw 'Invalid driver selection passed verification.'
}
Assert-Rejected $true
$candidate.Hash = '0' * 64
Assert-Rejected $false
}
$candidates | Group-Object ClassGuid | ForEach-Object { Write-Output ("Class " + $_.Name + ": " + $_.Count) }
Write-Output 'PASS: all candidates matched live active INF and hash; premature rollback and substituted hash rejected.'
