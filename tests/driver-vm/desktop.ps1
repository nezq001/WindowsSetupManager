using namespace System.Windows.Automation
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
Add-Type -TypeDefinition @'
public static class LabUiProbe {
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    public static extern System.IntPtr GetLastActivePopup(System.IntPtr owner);
}
'@
function Wait-LabUi($description,[scriptblock]$probe,$seconds=90){
    $timer=[Diagnostics.Stopwatch]::StartNew()
    do {
        if($proc.HasExited){throw 'Winluma exited unexpectedly'}
        try {
            $found=& $probe
            if($found){return $found}
        } catch [ElementNotAvailableException] {}
        Start-Sleep -Milliseconds 250
    } while($timer.Elapsed.TotalSeconds -lt $seconds)
    throw "Timeout waiting for $description"
}
function Find-LabUiControl($parent,$type,$name){
    $condition=[PropertyCondition]::new([AutomationElement]::ControlTypeProperty,$type)
    if($name){
        $condition=[AndCondition]::new($condition,[PropertyCondition]::new([AutomationElement]::NameProperty,$name))
    }
    $parent.FindFirst([TreeScope]::Descendants,$condition)
}
function Invoke-LabUiButton($name,$parent=$main){
    $button=Wait-LabUi $name {
        $item=Find-LabUiControl $parent ([ControlType]::Button) $name
        if($item -and $item.Current.IsEnabled){$item}
    }
    $button.GetCurrentPattern([InvokePattern]::Pattern).Invoke()
}
function Get-LabUiDialog($title,$text){
    Wait-LabUi $title {
        $popup=[LabUiProbe]::GetLastActivePopup($handle)
        if($popup -eq $handle -or $popup -eq [IntPtr]::Zero){return}
        $window=[AutomationElement]::FromHandle($popup)
        if($window.Current.ProcessId -ne $proc.Id -or $window.Current.Name -cne $title){return}
        if($text){
            $box=Find-LabUiControl $window ([ControlType]::Edit) $null
            if(!$box -or !$box.GetCurrentPattern([ValuePattern]::Pattern).Current.Value.Contains($text)){return}
        }
        $window
    }
}
function Close-LabUiReport($title,$text){
    $report=Get-LabUiDialog $title $text
    $report.GetCurrentPattern([WindowPattern]::Pattern).Close()
    $null=Wait-LabUi 'main window' { $main.Current.IsEnabled -and [LabUiProbe]::GetLastActivePopup($handle) -eq $handle }
}

