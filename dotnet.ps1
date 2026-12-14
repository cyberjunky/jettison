# Shared by publish.ps1 and package.ps1: finds a .NET 11 SDK and runs it.
# A per-user SDK (dotnet-install.ps1) is not on PATH, and "dotnet" on PATH may only have runtimes.
$candidates = @("$env:LOCALAPPDATA\Microsoft\dotnet\dotnet.exe", "$env:ProgramFiles\dotnet\dotnet.exe")
$onPath = Get-Command dotnet -ErrorAction SilentlyContinue
if ($onPath) { $candidates = @($onPath.Source) + $candidates }
$dotnet = $candidates | Where-Object { (Test-Path $_) -and ((& $_ --list-sdks) -match '^11\.') } | Select-Object -First 1
if (-not $dotnet) { throw 'The .NET 11 SDK was not found. Install it from https://dot.net and try again.' }

function Invoke-Dotnet {
    # A simple function (no [Parameter]): arguments such as -p:Platform=x64 must reach dotnet unparsed.
    $Arguments = $args
    Write-Host "> dotnet $($Arguments -join ' ')" -ForegroundColor DarkGray
    & $dotnet @Arguments
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($Arguments[0]) failed with exit code $LASTEXITCODE." }
}
