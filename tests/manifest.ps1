$ErrorActionPreference='Stop'
. (Join-Path (Split-Path $PSScriptRoot) 'packaging/sign-release.ps1')
function Assert-Rejected([scriptblock]$action) {
    try { & $action } catch { return }
    throw 'Expected a validation failure.'
}
# Ephemeral test-only key, never persisted to the Windows certificate store.
$rsa=[Security.Cryptography.RSA]::Create(2048)
try {
    $req=[Security.Cryptography.X509Certificates.CertificateRequest]::new('CN=Temporary WSM unit test',$rsa,[Security.Cryptography.HashAlgorithmName]::SHA256,[Security.Cryptography.RSASignaturePadding]::Pkcs1)
    $cert=$req.CreateSelfSigned([DateTimeOffset]::Now.AddMinutes(-2),[DateTimeOffset]::Now.AddMinutes(5))
    try {
        $pin=Get-CertificatePin $cert
        $content=[Text.Encoding]::UTF8.GetBytes('{"version":"1.0.0","assets":["installer","portable"]}')
        $encoded=New-ReleaseCms $content $cert
        Test-ReleaseCms $encoded $content $pin
        Assert-Rejected { Test-ReleaseCms $encoded $content ('0'*64) }
        Assert-Rejected { Test-ReleaseCms $encoded ([byte[]](1,2)) $pin }
        $corrupt=[byte[]]$encoded.Clone()
        $corrupt[$corrupt.Length-1]=$corrupt[$corrupt.Length-1] -bxor 1
        Assert-Rejected { Test-ReleaseCms $corrupt $content $pin }
        Assert-Rejected { Assert-Publisher ([Diagnostics.Process]::GetCurrentProcess().MainModule.FileName) ('0'*64) }
        'Passed CMS signing, pin, content, corruption and publisher rejection tests.'
    } finally {$cert.Dispose()}
} finally {$rsa.Dispose()}
