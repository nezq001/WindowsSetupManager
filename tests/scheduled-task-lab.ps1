# Native read-only startup-task inventory check using a disposable hosted runner fixture.
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') {
    throw 'Disposable hosted runner required'
}
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$app = Join-Path $root 'build\WindowsSetupManager.exe'
$runner = Join-Path $root 'build\ScheduledStartupTaskLab.exe'
& (Join-Path $framework 'csc.exe') /nologo /utf8output /codepage:65001 /platform:x64 /target:exe "/r:$app" "/out:$runner" (Join-Path $PSScriptRoot 'ScheduledStartupTaskLab.cs')
if ($LASTEXITCODE -ne 0) { throw 'Native scheduled task fixture runner compilation failed' }

$id = [Guid]::NewGuid().ToString('N')
$name = 'Winquora CI startup task ' + $id
$path = '\' + $name
$marker = 'WinquoraFixtureArgument' + $id
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
try { $sid = $identity.User.Value } finally { $identity.Dispose() }
$command = Join-Path ([Environment]::SystemDirectory) 'cmd.exe'
if (!(Test-Path -LiteralPath $command -PathType Leaf)) { throw 'Trusted system command fixture missing' }
$escapedCommand = [Security.SecurityElement]::Escape($command)
# Hidden, disabled, current-user interactive logon, least privilege. The inert
# command is supplied only to satisfy the Exec definition and is never launched.
$xml = @"
<Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
  <RegistrationInfo><Description>Winquora disposable CI fixture $id</Description></RegistrationInfo>
  <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>$sid</UserId></LogonTrigger></Triggers>
  <Principals><Principal id="FixtureUser"><UserId>$sid</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>
  <Settings><Enabled>false</Enabled><Hidden>true</Hidden><AllowStartOnDemand>false</AllowStartOnDemand><StartWhenAvailable>false</StartWhenAvailable></Settings>
  <Actions Context="FixtureUser"><Exec><Command>$escapedCommand</Command><Arguments>/d /c rem $marker</Arguments></Exec></Actions>
</Task>
"@
$service = New-Object -ComObject 'Schedule.Service'
$folder = $null
$registered = $null
$before = $null
$after = $null
$cleanup = $null
$created = $false
try {
    $service.Connect()
    $folder = $service.GetFolder('\')
    # TASK_CREATE (2), never TASK_CREATE_OR_UPDATE, plus ignore registration triggers (32).
    $registered = $folder.RegisterTask($name, $xml, 34, $sid, $null, 3, $null)
    $created = $true
    $before = $folder.GetTask($name)
    $beforeXml = [string]$before.Xml
    $beforeState = [int]$before.State
    $beforeLastRun = $before.LastRunTime
    $beforeLastResult = $before.LastTaskResult
    [xml]$definition = $beforeXml
    $ns = [Xml.XmlNamespaceManager]::new($definition.NameTable)
    $ns.AddNamespace('t','http://schemas.microsoft.com/windows/2004/02/mit/task')
    $description = $definition.SelectSingleNode('/t:Task/t:RegistrationInfo/t:Description',$ns)
    $exec = $definition.SelectSingleNode('/t:Task/t:Actions/t:Exec/t:Command',$ns)
    $argsNode = $definition.SelectSingleNode('/t:Task/t:Actions/t:Exec/t:Arguments',$ns)
    if ($before.Path -cne $path -or $before.Enabled -or $beforeState -ne 1 -or
        $null -eq $description -or $description.InnerText -cne "Winquora disposable CI fixture $id" -or
        $null -eq $exec -or $exec.InnerText -cne $command -or
        $null -eq $argsNode -or $argsNode.InnerText -cne "/d /c rem $marker" -or
        $before.GetInstances(0).Count -ne 0) { throw 'Unexpected fixture identity before inventory' }
    & $runner $path $command $marker
    if ($LASTEXITCODE -ne 0) { throw "Native startup task fixture failed with exit code $LASTEXITCODE" }
    $after = $folder.GetTask($name)
    if ($after.Path -cne $path -or $after.Xml -cne $beforeXml -or $after.Enabled -or
        $after.State -ne $beforeState -or $after.LastRunTime -ne $beforeLastRun -or
        $after.LastTaskResult -ne $beforeLastResult -or $after.GetInstances(0).Count -ne 0) {
        throw 'Task configuration or run observation changed during inventory'
    }
    Write-Output 'PASS hosted scheduled startup: exact XML and disabled/run observations unchanged'
} finally {
    try {
        if ($created) {
            $cleanup = $folder.GetTask($name)
            if (!$beforeXml -or $cleanup.Path -cne $path -or $cleanup.Xml -cne $beforeXml -or
                $cleanup.Enabled -or $cleanup.State -ne 1 -or $cleanup.GetInstances(0).Count -ne 0) {
                throw 'Fixture identity changed or unavailable; refusing task deletion'
            }
            $folder.DeleteTask($name, 0)
            Write-Output 'PASS hosted scheduled startup: verified fixture registration removed'
        }
    } finally {
        foreach ($item in @($cleanup,$after,$before,$registered,$folder,$service)) {
            if ($null -ne $item -and [Runtime.InteropServices.Marshal]::IsComObject($item)) {
                [void][Runtime.InteropServices.Marshal]::ReleaseComObject($item)
            }
        }
    }
}
