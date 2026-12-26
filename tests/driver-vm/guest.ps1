[CmdletBinding()]
param([switch]$Bootstrap)

$ErrorActionPreference = 'Stop'
$root = 'C:\WinlumaDriverLab'
$taskName = 'Winluma isolated driver acceptance'
$evidence = Join-Path $root 'Evidence'
$app = Join-Path $env:ProgramFiles 'Windows Setup Manager\WindowsSetupManager.exe'
$broker = Join-Path $env:ProgramFiles 'Windows Setup Manager\Wsm.DriverHost.exe'

function Write-Lab([string]$Message) {
    $serial = [IO.Ports.SerialPort]::new('COM1', 115200)
    try {
        $serial.Open()
        $serial.WriteLine($Message)
    } finally { $serial.Dispose() }
}

function Confirm-LabGuest {
    $machine = Get-CimInstance Win32_ComputerSystem
    $os = Get-CimInstance Win32_OperatingSystem
    if ($env:COMPUTERNAME -ine 'WinlumaLab' -or $machine.Manufacturer -cne 'Winluma Lab' -or
        $machine.Model -cne 'Disposable driver VM' -or $os.ProductType -ne 1 -or
        [int]$os.BuildNumber -lt 22000 -or ![Environment]::Is64BitProcess -or
        @(Get-CimInstance Win32_Processor | Where-Object Architecture -NE 9).Count) {
        throw 'This script requires the designated disposable native Windows 11 x64 lab.'
    }
    if (!(Confirm-SecureBootUEFI) -or !(Get-Tpm).TpmPresent) {
        throw 'Secure Boot and TPM 2.0 are required.'
    }
}

function Write-Phase([string]$Name, [string[]]$Instance, [string[]]$Inf) {
    $arguments = @{ Phase = $Name; EvidenceDirectory = $evidence; IsolatedLab = $true }
    if ($Name -eq 'Baseline') { $arguments.InstanceId = $Instance; $arguments.TargetInf = $Inf }
    & (Join-Path $root 'driver-lab-evidence.ps1') @arguments | Out-Null
    $record = Get-Content -Raw -LiteralPath (Join-Path $evidence "$Name.json") | ConvertFrom-Json
    Write-Lab ('EVIDENCE ' + ($record | ConvertTo-Json -Depth 8 -Compress))
    $record
}

function Invoke-Pnp([string[]]$Arguments) {
    $lines = & "$env:windir\System32\pnputil.exe" @Arguments
    $exitCode = $LASTEXITCODE
    Write-Lab ("PNP " + ($Arguments -join ' ') + " exit=$exitCode " + ($lines -join ' | '))
    if ($exitCode -notin @(0, 3010)) { throw "PnPUtil exited with $exitCode." }
}

function Get-LabAdapters {
    $adapters = @(Get-PnpDevice -PresentOnly | Where-Object InstanceId -Like 'PCI\VEN_1AF4&DEV_1041&*' |
        Sort-Object InstanceId)
    if ($adapters.Count -ne 2) { throw "Expected exactly two virtio-net instances. Found $($adapters.Count)." }
    $adapters.InstanceId
}

function Confirm-Catalog([string]$Directory) {
    $catalog = Join-Path $Directory 'netkvm.cat'
    $signature = Get-AuthenticodeSignature -LiteralPath $catalog
    Write-Lab ("CAT $Directory status=$($signature.Status) subject=$($signature.SignerCertificate.Subject) " +
        "SHA256=$((Get-FileHash -Algorithm SHA256 -LiteralPath $catalog).Hash)")
    if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch 'CN=Microsoft Windows') {
        throw "A valid Microsoft Windows driver catalog signature is required for $Directory."
    }
}

