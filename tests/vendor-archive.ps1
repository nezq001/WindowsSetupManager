# Nonexecuting SFX extraction tests. These only exercise a synthetic archive in a temporary directory.
[CmdletBinding()]param([string]$ApplicationPath=(Join-Path (Split-Path $PSScriptRoot) 'build\WindowsSetupManager.exe'))
$ErrorActionPreference='Stop'
$assembly=[Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $ApplicationPath))
$type=$assembly.GetType('Wsm.VendorArchive',$true)
$binding=[Reflection.BindingFlags]'Static,NonPublic'
$extract=$type.GetMethod('Extract',$binding)
$parse=$type.GetMethod('Parse',$binding)
$tool=Join-Path ([IO.Path]::GetDirectoryName($assembly.Location)) 'extractor\7za.exe'
$folder=Join-Path ([IO.Path]::GetTempPath()) ('WSM-ArchiveTest-'+[guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $folder | Out-Null
function Assert-Invalid([scriptblock]$action,[string]$message) {
    $refused=$false
    try { & $action | Out-Null }
    catch { if($_.Exception.GetBaseException() -is [IO.InvalidDataException]) {$refused=$true} else {throw} }
    if(!$refused){throw $message}
}
function Append-Stream([string]$path,[IO.FileStream]$output) {
    $inputStream=[IO.File]::OpenRead($path)
    try{$inputStream.CopyTo($output)}finally{$inputStream.Dispose()}
}
try {
    $source=Join-Path $folder 'package'
    $nested=Join-Path $source 'Display.Driver'
    New-Item -ItemType Directory -Force $nested | Out-Null
    [IO.File]::WriteAllText((Join-Path $nested 'test.inf'),'Synthetic read-only INF')
    $archive=Join-Path $folder 'package.7z'
    & $tool a -t7z -y -bd $archive $source | Out-Null
    if($LASTEXITCODE -ne 0){throw 'Synthetic archive creation failed'}
    $fixture=Join-Path $folder 'package.exe'
    $payload=[IO.File]::Create($fixture)
    try {
        # Append the test archive to a genuine PE prefix. The prefix is deliberately never executed.
        Append-Stream $tool $payload
        Append-Stream $archive $payload
        # Mimics data following the archive, such as a PE certificate table.
        $payload.Write([byte[]](1,2,3,4),0,4)
    } finally {$payload.Dispose()}
    $destination=Join-Path $folder 'extracted'
    New-Item -ItemType Directory $destination | Out-Null
    $extract.Invoke($null,@([string]$fixture,[string]$destination))
    $text=[IO.File]::ReadAllText((Join-Path $destination 'package\Display.Driver\test.inf'))
    if($text -ne 'Synthetic read-only INF'){throw 'Extracted test content differs'}
    Assert-Invalid {$extract.Invoke($null,@([string]$fixture,[string]$destination))} 'Non-empty destination accepted'
    $empty=Join-Path $folder 'empty'
    New-Item -ItemType Directory $empty | Out-Null
    Assert-Invalid {$extract.Invoke($null,@([string]$archive,[string]$empty))} 'Non-PE archive accepted'
    # Use the exact technical records emitted by 7-Zip for a controlled malicious-metadata test.
    $header="--`nPath = synthetic.exe`nType = 7z`nOffset = 1024`nPhysical Size = 200`n----------`n"
    function Record([string]$name,[string]$length='10',[string]$attrs='A',[string]$encrypted='-'){
        return "Path = $name`nSize = $length`nAttributes = $attrs`nEncrypted = $encrypted`n`n"
    }
    foreach($name in @('..\outside.inf','C:\absolute.inf','CON.inf','a:stream','folder\..\outside.inf','a.\b.inf','\\server\share\x.inf')){
        $invalid=$header+(Record $name)
        Assert-Invalid {$parse.Invoke($null,@([string]$invalid,[string]$empty,[long]2048))} "Unsafe archive path accepted: $name"
    }
    foreach($invalid in @(
        ($header+(Record 'linked.inf' '10' 'AL')),
        ($header+(Record 'encrypted.inf' '10' 'A' '+')),
        ($header+(Record 'huge.inf' '13000000000')),
        ($header+(Record 'test.inf')+(Record 'TEST.inf')),
        ($header+(Record 'dir')+(Record 'dir\file.inf'))
    )){
        Assert-Invalid {$parse.Invoke($null,@([string]$invalid,[string]$empty,[long]2048))} 'Unsafe archive directory accepted'
    }
    Write-Output 'PASS nonexecuting PE/7z extraction, signed-SFX-style tail, invalid-path/link/size/duplicate rejects.'
} finally {
    [IO.Directory]::Delete($folder,$true)
}
