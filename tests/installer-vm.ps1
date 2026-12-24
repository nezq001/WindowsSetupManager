# Run only on disposable GitHub-hosted Windows runners.
param(
    [switch]$PortableOnly,
    [string]$PublishedTag,
    [string]$SetupSha256,
    [string]$PortableSha256,
    [string]$UpgradeFromTag,
    [string]$PreviousSetupSha256
)
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') { throw "Disposable hosted runner required" }
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$install = Join-Path $env:ProgramFiles 'Windows Setup Manager'
$packageDirectory = Join-Path $root 'dist'
$expectedDirectory = Join-Path $root 'build'
$published = ![string]::IsNullOrEmpty($PublishedTag)
$signedRelease = $PublishedTag -ceq 'v1.2.0'
$current = !$published -or $signedRelease
if($PublishedTag -ceq 'v1.1.0' -and ($SetupSha256 -ne 'c0b8c9e4e4b7bf31e4858e2d8aaac3fdcfafc464ab1e1ab951c6b4b4183e538d' -or $PortableSha256 -ne '9448d1545d476b0e188394037f3f29daae7fecbf4cad19b90bc8001909f40003')){throw 'Pinned 1.1.0 packages required'}
$upgrade = ![string]::IsNullOrEmpty($UpgradeFromTag)
$setupName = 'WindowsSetupManager-Setup-x64.exe'
$portableName = 'WindowsSetupManager-Portable-x64.zip'
if($current){$setupName='Winluma-Setup-x64.exe';$portableName='Winluma-Portable-x64.zip'}
$previousName='WindowsSetupManager-Setup-x64.exe'
$validSource = if ($signedRelease) { $UpgradeFromTag -ceq 'v1.1.0' -and $PreviousSetupSha256 -eq 'c0b8c9e4e4b7bf31e4858e2d8aaac3fdcfafc464ab1e1ab951c6b4b4183e538d'
} elseif ($PublishedTag -eq 'v1.1.0') { $UpgradeFromTag -ceq 'v1.0.0' -and
    $PreviousSetupSha256 -ceq '389fe014957d5908b458704dea38c7e0d32fb1bd8317677854378226c9b4fe4f'
} else { $UpgradeFromTag -cmatch '^v(?:0\.1\.0-alpha|1\.0\.0-rc)\.[0-9]+$' }
if ($upgrade -and (!$published -or $PortableOnly -or !$validSource -or
    $PreviousSetupSha256 -cnotmatch '^[0-9a-f]{64}$')) { throw 'A verified earlier release installer is required for upgrade acceptance' }
