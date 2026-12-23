[CmdletBinding()]
param(
    [ValidateSet('Sign','Verify')][string]$Mode='Verify',
    [string]$Directory,
    [string]$Version,
    [string]$ManifestPin,
    [string]$PublisherPin
)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Security
Add-Type -AssemblyName System.IO.Compression.FileSystem

function Get-CertificatePin($certificate) {
    $sha=[Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($sha.ComputeHash($certificate.RawData)).Replace('-','') } finally { $sha.Dispose() }
}

function New-ReleaseCms([byte[]]$content,$certificate) {
    $cms=New-Object Security.Cryptography.Pkcs.SignedCms (,(New-Object Security.Cryptography.Pkcs.ContentInfo (,$content)))
    $signer=New-Object Security.Cryptography.Pkcs.CmsSigner $certificate
    $signer.DigestAlgorithm=New-Object Security.Cryptography.Oid '2.16.840.1.101.3.4.2.1'
    $signer.IncludeOption='EndCertOnly'
    $cms.ComputeSignature($signer,$true)
    return ,$cms.Encode()
}

function Test-ReleaseCms([byte[]]$encoded,[byte[]]$expected,[string]$pin) {
    if($encoded.Length -gt 131072){throw 'Oversized manifest.'}
    $cms=New-Object Security.Cryptography.Pkcs.SignedCms
    $cms.Decode($encoded)
    if($cms.Detached -or $cms.SignerInfos.Count -ne 1){throw 'Expected one attached CMS signature.'}
    $signer=$cms.SignerInfos[0]
    if($signer.DigestAlgorithm.Value -ne '2.16.840.1.101.3.4.2.1' -or (Get-CertificatePin $signer.Certificate) -ne $pin){throw 'Unexpected manifest signer or digest.'}
    $cms.CheckSignature($true)
    if([Convert]::ToBase64String($cms.ContentInfo.Content) -cne [Convert]::ToBase64String($expected)){throw 'Manifest differs from expected release.'}
}

function Assert-Publisher([string]$file,[string]$pin) {
    $signature=Get-AuthenticodeSignature -LiteralPath $file
    if($signature.Status -ne 'Valid' -or $signature.SignatureType -ne 'Authenticode' -or (Get-CertificatePin $signature.SignerCertificate) -ne $pin){throw "Authenticode publisher verification failed: $file"}
}

function Invoke-ReleasePreflight {
    if($Version -cnotmatch '^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(?:-(alpha|beta|rc)\.(0|[1-9][0-9]*))?$'){throw 'Expected a stable version or numbered alpha, beta or rc.'}
    foreach($pin in @($ManifestPin,$PublisherPin)){if($pin -notmatch '^[a-f0-9]{64}$'){throw 'Expected administrator-supplied SHA-256 certificate pin.'}}
    $root=(Resolve-Path -LiteralPath $Directory).ProviderPath
    $names=@('WindowsSetupManager-Setup-x64.exe','WindowsSetupManager-Portable-x64.zip')
    $setup=Join-Path $root $names[0]
    Assert-Publisher $setup $PublisherPin
    if([Diagnostics.FileVersionInfo]::GetVersionInfo($setup).ProductVersion.Trim() -cne $Version){throw 'Installer ProductVersion differs from requested version.'}
    $zip=[IO.Compression.ZipFile]::OpenRead((Join-Path $root $names[1]))
    $tmp=Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString() + '.exe')
    try {
        $entries=@($zip.Entries | ForEach-Object {$_.FullName})
        $expectedEntries=@('WindowsSetupManager.exe','README.md','README.en.md','branding/Winquora.png','branding/Winquora.ico','LICENSE',
            'extractor/7za.exe','extractor/License.txt','extractor/readme.txt','extractor/LGPL-2.1.txt','extractor/SOURCE.txt','extractor/SOURCE.7z')
        $actualFiles=@($zip.Entries | Where-Object { $_.Name -ne '' } | ForEach-Object { $_.FullName.Replace('\','/') })
        if(($actualFiles.Count -ne $expectedEntries.Count) -or (@(Compare-Object -CaseSensitive $expectedEntries $actualFiles).Count -ne 0)){throw 'Unexpected portable contents.'}
        $extractorEntry=$zip.Entries | Where-Object { $_.FullName.Replace('\','/') -ceq 'extractor/7za.exe' }
        $stream=$extractorEntry.Open()
        try {
            $sha=[Security.Cryptography.SHA256]::Create()
            try { $digest=[BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-','') } finally { $sha.Dispose() }
            if($digest -ne 'DD3757F31C97E33776F2590317D4FB12F2DA075DB3DBB1E3F94D0F2A01D84FFA'){throw 'Unexpected bundled extractor hash.'}
        } finally { $stream.Dispose() }
        $entry=$zip.GetEntry('WindowsSetupManager.exe')
        if($entry.Length -lt 1 -or $entry.Length -gt 268435456){throw 'Unexpected executable size.'}
        [IO.Compression.ZipFileExtensions]::ExtractToFile($entry,$tmp,$false)
        Assert-Publisher $tmp $PublisherPin
    } finally {
        $zip.Dispose()
        if([IO.File]::Exists($tmp)){[IO.File]::Delete($tmp)}
    }

    $assets=@(foreach($name in $names){
        $file=Get-Item -LiteralPath (Join-Path $root $name)
        [ordered]@{name=$name;size=$file.Length;sha256=(Get-FileHash -LiteralPath $file.FullName).Hash.ToLowerInvariant()}
    })
    $expected=[Text.Encoding]::UTF8.GetBytes(([ordered]@{schema=1;version=$Version;architecture='x64';assets=$assets} | ConvertTo-Json -Compress -Depth 4))
    $path=Join-Path $root 'release-manifest.p7m'
    $checksums=($assets | ForEach-Object {"$($_.sha256)  $($_.name)"}) -join "`n"
    if($Mode -eq 'Sign'){
        $certs=@(Get-ChildItem Cert:\CurrentUser\My | Where-Object {$_.HasPrivateKey -and (Get-CertificatePin $_) -eq $ManifestPin})
        if($certs.Count -ne 1){throw 'Expected one existing release certificate with a private key.'}
        $encoded=New-ReleaseCms $expected $certs[0]
        Test-ReleaseCms $encoded $expected $ManifestPin
        [IO.File]::WriteAllBytes($path,$encoded)
        [IO.File]::WriteAllText((Join-Path $root 'SHA256SUMS.txt'),$checksums+"`n",(New-Object Text.UTF8Encoding $false))
    }
    if((Get-Item -LiteralPath $path).Length -gt 131072){throw 'Oversized manifest.'}
    Test-ReleaseCms ([IO.File]::ReadAllBytes($path)) $expected $ManifestPin
    if(([IO.File]::ReadAllText((Join-Path $root 'SHA256SUMS.txt'))).Replace("`r`n","`n").TrimEnd("`n") -cne $checksums){throw 'Checksum list mismatch.'}
    Write-Output "Verified $Version (x64)."
}
if($MyInvocation.InvocationName -ne '.'){Invoke-ReleasePreflight}
