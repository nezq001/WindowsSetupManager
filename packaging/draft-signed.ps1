[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PublisherPin,
    [Parameter(Mandatory)][string]$ManifestPin,
    [switch]$CreateDraft
)
$ErrorActionPreference='Stop'
Set-Location (Split-Path $PSScriptRoot)
if($PublisherPin -eq $ManifestPin){throw 'Independent release identities required.'}
$version=(Select-String -Path packaging/setup.iss -Pattern '^#define WsmVersion "([^"]+)"$').Matches[0].Groups[1].Value
if($version -cnotmatch '^\d+\.\d+\.\d+(-(beta|rc)\.\d+)?$'){throw 'Unsupported update channel.'}
& ./packaging/sign-release.ps1 -Mode Verify -Directory dist -Version $version -PublisherPin $PublisherPin -ManifestPin $ManifestPin
$signature=Get-AuthenticodeSignature -LiteralPath dist/Winluma-Setup-x64.exe
if(!$signature.TimeStamperCertificate -or $signature.SignerCertificate.Subject -like '*Winluma CI*' -or
    $signature.SignerCertificate.Subject -eq $signature.SignerCertificate.Issuer){
    throw 'A timestamped production publisher is required.'
}
if(!$CreateDraft){return}
if($env:GITHUB_ACTIONS){throw 'Draft creation is restricted to the release operator.'}
$changes=git status --porcelain
if($LASTEXITCODE -or $changes){throw 'Clean checkout required.'}
$head=git rev-parse HEAD
if($LASTEXITCODE){throw 'Cannot determine source commit.'}
$tag="v$version"
$repo='nezq001/WindowsSetupManager'
$remote=gh api "repos/$repo/commits/$tag" --jq .sha
if($LASTEXITCODE -or $remote -cne $head){throw 'Push the reviewed tag at HEAD first.'}
$channel=@()
$notes=@('--generate-notes')
if(Test-Path -LiteralPath "docs/releases/$version.md"){$notes=@('--notes-file',"docs/releases/$version.md")}
if($version.Contains('-')){$channel+='--prerelease'}
gh release create $tag --repo $repo --verify-tag --draft --title "Winluma v$version" @notes @channel dist/Winluma-Setup-x64.exe dist/Winluma-Portable-x64.zip dist/SHA256SUMS.txt dist/release-manifest.p7m
if($LASTEXITCODE){throw 'Draft preparation failed. Inspect draft assets before retrying.'}
