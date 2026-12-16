[CmdletBinding()]
param(
    [string]$Version = '2.1.0'
)

$ErrorActionPreference = 'Stop'

$repoRoot = $PSScriptRoot
$buildDir = Join-Path $repoRoot 'build'
$stageDir = Join-Path $buildDir 'release-stage'
$outDir = Join-Path $repoRoot 'packages'
$zipName = "LanExpress-$Version.zip"
$zipPath = Join-Path $outDir $zipName

& (Join-Path $repoRoot 'build.ps1')

if (Test-Path $stageDir) { Remove-Item $stageDir -Recurse -Force }
New-Item -ItemType Directory -Force -Path $stageDir | Out-Null
New-Item -ItemType Directory -Force -Path $outDir | Out-Null

Copy-Item (Join-Path $buildDir 'LanExpress.exe') $stageDir -Force
Copy-Item (Join-Path $buildDir 'Renci.SshNet.dll') $stageDir -Force
Copy-Item (Join-Path $repoRoot 'docs\使用说明.txt') $stageDir -Force
Copy-Item (Join-Path $repoRoot 'docs\Guide.en.txt') $stageDir -Force
Copy-Item (Join-Path $repoRoot 'LICENSE') $stageDir -Force
Copy-Item (Join-Path $repoRoot 'THIRD_PARTY_NOTICES.md') $stageDir -Force

if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($stageDir, $zipPath, [System.IO.Compression.CompressionLevel]::Optimal, $false)

$zip = Get-Item $zipPath
$hash = Get-FileHash $zipPath -Algorithm SHA256

Write-Host "Package: $zipPath"
Write-Host "Size: $($zip.Length) bytes"
Write-Host "SHA-256: $($hash.Hash)"
