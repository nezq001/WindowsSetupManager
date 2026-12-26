using namespace System.Windows.Automation
param([ValidateSet('Inspect','Install','Rollback','Verify')][string]$Step)
$ErrorActionPreference='Stop'
if($Step -eq 'Inspect'){
    $outputFile=Join-Path $env:USERPROFILE 'inspection.txt'
    try{
        if($env:COMPUTERNAME -ine 'WinlumaLab' -or $env:USERNAME -ine 'LabReader' -or
            (Get-CimInstance Win32_ComputerSystem).Model -cne 'Disposable driver VM'){throw 'Wrong lab account or machine'}
        $assembly=[Reflection.Assembly]::LoadFrom("$env:ProgramFiles\Windows Setup Manager\WindowsSetupManager.exe")
        $adapters=@([Wsm.VendorDrivers]::Devices() | Where-Object Vendor -EQ 'VirtIO' | Sort-Object Instance)
        if($adapters.Count -ne 2){throw 'Missing VirtIO devices'}
        $path=Join-Path $PSScriptRoot 'new'
        $inspection=[Wsm.VendorDrivers]::InspectDetailed($adapters[0],$path,$true)
        try{
            $candidate=$inspection.Candidates[0]
            if($inspection.Candidates.Length -ne 1 -or $candidate.Hash -ine (Get-FileHash "$path\netkvm.inf").Hash -or
                $candidate.Version -ne '100.103.104.30200'){throw 'Unexpected NetKVM preview'}
            $prepare=$assembly.GetType('Wsm.VendorPackage',$true).GetMethod('Prepare',[Reflection.BindingFlags]'NonPublic,Static')
            $ticket=$prepare.Invoke($null,[object[]]@($inspection.PSObject.BaseObject,$candidate.PSObject.BaseObject))
            [IO.File]::WriteAllText($outputFile,$ticket)
        }finally{$inspection.Dispose()}
    }catch{
        [IO.File]::WriteAllText($outputFile,$_.Exception.GetBaseException().Message+' '+$_.ScriptStackTrace)
        exit 1
    }
    exit 0
}
Confirm-LabGuest
. "$PSScriptRoot\desktop.ps1"

