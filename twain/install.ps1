# Installs the HP Scanjet 3770 (hpscan) 64-bit TWAIN data source. Needs an elevated PowerShell.
# Usage: powershell -ExecutionPolicy Bypass -File twain\install.ps1 [-Remove]
param([switch]$Remove)
$ErrorActionPreference = 'Stop'
$id = [Security.Principal.WindowsIdentity]::GetCurrent()
if (-not (New-Object Security.Principal.WindowsPrincipal($id)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Run this script from an elevated (administrator) PowerShell.'
}
$dest = Join-Path $env:WINDIR 'twain_64\HpScan3770'
if ($Remove) {
    if (Test-Path $dest) { Remove-Item -Recurse -Force $dest; Write-Host "Removed $dest" } else { Write-Host 'Not installed.' }
    return
}
$src = Join-Path $PSScriptRoot '..\bin\twain'
$files = 'HpScan3770.ds', 'HpScan3770.Core.dll', 'hpscan.exe'
foreach ($f in $files) {
    if (-not (Test-Path (Join-Path $src $f))) { throw "Missing $f in $src - run build.cmd first." }
}
New-Item -ItemType Directory -Force $dest | Out-Null
foreach ($f in $files) { Copy-Item -Force (Join-Path $src $f) $dest }
Write-Host "Installed to $dest. Restart TWAIN applications; the source is listed as 'HP Scanjet 3770 (hpscan)'."
