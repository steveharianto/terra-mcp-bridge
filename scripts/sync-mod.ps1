$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$modName = 'TerraMcpBridge'
$dest = Join-Path $env:USERPROFILE "Documents\My Games\Terraria\tModLoader\ModSources\$modName"

New-Item -ItemType Directory -Force -Path $dest | Out-Null

# Remove stale files we own before copying
Get-ChildItem -Path $dest -File -ErrorAction SilentlyContinue | Remove-Item -Force

$patterns = @('*.cs', 'build.txt', 'description.txt', 'TerraMcpBridge.csproj')
foreach ($pat in $patterns) {
    Get-ChildItem -Path $repoRoot -Filter $pat -File | ForEach-Object {
        Copy-Item -Path $_.FullName -Destination (Join-Path $dest $_.Name) -Force
    }
}

Write-Host "Synced $modName source to: $dest"
Get-ChildItem -Path $dest -File | Select-Object -ExpandProperty Name
