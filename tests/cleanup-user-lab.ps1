# Run the public cleanup API only in a freshly created, disposable standard-user profile on a hosted Windows runner.
param([switch]$BlockNetwork,[switch]$SeparateVolume)
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') { throw 'Disposable hosted runner required' }
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$id = [Guid]::NewGuid().ToString('N')
$name = 'wsmci' + $id.Substring(0,12)
$folder = Join-Path $env:RUNNER_TEMP ('winquora-cleanup-lab-' + $id)
New-Item -ItemType Directory -Path $folder | Out-Null
$app = Join-Path $folder 'WindowsSetupManager.exe'
Copy-Item -LiteralPath (Join-Path $root 'build\WindowsSetupManager.exe') -Destination $app
$runner = Join-Path $folder 'CleanupPublicLab.exe'
& (Join-Path $framework 'csc.exe') /nologo /utf8output /codepage:65001 /platform:x64 /target:exe /r:System.IO.Compression.dll "/r:$app" "/out:$runner" (Join-Path $PSScriptRoot 'CleanupPublicLab.cs')
if ($LASTEXITCODE -ne 0) { throw 'Public cleanup fixture runner compilation failed' }
& $runner --assert-elevated-guard
if ($LASTEXITCODE -ne 0) { throw 'Elevated cleanup permission gate test failed' }
if (Get-LocalUser -Name $name -ErrorAction SilentlyContinue) { throw 'Fixture account already exists' }
$password = ConvertTo-SecureString ('aA9!' + [Guid]::NewGuid().ToString('N') + '!') -AsPlainText -Force
$account = New-LocalUser -Name $name -Password $password -Description 'Disposable Winquora standard-user CI fixture' -AccountExpires (Get-Date).AddHours(2)
$ruleName = 'Winquora-Cleanup-Fixture-Block-' + $id
$createdRule = $false
$volumeFixture = $null
$replacementFixture = $null
function Invoke-StandardUserFixture([string]$Arguments,[string]$Marker) {
    $start = [System.Diagnostics.ProcessStartInfo]::new()
    $start.FileName = $runner
    $start.Arguments = $Arguments
    $start.WorkingDirectory = $folder
    $start.UserName = $name
    $start.Domain = $env:COMPUTERNAME
    $start.Password = $password
    $start.LoadUserProfile = $true
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    # Let CreateProcessWithLogonW build the fixture account's own environment.
    # Copying the runner's environment would substitute its profile paths.
    $process = [System.Diagnostics.Process]::Start($start)
    try {
        $stdoutTask = $process.StandardOutput.ReadToEndAsync()
        $stderrTask = $process.StandardError.ReadToEndAsync()
        $null = $process.Handle
        if (!$process.WaitForExit(120000)) { $process.Kill(); $process.WaitForExit(); throw 'Standard-user cleanup lab timed out' }
        $stdout = $stdoutTask.GetAwaiter().GetResult()
        $stderr = $stderrTask.GetAwaiter().GetResult()
        if ($stdout) { Write-Output $stdout }
        if ($stderr) { Write-Output $stderr }
        if ($process.ExitCode -ne 0) { throw "Standard-user cleanup lab failed with exit code $($process.ExitCode)" }
        if ($stdout -notlike ('*PASS hosted standard-user cleanup: ' + $Marker + '*')) {
            throw 'Standard-user cleanup lab did not emit its verification result'
        }
    } finally { $process.Dispose() }
}
try {
    $users = Get-LocalGroup -SID ([System.Security.Principal.SecurityIdentifier]'S-1-5-32-545')
    if (-not (Get-LocalGroupMember -Group $users | Where-Object { $_.SID -eq $account.SID })) { Add-LocalGroupMember -Group $users -Member $account }
    $administrators = Get-LocalGroup -SID ([System.Security.Principal.SecurityIdentifier]'S-1-5-32-544')
    if (Get-LocalGroupMember -Group $administrators | Where-Object { $_.SID -eq $account.SID }) { throw 'Fixture unexpectedly belongs to Administrators' }
    $acl = Get-Acl -LiteralPath $folder
    $inherit = [System.Security.AccessControl.InheritanceFlags]::ContainerInherit -bor [System.Security.AccessControl.InheritanceFlags]::ObjectInherit
    $rights = [System.Security.AccessControl.FileSystemAccessRule]::new($account.SID,[System.Security.AccessControl.FileSystemRights]::ReadAndExecute,$inherit,
        [System.Security.AccessControl.PropagationFlags]::None,[System.Security.AccessControl.AccessControlType]::Allow)
    $acl.AddAccessRule($rights)
    Set-Acl -LiteralPath $folder -AclObject $acl
    foreach ($file in @($app,$runner)) {
        $fileAcl = Get-Acl -LiteralPath $file
        $fileAcl.AddAccessRule([System.Security.AccessControl.FileSystemAccessRule]::new($account.SID,[System.Security.AccessControl.FileSystemRights]::ReadAndExecute,[System.Security.AccessControl.AccessControlType]::Allow))
        Set-Acl -LiteralPath $file -AclObject $fileAcl
    }
    # Alternate-credential processes deliberately receive their own profile environment.
    # Bind the hosted launcher, fixture GUID and isolated account SID in a read-only marker.
    $markerPath = Join-Path $folder 'hosted-fixture.id'
    $markerBytes = [Text.UTF8Encoding]::new($false).GetBytes("$id|$($account.SID.Value)")
    $markerFile = [IO.FileStream]::new($markerPath, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
    try { $markerFile.Write($markerBytes,0,$markerBytes.Length); $markerFile.Flush($true) } finally { $markerFile.Dispose() }
    if ($BlockNetwork) {
        if (Get-NetFirewallRule -Name $ruleName -ErrorAction SilentlyContinue) { throw 'Unexpected existing fixture firewall rule' }
        New-NetFirewallRule -Name $ruleName -DisplayName 'Disposable Winquora cleanup fixture outbound block' `
            -Program $runner -Direction Outbound -Action Block -Enabled True -Profile Any | Out-Null
        $createdRule = $true
        $rule = Get-NetFirewallRule -PolicyStore ActiveStore -Name $ruleName
        $application = Get-NetFirewallApplicationFilter -AssociatedNetFirewallRule $rule
        if ($rule.Enabled -ne 'True' -or $rule.Direction -ne 'Outbound' -or $rule.Action -ne 'Block' -or $application.Program -ine $runner) {
            throw 'Active fixture-only outbound rule did not match the requested policy'
        }
        Write-Output 'PASS: outbound block rule verified for the standard-user cleanup fixture executable.'
    }
    if ($SeparateVolume) {
        . (Join-Path $PSScriptRoot 'cleanup-volume-fixture.ps1')
        $volumeFixture = New-CleanupFixtureVolume $folder $id $account.SID
        Invoke-StandardUserFixture "$name $id prepare $($volumeFixture.Root) --hosted-vhd-fixture" 'separate-volume journal binds distinct original and archive native volume identities'
        Dismount-CleanupFixtureVolume $volumeFixture
        Invoke-StandardUserFixture "$name $id offline $($volumeFixture.Root) --hosted-vhd-fixture" 'public restoration does not fall back to another archive location'
        $replacementId = [Guid]::NewGuid().ToString('N')
        $replacementFixture = New-CleanupFixtureVolume $folder $replacementId $account.SID
        if ($replacementFixture.VolumeUniqueId -eq $volumeFixture.VolumeUniqueId) { throw 'Replacement image unexpectedly has the same volume identity' }
        $replacementRoot = Set-CleanupFixtureLetter $replacementFixture ($volumeFixture.Root.Substring(0,1))
        Invoke-StandardUserFixture "$name $id replaced $replacementRoot --hosted-vhd-fixture" 'lookalike archive on a different volume at the original drive letter ignored'
        Dismount-CleanupFixtureVolume $replacementFixture
        Remove-Item -LiteralPath $replacementFixture.ImagePath -Force
        $replacementFixture = $null
        $newRoot = Mount-CleanupFixtureVolumeAtNewLetter $volumeFixture
        Invoke-StandardUserFixture "$name $id restore $newRoot --hosted-vhd-fixture" 'separate-volume fixture finalized'
    } else {
        Invoke-StandardUserFixture "$name $id" 'disposable file fixture finalized'
        Invoke-StandardUserFixture "$name $id startup-folder-prepare" 'Startup folder durable backup prepared for next process'
        Invoke-StandardUserFixture "$name $id startup-folder-restore" 'Startup folder cross-process restoration finalized'
    }
} finally {
    try {
        try {
            if ($replacementFixture) {
                Dismount-CleanupFixtureVolume $replacementFixture
                Remove-Item -LiteralPath $replacementFixture.ImagePath -Force
            }
        } finally {
            if ($volumeFixture) {
                Dismount-CleanupFixtureVolume $volumeFixture
                Remove-Item -LiteralPath $volumeFixture.ImagePath -Force
            }
        }
    } finally {
        try { if ($createdRule) { Remove-NetFirewallRule -Name $ruleName } }
        finally { Remove-LocalUser -SID $account.SID; $password.Dispose() }
    }
}