function Read-Preview($title,[string[]]$expected) {
    $dialog=Get-LabUiDialog $title $expected[0]
    $box=Find-LabUiControl $dialog ([ControlType]::Edit) $null
    $detail=$box.GetCurrentPattern([ValuePattern]::Pattern).Current.Value
    foreach($field in $expected){
        if(!$field -or $detail.IndexOf($field,[StringComparison]::OrdinalIgnoreCase) -lt 0){throw "Unexpected $title plan. Missing $field"}
    }
    $dialog
}
function Confirm-UiPlan($dialog,$action,$verb,$button,[string[]]$expected){
    if(Get-Process -Name Wsm.DriverHost -ErrorAction SilentlyContinue){throw 'Unexpected broker before consent'}
    Invoke-LabUiButton $action $dialog
    $child=Wait-LabUi 'installed driver broker' {
        $matchesFound=@(Get-Process -Name Wsm.DriverHost -ErrorAction SilentlyContinue |
            Where-Object { $_.SessionId -eq $proc.SessionId -and $_.Path -ieq $broker })
        if($matchesFound.Count -eq 1){$matchesFound[0]}
    }
    Invoke-DriverBroker $verb '' $button $expected $child
}
function Check-ActiveInf($device){
    $name=$device.Instance+' '+[char]0x2014+' Active INF '+$device.Active.Inf
    $null=Wait-LabUi $name {Find-LabUiControl $main ([ControlType]::Text) $name}
    Write-Lab "UI $Step $name"
}
$key=[Microsoft.Win32.Registry]::CurrentUser.CreateSubKey('Software\WindowsSetupManager\UI')
try{$key.SetValue('Language','en')}finally{$key.Dispose()}
$failed=$false
$proc=Start-Process -FilePath $app -PassThru
try{
    $handle=Wait-LabUi 'Winluma startup' {
        $proc.Refresh()
        if($proc.MainWindowHandle -ne [IntPtr]::Zero){$proc.MainWindowHandle}
    }
    $main=[AutomationElement]::FromHandle($handle)
    Invoke-LabUiButton 'Drivers'
    Write-Lab "UI $Step opened Drivers"
    if($Step -eq 'Install'){
        Invoke-LabUiButton 'Search'
        $null=Wait-LabUi 'search complete with eligible driver' {
            Find-LabUiControl $main ([ControlType]::Button) 'Select for installation'
        } 360
        Invoke-LabUiButton 'Select for installation'
        $null=Wait-LabUi 'two checked devices' {Find-LabUiControl $main ([ControlType]::Text) 'Selected 2 / 20'}
        $title='Selected driver update plan'
        $start='Back up and install selected drivers'
        $expected=$devices+@($plan.Inf)+@($plan.CurrentInf)+@('Devices selected 2')
        Invoke-LabUiButton $start
        $dialog=Read-Preview $title $expected
        Invoke-LabUiButton 'Cancel' $dialog
        $null=Wait-LabUi 'preview dismissed' {$main.Current.IsEnabled}
        if(@([Wsm.DriverJournal]::Records()).Count){throw 'Cancel created a transaction'}
        foreach($id in $devices){
            $current=Get-CimInstance Win32_PnPSignedDriver | Where-Object DeviceID -EQ $id
            if(!$current -or $current.InfName -ine ($plan | Where-Object Instance -EQ $id).CurrentInf){throw "Cancel changed $id"}
        }
        Write-Lab 'UI PASS Search, selection, cancel and unchanged INF'
        Invoke-LabUiButton $start
        $dialog=Read-Preview $title $expected
        Confirm-UiPlan $dialog 'Start verification and update' 'batch-backup' 'Back up and update' ($devices+@($plan.Inf))
        $null=Read-Preview $title ($devices+@('Original packages','Active INF ','Backup '))
        Close-LabUiReport $title 'Original packages'
        Write-Lab 'UI PASS two-driver plan and result'
    }else{
        Invoke-LabUiButton 'Verify active INFs'
        if($Step -eq 'Rollback'){
            foreach($device in $installed.Devices){
                Check-ActiveInf $device
                $before=$baseline.Devices | Where-Object Instance -EQ $device.Instance
                $expected=@($device.Instance,$device.Active.Inf,$before.Active.Inf)
                $target='DriverRollback.'+([guid]$device.TransactionId).ToString('N')
                $button=Wait-LabUi $target {
                    $found=$main.FindFirst([TreeScope]::Descendants,[PropertyCondition]::new([AutomationElement]::AutomationIdProperty,$target))
                    if($found -and $found.Current.IsEnabled -and $found.Current.ControlType -eq [ControlType]::Button -and $found.Current.ProcessId -eq $proc.Id){$found}
                }
                Write-Lab "UI Rollback matched $target"
                $button.GetCurrentPattern([InvokePattern]::Pattern).Invoke()
                $dialog=Read-Preview 'Driver rollback' $expected
                Confirm-UiPlan $dialog 'Restore original driver' 'rollback' 'Yes' $expected
                Close-LabUiReport 'Driver rollback' 'Check the driver transaction report'
            }
        }else{
            foreach($device in $restored.Devices){Check-ActiveInf $device}
            $null=Wait-LabUi 'restoration after restart' {
                Find-LabUiControl $main ([ControlType]::Text) 'Original INF verified after restart; PnP healthy.'
            }
            if(@([Wsm.DriverJournal]::Records() | Where-Object Status -EQ 'RolledBackAfterRestart').Count -ne 2){throw 'Incomplete UI recovery'}
        }
    }
}catch{
    $failed=$true
    if($Step -eq 'Rollback'){
        $buttons=$main.FindAll([TreeScope]::Descendants,[PropertyCondition]::new([AutomationElement]::ControlTypeProperty,[ControlType]::Button))
        foreach($b in $buttons){if($b.Current.Name -like 'Roll back*'){Write-Lab "BUTTON $($b.Current.AutomationId) enabled=$($b.Current.IsEnabled) $($b.Current.Name)"}}
    }
    Write-Lab ("UI ERROR "+$_.Exception.GetBaseException().Message+' '+$_.ScriptStackTrace)
    throw
}finally{
    if(!$proc.HasExited){
        $null=$proc.CloseMainWindow()
        if(!$proc.WaitForExit(15000) -and !$failed){throw 'UI did not close'}
    }
}
