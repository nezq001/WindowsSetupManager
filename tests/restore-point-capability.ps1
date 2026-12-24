# Isolated optional probe; never run on the developer or owner workstation.
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') { throw 'Disposable hosted runner required' }
$os = Get-CimInstance -ClassName Win32_OperatingSystem
if ($os.ProductType -ne 1 -or [int]$os.BuildNumber -lt 22000) { throw 'Windows 11 client required' }
$before = @(Get-CimInstance -Namespace root/default -ClassName SystemRestore)
$name = 'Winquora CI restore capability ' + [Guid]::NewGuid().ToString('N')
if ($before | Where-Object Description -ceq $name) { throw 'Unexpected fixture name collision' }
# Enable protection solely on this fresh disposable client to test the provider.
$drive = $env:SystemDrive + '\'
Enable-ComputerRestore -Drive $drive
Checkpoint-Computer -Description $name -RestorePointType MODIFY_SETTINGS
$after = @(Get-CimInstance -Namespace root/default -ClassName SystemRestore)
$found = @($after | Where-Object { $_.Description -ceq $name -and $_.SequenceNumber -notin $before.SequenceNumber })
if ($found.Count -ne 1) { throw 'The provider did not return exactly one new fixture restore point' }
Write-Output 'PASS: Windows native checkpoint returned one new exact restore point.'
