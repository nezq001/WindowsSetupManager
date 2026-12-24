# Collects read-only evidence from an explicitly selected disposable Windows 11 x64 lab.
[CmdletBinding()]
param(
    [ValidateSet('Baseline','Installed','Restored')][string]$Phase,
    [string]$EvidenceDirectory,
    [string[]]$InstanceId,
    [string[]]$TargetInf,
    [string]$ApplicationPath,
    [switch]$IsolatedLab
)

function Assert-LabIdentity($Actual, $Expected, [string]$Context) {
    foreach ($field in @('Inf','Hash','Section','Version','Provider','ClassGuid')) {
        if ([string]::IsNullOrWhiteSpace($Expected.$field) -or $Actual.$field -ine $Expected.$field) {
            throw "$Context $field mismatch."
        }
    }
}

function Get-LabSelectionIdentity($Selection, [switch]$Original) {
    if ($Original) {
        return [pscustomobject]@{
            Inf=$Selection.CurrentInf; Hash=$Selection.CurrentHash; Section=$Selection.CurrentSection
            Version=$Selection.CurrentVersion; Provider=$Selection.CurrentProvider; ClassGuid=$Selection.ClassGuid
        }
    }
    [pscustomobject]@{
        Inf=$Selection.Inf; Hash=$Selection.Hash; Section=$Selection.Section
        Version=$Selection.Version; Provider=$Selection.Provider; ClassGuid=$Selection.ClassGuid
    }
}

function Get-LabUtc([string]$Value) {
    [datetime]::ParseExact($Value, 'o', [Globalization.CultureInfo]::InvariantCulture,
        [Globalization.DateTimeStyles]::RoundtripKind).ToUniversalTime()
}

function Assert-LabSameMachine($Current, $Previous) {
    # Audit mode can refresh InstallDate at each boot. Pin the Windows installation
    # and volume directly, retaining the original check for legacy phase reports.
    $identity = if ($Previous.InstallationHash) { 'InstallationHash' } else { 'OsInstalledUtc' }
    foreach ($field in @('Machine',$identity,'OsBuild','ApplicationHash','BrokerHash')) {
        if ([string]::IsNullOrWhiteSpace($Previous.$field) -or $Current.$field -ine $Previous.$field) {
            throw "Lab $field changed between phases."
        }
    }
}

