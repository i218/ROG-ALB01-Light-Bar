<#
.SYNOPSIS
  Командная строка для ROG Aura Monitor Light Bar. Работает без DisplayWidget Center:
  нужны только ScreenLightBarHid.dll и src\LightBarCore.cs рядом со скриптом.
  Пресеты берутся из settings.json приложения LightBar.exe.

.EXAMPLE
  .\lightbar.ps1 status
  .\lightbar.ps1 white -Brightness 60 -Kelvin 4000
  .\lightbar.ps1 rgb -R 255 -G 0 -B 128 -Effect breath
  .\lightbar.ps1 rgb -Effect rainbow
  .\lightbar.ps1 rgb -Effect off
  .\lightbar.ps1 off
  .\lightbar.ps1 preset            # список
  .\lightbar.ps1 preset Ночь
  .\lightbar.ps1 raw -Cold 100 -Warm 40
#>
[CmdletBinding()]
param(
    [Parameter(Position = 0)]
    [ValidateSet('status', 'white', 'rgb', 'off', 'preset', 'raw')]
    [string]$Command = 'status',
    [Parameter(Position = 1)] [string]$Preset,
    [ValidateRange(0, 100)] [int]$Brightness = 60,
    [ValidateRange(2700, 6500)] [int]$Kelvin = 5000,
    [ValidateRange(0, 255)] [int]$R = 255,
    [ValidateRange(0, 255)] [int]$G = 255,
    [ValidateRange(0, 255)] [int]$B = 255,
    [ValidateSet('off', 'static', 'breath', 'strobe', 'cycle', 'rainbow')] [string]$Effect = 'static',
    [ValidateRange(0, 255)] [int]$Cold = 0,
    [ValidateRange(0, 255)] [int]$Warm = 0,
    [ValidateRange(0, 3000)] [int]$Fade = 350,   # плавность для off и preset, мс (0 — мгновенно)
    [string]$Serial
)
$ErrorActionPreference = 'Stop'

# DLL 32-битная: из 64-битного PowerShell перезапускаемся в 32-битном
if ([Environment]::Is64BitProcess) {
    $fwd = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $PSCommandPath)
    foreach ($kv in $PSBoundParameters.GetEnumerator()) { $fwd += "-$($kv.Key)"; $fwd += "$($kv.Value)" }
    & (Join-Path $env:windir 'SysWOW64\WindowsPowerShell\v1.0\powershell.exe') @fwd
    exit $LASTEXITCODE
}

if (-not ('LightBar.LightBarDevice' -as [type])) {
    Add-Type -TypeDefinition 'using System; using System.Runtime.InteropServices; public static class LightBarLoader { [DllImport("kernel32.dll", CharSet=CharSet.Unicode)] public static extern IntPtr LoadLibrary(string p); }'
    if ([LightBarLoader]::LoadLibrary((Join-Path $PSScriptRoot 'ScreenLightBarHid.dll')) -eq [IntPtr]::Zero) { throw 'Не удалось загрузить ScreenLightBarHid.dll' }
    Add-Type -Path (Join-Path $PSScriptRoot 'src\LightBarCore.cs')
}

$dev = [LightBar.LightBarDevice]::Find($Serial)
if (-not $dev) { throw 'ROG Aura Monitor Light Bar не найдена (USB 0B05:1AC8).' }
$fxMap = @{ off = 'Off'; static = 'Static'; breath = 'Breath'; strobe = 'Strobe'; cycle = 'Cycle'; rainbow = 'Rainbow' }

function Get-Presets {
    $f = Join-Path $PSScriptRoot 'settings.json'
    if (Test-Path $f) { (Get-Content $f -Raw -Encoding UTF8 | ConvertFrom-Json).Presets } else { @() }
}

switch ($Command) {
    'status' {
        $s = $dev.GetState(); $br = 0; $k = 0
        [LightBar.LightBarDevice]::ChannelsToWhite($s.Cold, $s.Warm, [ref]$br, [ref]$k)
        "Лампа:  $($dev.Info.ProductName) ($($dev.Info.ModelName)), SN $($dev.Serial), прошивка $($dev.Info.FirmwareVersion)"
        "Белый:  $br %, ~$k K (каналы 6500K=$($s.Cold) 2700K=$($s.Warm))"
        "RGB:    $($s.Effect) $($s.R),$($s.G),$($s.B)"
        "Перегрузка по питанию: $(if ($dev.IsOverPower()) { 'да' } else { 'нет' })"
    }
    'white' { $dev.SetWhite($Brightness, $Kelvin); "Белый: $Brightness %, $Kelvin K" }
    'raw'   { $dev.SetWhiteChannels([byte]$Cold, [byte]$Warm); "Белый: каналы 6500K=$Cold 2700K=$Warm" }
    'rgb'   { $dev.SetRgb([LightBar.RgbEffect]$fxMap[$Effect], [byte]$R, [byte]$G, [byte]$B); "RGB: $Effect $R,$G,$B" }
    'off'   { $dev.FadeOut($Fade); 'Лампа выключена.' }
    'preset' {
        $list = @(Get-Presets)
        if (-not $Preset) { 'Пресеты: ' + (($list | ForEach-Object Name) -join ', '); break }
        $p = $list | Where-Object { $_.Name -eq $Preset } | Select-Object -First 1
        if (-not $p) { throw "Нет пресета '$Preset'." }
        $st = New-Object LightBar.LightState
        $c = [byte]0; $w = [byte]0; [LightBar.LightBarDevice]::WhiteToChannels($p.Brightness, $p.Kelvin, [ref]$c, [ref]$w)
        $st.Cold = $c; $st.Warm = $w; $st.Effect = [LightBar.RgbEffect]$p.Effect; $st.R = $p.R; $st.G = $p.G; $st.B = $p.B
        $dev.FadeTo($st, $Fade)
        "Пресет «$($p.Name)»: $($p.Brightness) %, $($p.Kelvin) K, RGB $($p.Effect)"
    }
}
