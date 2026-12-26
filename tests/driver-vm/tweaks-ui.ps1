using namespace System.Windows.Automation
$ErrorActionPreference='Stop'
if($env:WINLUMA_DISPOSABLE_TWEAK_TEST -ceq 'yes'){
    if($env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or $env:GITHUB_ACTIONS -ne 'true' -or
       $env:GITHUB_REPOSITORY -cne 'nezq001/Winluma' -or $env:USERNAME -ne 'runneradmin' -or
       (Get-CimInstance Win32_OperatingSystem).ProductType -ne 3){
        throw 'Disposable hosted Windows Server VM required'
    }
    $app=(Resolve-Path 'build\WindowsSetupManager.exe').Path
}else{
    Confirm-LabGuest
}
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class TweakProbe {
    [DllImport("user32.dll")] public static extern IntPtr GetLastActivePopup(IntPtr owner);
    [StructLayout(LayoutKind.Sequential)] struct StickyKeys { public uint Size; public int Flags; }
    [DllImport("user32.dll",ExactSpelling=true,SetLastError=true)]
    static extern bool SystemParametersInfoW(uint action,uint size,ref StickyKeys data,uint flags);
    public static int Read() {
        var data=new StickyKeys {Size=8};
        if(!SystemParametersInfoW(0x3a,8,ref data,0)) throw new System.ComponentModel.Win32Exception();
        return data.Flags;
    }
}
'@
function Wait-Tweak($description,[scriptblock]$probe){
    $timer=[Diagnostics.Stopwatch]::StartNew()
    do {
        if($proc.HasExited){throw 'Winluma exited unexpectedly'}
        try {
            $found=& $probe
            if($found){return $found}
        } catch [ElementNotAvailableException] {}
        Start-Sleep -Milliseconds 250
    } while($timer.Elapsed.TotalSeconds -lt 60)
    throw "Timeout waiting for $description"
}
function Find-TweakControl($parent,$type,$name){
    $condition=[PropertyCondition]::new([AutomationElement]::ControlTypeProperty,$type)
    if($name){
        $condition=[AndCondition]::new($condition,[PropertyCondition]::new([AutomationElement]::NameProperty,$name))
    }
    $parent.FindFirst([TreeScope]::Descendants,$condition)
}
function Invoke-TweakButton($name,$parent=$main){
    $button=Wait-Tweak $name {
        $item=Find-TweakControl $parent ([ControlType]::Button) $name
        if($item -and $item.Current.IsEnabled){$item}
    }
    $button.GetCurrentPattern([InvokePattern]::Pattern).Invoke()
}
function Get-TweakDialog($title,$text){
    Wait-Tweak $title {
        $popup=[TweakProbe]::GetLastActivePopup($handle)
        if($popup -eq $handle -or $popup -eq [IntPtr]::Zero){return}
        $window=[AutomationElement]::FromHandle($popup)
        if($window.Current.ProcessId -ne $proc.Id -or $window.Current.Name -cne $title){return}
        if($text){
            $box=Find-TweakControl $window ([ControlType]::Edit) $null
            if(!$box -or !$box.GetCurrentPattern([ValuePattern]::Pattern).Current.Value.Contains($text)){return}
        }
        $window
    }
}
function Close-TweakReport($title,$text){
    $report=Get-TweakDialog $title $text
    $report.GetCurrentPattern([WindowPattern]::Pattern).Close()
    $null=Wait-Tweak 'main window' { $main.Current.IsEnabled -and [TweakProbe]::GetLastActivePopup($handle) -eq $handle }
}

$before=[TweakProbe]::Read()
if(($before -band 6) -ne 6){throw 'Lab requires an available, enabled Sticky Keys shortcut'}
$label='Disable the five-Shift Sticky Keys shortcut'
$key=[Microsoft.Win32.Registry]::CurrentUser.CreateSubKey('Software\WindowsSetupManager\UI')
$old=$key.GetValue('Language')
$proc=$null
try {
    $key.SetValue('Language','en')
    $proc=Start-Process -FilePath $app -PassThru
    $handle=Wait-Tweak 'Winluma startup' {
        $proc.Refresh()
        if($proc.MainWindowHandle -ne [IntPtr]::Zero){$proc.MainWindowHandle}
    }
    $main=[AutomationElement]::FromHandle($handle)
    Invoke-TweakButton 'Windows tweaks'
    Invoke-TweakButton 'Clear selection'
    Invoke-TweakButton 'Category: Keyboard'
    $box=Wait-Tweak $label {Find-TweakControl $main ([ControlType]::CheckBox) $label}
    $toggle=$box.GetCurrentPattern([TogglePattern]::Pattern)
    if($toggle.Current.ToggleState -ne [ToggleState]::Off){throw 'Shortcut already selected'}
    $toggle.Toggle()
    Invoke-TweakButton 'Review changes'
    $title='Apply selected settings?'
    $preview=Get-TweakDialog $title "$label   Shortcut on $([char]0x2192) Shortcut off"
    if([TweakProbe]::Read() -ne $before){throw 'Preview modified Sticky Keys'}
    Invoke-TweakButton 'Apply' $preview
    Close-TweakReport $title 'Applied settings: 1'
    if([TweakProbe]::Read() -ne ($before -bxor 4)){throw 'Unexpected Sticky Keys flags after apply'}
    Invoke-TweakButton 'Recovery'
    Invoke-TweakButton $label
    $title='Restore setting?'
    $confirm=Get-TweakDialog $title $null
    $ok=Wait-Tweak 'confirm restore' {
        $confirm.FindFirst([TreeScope]::Descendants,[PropertyCondition]::new([AutomationElement]::AutomationIdProperty,'1'))
    }
    $ok.GetCurrentPattern([InvokePattern]::Pattern).Invoke()
    Close-TweakReport $title 'Original values restored.'
    if([TweakProbe]::Read() -ne $before){throw 'Sticky Keys flags did not round trip'}
} finally {
    try {
        if($proc -and !$proc.HasExited){
            $null=$proc.CloseMainWindow()
            if(!$proc.WaitForExit(10000)){$proc.Kill()}
        }
    } finally {
        if($null -eq $old){$key.DeleteValue('Language',$false)}else{$key.SetValue('Language',$old)}
        $key.Dispose()
    }
}
if($env:WINLUMA_DISPOSABLE_TWEAK_TEST -ceq 'yes'){Write-Output 'PASS TWEAK-UI'}
else{Write-Lab 'PASS TWEAK-UI'}
