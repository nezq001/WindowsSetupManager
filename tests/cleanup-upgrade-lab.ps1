param([Parameter(Mandatory)][ValidateSet('11','15','20','23','24','26','28')][string]$Release)
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') { throw 'GitHub-hosted runner required' }
$hash = @{
    '11' = '6abca47016b0f80668121555bf2e81568a6e58af13c155cc7774816a5be9e173'
    '15' = '3d6c8dddaceb13a60a3160c0ef45871f24a51222ce3aeef561c49c9164254b31'
    '20' = 'f812d779c1e936a89ed8de362a6f861f8086156df0eee2b65035daf2465aaaa0'
    '23' = '8cb74ce20dea8c3da58aa71e999fd554983982b9d7bcd808cd0dc285631883e4'
    '24' = 'ae7cfba967b508cc78b44d7ee3abf0352ef541498e4ec45e9ecadc6352d35f58'
    '26' = 'ecb3c41b0f2c76ccc6f8efb7dc756190ca10ccb875331f48757b9b182718409c'
    '28' = 'e903078d3a4b32cb1f3ac9e3b3be0f906ad02f3ead9c77359515413294fe6cef'
}
$startupFolderReleases = @('23','24','26','28')
$id = [Guid]::NewGuid().ToString('N')
$name = 'wsmci' + $id.Substring(0,12)
$folder = Join-Path $env:RUNNER_TEMP "cleanup-upgrade-$id"
$old = New-Item -ItemType Directory -Path (Join-Path $folder 'legacy') -Force
$new = New-Item -ItemType Directory -Path (Join-Path $folder 'candidate')
$archive = Join-Path $folder 'portable.zip'
Invoke-WebRequest -UseBasicParsing -Uri "https://github.com/nezq001/WindowsSetupManager/releases/download/v0.1.0-alpha.$Release/WindowsSetupManager-Portable-x64.zip" -OutFile $archive
if ((Get-FileHash -LiteralPath $archive).Hash -ine $hash[$Release]) { throw 'Published ZIP hash mismatch' }
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [IO.Compression.ZipFile]::OpenRead($archive)
try {
    [IO.Compression.ZipFileExtensions]::ExtractToFile($zip.GetEntry('WindowsSetupManager.exe'), (Join-Path $old.FullName 'WindowsSetupManager.exe'))
} finally { $zip.Dispose() }
Copy-Item -LiteralPath (Join-Path $PSScriptRoot '../build/WindowsSetupManager.exe') -Destination $new.FullName
foreach ($dir in @($old,$new)) {
    $flags = @()
    if ($dir.Name -eq 'legacy') { $flags += '/define:LEGACY' }
    if ($dir.Name -eq 'legacy' -and $Release -eq '20') { $flags += '/define:LEGACY20' }
    if ($dir.Name -eq 'legacy' -and $Release -in $startupFolderReleases) { $flags += '/define:LEGACY_STARTUP_FOLDER' }
    $app = Join-Path $dir.FullName 'WindowsSetupManager.exe'
    $runner = Join-Path $dir.FullName 'CleanupUpgradeLab.exe'
    & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /platform:x64 @flags "/r:$app" "/out:$runner" (Join-Path $PSScriptRoot 'CleanupUpgradeLab.cs')
    if ($LASTEXITCODE -ne 0) { throw 'Fixture compilation failed' }
}
$password = ConvertTo-SecureString ('aA9!' + [Guid]::NewGuid().ToString('N')) -AsPlainText -Force
$account = New-LocalUser -Name $name -Password $password -AccountExpires (Get-Date).AddHours(2)
try {
    $users = Get-LocalGroup -SID ([Security.Principal.SecurityIdentifier]'S-1-5-32-545')
    if (!(Get-LocalGroupMember -Group $users | Where-Object SID -eq $account.SID)) { Add-LocalGroupMember -Group $users -Member $account }
    $admins = Get-LocalGroup -SID ([Security.Principal.SecurityIdentifier]'S-1-5-32-544')
    if (Get-LocalGroupMember -Group $admins | Where-Object SID -eq $account.SID) { throw 'Isolated standard account required' }
    $markerPath = Join-Path $folder 'hosted-fixture.id'
    [IO.File]::WriteAllText($markerPath,"$id|$($account.SID.Value)",[Text.UTF8Encoding]::new($false))
    & icacls.exe $folder /grant ("*" + $account.SID.Value + ':(OI)(CI)RX') /T | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Cannot grant read access to fixture' }
    foreach ($dir in @($old,$new)) {
        $start = New-Object Diagnostics.ProcessStartInfo
        $start.FileName = Join-Path $dir.FullName 'CleanupUpgradeLab.exe'
        $start.WorkingDirectory = $dir.FullName
        $start.Arguments = "$name $id $Release"
        $start.UserName = $name
        $start.Domain = $env:COMPUTERNAME
        $start.Password = $password
        $start.LoadUserProfile = $true
        $start.UseShellExecute = $false
        $start.CreateNoWindow = $true
        $start.RedirectStandardOutput = $true
        $start.RedirectStandardError = $true
        $process = [Diagnostics.Process]::Start($start)
        try {
            $stdout = $process.StandardOutput.ReadToEndAsync()
            $stderr = $process.StandardError.ReadToEndAsync()
            $null = $process.Handle
            if (!$process.WaitForExit(120000)) { $process.Kill(); $process.WaitForExit(); throw 'Cleanup upgrade phase timed out' }
            $output = $stdout.GetAwaiter().GetResult()
            $errors = $stderr.GetAwaiter().GetResult()
            if ($output) { Write-Output $output }
            if ($errors) { Write-Output $errors }
            if ($process.ExitCode -ne 0) { throw "Cleanup upgrade failed in $($dir.Name) with $($process.ExitCode)" }
            $marker = if ($dir.Name -eq 'legacy') { "PASS alpha.$Release created its own cleanup journal and archive." } else { "PASS alpha.$Release backup restored with exact bytes and timestamps." }
            if (!$output.Contains($marker)) { throw "Cleanup upgrade verification marker missing for $($dir.Name)" }
            if ($dir.Name -eq 'candidate' -and !$output.Contains("PASS alpha.$Release original private backup root supports candidate exclusion creation and removal.")) {
                throw 'Upgraded private exclusion store verification marker missing'
            }
            if ($dir.Name -eq 'candidate' -and !$output.Contains("PASS alpha.$Release legacy Run registry journal restored exact unexpanded value and type.")) {
                throw 'Upgraded Run registry journal verification marker missing'
            }
            if ($dir.Name -eq 'candidate' -and $Release -eq '20' -and !$output.Contains('PASS alpha.20 published exclusion record reopened and removed by the candidate.')) {
                throw 'Published exclusion record compatibility marker missing'
            }
            if ($dir.Name -eq 'candidate' -and $Release -in $startupFolderReleases -and !$output.Contains("PASS alpha.$Release published Startup Folder records recovered with exact bytes, times and ACL.")) {
                throw 'Published Startup Folder journal compatibility marker missing'
            }
            if ($dir.Name -eq 'candidate' -and $Release -in $startupFolderReleases -and !$output.Contains("PASS alpha.$Release published torn cleanup marker finalized without replacing original.")) {
                throw 'Published cleanup marker finalization compatibility marker missing'
            }
        } finally { $process.Dispose() }
    }
} finally {
    Remove-LocalUser -SID $account.SID
    $password.Dispose()
}
