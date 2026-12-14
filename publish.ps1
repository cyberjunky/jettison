<#
.SYNOPSIS
    Runs the tests and builds Jettison into artifacts\publish\<rid>, with .NET and the Windows App SDK included.

.EXAMPLE
    .\publish.ps1
    .\publish.ps1 -Runtime all
#>
[CmdletBinding()]
param(
    [ValidateSet('win-x64', 'win-arm64', 'all')]
    [string] $Runtime = 'win-x64',
    [switch] $SkipTests
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = $PSScriptRoot

. (Join-Path $root 'dotnet.ps1')

Push-Location $root   # so that global.json is used
try {
    if (-not $SkipTests) { Invoke-Dotnet test --project tests\Jettison.Core.Tests -p:Platform=x64 }

    $version = ([xml](Get-Content Directory.Build.props)).Project.PropertyGroup.Version
    foreach ($rid in $(if ($Runtime -eq 'all') { 'win-x64', 'win-arm64' } else { $Runtime })) {
        $platform = if ($rid -eq 'win-arm64') { 'ARM64' } else { 'x64' }
        $out = Join-Path $root "artifacts\publish\$rid"
        if (Test-Path $out) { Remove-Item $out -Recurse -Force }
        Invoke-Dotnet publish src\Jettison.App -c Release -r $rid "-p:Platform=$platform" "-p:RuntimeIdentifiers=$rid" --self-contained -p:PublishReadyToRun=true -p:DebugType=none -o $out
        if (-not (Test-Path "$out\Jettison.exe")) { throw "Jettison.exe is missing from $out." }
        Write-Host "Jettison $version is in $out" -ForegroundColor Green
    }
}
finally { Pop-Location }
