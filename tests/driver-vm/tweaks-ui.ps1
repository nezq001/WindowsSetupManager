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
. "$PSScriptRoot\desktop.ps1"
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class TweakProbe {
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
$before=[TweakProbe]::Read()
if(($before -band 6) -ne 6){throw 'Lab requires an available, enabled Sticky Keys shortcut'}
$label='Disable the five-Shift Sticky Keys shortcut'
$key=[Microsoft.Win32.Registry]::CurrentUser.CreateSubKey('Software\WindowsSetupManager\UI')
$old=$key.GetValue('Language')
$proc=$null
try {
    $key.SetValue('Language','en')
    $proc=Start-Process -FilePath $app -PassThru
    $handle=Wait-LabUi 'Winluma startup' {
        $proc.Refresh()
        if($proc.MainWindowHandle -ne [IntPtr]::Zero){$proc.MainWindowHandle}
    }
    $main=[AutomationElement]::FromHandle($handle)
    Invoke-LabUiButton 'Windows tweaks'
    Invoke-LabUiButton 'Clear selection'
    Invoke-LabUiButton 'Category: Keyboard'
    $box=Wait-LabUi $label {Find-LabUiControl $main ([ControlType]::CheckBox) $label}
    $toggle=$box.GetCurrentPattern([TogglePattern]::Pattern)
    if($toggle.Current.ToggleState -ne [ToggleState]::Off){throw 'Shortcut already selected'}
    $toggle.Toggle()
    Invoke-LabUiButton 'Review changes'
    $title='Apply selected settings?'
    $preview=Get-LabUiDialog $title "$label   Shortcut on $([char]0x2192) Shortcut off"
    if([TweakProbe]::Read() -ne $before){throw 'Preview modified Sticky Keys'}
    Invoke-LabUiButton 'Apply' $preview
    Close-LabUiReport $title 'Applied settings: 1'
    if([TweakProbe]::Read() -ne ($before -bxor 4)){throw 'Unexpected Sticky Keys flags after apply'}
    Invoke-LabUiButton 'Recovery'
    Invoke-LabUiButton $label
    $title='Restore setting?'
    $confirm=Get-LabUiDialog $title $null
    if([TweakProbe]::Read() -ne ($before -bxor 4)){throw 'Recovery preview modified Sticky Keys'}
    Invoke-LabUiButton 'Restore setting' $confirm
    Close-LabUiReport $title 'Original values restored.'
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
