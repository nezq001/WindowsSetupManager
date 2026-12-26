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
Set-ItemProperty $key WelcomeCompleted 1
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
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet=System.Runtime.InteropServices.CharSet.Unicode)]
    public static extern System.IntPtr FindWindow(string cls, string title);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    public static extern System.IntPtr GetWindow(System.IntPtr hwnd,int command);
}
'@
function Wait-Dialog($title){
    Wait-Control $title {
        $popup=[AppProbe]::FindWindow($null,$title)
        if($popup -eq [IntPtr]::Zero -or [AppProbe]::GetWindow($popup,4) -ne $handle){
            $popup=[AppProbe]::GetLastActivePopup($handle)
        }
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
    Press $main 'Installed apps'
    $type=[Reflection.Assembly]::LoadFrom($exe).GetType('Wsm.SystemEngine',$true)
    $list=$type.GetMethod('OptionalAppInventory',[Reflection.BindingFlags]'Public,NonPublic,Static')
    $target=$list.Invoke($null,@()) | Where-Object State -CEQ 'Removable' | Select-Object -First 1
    if(!$target){Write-Output 'BLOCKED No removable catalog app for this hosted user';return}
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
    Start-Sleep -Seconds 4
    Write-Output "After confirmation count=$(Package-Count) enabled=$($main.Current.IsEnabled)"
    $active=[AppProbe]::GetLastActivePopup($handle)
    if($active -ne [IntPtr]::Zero){Write-Output "Active dialog $([AutomationElement]::FromHandle($active).Current.Name)"}
    $report=Wait-Dialog $target.Label
    $body=Wait-Control 'result' {$report.FindFirst([TreeScope]::Descendants,[PropertyCondition]::new([AutomationElement]::ControlTypeProperty,[ControlType]::Edit))}
    if($body.GetCurrentPattern([ValuePattern]::Pattern).Current.Value -ne 'Removal verified for the current user.'){throw 'UI did not verify removal'}
    $report.GetCurrentPattern([WindowPattern]::Pattern).Close()
    if((Package-Count) -ne 0){throw 'Package remains registered'}
    Write-Output "PASS UI confirmed removal and independent AppX readback $($target.Name)"
}finally{
    if(!$proc.HasExited){$null=$proc.CloseMainWindow();if(!$proc.WaitForExit(10000)){$proc.Kill()}}
}