function Assert-LabTransition($Baseline, $Previous, $Current, $Journal, [bool]$Restoring) {
    Assert-LabSameMachine $Current $Baseline
    Assert-LabSameMachine $Current $Previous
    $previousBoot = Get-LabUtc $Previous.BootUtc
    $currentBoot = Get-LabUtc $Current.BootUtc
    if ($currentBoot -le $previousBoot.AddSeconds(1)) { throw 'A new Windows boot was not observed.' }
    if ($Baseline.Devices.Count -lt 2 -or $Baseline.Devices.Count -gt 20 -or
        @($Baseline.Devices.Instance | Select-Object -Unique).Count -ne $Baseline.Devices.Count) {
        throw 'Baseline must contain between two and twenty distinct devices.'
    }
    if ($Current.Devices.Count -ne $Baseline.Devices.Count) { throw 'Live batch coverage changed.' }
    $accepted = if ($Restoring) { 'RollbackAccepted' } else { 'InstallAccepted' }
    $status = if ($Restoring) { 'RolledBackAfterRestart' } else { 'InstalledAfterRestart' }
    $batchId = $null
    foreach ($device in $Baseline.Devices) {
        $rows = @($Journal | Where-Object { $_.Instance -ieq $device.Instance -and $_.Status -ne 'Superseded' })
        $live = @($Current.Devices | Where-Object Instance -IEQ $device.Instance)
        if ($rows.Count -ne 1 -or $live.Count -ne 1) { throw "Unique journal and PnP evidence required for $($device.Instance)." }
        $row = $rows[0]
        $backup = [guid]::Empty
        $transaction = [guid]::Empty
        if ($row.Phase -cne $accepted -or $row.Status -cne $status -or $row.ProblemCode -ne 0 -or
            ![guid]::TryParse([string]$row.BackupId,[ref]$backup) -or $backup -eq [guid]::Empty -or
            ![guid]::TryParse([string]$row.Id,[ref]$transaction) -or $transaction -eq [guid]::Empty) {
            throw "Expected accepted and verified phase for $($device.Instance)."
        }
        if ($null -ne $batchId -and $backup -ne $batchId) { throw 'Selected devices do not share one backup batch.' }
        $batchId = $backup
        $started = Get-LabUtc $row.StartedUtc
        if ([math]::Abs(((Get-LabUtc $row.BootUtc) - $previousBoot).TotalSeconds) -gt 1 -or
            $started -lt (Get-LabUtc $Previous.ObservedUtc) -or $started -gt $currentBoot) {
            throw "Operation was not recorded between the expected observations for $($device.Instance)."
        }
        Assert-LabIdentity (Get-LabSelectionIdentity $row.Selection -Original) $device.Active $device.Instance
        Assert-LabIdentity (Get-LabSelectionIdentity $row.Selection) $device.Target $device.Instance
        if ($Restoring) {
            $prior = @($Previous.Devices | Where-Object Instance -IEQ $device.Instance)
            if ($prior.Count -ne 1 -or $transaction -ne [guid]$prior[0].TransactionId -or
                $backup -ne [guid]$Previous.BackupId) { throw "Rollback does not belong to the verified batch for $($device.Instance)." }
            $expected = Get-LabSelectionIdentity $row.Selection -Original
            if (![string]::IsNullOrEmpty($row.RestoredInf)) { $expected.Inf = $row.RestoredInf }
        } else {
            $expected = $device.Target
        }
        if ($live[0].Active.ProblemCode -ne 0 -or $row.ActiveInf -ine $expected.Inf -or
            $row.RollbackAvailable -ne !$Restoring) {
            throw "Journal or PnP health does not match the expected driver for $($device.Instance)."
        }
        Assert-LabIdentity $live[0].Active $expected $device.Instance
        $live[0].TransactionId = $transaction.ToString('D')
    }
    if (@($Journal | Where-Object BackupId -EQ $batchId).Count -ne $Baseline.Devices.Count) {
        throw 'Backup batch journal coverage does not match the selected devices.'
    }
    $Current.BackupId = $batchId.ToString('D')
}

