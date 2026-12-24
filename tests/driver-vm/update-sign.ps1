param([string[]]$Files,[string]$Pin,[string]$TimestampUrl)
$ErrorActionPreference='Stop'
Confirm-LabGuest
if ($TimestampUrl) {throw 'Lab signing only'}
foreach($file in $Files) {
    $result=Set-AuthenticodeSignature -FilePath (Resolve-Path $file).Path -Certificate $labSigner -HashAlgorithm SHA256 -IncludeChain Signer
    if($result.Status -ne 'Valid' -or (Get-LabPin $result.SignerCertificate) -ne $Pin) {
        throw "Lab signing failed $file $($result.StatusMessage)"
    }
}
