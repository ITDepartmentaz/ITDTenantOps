<#
.SYNOPSIS
    Builds ITD TenantOps as one self-contained .exe (win-x64) and runs the tests.
.EXAMPLE
    ./build.ps1
    ./build.ps1 -SkipTests -Output D:\out
#>
param(
    [string]$Configuration = 'Release',
    [string]$Runtime = 'win-x64',
    [string]$Output = (Join-Path $PSScriptRoot 'publish'),
    [switch]$SkipTests
)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw '.NET SDK 10 is required: https://dotnet.microsoft.com/download/dotnet/10.0'
}

if (-not $SkipTests) {
    dotnet test tests/ITD.TenantOps.Tests -c $Configuration --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Tests failed' }
}

dotnet publish src/ITD.TenantOps -c $Configuration -r $Runtime -o $Output --nologo
if ($LASTEXITCODE -ne 0) { throw 'Publish failed' }

$exe = Join-Path $Output 'ITD.TenantOps.exe'
$size = [math]::Round((Get-Item $exe).Length / 1MB, 1)
Write-Host "Done: $exe ($size MB)"
