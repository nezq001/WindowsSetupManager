[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
$root=(Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$out=Join-Path $root 'build\extractor'
$release='https://github.com/ip7z/7zip/releases/download/26.06'
$exeHash='DD3757F31C97E33776F2590317D4FB12F2DA075DB3DBB1E3F94D0F2A01D84FFA'
$archiveHash='396C180F12D2247C24B0B1FCD482C6FC2A2700F61211FFEDE1061DD971F5E104'
$srcHash='E0364D39E8208557D939472C9A12D02ED1C12F45CA402E3B408BCAA63B36DD93'
$licenseHash='39D2187B942CC88818DD959E53C6B7DDDD152097A42061467C4D56050168D646'
$readmeHash='2C4FF75BFD65FB994B51D68F579B8D64BA9199C72B4CD88AF0103F8BEA390D03'
$lgplHash='20E50FE7AAE3E56378EBF0417D9DE904F55A0E61E4DF315333E632A4D3555D95'
$lgplSource=Join-Path $PSScriptRoot 'LGPL-2.1.txt'
$notice=@"
7-Zip Extra 26.06, unmodified standalone console x64 binary.
Copyright (C) 1999-2026 Igor Pavlov.
See License.txt and LGPL-2.1.txt. Corresponding upstream source: SOURCE.7z.
Official download page: https://www.7-zip.org/download.html
Binary release asset: $release/7z2606-extra.7z
Binary release SHA256: $archiveHash
7za.exe SHA256: $exeHash
Source release asset: $release/7z2606-src.7z
Source release SHA256: $srcHash
"@
$hashes=[ordered]@{
    '7za.exe'=$exeHash
    'License.txt'=$licenseHash
    'readme.txt'=$readmeHash
    'SOURCE.7z'=$srcHash
    'LGPL-2.1.txt'=$lgplHash
}
$names=@($hashes.Keys)+@('SOURCE.txt')
function Assert-Hash([string]$file,[string]$hash) {
    if ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $hash) {throw "7-Zip checksum mismatch: $file"}
}
Assert-Hash $lgplSource $lgplHash
function Test-Cache {
    if(!(Test-Path -LiteralPath $out)){return $false}
    if(((Get-Item -LiteralPath $out -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0){throw 'Extractor cache cannot be a reparse point'}
    foreach($item in Get-ChildItem -LiteralPath $out -Force){
        if($item.Name -notin $names -or $item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0){
            throw "Unexpected extractor cache entry: $($item.Name)"
        }
    }
    foreach($name in $hashes.Keys){
        $file=Join-Path $out $name
        if(!(Test-Path -LiteralPath $file -PathType Leaf) -or (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $hashes[$name]){
            return $false
        }
    }
    $noticeFile=Join-Path $out 'SOURCE.txt'
    if(!(Test-Path -LiteralPath $noticeFile -PathType Leaf)){return $false}
    return ((Get-Content -Raw -LiteralPath $noticeFile).Replace("`r`n","`n").TrimEnd() -ceq $notice.Replace("`r`n","`n").TrimEnd())
}
if(Test-Cache){
    Write-Output 'Verified cached 7-Zip Extra 26.06 and corresponding source.'
    return
}
# Every new build obtains the same pinned upstream release. No third-party installer is run.
$work=Join-Path $root ('build\extractor-fetch-'+[guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force $work | Out-Null
try {
    $extra=Join-Path $work 'extra.7z'
    $source=Join-Path $work 'SOURCE.7z'
    Invoke-WebRequest -UseBasicParsing -TimeoutSec 90 -Uri "$release/7z2606-extra.7z" -OutFile $extra
    Assert-Hash $extra $archiveHash
    Invoke-WebRequest -UseBasicParsing -TimeoutSec 90 -Uri "$release/7z2606-src.7z" -OutFile $source
    Assert-Hash $source $srcHash
    $tar=Join-Path $env:windir 'System32\tar.exe'
    & $tar -xf $extra -C $work 'x64/7za.exe' 'License.txt' 'readme.txt'
    if($LASTEXITCODE -ne 0){
        # Older Windows tar builds do not support the archive's LZMA codec.
        # Use the build host's installed 7-Zip, and still verify every output against the pinned hashes below.
        $host7zip=Join-Path $env:ProgramFiles '7-Zip\7z.exe'
        if(!(Test-Path -LiteralPath $host7zip -PathType Leaf) -or
            ((Get-Item -LiteralPath $host7zip -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)){
            throw '7-Zip build dependency extraction requires an LZMA-capable Windows tar or the installed Program Files 7-Zip tool.'
        }
        Write-Output 'Windows tar could not extract the verified archive; using the installed build-host 7-Zip.'
        & $host7zip x -y -bd "-o$work" $extra 'x64/7za.exe' 'License.txt' 'readme.txt' | Out-Host
        if($LASTEXITCODE -ne 0){throw '7-Zip build dependency extraction failed'}
    }
    Assert-Hash (Join-Path $work 'x64\7za.exe') $exeHash
    Assert-Hash (Join-Path $work 'License.txt') $licenseHash
    Assert-Hash (Join-Path $work 'readme.txt') $readmeHash
    # Verbatim, pinned text from https://www.gnu.org/licenses/old-licenses/lgpl-2.1.txt.
    # Keep it with the build inputs so release publication does not depend on GNU hosting uptime.
    $lgpl=Join-Path $work 'LGPL-2.1.txt'
    Copy-Item -LiteralPath $lgplSource -Destination $lgpl
    Assert-Hash $lgpl $lgplHash
    New-Item -ItemType Directory -Force $out | Out-Null
    foreach($name in @('License.txt','readme.txt','SOURCE.7z','LGPL-2.1.txt')){
        Copy-Item -LiteralPath (Join-Path $work $name) -Destination (Join-Path $out $name) -Force
    }
    Copy-Item -LiteralPath (Join-Path $work 'x64\7za.exe') -Destination (Join-Path $out '7za.exe') -Force
    $notice | Set-Content -LiteralPath (Join-Path $out 'SOURCE.txt') -Encoding UTF8
    if(!(Test-Cache)){throw 'Extractor cache failed final verification'}
    Write-Output 'Verified 7-Zip Extra 26.06 and corresponding source.'
} finally {
    # The path is a newly allocated child of this workspace's build directory.
    [IO.Directory]::Delete($work,$true)
}