function Invoke-DriverBroker([string]$Verb, [string]$Ticket, [string]$Button, [string[]]$ExpectedText, $process=$null) {
    if (!('LabDialog' -as [type])) {
        Add-Type -Path (Join-Path $root 'LabDialog.cs')
    }
    if(!$process){
        if($driverUI){throw 'Expected broker launched by the application'}
        $process = Start-Process -FilePath $broker -ArgumentList @($Verb, $Ticket) -PassThru
    }
    # Get-Process attaches to an existing child. Retain its handle before it can exit.
    $null=$process.Handle
    $confirmed = $false
    $deadline = [datetime]::UtcNow.AddMinutes(3)
    while ([datetime]::UtcNow -lt $deadline) {
        $process.Refresh()
        if ($process.HasExited) {
            $process.WaitForExit()
            Write-Lab "EXIT $Verb confirmed=$confirmed code=$($process.ExitCode)"
            if (!$confirmed -or $process.ExitCode -notin @(0, 3010)) {
                foreach ($delay in @(0,5,15)) {
                    Start-Sleep -Seconds $delay
                    foreach ($row in [Wsm.DriverJournal]::Records()) {
                        Write-Lab ("JOURNAL " + ($row | Select-Object Instance,Phase,Status,ActiveInf,ProblemCode,NeedReboot,Error,ObservationError | ConvertTo-Json -Compress))
                    }
                }
                foreach ($id in Get-LabAdapters) {
                    Invoke-Pnp @('/enum-devices','/instanceid',$id,'/drivers')
                }
                $log = Get-Content "$env:windir\INF\setupapi.dev.log" -Tail 300 |
                    Select-String '!!!|Exit status|netkvm|Device Status' | Select-Object -Last 30
                Write-Lab ("SETUPAPI " + ($log -join ' | '))
                throw "$Verb failed or had no verified confirmation. Exit code: $($process.ExitCode)."
            }
            Write-Lab "BROKER $Verb exit=$($process.ExitCode)"
            return
        }
        $window = [LabDialog]::FindDialog($process.Id)
        if ($window -ne [IntPtr]::Zero) {
            $controls = [LabDialog]::Children($window,$process.Id)
            $description = $controls.Text -join [Environment]::NewLine
            $buttons = @($controls | Where-Object { $_.IsButton -and $_.Text.Replace('&','') -ceq $Button })
            if ($buttons.Count -eq 1 -and !$confirmed) {
                foreach ($value in $ExpectedText) {
                    if ($description.IndexOf($value,[StringComparison]::OrdinalIgnoreCase) -lt 0) {
                        throw "$Verb missing expected selection $value."
                    }
                }
                [LabDialog]::Click($window,$buttons[0].Handle,$process.Id)
                Write-Lab "CONFIRMED $Verb $Button"
                $confirmed = $true
            } elseif ($controls.Text -contains 'OK') {
                throw "$Verb reported: $description"
            }
        }
        Start-Sleep -Seconds 1
    }
    throw "$Verb deadline. Confirmed=$confirmed. $description"
}

function Test-OfflineLaunch([string]$Executable) {
    $process = Start-Process -FilePath $Executable -PassThru
    try {
        if (!$process.WaitForInputIdle(60000)) { throw "No UI message loop for $Executable." }
        for ($attempt = 0; $attempt -lt 30; $attempt++) {
            $process.Refresh()
            if ($process.HasExited) { throw "Premature exit for $Executable." }
            if ($process.MainWindowHandle -ne [IntPtr]::Zero -and $process.Responding) {
                Write-Lab "OFFLINE responsive $Executable version=$((Get-Item $Executable).VersionInfo.ProductVersion)"
                return
            }
            Start-Sleep -Seconds 1
        }
        throw "No responsive main window for $Executable."
    } finally {
        if (!$process.HasExited) {
            $null = $process.CloseMainWindow()
            if (!$process.WaitForExit(10000)) { $process.Kill(); throw "Close timed out for $Executable." }
        }
    }
}

function Start-NextBoot {
    Write-Lab 'RESTART requested'
    Restart-Computer -Force
}