if ($published) {
    if ($env:GITHUB_REPOSITORY -cne 'nezq001/WindowsSetupManager' -or $PublishedTag -cnotmatch '^v(?:(?:0\.1\.0-alpha|1\.0\.0-rc)\.[0-9]+|1\.0\.0|1\.1\.0|1\.2\.0)$' -or
        $SetupSha256 -cnotmatch '^[0-9a-f]{64}$' -or $PortableSha256 -cnotmatch '^[0-9a-f]{64}$') {
        throw 'Exact published source and both verified package checksums are required'
    }
    if ($upgrade -and !$signedRelease -and $PublishedTag -notin @('v1.0.0','v1.1.0')) {
        $sameChannel = $PublishedTag.Split('-')[0] -eq $UpgradeFromTag.Split('-')[0]
        if ((!$sameChannel -and $UpgradeFromTag.Contains('-rc.')) -or
            ($sameChannel -and [int]($UpgradeFromTag.Split('.')[-1]) -ge [int]($PublishedTag.Split('.')[-1]))) {
            throw 'Upgrade source must precede the target.'
        }
    }
    $os = Get-CimInstance -ClassName Win32_OperatingSystem
    if ($os.ProductType -ne 1 -or [int]$os.BuildNumber -lt 22000) { throw 'Windows 11 client required' }
    $metadata = gh release view $PublishedTag --repo $env:GITHUB_REPOSITORY --json tagName,isPrerelease,isDraft
    if ($LASTEXITCODE -ne 0) { throw 'Published release metadata unavailable' }
    $release = $metadata | ConvertFrom-Json
    if ($release.tagName -cne $PublishedTag -or $release.isDraft -or
        ($PublishedTag.Contains('-') -ne $release.isPrerelease)) { throw 'Unexpected published release metadata' }
    $packageDirectory = Join-Path $env:RUNNER_TEMP ('winluma-published-' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $packageDirectory | Out-Null
    gh release download $PublishedTag --repo $env:GITHUB_REPOSITORY --dir $packageDirectory --pattern $setupName --pattern $portableName --pattern SHA256SUMS.txt
    if ($LASTEXITCODE -ne 0) { throw 'Published release assets could not be downloaded' }
    if ($signedRelease) {
        $publisher=$env:WINLUMA_PUBLISHER_SHA256
        $signer=$env:WINLUMA_MANIFEST_SHA256
        if($publisher -notmatch '^[a-f0-9]{64}$' -or $signer -notmatch '^[a-f0-9]{64}$' -or $signer -eq $publisher) {
            throw 'Configure independent certificate pins in repository variables before testing v1.2.0.'
        }
        gh release download $PublishedTag --repo $env:GITHUB_REPOSITORY --dir $packageDirectory --pattern release-manifest.p7m
        if($LASTEXITCODE){throw 'Missing signed release manifest.'}
        & "$root\packaging\sign-release.ps1" -Mode Verify -Directory $packageDirectory -Version $PublishedTag.Substring(1) -PublisherPin $publisher -ManifestPin $signer
        $signature=Get-AuthenticodeSignature -LiteralPath (Join-Path $packageDirectory $setupName)
        if(!$signature.TimeStamperCertificate -or $signature.SignerCertificate.Subject -eq $signature.SignerCertificate.Issuer) {
            throw 'A timestamped production signature is required.'
        }
    }
    $expectedChecksums = @{ $setupName = $SetupSha256; $portableName = $PortableSha256 }
    $manifest = @(Get-Content -LiteralPath (Join-Path $packageDirectory 'SHA256SUMS.txt'))
    if ($manifest.Count -ne 2) { throw 'Both published checksums are required' }
    foreach ($name in @($setupName,$portableName)) {
        $expected = $expectedChecksums[$name]
        $actual = (Get-FileHash -Algorithm SHA256 -LiteralPath (Join-Path $packageDirectory $name)).Hash.ToLowerInvariant()
        if ($manifest -cnotcontains "$expected  $name" -or $actual -cne $expected) { throw "Published checksum mismatch for $name" }
    }
    if ($upgrade) {
        $previousDirectory = New-Item -ItemType Directory -Path (Join-Path $packageDirectory 'previous')
        gh release download $UpgradeFromTag --repo $env:GITHUB_REPOSITORY --dir $previousDirectory.FullName --pattern $previousName --pattern SHA256SUMS.txt
        if ($LASTEXITCODE -ne 0) { throw 'Previous published installer could not be downloaded' }
        $previousSetup = Join-Path $previousDirectory.FullName $previousName
        $previousManifest = @(Get-Content -LiteralPath (Join-Path $previousDirectory.FullName 'SHA256SUMS.txt'))
        if ($previousManifest -cnotcontains "$PreviousSetupSha256  $previousName" -or
            (Get-FileHash -Algorithm SHA256 -LiteralPath $previousSetup).Hash.ToLowerInvariant() -cne $PreviousSetupSha256 -or
            (Get-Item -LiteralPath $previousSetup).VersionInfo.ProductVersion.Trim() -cne $UpgradeFromTag.Substring(1)) {
            throw 'Previous installer checksum or version mismatch'
        }
    }
    Write-Output ('Published package checksums verified on Windows 11 build {0}, {1}.' -f $os.BuildNumber,[Runtime.InteropServices.RuntimeInformation]::OSArchitecture)
}
$setup = Join-Path $packageDirectory $setupName
$portable = Join-Path $env:RUNNER_TEMP ('winluma-portable-' + [Guid]::NewGuid().ToString('N'))
Expand-Archive -LiteralPath (Join-Path $packageDirectory $portableName) -DestinationPath $portable
$portableExe = Join-Path $portable 'WindowsSetupManager.exe'
if (Test-Path (Join-Path $portable 'Wsm.DriverHost.exe')) { throw 'Portable unexpectedly contains privileged broker' }
if ($published) {
    $expectedDirectory = $portable
    $version = $PublishedTag.Substring(1)
    foreach ($file in @($setup,$portableExe)) {
        if ((Get-Item -LiteralPath $file).VersionInfo.ProductVersion.Trim() -cne $version) { throw 'Published artifact version mismatch' }
    }
}
function Wait-Tool($file, $arguments) {
    $p = Start-Process -FilePath $file -ArgumentList $arguments -WindowStyle Hidden -PassThru
    try {
        if (!$p.WaitForExit(120000) -or $p.ExitCode -ne 0) { throw ("Installation test failed: " + $file) }
    } finally {
        if (!$p.HasExited) { $p.Kill(); $p.WaitForExit() }
        $p.Dispose()
    }
}
if (!$PortableOnly) {
    if ($published -and (Test-Path -LiteralPath $install)) { throw 'Empty installation directory required for published-client acceptance' }
    $setupArguments = @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART',('/DIR="' + $install + '"'))
    $exe = Join-Path $install 'WindowsSetupManager.exe'
    if ($upgrade) {
        Wait-Tool $previousSetup $setupArguments
        if ((Get-Item -LiteralPath $exe).VersionInfo.ProductVersion.Trim() -cne $UpgradeFromTag.Substring(1)) { throw 'Previous package installation mismatch' }
        $appData = Join-Path ([Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)) 'WindowsSetupManager'
        New-Item -ItemType Directory -Path $appData -Force | Out-Null
        $fixture = Join-Path $appData ('hosted-upgrade-fixture-' + [Guid]::NewGuid().ToString('N') + '.txt')
        [IO.File]::WriteAllText($fixture,'disposable upgrade fixture')
        $fixtureHash = (Get-FileHash -LiteralPath $fixture).Hash
    }
    Wait-Tool $setup $setupArguments
    if ($upgrade -and (Get-FileHash -LiteralPath $fixture).Hash -cne $fixtureHash) { throw 'In-place upgrade changed the existing local data fixture' }
    if ((Get-FileHash $exe).Hash -ne (Get-FileHash (Join-Path $expectedDirectory 'WindowsSetupManager.exe')).Hash) {throw 'Installed executable hash mismatch'}
    $broker = Join-Path $install 'Wsm.DriverHost.exe'
    if ($signedRelease) {
        foreach($installedFile in @($exe,$broker,(Join-Path $install "Wsm.Update-$version.exe"))){
            $signature=Get-AuthenticodeSignature -LiteralPath $installedFile
            if ($signature.Status -ne 'Valid' -or !$signature.TimeStamperCertificate -or
                $signature.SignerCertificate.GetCertHashString([Security.Cryptography.HashAlgorithmName]::SHA256) -ne $publisher -or
                (Get-Item $installedFile).VersionInfo.ProductVersion -cne $version) {
                throw "Installed release identity mismatch: $installedFile"
            }
        }
    }
    if (!$published -and (Get-FileHash $broker).Hash -ne (Get-FileHash (Join-Path $expectedDirectory 'Wsm.DriverHost.exe')).Hash) {throw 'Installed broker hash mismatch'}
    foreach($file in Get-ChildItem (Join-Path $expectedDirectory 'extractor') -File){
        if((Get-FileHash (Join-Path $install ("extractor\"+$file.Name))).Hash -ne (Get-FileHash $file.FullName).Hash){throw "Installed extractor file mismatch"}
    }
    $invalid = Start-Process -FilePath $broker -ArgumentList @('install','invalid') -WindowStyle Hidden -Wait -PassThru
    if ($invalid.ExitCode -ne 87) {throw 'Broker accepted invalid selection'}
    $invalidVendor = Start-Process -FilePath $broker -ArgumentList @("stage-vendor","invalid") -WindowStyle Hidden -Wait -PassThru
    if ($invalidVendor.ExitCode -ne 87) {throw "Broker accepted invalid vendor ticket"}
    $invalidBatch = Start-Process -FilePath $broker -ArgumentList @("batch-backup","invalid") -WindowStyle Hidden -Wait -PassThru
    if ($invalidBatch.ExitCode -ne 87) {throw "Broker accepted invalid backup batch ticket"}
    $invalidMixed = Start-Process -FilePath $broker -ArgumentList @("batch-update","invalid") -WindowStyle Hidden -Wait -PassThru
    if ($invalidMixed.ExitCode -ne 87) {throw "Broker accepted invalid mixed driver update ticket"}
    if ((Get-Item $exe).VersionInfo.ProductVersion -cne (Get-Item $broker).VersionInfo.ProductVersion) {throw 'UI and broker release versions differ'}
    $p = Start-Process -FilePath $exe -PassThru -WindowStyle Hidden
    try {
        if (!$p.WaitForInputIdle(30000) -or $p.HasExited) {throw 'Installed UI startup failed'}
    } finally { if (!$p.HasExited) { $p.Kill(); $p.WaitForExit() } }
    Wait-Tool (Join-Path $install 'unins000.exe') @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART')
    if (Test-Path $exe) {throw 'Uninstall left the application executable behind'}
    if ($upgrade) {
        if ((Get-FileHash -LiteralPath $fixture).Hash -cne $fixtureHash) { throw 'Uninstallation changed the existing local data fixture' }
        [IO.File]::Delete($fixture)
        Write-Output "Published in-place upgrade $UpgradeFromTag to $PublishedTag and local data fixture preservation passed"
    }
    Write-Output 'Installed hash, desktop startup and uninstallation passed'
}

if (!$published) {
    if ((Get-FileHash $portableExe).Hash -ne (Get-FileHash (Join-Path $expectedDirectory 'WindowsSetupManager.exe')).Hash) {throw 'Portable executable hash mismatch'}
    foreach($file in Get-ChildItem (Join-Path $expectedDirectory 'extractor') -File){
        if((Get-FileHash (Join-Path $portable ('extractor\'+$file.Name))).Hash -ne (Get-FileHash $file.FullName).Hash){throw 'Portable extractor file mismatch'}
    }
}
$p = Start-Process -FilePath $portableExe -PassThru -WindowStyle Hidden
try {
    if (!$p.WaitForInputIdle(30000) -or $p.HasExited) {throw 'Portable UI startup failed'}
} finally { if (!$p.HasExited) { $p.Kill(); $p.WaitForExit() } }
Write-Output 'Portable hashes, extractor, no privileged broker and desktop startup passed'
if ($published) {
    & (Join-Path $PSScriptRoot 'ui-smoke.ps1') -ApplicationPath $portableExe
    Write-Output 'Published executable passed bilingual UI navigation and read-only selection tests'
}
