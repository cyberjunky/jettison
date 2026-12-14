<#
.SYNOPSIS
    Turns the output of publish.ps1 into the files of a release: a signed .zip per processor and JettisonSetup.exe.

.DESCRIPTION
    Needs the signing certificate of Directory.Build.props (see new-certificate.ps1) in Current User > Personal.

.EXAMPLE
    .\publish.ps1 -Runtime all; .\package.ps1 -Runtime all
#>
[CmdletBinding()]
param(
    [ValidateSet('win-x64', 'win-arm64', 'all')]
    [string] $Runtime = 'win-x64'
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Add-Type -AssemblyName System.Security, System.IO.Compression.FileSystem
$root = $PSScriptRoot
$artifacts = Join-Path $root 'artifacts'

$group = ([xml](Get-Content (Join-Path $root 'Directory.Build.props'))).Project.PropertyGroup
$version = $group.Version
$thumbprint = $group.SigningThumbprint.InnerText
if (-not $thumbprint) { throw 'There is no signing certificate yet. Run new-certificate.ps1 once.' }
$cert = Get-Item "Cert:\CurrentUser\My\$thumbprint" -ErrorAction SilentlyContinue
if (-not $cert -or -not $cert.HasPrivateKey) { throw "The signing certificate $thumbprint is not in Current User > Personal." }

function Set-Signature([string] $File) {
    $result = Set-AuthenticodeSignature -FilePath $File -Certificate $cert -HashAlgorithm SHA256
    # The certificate is self-signed, so "untrusted root" (UnknownError) is expected; the signature itself must be there.
    if (-not $result.SignerCertificate -or $result.SignerCertificate.Thumbprint -ne $thumbprint) { throw "$File could not be signed: $($result.StatusMessage)" }
}

foreach ($rid in $(if ($Runtime -eq 'all') { 'win-x64', 'win-arm64' } else { $Runtime })) {
    $folder = Join-Path $artifacts "publish\$rid"
    if (-not (Test-Path "$folder\Jettison.exe")) { throw "Run publish.ps1 -Runtime $rid first." }
    Set-Signature "$folder\Jettison.exe"

    $name = "Jettison-$version-$rid.zip"
    $zip = Join-Path $artifacts $name
    if (Test-Path $zip) { Remove-Item $zip }
    [IO.Compression.ZipFile]::CreateFromDirectory($folder, $zip, 'Optimal', $false)

    # A detached signature of "name|SHA-256", which Setup checks. See Installer.IsSignedByUs.
    $hash = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant()
    $content = New-Object Security.Cryptography.Pkcs.ContentInfo (, [Text.Encoding]::UTF8.GetBytes("$name|$hash"))
    $cms = New-Object Security.Cryptography.Pkcs.SignedCms $content, $true
    $signer = New-Object Security.Cryptography.Pkcs.CmsSigner $cert
    $signer.IncludeOption = 'EndCertOnly'
    $signer.DigestAlgorithm = New-Object Security.Cryptography.Oid '2.16.840.1.101.3.4.2.1'   # SHA-256
    $cms.ComputeSignature($signer)
    [IO.File]::WriteAllBytes("$zip.p7s", $cms.Encode())
    Write-Host "$zip" -ForegroundColor Green
}

. (Join-Path $root 'dotnet.ps1')
Push-Location $root
try { Invoke-Dotnet build src\Jettison.Setup -c Release -o "$artifacts\setup" }
finally { Pop-Location }
Copy-Item "$artifacts\setup\JettisonSetup.exe" $artifacts -Force
Remove-Item "$artifacts\setup" -Recurse -Force
Set-Signature "$artifacts\JettisonSetup.exe"
Write-Host "$artifacts\JettisonSetup.exe" -ForegroundColor Green
