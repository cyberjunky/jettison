<#
.SYNOPSIS
    Run once: makes the certificate that signs Jettison releases.

.DESCRIPTION
    - Creates a self-signed code signing certificate in your certificate store (Current User > Personal).
    - Writes its thumbprint to Directory.Build.props. Setup and the updater accept only this certificate, so
      commit that change, and never lose the certificate: installed copies cannot update without it.
    - Exports it with a password of your choice, to keep as a backup outside this repository.
    - With -GitHub: stores it as the secrets SIGNING_PFX and SIGNING_PASSWORD for the release workflow.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $ExportTo,
    [switch] $GitHub
)

$ErrorActionPreference = 'Stop'
$props = Join-Path $PSScriptRoot 'Directory.Build.props'
$text = [IO.File]::ReadAllText($props)
if ($text -notmatch "(<SigningThumbprint[^>]*>)(</SigningThumbprint>)") { throw 'Directory.Build.props already has a thumbprint. Remove it first if you really want another certificate.' }
$full = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($ExportTo)
if ($full.StartsWith($PSScriptRoot + '\', [StringComparison]::OrdinalIgnoreCase)) { throw 'Export the certificate to a folder outside the repository.' }

$password = Read-Host 'Password for the exported certificate' -AsSecureString
if ($password.Length -lt 8) { throw 'Use a password of at least 8 characters.' }
$cert = New-SelfSignedCertificate -Type CodeSigningCert -Subject 'CN=Jettison self-signed' -FriendlyName 'Jettison release signing' `
    -KeyUsage DigitalSignature -KeyAlgorithm RSA -KeyLength 3072 -HashAlgorithm SHA256 -KeyExportPolicy Exportable `
    -CertStoreLocation Cert:\CurrentUser\My -NotAfter (Get-Date).AddYears(15)
Export-PfxCertificate -Cert $cert -FilePath $full -Password $password | Out-Null
[IO.File]::WriteAllText($props, ($text -replace "(<SigningThumbprint[^>]*>)(</SigningThumbprint>)", "`${1}$($cert.Thumbprint)`${2}"))
Write-Host "Certificate $($cert.Thumbprint) exported to $full" -ForegroundColor Green

if ($GitHub) {
    [Convert]::ToBase64String([IO.File]::ReadAllBytes($full)) | gh secret set SIGNING_PFX
    if ($LASTEXITCODE -ne 0) { throw 'gh could not store the secret.' }
    (New-Object Net.NetworkCredential '', $password).Password | gh secret set SIGNING_PASSWORD
    if ($LASTEXITCODE -ne 0) { throw 'gh could not store the secret.' }
    Write-Host 'Stored as GitHub secrets.' -ForegroundColor Green
}
