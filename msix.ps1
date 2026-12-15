<#
.SYNOPSIS
    Builds a signed MSIX package of Jettison, and optionally installs it.

.DESCRIPTION
    Packages the published folder (artifacts\publish\<runtime>, made by publish.ps1) as
    artifacts\Jettison-<version>-<runtime>.msix and signs it with a self-signed certificate.

    The certificate is created once in your certificate store (Current User > Personal, key not exportable) and
    reused, so later packages update an installed one. Its public part is saved as artifacts\Jettison.cer: a computer
    must trust it before it installs the package.

    The manifest turns off the private AppData folder and registry that Windows gives packaged apps: Jettison has to
    see and clean the real ones. Its settings and backups stay when it is uninstalled.

    -Install trusts the certificate (Local Computer > Trusted People, needs administrator rights once) and
    installs or updates the package for the current user. When the same <Version> is installed already, the new
    package gets the next revision (1.0.0.1, ...), because Windows does not reinstall an installed version.

    -Setup also builds and signs artifacts\JettisonSetup.exe, the installer for the release page. It downloads and
    installs the latest GitHub release, not the package built here. -Runtime all does this too.

.EXAMPLE
    .\msix.ps1 -Publish -Install
    .\msix.ps1 -Runtime win-arm64 -Publish
#>
[CmdletBinding()]
param(
    [ValidateSet('win-x64', 'win-arm64', 'all')]
    [string]$Runtime = 'win-x64',
    [switch]$Publish,
    [switch]$Install,
    [switch]$NoBuild,
    [switch]$Setup,
    [string]$Publisher = 'CN=Jettison self-signed'
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

if ($Runtime -eq 'all') {
    if ($Install) { throw 'Choose one -Runtime to install.' }
    & $PSCommandPath -Runtime win-x64 -Publish:$Publish -Publisher $Publisher
    & $PSCommandPath -Runtime win-arm64 -Publish:$Publish -Publisher $Publisher -Setup
    return
}

$root = $PSScriptRoot
$artifacts = Join-Path $root 'artifacts'
$version = ([xml](Get-Content (Join-Path $root 'Directory.Build.props'))).Project.PropertyGroup.Version
$packageVersion = (@($version.Split('.')) + @('0', '0', '0', '0'))[0..3] -join '.'   # MSIX needs four parts
if ($Install -and -not $NoBuild) {
    # Windows will not reinstall a version that is already installed. A local build to install gets the next
    # revision (1.0.0.1, 1.0.0.2, ...) so it updates in place and keeps settings and history; releases stay .0.
    $installed = Get-AppxPackage -Name 'Jettison' -ErrorAction SilentlyContinue | Select-Object -First 1
    $base = [version]$packageVersion
    if ($installed -and ([version]$installed.Version).ToString(3) -eq $base.ToString(3)) {
        $packageVersion = '{0}.{1}' -f $base.ToString(3), (([version]$installed.Version).Revision + 1)
    }
}
$arch = if ($Runtime -eq 'win-arm64') { 'arm64' } else { 'x64' }
$msix = Join-Path $artifacts "Jettison-$version-$Runtime.msix"
$cerFile = Join-Path $artifacts 'Jettison.cer'

function Get-NuGetRoot { if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $env:USERPROFILE '.nuget\packages' } }

function Get-SdkTool([string]$name) {
    # Microsoft.Windows.SDK.BuildTools comes with the app's NuGet packages; no Windows SDK install is needed.
    $tool = Get-ChildItem (Join-Path (Get-NuGetRoot) 'microsoft.windows.sdk.buildtools') -Recurse -Filter $name -ErrorAction SilentlyContinue |
        Where-Object { $_.Directory.Name -eq 'x64' } |
        Sort-Object { [version]$_.Directory.Parent.Name } -Descending |
        Select-Object -First 1
    if (-not $tool) { throw "$name was not found. Build the solution once (dotnet build) so NuGet downloads Microsoft.Windows.SDK.BuildTools." }
    $tool.FullName
}

