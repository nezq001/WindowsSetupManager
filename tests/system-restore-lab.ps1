# Public creation acceptance on a disposable Windows 11 client only.
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') { throw 'Disposable hosted runner required' }
$os = Get-CimInstance -ClassName Win32_OperatingSystem
if ($os.ProductType -ne 1 -or [int]$os.BuildNumber -lt 22000) { throw 'Windows 11 client required' }
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$app = Join-Path $root 'build\WindowsSetupManager.exe'
$binary = Join-Path $root 'build\SystemRestoreLab.exe'
& $compiler /nologo /platform:x64 /langversion:5 /utf8output /codepage:65001 "/r:$app" "/out:$binary" (Join-Path $PSScriptRoot 'SystemRestoreLab.cs')
if ($LASTEXITCODE -ne 0) { throw 'System Restore lab compilation failed' }
if ($env:SystemDrive -notmatch '^[A-Z]:$') { throw 'Unexpected disposable system drive' }
# Enable only on the disposable hosted client. Winquora itself never enables protection.
Enable-ComputerRestore -Drive ($env:SystemDrive + '\')
# The documented Enable method starts monitoring asynchronously. Allow the
# disposable client's protection service to initialize before testing creation.
Start-Sleep -Seconds 20
$registryPath = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\SystemRestore'
$frequencyName = 'SystemRestorePointCreationFrequency'
function Read-Frequency {
    $key = Get-Item -LiteralPath $registryPath -ErrorAction SilentlyContinue
    if ($null -eq $key) { return 'Unavailable' }
    try {
        if ($frequencyName -notin $key.GetValueNames()) { return 'Absent' }
        return ($key.GetValueKind($frequencyName).ToString() + ':' + $key.GetValue($frequencyName,$null,[Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames))
    } finally { $key.Dispose() }
}
$frequencyBefore = Read-Frequency
$lines = @(& $binary)
$exitCode = $LASTEXITCODE
$lines | Write-Output
if ($exitCode -ne 0 -or 'PASS hosted restore point: verified public creation finalized' -cnotin $lines) {
    $nativePoints = @(Get-CimInstance -Namespace root/default -ClassName SystemRestore)
    Write-Output ('RESTORE LAB native CIM inventory after unconfirmed request: {0} points.' -f $nativePoints.Count)
    foreach ($point in @($nativePoints | Where-Object Description -like 'Winquora restore point *')) {
        Write-Output ('RESTORE LAB native synthetic point: sequence={0}; type={1}; event={2}; time={3}' -f $point.SequenceNumber,$point.RestorePointType,$point.EventType,$point.CreationTime)
    }
    Write-Output ('RESTORE LAB native creation frequency setting: {0}' -f $frequencyBefore)
    throw 'Public restore point creation acceptance failed'
}
if ((Read-Frequency) -cne $frequencyBefore) { throw 'System Restore creation frequency changed unexpectedly' }
Write-Output 'PASS: Windows creation frequency policy unchanged by the public operation.'