function Get-LabActiveDriver([string]$Instance) {
    $present = @(Get-PnpDevice -PresentOnly -InstanceId $Instance | Where-Object InstanceId -IEQ $Instance)
    if ($present.Count -ne 1) { throw "Device is not uniquely present: $Instance" }
    $properties = @{}
    $keys = @('DriverInfPath','DriverInfSection','DriverVersion','DriverProvider','ClassGuid','ProblemCode')
    foreach ($property in Get-PnpDeviceProperty -InstanceId $Instance -KeyName ($keys | ForEach-Object { "DEVPKEY_Device_$_" })) {
        $properties[$property.KeyName] = $property.Data
    }
    $inf = $properties.DEVPKEY_Device_DriverInfPath
    if ($inf -notmatch '\A[0-9a-z_.-]+\.inf\z') { throw "PnP did not supply the active INF for $Instance." }
    $problem = $properties.DEVPKEY_Device_ProblemCode
    if ($null -eq $problem) {
        $literalInstance = $Instance.Replace('\','\\').Replace("'","\'")
        $detected = @(Get-CimInstance Win32_PnPEntity -Filter "DeviceID='$literalInstance'" |
            Where-Object { $_.DeviceID -ieq $Instance -and $_.Present -eq $true })
        if ($detected.Count -ne 1 -or $null -eq $detected[0].ConfigManagerErrorCode) {
            throw "Windows did not supply a problem code for $Instance."
        }
        $problem = $detected[0].ConfigManagerErrorCode
    }
    [pscustomobject]@{
        Inf=$inf
        Hash=(Get-FileHash -Algorithm SHA256 -LiteralPath (Join-Path (Join-Path $env:windir 'INF') $inf)).Hash
        Section=$properties.DEVPKEY_Device_DriverInfSection
        Version=$properties.DEVPKEY_Device_DriverVersion
        Provider=$properties.DEVPKEY_Device_DriverProvider
        ClassGuid=([guid]$properties.DEVPKEY_Device_ClassGuid).ToString('D')
        ProblemCode=$problem
    }
}

function Read-LabEvidence([string]$Path, [string]$ExpectedPhase) {
    $file = Get-Item -LiteralPath $Path
    if ($file.PSIsContainer -or $file.Length -gt 262144) { throw "Invalid lab evidence file: $Path" }
    $record = Get-Content -Raw -LiteralPath $Path | ConvertFrom-Json
    if ($record.Schema -ne 1 -or $record.Phase -cne $ExpectedPhase) { throw "Unexpected evidence phase: $Path" }
    $record
}

function Confirm-LabBackups($Broker, $Report, $Journal) {
    $candidateType = $Broker.GetType('Wsm.DriverCandidate', $true)
    $verify = $Broker.GetType('Wsm.DriverBackup', $true).GetMethod('Verify', [Reflection.BindingFlags]'Static,NonPublic')
    foreach ($device in $Report.Devices) {
        $row = $Journal | Where-Object Id -EQ ([guid]$device.TransactionId)
        $candidate = [Activator]::CreateInstance($candidateType)
        foreach ($field in $candidateType.GetFields([Reflection.BindingFlags]'Instance,Public')) {
            $field.SetValue($candidate, $row.Selection.($field.Name))
        }
        $verify.Invoke($null, [object[]]@([guid]$Report.BackupId, $candidate))
    }
}

if ($MyInvocation.InvocationName -eq '.') { return }
$ErrorActionPreference = 'Stop'
if (!$IsolatedLab -or !$Phase -or !$EvidenceDirectory -or $PSVersionTable.PSEdition -cne 'Desktop' -or ![Environment]::Is64BitProcess) {
    throw 'Use 64-bit Windows PowerShell on a disposable Windows 11 x64 lab, with -IsolatedLab and an evidence directory.'
}
$os = Get-CimInstance Win32_OperatingSystem
$processors = @(Get-CimInstance Win32_Processor)
if ($os.ProductType -ne 1 -or [int]$os.BuildNumber -lt 22000 -or !$processors.Count -or
    @($processors | Where-Object Architecture -NE 9).Count) { throw 'Native Windows 11 x64 client required.' }
$directory = Get-Item -LiteralPath $EvidenceDirectory
if (!$directory.PSIsContainer -or $directory.FullName -notmatch '\A[A-Za-z]:\\' -or
    [IO.DriveInfo]::new([IO.Path]::GetPathRoot($directory.FullName)).DriveType -ne [IO.DriveType]::Fixed) {
    throw 'Select an existing directory on a local fixed disk for the lab reports.'
}
for ($ancestor = $directory; $null -ne $ancestor; $ancestor = $ancestor.Parent) {
    if ($ancestor.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Redirected lab evidence directory.' }
}
if (!$ApplicationPath) {
    $ApplicationPath = Join-Path (Join-Path $env:ProgramFiles 'Windows Setup Manager') 'WindowsSetupManager.exe'
}
$app = Get-Item -LiteralPath $ApplicationPath
$broker = Get-Item -LiteralPath (Join-Path $app.DirectoryName 'Wsm.DriverHost.exe')
$reportPath = Join-Path $directory.FullName "$Phase.json"
$null = [Reflection.Assembly]::LoadFrom($app.FullName)
$machineGuid = [guid](Get-ItemPropertyValue 'HKLM:\SOFTWARE\Microsoft\Cryptography' -Name MachineGuid)
$volume = (Get-CimInstance Win32_LogicalDisk -Filter "DeviceID='$env:SystemDrive'").VolumeSerialNumber
if ($machineGuid -eq [guid]::Empty -or !$volume) { throw 'Windows installation identity unavailable.' }
$sha = [Security.Cryptography.SHA256]::Create()
try {
    $identityBytes = [Text.Encoding]::UTF8.GetBytes("$machineGuid|$volume")
    $installationHash = [BitConverter]::ToString($sha.ComputeHash($identityBytes)).Replace('-','')
} finally { $sha.Dispose() }
$current = [pscustomobject]@{
    InstallationHash=$installationHash
    Schema=1; Phase=$Phase; Machine=([guid](Get-CimInstance Win32_ComputerSystemProduct).UUID).ToString('D')
    OsInstalledUtc=$os.InstallDate.ToUniversalTime().ToString('o'); OsBuild=$os.BuildNumber
    ApplicationHash=(Get-FileHash -Algorithm SHA256 -LiteralPath $app.FullName).Hash
    BrokerHash=(Get-FileHash -Algorithm SHA256 -LiteralPath $broker.FullName).Hash
    BootUtc=$os.LastBootUpTime.ToUniversalTime().ToString('o')
    ObservedUtc=[datetime]::UtcNow.ToString('o'); Devices=@(); BackupId=$null
}
if ($current.Machine -eq [guid]::Empty.ToString('D')) { throw 'Unique lab UUID required.' }
if ($Phase -eq 'Baseline') {
    if ($InstanceId.Count -lt 2 -or $InstanceId.Count -gt 20 -or $InstanceId.Count -ne $TargetInf.Count -or
        @($InstanceId | Select-Object -Unique).Count -ne $InstanceId.Count) {
        throw 'Supply a list of two to twenty distinct instance IDs and the corresponding staged target INFs.'
    }
    $available = @([Wsm.DriverNative]::List())
    for ($i=0; $i -lt $InstanceId.Count; $i++) {
        $instance = $InstanceId[$i]
        $candidates = @($available | Where-Object { $_.Instance -ieq $instance -and $_.Inf -ieq $TargetInf[$i] })
        if ($candidates.Count -ne 1) { throw "One verified driver alternative is required for $instance." }
        $candidate = $candidates[0]
        [Wsm.DriverNative]::Validate($candidate, $false)
        $active = Get-LabActiveDriver $instance
        if ($active.ProblemCode -ne 0) { throw "Baseline device is unhealthy: $instance" }
        Assert-LabIdentity $active (Get-LabSelectionIdentity $candidate -Original) $instance
        $current.Devices += [pscustomobject]@{Instance=$instance; Active=$active; Target=(Get-LabSelectionIdentity $candidate)}
    }
} else {
    if ($InstanceId -or $TargetInf) { throw 'Subsequent phases use only the saved baseline selection.' }
    $baseline = Read-LabEvidence (Join-Path $directory.FullName 'Baseline.json') 'Baseline'
    $previous = if ($Phase -eq 'Installed') { $baseline } else {
        Read-LabEvidence (Join-Path $directory.FullName 'Installed.json') 'Installed'
    }
    $current.Devices = @(foreach ($device in $baseline.Devices) {
        [pscustomobject]@{Instance=$device.Instance; Active=(Get-LabActiveDriver $device.Instance); TransactionId=$null}
    })
    $journal = @([Wsm.DriverJournal]::Records())
    Assert-LabTransition $baseline $previous $current $journal ($Phase -eq 'Restored')
    Confirm-LabBackups ([Reflection.Assembly]::LoadFrom($broker.FullName)) $current $journal
}
$current.ObservedUtc = [datetime]::UtcNow.ToString('o')
$bytes = [Text.Encoding]::UTF8.GetBytes(($current | ConvertTo-Json -Depth 7))
$output = [IO.File]::Open($reportPath, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
try { $output.Write($bytes,0,$bytes.Length); $output.Flush($true) }
finally { $output.Dispose() }
Write-Output "PASS $Phase evidence for $($current.Devices.Count) selected devices: $reportPath"
