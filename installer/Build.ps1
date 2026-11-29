<#
.SYNOPSIS
  Runs the tests and publishes Guardian into .\dist, ready for Install.ps1.
.DESCRIPTION
  Needs the .NET 8 SDK (winget install Microsoft.DotNet.SDK.8). The output is "self-contained":
  it bundles the .NET runtime, so nothing extra has to be installed on the PC you deploy to.
#>
[CmdletBinding()]
param([string]$Configuration = 'Release')
$ErrorActionPreference = 'Stop'

$root = Split-Path $PSScriptRoot -Parent
$dist = Join-Path $root 'dist'
if (Test-Path $dist) { Remove-Item $dist -Recurse -Force }

Write-Host '== Running unit tests' -ForegroundColor Cyan
dotnet test (Join-Path $root 'tests\Guardian.Tests') -c $Configuration
if ($LASTEXITCODE -ne 0) { throw 'Unit tests failed; not publishing.' }

foreach ($p in @(
    @{ Project = 'src\Guardian.Service'; Out = 'Service' },
    @{ Project = 'src\Guardian.Console'; Out = 'Console' })) {
    Write-Host "== Publishing $($p.Project)" -ForegroundColor Cyan
    dotnet publish (Join-Path $root $p.Project) -c $Configuration -r win-x64 --self-contained true -o (Join-Path $dist $p.Out)
    if ($LASTEXITCODE -ne 0) { throw "Publish failed for $($p.Project)" }
}

Copy-Item (Join-Path $PSScriptRoot 'Install.ps1'), (Join-Path $PSScriptRoot 'Uninstall.ps1') $dist
Write-Host "`nDone. To install, from an elevated PowerShell:" -ForegroundColor Green
Write-Host "  powershell -ExecutionPolicy Bypass -File `"$dist\Install.ps1`""
