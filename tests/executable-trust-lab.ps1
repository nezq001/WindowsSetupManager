$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') { throw 'Disposable hosted runner required' }
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$app = Join-Path $root 'build\WindowsSetupManager.exe'
$runner = Join-Path $root 'build\ExecutableTrustLab.exe'
& (Join-Path $framework 'csc.exe') /nologo /utf8output /codepage:65001 /platform:x64 /target:exe "/r:$app" "/out:$runner" (Join-Path $PSScriptRoot 'ExecutableTrustLab.cs')
if ($LASTEXITCODE -ne 0) { throw 'Native signature fixture compilation failed' }
$system = [Environment]::SystemDirectory
$programFiles = [Environment]::GetFolderPath([Environment+SpecialFolder]::ProgramFiles)
$known = @('WindowsPowerShell\v1.0\powershell.exe','wusa.exe','dism.exe','cmd.exe','mmc.exe','reg.exe') | ForEach-Object { Join-Path $system $_ }
$known += Join-Path $programFiles 'PowerShell\7\pwsh.exe'
$signed = $null
foreach ($path in $known) {
    if (!(Test-Path -LiteralPath $path -PathType Leaf)) { continue }
    try {
        $cert = [Security.Cryptography.X509Certificates.X509Certificate2]::new([Security.Cryptography.X509Certificates.X509Certificate]::CreateFromSignedFile($path))
        try { if ($cert.Subject -match 'Microsoft') { $signed = $path; break } } finally { $cert.Dispose() }
    } catch [Security.Cryptography.CryptographicException] { }
}
if (!$signed) { throw 'No supported embedded-signed Microsoft executable fixture found' }
& $runner $signed
if ($LASTEXITCODE -ne 0) { throw "Native executable trust fixture failed with exit code $LASTEXITCODE" }
