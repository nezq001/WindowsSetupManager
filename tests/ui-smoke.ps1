# Requires an interactive x64 Windows desktop. Builds the test runner in a private temp directory.
param([string]$ApplicationPath = (Join-Path $PSScriptRoot '..\build\WindowsSetupManager.exe'))
$ErrorActionPreference = 'Stop'
$application = Get-Item -LiteralPath $ApplicationPath
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$folder = Join-Path ([IO.Path]::GetTempPath()) ("wsm-ui-test-" + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $folder | Out-Null
$runner = Join-Path $folder 'UiSmoke.exe'
$copy = Join-Path $folder ($application.BaseName + '.exe')
try {
    Copy-Item -LiteralPath $application.FullName -Destination $copy
    $references = @('WindowsBase','PresentationCore','PresentationFramework') | ForEach-Object { "/r:$framework\WPF\$_.dll" }
    & (Join-Path $framework 'csc.exe') /nologo /utf8output /platform:x64 /target:exe @references "/r:$framework\System.Xaml.dll" "/r:$copy" "/out:$runner" (Join-Path $PSScriptRoot 'UiSmoke.cs')
    if ($LASTEXITCODE -ne 0) {throw 'UI smoke runner compilation failed.'}
    & $runner
    if ($LASTEXITCODE -ne 0) {throw "UI smoke runner exited with $LASTEXITCODE."}
} finally {
    foreach ($file in @($runner,$copy)) {
        if (Test-Path -LiteralPath $file) { Remove-Item -LiteralPath $file -Force }
    }
    [IO.Directory]::Delete($folder)
}
