# Synthetic reports by default. Optional Windows readback requires a disposable hosted runner.
param([switch]$HostedObservation)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'driver-lab-evidence.ps1')

function Require-Rejection([scriptblock]$Check, [string]$Expected) {
    $message = $null
    try { & $Check }
    catch { $message = $_.Exception.Message }
    if ($message -notlike "*$Expected*") { throw "Expected rejection '$Expected'; observed '$message'." }
}

function New-Report([string]$Phase, [datetime]$Boot, [datetime]$Observed, $Devices) {
    [pscustomobject]@{
        Phase=$Phase; Machine='cf9a53e8-a2e1-400a-b293-24e7135ef76c'; OsInstalledUtc='fixture'
        InstallationHash='fixture installation'; OsBuild='26100'; ApplicationHash='fixture app'; BrokerHash='fixture broker'
        BootUtc=$Boot.ToString('o'); ObservedUtc=$Observed.ToString('o'); Devices=@($Devices); BackupId=$null
    }
}

$boot = [datetime]::new(2026,1,1,8,0,0,[DateTimeKind]::Utc)
$batch = [guid]::NewGuid()
$rows = @()
$sourceDevices = @()
$installedDevices = @()
$restoredDevices = @()
foreach ($index in 1,2) {
    $instance = "ROOT\WINQUORA_FIXTURE\$index"
    $identity = [pscustomobject]@{
        Inf="oem$index.inf"; Hash='1'*64; Section='Before'; Version='1.0'; Provider='Fixture'
        ClassGuid='4d36e96e-e325-11ce-bfc1-08002be10318'; ProblemCode=0
    }
    $target = $identity.PSObject.Copy()
    $target.Inf = "oem2$index.inf"
    $target.Version = '2.0'
    $target.Hash = '2'*64
    $restored = $identity.PSObject.Copy()
    $restored.Inf = "oem3$index.inf"
    $sourceDevices += [pscustomobject]@{Instance=$instance; Active=$identity; Target=$target}
    $installedDevices += [pscustomobject]@{Instance=$instance; Active=$target.PSObject.Copy(); TransactionId=$null}
    $restoredDevices += [pscustomobject]@{Instance=$instance; Active=$restored; TransactionId=$null}
    $rows += [pscustomobject]@{
        Instance=$instance; Id=[guid]::NewGuid(); BackupId=$batch; BootUtc=$boot.ToString('o')
        StartedUtc=$boot.AddMinutes(3).ToString('o'); Phase='InstallAccepted'; Status='InstalledAfterRestart'
        ProblemCode=0; ActiveInf=$target.Inf; RestoredInf=$null; RollbackAvailable=$true
        Selection=[pscustomobject]@{
            Inf=$target.Inf; Hash=$target.Hash; Section=$target.Section; Version=$target.Version
            Provider=$target.Provider; ClassGuid=$target.ClassGuid; CurrentInf=$identity.Inf
            CurrentHash=$identity.Hash; CurrentSection=$identity.Section
            CurrentVersion=$identity.Version; CurrentProvider=$identity.Provider
        }
    }
}

$baseline = New-Report Baseline $boot ($boot.AddMinutes(2)) $sourceDevices
$installed = New-Report Installed ($boot.AddMinutes(4)) ($boot.AddMinutes(6)) $installedDevices
Assert-LabTransition $baseline $baseline $installed $rows $false
$sameBoot = New-Report Installed $boot ($boot.AddMinutes(6)) $installedDevices
Require-Rejection { Assert-LabTransition $baseline $baseline $sameBoot $rows $false } 'new Windows boot'
$otherMachine = $installed.PSObject.Copy()
$otherMachine.Machine = [guid]::NewGuid().ToString('D')
Require-Rejection { Assert-LabTransition $baseline $baseline $otherMachine $rows $false } 'Machine changed'
$otherInstall = $installed.PSObject.Copy()
$otherInstall.OsInstalledUtc = 'audit mode refreshed'
Assert-LabSameMachine $otherInstall $baseline
$otherInstall.InstallationHash = 'other installation'
Require-Rejection { Assert-LabSameMachine $otherInstall $baseline } 'InstallationHash changed'
Require-Rejection { Assert-LabTransition $baseline $baseline $installed @($rows[0]) $false } 'Unique journal'
$rows[1].BackupId = [guid]::NewGuid()
Require-Rejection { Assert-LabTransition $baseline $baseline $installed $rows $false } 'share one backup batch'
$rows[1].BackupId = $batch
$installedDevices[1].Active.Hash = '0'*64
Require-Rejection { Assert-LabTransition $baseline $baseline $installed $rows $false } 'Hash mismatch'
$installedDevices[1].Active.Hash = '2'*64
$installedDevices[1].Active.ProblemCode = 10
Require-Rejection { Assert-LabTransition $baseline $baseline $installed $rows $false } 'PnP health'
$installedDevices[1].Active.ProblemCode = 0
$rows[0].StartedUtc = $boot.AddMinutes(1).ToString('o')
Require-Rejection { Assert-LabTransition $baseline $baseline $installed $rows $false } 'expected observations'
$rows[0].StartedUtc = $boot.AddMinutes(3).ToString('o')