if ($env:COMPUTERNAME -ine 'WinlumaLab') { throw 'Designated lab only.' }
try {
    Confirm-LabGuest
    if (Test-Path "$PSScriptRoot\discovery.ps1") {
        & "$PSScriptRoot\discovery.ps1"
        return
    }
    if (Test-Path "$PSScriptRoot\published.ps1") {
        & "$PSScriptRoot\published.ps1"
        return
    }
    if (Test-Path "$PSScriptRoot\update.ps1") {
        function Confirm-UpdateEnvironment { Confirm-LabGuest }
        & "$PSScriptRoot\update.ps1"
        return
    }
    if(Test-Path "$PSScriptRoot\tweaks-ui.ps1"){
        $installed=Start-Process "$PSScriptRoot\Winluma-Setup.exe" -ArgumentList '/VERYSILENT /NORESTART /SUPPRESSMSGBOXES /SP- /LANG=english' -Wait -PassThru
        if($installed.ExitCode -or !(Test-Path $app)){throw "Setup failed $($installed.ExitCode)"}
        & "$PSScriptRoot\tweaks-ui.ps1"
        Write-Lab 'WINLUMA-LAB PASS TWEAK-UI'
        return
    }
    if ($Bootstrap) {
        if (Test-Path "$root\guest.ps1") {
            & (Join-Path $root 'guest.ps1')
            return
        }
        New-Item -ItemType Directory -Path $root, $evidence -Force | Out-Null
        if(Test-Path "$PSScriptRoot\driver-ui.ps1"){
            Copy-Item "$PSScriptRoot\driver-ui.ps1","$PSScriptRoot\desktop.ps1" -Destination $root
        }
        foreach ($file in @('guest.ps1','LabDialog.cs','driver-lab-evidence.ps1','Winluma-Setup.exe','portable.zip','old','new')) {
            Copy-Item -LiteralPath (Join-Path $PSScriptRoot $file) -Destination $root -Recurse
        }
        $command = 'powershell.exe -NoProfile -STA -ExecutionPolicy Bypass -File "' + (Join-Path $root 'guest.ps1') + '"'
        $run = [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey('Software\Microsoft\Windows\CurrentVersion\Run')
        try { $run.SetValue($taskName, $command) } finally { $run.Dispose() }
        Write-Lab 'BOOTSTRAP registered for guest account'
        Start-Sleep -Seconds 3
        & (Join-Path $root 'guest.ps1')
        return
    }

    $driverUI=Test-Path "$root\driver-ui.ps1"
    $boot = (Get-CimInstance Win32_OperatingSystem).LastBootUpTime.ToUniversalTime().ToString('yyyyMMddHHmmss')
    $marker = Join-Path $root "$boot.lock"
    if (Test-Path $marker) { return }
    [IO.File]::Open($marker,'CreateNew','Write','None').Dispose()
    $os = Get-CimInstance Win32_OperatingSystem
    Write-Lab "WINDOWS $($os.Caption) build=$($os.BuildNumber) boot=$($os.LastBootUpTime.ToUniversalTime().ToString('o'))"
    if (Test-Path (Join-Path $evidence 'Restored.json')) { return }
    if (!(Test-Path (Join-Path $evidence 'Baseline.json'))) {
        $setup = Start-Process -FilePath (Join-Path $root 'Winluma-Setup.exe') -ArgumentList @(
            '/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/SP-','/LANG=english') -Wait -PassThru
        if ($setup.ExitCode -ne 0 -or !(Test-Path -LiteralPath $broker)) {
            throw "Winluma setup exit=$($setup.ExitCode); expected x64 broker: $broker"
        }
        Expand-Archive -LiteralPath "$root\portable.zip" -DestinationPath "$root\portable"
        $portable = "$root\portable\WindowsSetupManager.exe"
        if ((Get-FileHash $portable).Hash -ne (Get-FileHash $app).Hash -or
            (Test-Path "$root\portable\Wsm.DriverHost.exe")) { throw 'Unexpected portable package contents.' }
        Test-OfflineLaunch $app
        Test-OfflineLaunch $portable
        $assembly = [Reflection.Assembly]::LoadFrom($app)
        $devices = @(Get-LabAdapters)
        $old = Join-Path $root 'old'
        $new = Join-Path $root 'new'
        Confirm-Catalog $old
        Confirm-Catalog $new
        $oldInf = Join-Path $old 'netkvm.inf'
        $newInf = Join-Path $new 'netkvm.inf'
        Invoke-Pnp @('/add-driver', $oldInf, '/install')
        $oldHash = (Get-FileHash -Algorithm SHA256 -LiteralPath $oldInf).Hash
        $newHash = (Get-FileHash -Algorithm SHA256 -LiteralPath $newInf).Hash
        if ($oldHash -eq $newHash) { throw 'Expected two distinct driver INF documents.' }
        if($driverUI){
            if(@([Wsm.DriverNative]::List() | Where-Object Hash -EQ $newHash).Count){throw 'Target already staged'}
            # Audit mode uses the built-in administrator. Inspect in a separate ordinary profile.
            $password=ConvertTo-SecureString ([guid]::NewGuid().ToString('N')+'!qQ8') -AsPlainText -Force
            $user=New-LocalUser -Name LabReader -Password $password
            Add-LocalGroupMember -SID 'S-1-5-32-545' -Member $user
            $credential=[pscredential]::new("$env:COMPUTERNAME\LabReader",$password)
            $reader=Start-Process powershell.exe -Credential $credential -LoadUserProfile -WorkingDirectory $root -PassThru -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File $root\driver-ui.ps1 Inspect"
            if(!$reader.WaitForExit(180000)){throw 'Inspection deadline'}
            $profilePath=(Get-CimInstance Win32_UserProfile | Where-Object SID -EQ $user.SID.Value).LocalPath
            if(!$profilePath){throw 'Missing ordinary profile'}
            $result=Get-Content -LiteralPath "$profilePath\inspection.txt" -Raw
            if($reader.ExitCode -ne 0 -or $result.Trim() -cnotmatch '^[a-f0-9]{64}
        $available = @([Wsm.DriverNative]::List())
        $plan = @(foreach ($id in $devices) {
            $entry = @($available | Where-Object { $_.Instance -ieq $id -and $_.CurrentHash -ieq $oldHash -and $_.Hash -ieq $newHash })
            if ($entry.Count -ne 1) {
                Invoke-Pnp @('/enum-devices','/instanceid',$id,'/drivers')
                throw "Expected one Winluma candidate with both verified INF hashes for $id."
            }
            Write-Lab "PLAN $id $($entry[0].CurrentInf) $($entry[0].CurrentVersion) -> $($entry[0].Inf) $($entry[0].Version)"
            $entry[0]
        })
        $null = Write-Phase Baseline $devices $plan.Inf
        if($driverUI){
            & "$root\driver-ui.ps1" Install
        }else{
            $key = $assembly.GetType('Wsm.DriverTicket', $true).GetMethod('Key')
            $ticket = ($plan | ForEach-Object { $key.Invoke($null, [object[]]@($_.PSObject.BaseObject)) }) -join ','
            Invoke-DriverBroker 'batch-backup' $ticket 'Back up and update' ($devices + @($plan.Inf))
        }
        $rows = @([Wsm.DriverJournal]::Records() | Where-Object { $_.Instance -in $devices })
        if ($rows.Count -ne 2 -or @($rows | Where-Object Phase -NE 'InstallAccepted').Count -or
            !$rows[0].BackupId -or $rows[0].BackupId -ne $rows[1].BackupId) {
            throw "Both updates must be accepted by Winluma in the same backup batch. Results: $($rows.Status -join ', ')."
        }
        Start-NextBoot
        return
    }
    $null = [Reflection.Assembly]::LoadFrom($app)
    if (!(Test-Path (Join-Path $evidence 'Installed.json'))) {
        $installed = Write-Phase Installed
        $baseline = Get-Content -Raw -LiteralPath (Join-Path $evidence 'Baseline.json') | ConvertFrom-Json
        if($driverUI){
            & "$root\driver-ui.ps1" Rollback
        }else{
            foreach ($device in $installed.Devices) {
                $before = $baseline.Devices | Where-Object Instance -EQ $device.Instance
                Invoke-DriverBroker 'rollback' ([guid]$device.TransactionId).ToString('N') 'Yes' @(
                    $device.Instance, $device.Active.Inf, $before.Active.Inf)
            }
        }
        Start-NextBoot
        return
    }
    $restored = Write-Phase Restored
    if($driverUI){ & "$root\driver-ui.ps1" Verify }
    Remove-ItemProperty -LiteralPath 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name $taskName -ErrorAction SilentlyContinue
    if($driverUI){Write-Lab 'WINLUMA-LAB PASS UI-BATCH-REBOOT-ROLLBACK'}
    else{Write-Lab 'WINLUMA-LAB PASS BATCH-REBOOT-ROLLBACK'}
} catch {
    Write-Lab ("WINLUMA-LAB FAIL " + $_.Exception.GetBaseException().Message + ' ' + $_.ScriptStackTrace)
    throw
}
){throw "Inspection failed $result"}
            $ticket=$result.Trim()
            Write-Lab "IMPORT verified signed NetKVM as ordinary user $newHash"
            $relative="WindowsSetupManager\VendorPrepared"
            $destination=Join-Path $env:LOCALAPPDATA $relative
            New-Item -ItemType Directory -Path $destination -Force | Out-Null
            Copy-Item -LiteralPath "$profilePath\AppData\Local\$relative\$ticket" -Destination $destination -Recurse
            $hostProcess=Start-Process -FilePath $broker -ArgumentList @('stage-vendor',$ticket) -PassThru
            Invoke-DriverBroker 'stage-vendor' $ticket 'Yes' @('VirtIO / Net',$devices[0],'netkvm.inf','no binding') $hostProcess
            if(@([Wsm.DriverJournal]::Records()).Count){throw 'Staging created a binding transaction'}
        }else{
            Invoke-Pnp @('/add-driver', $newInf)
        }
        $available = @([Wsm.DriverNative]::List())
        $plan = @(foreach ($id in $devices) {
            $entry = @($available | Where-Object { $_.Instance -ieq $id -and $_.CurrentHash -ieq $oldHash -and $_.Hash -ieq $newHash })
            if ($entry.Count -ne 1) {
                Invoke-Pnp @('/enum-devices','/instanceid',$id,'/drivers')
                throw "Expected one Winluma candidate with both verified INF hashes for $id."
            }
            Write-Lab "PLAN $id $($entry[0].CurrentInf) $($entry[0].CurrentVersion) -> $($entry[0].Inf) $($entry[0].Version)"
            $entry[0]
        })
        $null = Write-Phase Baseline $devices $plan.Inf
        if($driverUI){
            & "$root\driver-ui.ps1" Install
        }else{
            $key = $assembly.GetType('Wsm.DriverTicket', $true).GetMethod('Key')
            $ticket = ($plan | ForEach-Object { $key.Invoke($null, [object[]]@($_.PSObject.BaseObject)) }) -join ','
            Invoke-DriverBroker 'batch-backup' $ticket 'Back up and update' ($devices + @($plan.Inf))
        }
        $rows = @([Wsm.DriverJournal]::Records() | Where-Object { $_.Instance -in $devices })
        if ($rows.Count -ne 2 -or @($rows | Where-Object Phase -NE 'InstallAccepted').Count -or
            !$rows[0].BackupId -or $rows[0].BackupId -ne $rows[1].BackupId) {
            throw "Both updates must be accepted by Winluma in the same backup batch. Results: $($rows.Status -join ', ')."
        }
        Start-NextBoot
        return
    }
    $null = [Reflection.Assembly]::LoadFrom($app)
    if (!(Test-Path (Join-Path $evidence 'Installed.json'))) {
        $installed = Write-Phase Installed
        $baseline = Get-Content -Raw -LiteralPath (Join-Path $evidence 'Baseline.json') | ConvertFrom-Json
        if($driverUI){
            & "$root\driver-ui.ps1" Rollback
        }else{
            foreach ($device in $installed.Devices) {
                $before = $baseline.Devices | Where-Object Instance -EQ $device.Instance
                Invoke-DriverBroker 'rollback' ([guid]$device.TransactionId).ToString('N') 'Yes' @(
                    $device.Instance, $device.Active.Inf, $before.Active.Inf)
            }
        }
        Start-NextBoot
        return
    }
    $restored = Write-Phase Restored
    if($driverUI){ & "$root\driver-ui.ps1" Verify }
    Remove-ItemProperty -LiteralPath 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name $taskName -ErrorAction SilentlyContinue
    if($driverUI){Write-Lab 'WINLUMA-LAB PASS UI-BATCH-REBOOT-ROLLBACK'}
    else{Write-Lab 'WINLUMA-LAB PASS BATCH-REBOOT-ROLLBACK'}
} catch {
    Write-Lab ("WINLUMA-LAB FAIL " + $_.Exception.GetBaseException().Message + ' ' + $_.ScriptStackTrace)
    throw
}
