param([string[]]$Files,[string]$Pin,[string]$TimestampUrl)
$ErrorActionPreference='Stop'
$sha=[Security.Cryptography.SHA256]::Create()
try {
    $certs=@(Get-ChildItem Cert:\CurrentUser\My -CodeSigningCert | Where-Object {
        $_.HasPrivateKey -and [BitConverter]::ToString($sha.ComputeHash($_.RawData)).Replace('-','') -eq $Pin
    })
} finally { $sha.Dispose() }
if ($certs.Count -ne 1) { throw 'One pinned code signing certificate is required.' }
$tool=Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\signtool.exe" -ErrorAction SilentlyContinue |
    Sort-Object FullName -Descending | Select-Object -First 1
if (!$tool) {throw 'Windows SDK x64 SignTool is required.'}
$timeArgs=@()
if ($TimestampUrl) {
    if (([uri]$TimestampUrl).Scheme -ne 'https') {throw 'HTTPS timestamp URL required.'}
    $timeArgs=@('/tr',$TimestampUrl,'/td','SHA256')
} elseif ($env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or $certs[0].Subject -ne 'CN=Winquora CI Publisher') {
    throw 'Timestamp required for production signing.'
}
foreach ($file in $Files) {
    & $tool.FullName sign /sha1 $certs[0].Thumbprint /fd SHA256 @timeArgs $file
    if ($LASTEXITCODE) {throw "Signing failed for $file"}
    & $tool.FullName verify /pa /all $file
    if ($LASTEXITCODE) {throw "Signature verification failed for $file"}
    $signature=Get-AuthenticodeSignature -LiteralPath $file
    if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Thumbprint -ne $certs[0].Thumbprint -or
        ($TimestampUrl -and !$signature.TimeStamperCertificate)) {throw "Unexpected signing identity or timestamp for $file"}
}
