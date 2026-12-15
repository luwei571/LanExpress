[CmdletBinding()]
param(
    [string]$OutputName = 'LanExpress.exe'
)

$ErrorActionPreference = 'Stop'

$repoRoot = $PSScriptRoot
$srcDir = Join-Path $repoRoot 'src'
$outDir = Join-Path $repoRoot 'build'
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'

if (-not (Test-Path $csc)) {
    throw "C# compiler not found: $csc"
}

New-Item -ItemType Directory -Force -Path $outDir | Out-Null

$references = @(
    'System.dll',
    'System.Core.dll',
    'System.Drawing.dll',
    'System.Windows.Forms.dll',
    'System.Web.Extensions.dll',
    'System.Xml.dll',
    'System.IO.Compression.dll',
    'System.IO.Compression.FileSystem.dll'
)

$sources = Get-ChildItem $srcDir -Filter '*.cs' | ForEach-Object FullName
$outputExe = Join-Path $outDir $OutputName
$icon = Join-Path $srcDir 'app.ico'
$sshDll = Join-Path $srcDir 'Renci.SshNet.dll'

$argList = @(
    '/nologo',
    '/target:winexe',
    "/out:$outputExe",
    "/win32icon:$icon",
    "/reference:$sshDll"
)
$argList += $references | ForEach-Object { "-reference:$_" }
$argList += $sources

& $csc @argList
if ($LASTEXITCODE -ne 0) {
    throw "Build failed with exit code $LASTEXITCODE"
}

Copy-Item $sshDll $outDir -Force

Write-Host "Build complete: $outputExe"