function Invoke-Tool([string]$exe, [string[]]$arguments) {
    Write-Host "> $(Split-Path $exe -Leaf) $($arguments -join ' ')" -ForegroundColor DarkGray
    $output = & $exe @arguments 2>&1
    if ($LASTEXITCODE -ne 0) {
        $output | ForEach-Object { Write-Host "  $_" }
        throw "$(Split-Path $exe -Leaf) failed with exit code $LASTEXITCODE."
    }
}

function New-Logo([string]$source, [string]$target, [int]$size) {
    Add-Type -AssemblyName System.Drawing
    $image = [Drawing.Image]::FromFile($source)
    try {
        $bitmap = New-Object Drawing.Bitmap $size, $size
        $graphics = [Drawing.Graphics]::FromImage($bitmap)
        $graphics.InterpolationMode = [Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
        $graphics.PixelOffsetMode = [Drawing.Drawing2D.PixelOffsetMode]::HighQuality
        $graphics.DrawImage($image, 0, 0, $size, $size)
        $graphics.Dispose()
        $bitmap.Save($target, [Drawing.Imaging.ImageFormat]::Png)
        $bitmap.Dispose()
    }
    finally { $image.Dispose() }
}

# The Windows App SDK is included in the app (self-contained). A packaged app finds its WinRT classes
# through the package manifest, so copy the registrations the SDK ships for packaged builds.
function Add-WindowsAppSdkClasses([xml]$manifest, [string]$layout) {
    $nuget = Get-NuGetRoot
    $project = [xml](Get-Content (Join-Path $root 'src\Jettison.App\Jettison.App.csproj'))
    $sdkVersion = $project.SelectSingleNode("//PackageReference[@Include='Microsoft.WindowsAppSDK.WinUI']").Version
    $sources = @(Get-ChildItem (Join-Path $nuget "microsoft.windowsappsdk.*\$sdkVersion\runtimes-framework\package.appxfragment") -ErrorAction SilentlyContinue) +
               @(Get-ChildItem (Join-Path $nuget "microsoft.windowsappsdk.winui\$sdkVersion\build\native\LiftedWinRTClassRegistrations.xml") -ErrorAction SilentlyContinue)
    if (-not $sources) { throw "The Windows App SDK $sdkVersion NuGet packages were not found in $nuget. Build the solution once." }

    $ns = New-Object Xml.XmlNamespaceManager $manifest.NameTable
    $ns.AddNamespace('m', 'http://schemas.microsoft.com/appx/manifest/foundation/windows10')
    $extensions = $manifest.SelectSingleNode('/m:Package/m:Extensions', $ns)
    $seen = @{}
    foreach ($file in $sources) {
        $fragment = [xml](Get-Content $file.FullName -Raw)
        $fns = New-Object Xml.XmlNamespaceManager $fragment.NameTable
        $fns.AddNamespace('m', 'http://schemas.microsoft.com/appx/manifest/foundation/windows10')
        foreach ($extension in $fragment.SelectNodes("//m:Extension[@Category='windows.activatableClass.inProcessServer']", $fns)) {
            $dll = $extension.SelectSingleNode('m:InProcessServer/m:Path', $fns).InnerText
            if ($seen.ContainsKey($dll) -or -not (Test-Path (Join-Path $layout $dll))) { continue }   # component not used by the app
            $seen[$dll] = $true
            [void]$extensions.AppendChild($manifest.ImportNode($extension, $true))
        }
    }
    Write-Host "  WinRT classes from $($seen.Count) Windows App SDK libraries"
}

function Get-SigningCertificate {
    $cert = Get-ChildItem Cert:\CurrentUser\My |
        Where-Object { $_.Subject -eq $Publisher -and $_.HasPrivateKey -and $_.NotAfter -gt (Get-Date).AddDays(30) } |
        Sort-Object NotAfter -Descending | Select-Object -First 1
    if (-not $cert) {
        Write-Host "Creating a self-signed code signing certificate '$Publisher' (Current User > Personal)..."
        # Code signing only (EKU 1.3.6.1.5.5.7.3.3), not a CA (empty basic constraints), key not exportable.
        $cert = New-SelfSignedCertificate -Type Custom -Subject $Publisher -KeyUsage DigitalSignature `
            -FriendlyName 'Jettison package signing' -CertStoreLocation Cert:\CurrentUser\My -KeyExportPolicy NonExportable `
            -TextExtension @('2.5.29.37={text}1.3.6.1.5.5.7.3.3', '2.5.29.19={text}') -NotAfter (Get-Date).AddYears(5)
    }
    $cert
}

function Build-Package {
    if ($Publish) { & (Join-Path $root 'publish.ps1') -Runtime $Runtime -SkipTests }
    $source = Join-Path $artifacts "publish\$Runtime"
    foreach ($file in 'Jettison.exe', 'Jettison.pri', 'Assets\AppIcon.png') {
        if (-not (Test-Path (Join-Path $source $file))) { throw "$file is missing from $source. Run .\publish.ps1 first, or use -Publish." }
    }
    $makeappx = Get-SdkTool 'makeappx.exe'
    $signtool = Get-SdkTool 'signtool.exe'
    Write-Host "Packaging Jettison $version for $Runtime" -ForegroundColor Cyan

    # Layout: the published files, the tile images and the manifest.
    $layout = Join-Path $artifacts "msix\$Runtime"
    if (Test-Path $layout) { Remove-Item $layout -Recurse -Force }
    New-Item -ItemType Directory -Force $layout | Out-Null
    Copy-Item -Path (Join-Path $source '*') -Destination $layout -Recurse
    $logos = Join-Path $layout 'Assets\Package'
    New-Item -ItemType Directory -Force $logos | Out-Null
    $icon = Join-Path $source 'Assets\AppIcon.png'
    New-Logo $icon (Join-Path $logos 'Square150x150Logo.png') 150
    New-Logo $icon (Join-Path $logos 'Square44x44Logo.png') 44
    New-Logo $icon (Join-Path $logos 'Square44x44Logo.targetsize-256_altform-unplated.png') 256
    New-Logo $icon (Join-Path $logos 'StoreLogo.png') 50

    $cert = Get-SigningCertificate
    [xml]$manifest = @"
<?xml version="1.0" encoding="utf-8"?>
<Package
  xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10"
  xmlns:uap="http://schemas.microsoft.com/appx/manifest/uap/windows10"
  xmlns:uap3="http://schemas.microsoft.com/appx/manifest/uap/windows10/3"
  xmlns:desktop="http://schemas.microsoft.com/appx/manifest/desktop/windows10"
  xmlns:desktop6="http://schemas.microsoft.com/appx/manifest/desktop/windows10/6"
  xmlns:rescap="http://schemas.microsoft.com/appx/manifest/foundation/windows10/restrictedcapabilities"
  IgnorableNamespaces="uap uap3 desktop desktop6 rescap">
  <Identity Name="Jettison" Publisher="$([Security.SecurityElement]::Escape($cert.Subject))" Version="$packageVersion" ProcessorArchitecture="$arch" />
  <Properties>
    <DisplayName>Jettison</DisplayName>
    <PublisherDisplayName>cyberjunky</PublisherDisplayName>
    <Logo>Assets\Package\StoreLogo.png</Logo>
    <desktop6:FileSystemWriteVirtualization>disabled</desktop6:FileSystemWriteVirtualization>
    <desktop6:RegistryWriteVirtualization>disabled</desktop6:RegistryWriteVirtualization>
  </Properties>
  <Dependencies>
    <TargetDeviceFamily Name="Windows.Desktop" MinVersion="10.0.19041.0" MaxVersionTested="10.0.26100.0" />
  </Dependencies>
  <Resources>
    <Resource Language="en-us" />
  </Resources>
  <Applications>
    <Application Id="App" Executable="Jettison.exe" EntryPoint="Windows.FullTrustApplication">
      <uap:VisualElements DisplayName="Jettison" Description="Disk and registry cleaner"
        BackgroundColor="transparent" Square150x150Logo="Assets\Package\Square150x150Logo.png" Square44x44Logo="Assets\Package\Square44x44Logo.png" />
      <Extensions>
        <!-- Starts the app with its package identity: used to restart it as administrator. -->
        <uap3:Extension Category="windows.appExecutionAlias" Executable="Jettison.exe" EntryPoint="Windows.FullTrustApplication">
          <uap3:AppExecutionAlias>
            <desktop:ExecutionAlias Alias="Jettison.exe" />
          </uap3:AppExecutionAlias>
        </uap3:Extension>
      </Extensions>
    </Application>
  </Applications>
  <Capabilities>
    <rescap:Capability Name="runFullTrust" />
    <rescap:Capability Name="allowElevation" />
    <rescap:Capability Name="unvirtualizedResources" />
  </Capabilities>
  <Extensions />
</Package>
"@
    Add-WindowsAppSdkClasses $manifest $layout
    $manifest.Save((Join-Path $layout 'AppxManifest.xml'))

    if (Test-Path $msix) { Remove-Item $msix -Force }
    Invoke-Tool $signtool @('sign', '/fd', 'SHA256', '/sha1', $cert.Thumbprint, '/s', 'My', (Join-Path $layout 'Jettison.exe'))
    Invoke-Tool $makeappx @('pack', '/d', $layout, '/p', $msix, '/o')
    Invoke-Tool $signtool @('sign', '/fd', 'SHA256', '/sha1', $cert.Thumbprint, '/s', 'My', $msix)
    Export-Certificate -Cert $cert -FilePath $cerFile -Force | Out-Null
    Remove-Item $layout -Recurse -Force -ErrorAction SilentlyContinue   # only needed for makeappx

    Write-Host ("  {0} ({1:N0} MB)" -f $msix, ((Get-Item $msix).Length / 1MB)) -ForegroundColor Green
    Write-Host "  $cerFile (certificate to trust)" -ForegroundColor Green
}

function Build-Setup {
    Write-Host "Building JettisonSetup.exe" -ForegroundColor Cyan
    $output = Join-Path $artifacts "setup"
    & dotnet build (Join-Path $root "src\Jettison.Setup\Jettison.Setup.csproj") -c Release -o $output -v quiet -nologo
    if ($LASTEXITCODE -ne 0) { throw "dotnet build failed with exit code $LASTEXITCODE." }
    $exe = Join-Path $artifacts "JettisonSetup.exe"
    Copy-Item (Join-Path $output "JettisonSetup.exe") $exe -Force
    Remove-Item $output -Recurse -Force
    Invoke-Tool (Get-SdkTool "signtool.exe") @("sign", "/fd", "SHA256", "/sha1", (Get-SigningCertificate).Thumbprint, "/s", "My", $exe)
    Write-Host "  $exe" -ForegroundColor Green
}

function Install-Package {
    if (-not (Test-Path $msix)) { throw "$msix was not found. Build it first (without -NoBuild)." }

    $trusted = Get-ChildItem Cert:\LocalMachine\TrustedPeople | Where-Object { $_.Thumbprint -eq (New-Object Security.Cryptography.X509Certificates.X509Certificate2 $cerFile).Thumbprint }
    if (-not $trusted) {
        Write-Host 'Trusting the signing certificate (Local Computer > Trusted People); confirm the Windows prompt...'
        $command = "Import-Certificate -FilePath '$cerFile' -CertStoreLocation Cert:\LocalMachine\TrustedPeople | Out-Null"
        $p = Start-Process powershell.exe -Verb RunAs -Wait -PassThru -ArgumentList @('-NoProfile', '-Command', $command)
        if ($p.ExitCode -ne 0) { throw 'The certificate was not trusted, so Windows will refuse the package.' }
    }

    Write-Host "Installing $msix for $env:USERNAME..."
    Add-AppxPackage -Path $msix -ForceUpdateFromAnyVersion -ForceApplicationShutdown
    Write-Host 'Installed. Start "Jettison" from the Start menu.' -ForegroundColor Green
}

if (-not $NoBuild) {
    Build-Package
    if ($Setup) { Build-Setup }
}
if ($Install) { Install-Package }
Write-Host 'Done.' -ForegroundColor Cyan
