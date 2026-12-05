# Build the desktop app (single-file exe): tray server shell + embedded engine.
#
#   powershell -ExecutionPolicy Bypass -File tools\build-app.ps1
#
# The engine (Node SEA exe) is gzipped and embedded as a managed resource, so the
# result is one file. On first run the app extracts it to
#   %LOCALAPPDATA%\lan-share\app\engine\<hash>\best-lan-share-engine.exe
# and verifies its SHA-256 before use.
#
# Requirements: tools\build-exe.ps1 output (or -Engine), plus the csc.exe that
# ships with the .NET Framework (no SDK install). Keep this file ASCII-only:
# Windows PowerShell reads .ps1 with the ANSI code page.

param(
  [string]$OutDir = 'dist',
  [string]$Version = '',
  [string]$Engine = ''
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
Set-Location $root

function Invoke-Native([string]$Exe, [string[]]$CmdArgs) {
  $prev = $ErrorActionPreference
  $ErrorActionPreference = 'Continue'
  try { & $Exe @CmdArgs } finally { $ErrorActionPreference = $prev }
  if ($LASTEXITCODE -ne 0) { throw "$Exe exited with code $LASTEXITCODE" }
}

try {
  $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
  if (-not (Test-Path $csc)) { throw "csc.exe not found: $csc (needs .NET Framework 4.x)" }

  if (-not $Version) {
    $src = Get-Content (Join-Path $root 'app\App.cs') -Raw
    $m = [regex]::Match($src, 'AppVersion\s*=\s*"([0-9]+\.[0-9]+\.[0-9]+)"')
    if (-not $m.Success) { throw 'cannot read AppVersion from app\App.cs' }
    $Version = $m.Groups[1].Value
  }

  if (-not $Engine) {
    $pkg = Get-Content (Join-Path $root 'package.json') -Raw | ConvertFrom-Json
    $Engine = Join-Path $root ("dist\best_lan-share-{0}-win-x64.exe" -f $pkg.version)
  }
  if (-not (Test-Path $Engine)) { throw "engine not found: $Engine (run: npm run build:exe first)" }

  New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
  $work = Join-Path $OutDir 'app-work'
  New-Item -ItemType Directory -Force -Path $work | Out-Null

  Write-Host ("[app] engine : {0}" -f $Engine)
  Write-Host ("[app] version: {0}" -f $Version)
  Write-Host '[app] compressing engine...'
  Invoke-Native 'node' @('tools\pack-app.js', $Engine, $work)

  $exe = Join-Path $OutDir ("best-lan-share-app-{0}-win-x64.exe" -f $Version)
  if (Test-Path $exe) { Remove-Item $exe -Force }

  Write-Host '[app] compiling shell (csc)...'
  $cscArgs = @(
    '/nologo', '/target:winexe', '/platform:anycpu', '/optimize+', '/codepage:65001',
    ('/win32icon:' + (Join-Path $root 'app\app.ico')),
    ('/win32manifest:' + (Join-Path $root 'app\app.manifest')),
    '/reference:System.dll', '/reference:System.Core.dll', '/reference:System.Drawing.dll',
    '/reference:System.Windows.Forms.dll', '/reference:System.Web.Extensions.dll',
    ('/resource:' + (Join-Path $work 'engine.gz') + ',engine.gz'),
    ('/resource:' + (Join-Path $root 'app\app.ico') + ',app.ico'),
    ('/out:' + $exe),
    (Join-Path $root 'app\App.cs')
  )
  Invoke-Native $csc $cscArgs

  $info = Get-Item $exe
  $hash = (Get-FileHash $exe -Algorithm SHA256).Hash
  Write-Host ''
  Write-Host ("[app] OK     {0}" -f $exe)
  Write-Host ("[app] size   {0:N1} MB" -f ($info.Length / 1MB))
  Write-Host ("[app] sha256 {0}" -f $hash)
  exit 0
} catch {
  Write-Host ("[app] FAILED: {0}" -f $_.Exception.Message)
  exit 1
}
