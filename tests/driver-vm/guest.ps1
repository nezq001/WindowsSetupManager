[CmdletBinding()]
param([switch]$Bootstrap)

$ErrorActionPreference = 'Stop'
$root = 'C:\WinquoraDriverLab'
$taskName = 'Winquora isolated driver acceptance'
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
    if ($env:COMPUTERNAME -ine 'WinquoraLab' -or $machine.Manufacturer -cne 'Winquora Lab' -or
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

function Invoke-DriverBroker([string]$Verb, [string]$Ticket, [string]$Button, [string[]]$ExpectedText) {
    if (!('LabDialog' -as [type])) {
        Add-Type -Path (Join-Path $root 'LabDialog.cs')
    }
    $process = Start-Process -FilePath $broker -ArgumentList @($Verb, $Ticket) -PassThru
    $confirmed = $false
    $deadline = [datetime]::UtcNow.AddMinutes(3)
    while ([datetime]::UtcNow -lt $deadline) {
        $process.Refresh()
        if ($process.HasExited) {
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

if ($env:COMPUTERNAME -ine 'WinquoraLab') { throw 'Designated lab only.' }
try {
    Confirm-LabGuest
$install=Split-Path $app
$key='HKCU:\Software\WindowsSetupManager\UI'
$data=Join-Path $env:LOCALAPPDATA 'WindowsSetupManager'
$fixture=Join-Path $data 'upgrade-check.txt'
function Install-Version($path,$v) {
    if((Get-Item $path).VersionInfo.ProductVersion.Trim() -cne $v){throw 'Setup version mismatch'}
    $proc=Start-Process -FilePath $path -ArgumentList '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-' -Wait -PassThru
    if($proc.ExitCode -ne 0){throw "Setup exit $($proc.ExitCode)"}
    foreach($file in @($app,$broker)){
        if((Get-Item $file).VersionInfo.ProductVersion -cne $v){throw "Installed version mismatch $file"}
    }
    $entries=@(Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*' | Where-Object DisplayName -like 'Winquora*')
    if($entries.Count -ne 1 -or $entries[0].DisplayVersion -ne $v){throw "Unexpected registration $($entries.DisplayName) $($entries.DisplayVersion)"}
    Write-Lab "SETUP $v exit=0 one uninstall entry"
    Test-OfflineLaunch $app
}
if(Test-Path $install){throw 'Not a clean guest'}
$previous=Join-Path $PSScriptRoot 'previous.exe'
$mode=if(Test-Path $previous){'upgrade'}else{'clean'}
Write-Lab "WINDOWS $((Get-CimInstance Win32_OperatingSystem).Caption) build=$((Get-CimInstance Win32_OperatingSystem).BuildNumber) $env:PROCESSOR_ARCHITECTURE $mode"
if($mode -eq 'upgrade'){
    Install-Version $previous '1.0.0'
    New-Item -Path $key -Force | Out-Null
    Set-ItemProperty $key Language en
    Set-ItemProperty $key Theme light
    New-Item -ItemType Directory $data -Force | Out-Null
    [IO.File]::WriteAllText($fixture,'preserve me')
}
$setup=Join-Path $PSScriptRoot 'Winquora-Setup.exe'
$zip=Join-Path $PSScriptRoot 'portable.zip'
Write-Lab "SETUP SHA256 $((Get-FileHash $setup).Hash)"
Write-Lab "PORTABLE SHA256 $((Get-FileHash $zip).Hash)"
Install-Version $setup '1.1.0'
Expand-Archive $zip 'C:\Portable'
$portable='C:\Portable\WindowsSetupManager.exe'
if((Get-FileHash $portable).Hash -ne (Get-FileHash $app).Hash -or (Test-Path 'C:\Portable\Wsm.DriverHost.exe')){throw 'Portable contents mismatch'}
Test-OfflineLaunch $portable
if($mode -eq 'upgrade'){
    $prefs=Get-ItemProperty $key
    if($prefs.Language -ne 'en' -or $prefs.Theme -ne 'light' -or [IO.File]::ReadAllText($fixture) -ne 'preserve me'){throw 'Lost preferences'}
    Write-Lab 'PRESERVED language theme and local file'
}
Write-Lab "WINQUORA-LAB PASS PUBLISHED-110-$mode"
} catch {
    Write-Lab ("WINQUORA-LAB FAIL " + $_.Exception.GetBaseException().Message + " " + $_.ScriptStackTrace)
    throw
}
