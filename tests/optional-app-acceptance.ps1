# Execute only on a newly provisioned, disposable GitHub-hosted Windows runner.
using namespace System.Windows.Automation
$ErrorActionPreference='Stop'
if($env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or $env:GITHUB_ACTIONS -ne 'true' -or
   $env:WINLUMA_DISPOSABLE_APP_TEST -cne 'yes' -or $env:GITHUB_REPOSITORY -cne 'nezq001/Winluma' -or
   $env:USERNAME -ne 'runneradmin' -or (Get-CimInstance Win32_OperatingSystem).ProductType -ne 3){
    throw 'Disposable hosted Windows Server VM required'
}
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
$exe=(Resolve-Path 'build\WindowsSetupManager.exe').Path
$key='HKCU:\Software\WindowsSetupManager\UI'
New-Item $key -Force | Out-Null
Set-ItemProperty $key Language en
Set-ItemProperty $key WelcomeCompleted 0
$proc=Start-Process $exe -PassThru
function Wait-Control($label,[scriptblock]$read){
    $clock=[Diagnostics.Stopwatch]::StartNew()
    do{
        $proc.Refresh()
        if($proc.HasExited){throw 'App closed early'}
        try{$found=& $read;if($found){return $found}}catch [ElementNotAvailableException]{}
        Start-Sleep -Milliseconds 250
    }while($clock.Elapsed.TotalSeconds -lt 90)
    throw "Timeout $label"
}
function Find-ByName($root,$name){
    $root.FindFirst([TreeScope]::Descendants,[PropertyCondition]::new([AutomationElement]::NameProperty,$name))
}
function Press($root,$name){
    $button=Wait-Control $name {Find-ByName $root $name}
    if($button.Current.ProcessId -ne $proc.Id -or $button.Current.ControlType -ne [ControlType]::Button){throw 'Wrong target'}
    $button.GetCurrentPattern([InvokePattern]::Pattern).Invoke()
}
Add-Type -TypeDefinition @'
public static class AppProbe {
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    public static extern System.IntPtr GetLastActivePopup(System.IntPtr owner);
}
'@
function Wait-Dialog($title){
    Wait-Control $title {
        $popup=[AppProbe]::GetLastActivePopup($handle)
        if($popup -eq $handle -or $popup -eq [IntPtr]::Zero){return}
        $w=[AutomationElement]::FromHandle($popup)
        if($w.Current.ProcessId -eq $proc.Id -and $w.Current.Name -ceq $title){$w}
    }
}
function Package-Count {
    @(Get-AppxPackage -PackageTypeFilter Main,Framework,Resource,Bundle,Optional | Where-Object PackageFamilyName -CEQ $target.Family).Count
}
try{
    $main=Wait-Control 'window' {if($proc.MainWindowHandle -ne [IntPtr]::Zero){[AutomationElement]::FromHandle($proc.MainWindowHandle)}}
    $handle=[IntPtr]$main.Current.NativeWindowHandle
    $null=Wait-Control 'first-run local results' {Find-ByName $main 'Local scan results'}
    Press $main 'Save selection'
    $null=Wait-Control 'saved profile' {
        $saved=Get-ItemProperty $key
        if($saved.WelcomeCompleted -eq 1 -and $saved.PreferredScenario -eq 'Balanced'){$true}
    }
    Press $main 'Scan again'
    $null=Wait-Control 'repeat scan' {Find-ByName $main 'Local scan results'}
    Write-Output 'PASS Welcome, local assessment, independent preferences readback and rescan'
    function Read-InfInventory {
        $items=Get-ChildItem -LiteralPath "$env:windir\INF" -Filter 'oem*.inf' -File | Sort-Object Name
        if(!$items){throw 'No OEM inventory for comparison'}
        ($items | ForEach-Object {$_.Name+':'+(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash}) -join '|'
    }
    $prior=Read-InfInventory
    Press $main 'Check drivers online'
    Press $main 'Cancel search'
    $null=Wait-Control 'cancelled search result' {Find-ByName $main 'Search cancelled. No packages were staged.'}
    if((Read-InfInventory) -cne $prior){throw 'Published OEM INF inventory changed'}
    Write-Output 'PASS Online search cancellation, published OEM INF names and hashes unchanged'
    Press $main 'Installed apps'
    Press $main ('Help '+[char]0xb7+' F1')
    $help=Wait-Dialog ('Help '+[char]0x2014+' Installed apps')
    $text=$help.FindFirst([TreeScope]::Descendants,[PropertyCondition]::new([AutomationElement]::ControlTypeProperty,[ControlType]::Edit))
    if(!$text.GetCurrentPattern([ValuePattern]::Pattern).Current.Value.Contains('Save data before removal.')){throw 'Incorrect app help'}
    $help.GetCurrentPattern([WindowPattern]::Pattern).Close()
    $null=Wait-Control 'return from help' {if($main.Current.IsEnabled){$true}}
    Write-Output 'PASS Contextual help'
    $type=[Reflection.Assembly]::LoadFrom($exe).GetType('Wsm.SystemEngine',$true)
    $list=$type.GetMethod('OptionalAppInventory',[Reflection.BindingFlags]'Public,NonPublic,Static')
    $target=$list.Invoke($null,@()) | Where-Object State -CEQ 'Removable' | Select-Object -First 1
    if(!$target){throw 'BLOCKED No removable catalog app for this hosted user'}
    $before=Package-Count
    if(!$before){throw 'Missing test baseline'}
    Write-Output "OBSERVED $($target.Name) $($target.Version)"
    $remove='Remove'+[char]0x2026+' '+[char]0x2014+' '+$target.Label
    $title='Remove '+$target.Label+'?'
    Press $main $remove
    $preview=Wait-Dialog $title
    Press $preview 'Cancel'
    $null=Wait-Control 'cancelled preview' {if($main.Current.IsEnabled){$true}}
    if((Package-Count) -ne $before){throw 'Cancelled action changed registration'}
    Write-Output 'PASS Cancel preserved registration'
    Press $main $remove
    $preview=Wait-Dialog $title
    Press $preview ('Remove '+$target.Label)
    $null=Wait-Control 'independent AppX readback' {if((Package-Count) -eq 0){$true}}
    Write-Output 'PASS Package no longer registered'
    $report=Wait-Dialog $target.Label
    $body=Wait-Control 'result' {$report.FindFirst([TreeScope]::Descendants,[PropertyCondition]::new([AutomationElement]::ControlTypeProperty,[ControlType]::Edit))}
    if($body.GetCurrentPattern([ValuePattern]::Pattern).Current.Value -ne 'Removal verified for the current user.'){throw 'UI did not verify removal'}
    $report.GetCurrentPattern([WindowPattern]::Pattern).Close()
    if((Package-Count) -ne 0){throw 'Package remains registered'}
    Write-Output "PASS UI confirmed removal and independent AppX readback $($target.Name)"
}finally{
    if(!$proc.HasExited){$null=$proc.CloseMainWindow();if(!$proc.WaitForExit(10000)){$proc.Kill()}}
}