$restored = New-Report Restored ($boot.AddMinutes(8)) ($boot.AddMinutes(10)) $restoredDevices
for ($i=0; $i -lt $rows.Count; $i++) {
    $rows[$i].BootUtc = $installed.BootUtc
    $rows[$i].StartedUtc = $boot.AddMinutes(7).ToString('o')
    $rows[$i].Phase = 'RollbackAccepted'
    $rows[$i].Status = 'RolledBackAfterRestart'
    $rows[$i].RestoredInf = $rows[$i].ActiveInf = $restoredDevices[$i].Active.Inf
    $rows[$i].RollbackAvailable = $false
}
Assert-LabTransition $baseline $installed $restored $rows $true
$rows[1].Id = [guid]::NewGuid()
Require-Rejection { Assert-LabTransition $baseline $installed $restored $rows $true } 'verified batch'
Write-Output 'PASS synthetic driver-lab evidence: two boots, batch identity, exact INF identity and rollback aliases.'

& {
    $fixtureInstance = 'ROOT\WINQUORA_FIXTURE\1'
    $fixtureInf = 'OEM42.inf'
    function Get-PnpDevice {
        param([switch]$PresentOnly,[string]$InstanceId)
        [pscustomobject]@{InstanceId=$InstanceId}
    }
    function Get-PnpDeviceProperty {
        [pscustomobject]@{KeyName='DEVPKEY_Device_DriverInfPath'; Data=$fixtureInf}
        [pscustomobject]@{KeyName='DEVPKEY_Device_ClassGuid'; Data='4d36e96e-e325-11ce-bfc1-08002be10318'}
        [pscustomobject]@{KeyName='DEVPKEY_Device_DriverInfSection'; Data='FixtureSection'}
        [pscustomobject]@{KeyName='DEVPKEY_Device_DriverVersion'; Data='1.0'}
        [pscustomobject]@{KeyName='DEVPKEY_Device_DriverProvider'; Data='Fixture'}
    }
    function Get-CimInstance {
        param([string]$ClassName,[string]$Filter)
        if ($Filter -cne "DeviceID='ROOT\\WINQUORA_FIXTURE\\1'") { throw 'Incorrect WQL literal.' }
        [pscustomobject]@{DeviceID=$fixtureInstance; Present=$true; ConfigManagerErrorCode=0}
    }
    function Get-FileHash {
        param([string]$LiteralPath,[string]$Algorithm)
        if ($LiteralPath -ine (Join-Path (Join-Path $env:windir 'INF') $fixtureInf)) { throw 'Incorrect INF location.' }
        [pscustomobject]@{Hash='a'*64}
    }
    $readback = Get-LabActiveDriver $fixtureInstance
    if ($readback.Inf -cne 'OEM42.inf' -or $readback.ProblemCode -ne 0 -or $readback.Hash -ne ('a'*64)) {
        throw 'Synthetic PnP evidence did not match the expected fixture.'
    }
    $fixtureInf = '..\OEM42.inf'
    Require-Rejection { Get-LabActiveDriver $fixtureInstance } 'PnP did not supply the active INF'
}
Write-Output 'PASS synthetic PnP provider: exact INF syntax, local path and Config Manager health fallback.'

if ($HostedObservation) {
    if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') {
        throw 'Disposable hosted runner required.'
    }
    $app = Join-Path (Join-Path (Split-Path $PSScriptRoot) 'build') 'WindowsSetupManager.exe'
    $null = [Reflection.Assembly]::LoadFrom($app)
    $network = Get-PnpDevice -PresentOnly -Class Net -Status OK | Select-Object -First 1
    if (!$network) { throw 'No healthy hosted network adapter for readback.' }
    $active = Get-LabActiveDriver $network.InstanceId
    $independent = [Wsm.DriverNative]::GetActive($network.InstanceId)
    $liveInf = [Wsm.DriverNative].GetMethod('LiveInf',[Reflection.BindingFlags]'Static,NonPublic')
    $published = $liveInf.Invoke($null,[object[]]@([string]$network.InstanceId))
    if ($published -ine $active.Inf) { throw 'Configuration Manager returned a different active INF.' }
    Write-Output 'PASS live Configuration Manager INF agrees with the PnP device property.'
    Assert-LabIdentity $active (Get-LabSelectionIdentity $independent) 'Hosted PnP versus SetupAPI'
    if ($active.ProblemCode -ne 0 -or $independent.ProblemCode -ne 0) { throw 'Hosted device problem code differed from zero.' }
    Write-Output 'PASS hosted read-only PnP readback: active INF, SHA-256, section, version, provider, class and problem code agree with SetupAPI.'
}
