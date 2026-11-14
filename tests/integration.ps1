<#
.SYNOPSIS
    End-to-end checks that need the real Whiter.exe process, not just the
    libraries.

.DESCRIPTION
    The smoke tests cover logic and single APIs. This script covers what only
    exists once the window is up: the crosshair window, the phone listener, and
    the preset activator driven by a real process starting and exiting.

    Every check runs against a throwaway data directory via WHITER_DATA_DIR, so
    the real %APPDATA%\Whiter is never touched.

.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File tests\integration.ps1
#>

$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $root 'src\Whiter\bin\Release\net8.0-windows\Whiter.exe'
$script:failures = 0

function Check([string]$name, [bool]$condition, [string]$detail) {
    if ($condition) {
        Write-Host ('  ok    ' + $name)
    } else {
        $suffix = ''
        if ($detail) { $suffix = ' [' + $detail + ']' }
        Write-Host ('  FAIL  ' + $name + $suffix)
        $script:failures++
    }
}

function New-TestData([string]$json) {
    $dir = Join-Path $root '.testdata'
    Remove-Item $dir -Recurse -Force -ErrorAction SilentlyContinue
    New-Item -ItemType Directory -Path $dir -Force | Out-Null
    Set-Content -Path (Join-Path $dir 'settings.json') -Value $json -Encoding UTF8
    return $dir
}

function Read-Settings([string]$dir) {
    return Get-Content (Join-Path $dir 'settings.json') -Raw | ConvertFrom-Json
}

if (-not (Test-Path $exe)) {
    throw 'Build first: dotnet build src/Whiter/Whiter.csproj -c Release'
}

# ---------------------------------------------------------------- scenario 1 --
Write-Host 'Start-up with phone control and crosshair enabled'

$dir = New-TestData @'
{
  "SchemaVersion": 2, "SaturationPercent": 150, "EffectEnabled": true, "FirstRunCompleted": true,
  "Presets": [],
  "Crosshair": { "Enabled": true, "Style": "Cross", "Size": 20, "Color": "#00FF66", "Opacity": 90, "Outline": true, "Hotkey": "None" },
  "DarkBoost": { "Enabled": false },
  "Phone": { "Enabled": true, "Port": 0 }
}
'@

$env:WHITER_DATA_DIR = $dir
$app = Start-Process -FilePath $exe -PassThru

try {
    Start-Sleep -Seconds 8
    $app.Refresh()

    Check 'the app is still running after 8 s' (-not $app.HasExited) ''
    Check 'no unhandled exception was logged' (-not (Test-Path (Join-Path $dir 'error.log'))) ''

    $saved = Read-Settings $dir
    Check 'the phone listener persisted its port' ($saved.Phone.Port -gt 0) ('port ' + $saved.Phone.Port)

    if ($saved.Phone.Port -gt 0) {
        $code = & curl.exe -s -o NUL -w "%{http_code}" --max-time 5 ('http://127.0.0.1:' + $saved.Phone.Port + '/')
        Check 'the listener refuses a request without a token' ($code -eq '401') ('HTTP ' + $code)
    }

    Add-Type -TypeDefinition @'
using System;
using System.Text;
using System.Collections.Generic;
using System.Runtime.InteropServices;
public static class WinQuery {
  public delegate bool EnumProc(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr l);
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetWindowTextW(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
  public static List<string> Titles(uint target) {
    var list = new List<string>();
    EnumWindows((h, l) => {
      uint pid; GetWindowThreadProcessId(h, out pid);
      if (pid == target && IsWindowVisible(h)) {
        var sb = new StringBuilder(256); GetWindowTextW(h, sb, 256);
        if (sb.Length > 0) list.Add(sb.ToString());
      }
      return true;
    }, IntPtr.Zero);
    return list;
  }
}
'@ -ErrorAction SilentlyContinue

    $titles = [WinQuery]::Titles([uint32]$app.Id)
    Check 'the main window is up' ($titles -contains 'Whiter') ($titles -join ', ')
    Check 'the crosshair overlay window is up' ($titles -contains 'Whiter Crosshair') ($titles -join ', ')
}
finally {
    if (-not $app.HasExited) { Stop-Process -Id $app.Id -Force }
    Remove-Item Env:\WHITER_DATA_DIR -ErrorAction SilentlyContinue
}

# ---------------------------------------------------------------- scenario 2 --
Write-Host ''
Write-Host 'Preset activation driven by a real process'

$dir = New-TestData @'
{
  "SchemaVersion": 2, "SaturationPercent": 150, "EffectEnabled": true, "FirstRunCompleted": true,
  "RestoreAfterGame": true,
  "Presets": [
    { "Id": "test-game", "Name": "Game look", "Saturation": 210, "Vibrance": 30, "Hue": 0,
      "Contrast": 100, "Gamma": 1.0, "Processes": [ "cmd.exe" ], "BuiltIn": false, "Tags": [] }
  ],
  "Crosshair": { "Enabled": false, "Hotkey": "None" },
  "DarkBoost": { "Enabled": false },
  "Phone": { "Enabled": false, "Port": 0 }
}
'@

$env:WHITER_DATA_DIR = $dir
$app = Start-Process -FilePath $exe -PassThru
$child = $null

try {
    Start-Sleep -Seconds 6
    Check 'the app starts from a seeded settings file' (-not $app.HasExited) ''
    Check 'the desktop look is untouched before the game' ((Read-Settings $dir).SaturationPercent -eq 150) ''

    $child = Start-Process -FilePath 'cmd.exe' -ArgumentList '/c ping -n 12 127.0.0.1 >nul' -PassThru -WindowStyle Hidden
    Start-Sleep -Seconds 6

    $during = Read-Settings $dir
    Check 'the bound preset activates when the process starts' ($during.SaturationPercent -eq 210) ('saturation ' + $during.SaturationPercent)
    Check 'every value of the preset is applied' ($during.Vibrance -eq 30) ('vibrance ' + $during.Vibrance)
    Check 'the active preset is recorded' ($during.ActivePresetId -eq 'test-game') ([string]$during.ActivePresetId)

    Stop-Process -Id $child.Id -Force -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 6

    $after = Read-Settings $dir
    Check 'the previous look returns when the process exits' ($after.SaturationPercent -eq 150) ('saturation ' + $after.SaturationPercent)
    Check 'the active preset is cleared again' ([string]::IsNullOrEmpty($after.ActivePresetId)) ([string]$after.ActivePresetId)
    Check 'no unhandled exception was logged' (-not (Test-Path (Join-Path $dir 'error.log'))) ''
}
finally {
    if ($child -and -not $child.HasExited) { Stop-Process -Id $child.Id -Force -ErrorAction SilentlyContinue }
    if (-not $app.HasExited) { Stop-Process -Id $app.Id -Force }
    Remove-Item Env:\WHITER_DATA_DIR -ErrorAction SilentlyContinue
    Remove-Item $dir -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host ''
if ($script:failures -eq 0) {
    Write-Host 'ALL INTEGRATION CHECKS PASSED'
    exit 0
}

Write-Host ('FAILED: ' + $script:failures)
exit 1
