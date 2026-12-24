$ErrorActionPreference='Stop'
function Confirm-UpdateEnvironment {
    if($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or
        $env:GITHUB_REPOSITORY -cne 'nezq001/WindowsSetupManager' -or
        (Get-CimInstance Win32_OperatingSystem).ProductType -ne 3){throw 'Disposable GitHub-hosted Windows Server required.'}
}
Confirm-UpdateEnvironment
function Write-Lab($message){Write-Host $message}
function Test-OfflineLaunch($file){
    $proc=Start-Process $file -PassThru
    if(!$proc.WaitForInputIdle(30000)){throw 'Startup timeout'}
    for($i=0;$i -lt 30;$i++){
        $proc.Refresh()
        if($proc.MainWindowHandle -ne [IntPtr]::Zero -and $proc.Responding){break}
        Start-Sleep -Seconds 1
    }
    if(!$proc.CloseMainWindow() -or !$proc.WaitForExit(30000)){throw "Failed to open/close $file"}
    Write-Lab "Responsive $file"
}
$app=Join-Path $env:ProgramFiles 'Windows Setup Manager\WindowsSetupManager.exe'
$release='https://github.com/nezq001/WindowsSetupManager/releases/download/v1.0.0'
foreach($line in (Get-Content "$PSScriptRoot\media-sha256.txt" -Tail 2)){
    $hash,$name=$line -split '  '
    $target=if($name.EndsWith('.exe')){'Winquora-Setup.exe'}else{'portable.zip'}
    $output=Join-Path $PSScriptRoot $target
    curl.exe --fail -sSL --retry 2 -o $output "$release/$name"
    if($LASTEXITCODE -or (Get-FileHash $output).Hash -ne $hash){throw "Bad $name"}
}
git archive --format=zip "--output=$PSScriptRoot\source.zip" HEAD -- core engine ui broker updater branding packaging build.ps1 LICENSE README.md README.en.md
if($LASTEXITCODE){throw 'Source archive failed'}
& "$PSScriptRoot\update.ps1"
