<#
.SYNOPSIS
  Командная строка для ROG Aura Monitor Light Bar. Работает без DisplayWidget Center и без DLL ASUS:
  нужны только src\LightBarCore.cs и src\LightBarHid.cs рядом со скриптом.
  Пресеты берутся из settings.json приложения LightBar.exe.
  Если ламп подключено несколько, команда идёт всем; -Serial выбирает одну.

.EXAMPLE
  .\lightbar.ps1 list              # подключённые лампы
  .\lightbar.ps1 status
  .\lightbar.ps1 off -Serial W3LAHK000775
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
    [ValidateSet('status', 'list', 'white', 'rgb', 'off', 'preset', 'raw')]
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
    [string]$Serial   # серийный номер одной лампы; без него — все подключённые
)
$ErrorActionPreference = 'Stop'

if (-not ('LightBar.LightBarDevice' -as [type])) {
    Add-Type -Path (Join-Path $PSScriptRoot 'src\LightBarHid.cs'), (Join-Path $PSScriptRoot 'src\LightBarCore.cs')
}

$devs = [LightBar.LightBarDevice]::OpenAll($null)
if ($Serial) {
    foreach ($d in @($devs | Where-Object { $_.Serial -ne $Serial })) { $d.Dispose(); [void]$devs.Remove($d) }
    if ($devs.Count -eq 0) { throw "Лампа SN $Serial не подключена. Список: .\lightbar.ps1 list" }
}
if ($devs.Count -eq 0) { throw 'ROG Aura Monitor Light Bar не найдена (USB 0B05:1AC8).' }
$fxMap = @{ off = 'Off'; static = 'Static'; breath = 'Breath'; strobe = 'Strobe'; cycle = 'Cycle'; rainbow = 'Rainbow' }

function Get-Presets {
    $f = Join-Path $PSScriptRoot 'settings.json'
    if (Test-Path $f) { (Get-Content $f -Raw -Encoding UTF8 | ConvertFrom-Json).Presets } else { @() }
}

# плавный переход всех выбранных ламп в одно состояние, шаги идут вместе
function Fade-All([LightBar.LightState]$To) {
    $from = New-Object 'Collections.Generic.List[LightBar.LightState]'
    $to = New-Object 'Collections.Generic.List[LightBar.LightState]'
    foreach ($d in $devs) { $from.Add($d.GetState()); $to.Add($To) }
    $failed = [LightBar.LightBarDevice]::FadeAll($devs, $from, $to, $Fade)
    foreach ($kv in $failed.GetEnumerator()) { Write-Warning "Лампа SN $($kv.Key.Serial): $($kv.Value.Message)" }
}
$many = $devs.Count -gt 1

try {
switch ($Command) {
    'list' {
        foreach ($d in $devs) { "SN $($d.Serial)  $($d.Info.ProductName) ($($d.Info.ModelName)), прошивка $($d.Info.FirmwareVersion)" }
    }
    'status' {
        $first = $true
        foreach ($dev in $devs) {
            if (-not $first) { '' }; $first = $false
            $s = $dev.GetState(); $br = 0; $k = 0
            [LightBar.LightBarDevice]::ChannelsToWhite($s.Cold, $s.Warm, [ref]$br, [ref]$k)
            "Лампа:  $($dev.Info.ProductName) ($($dev.Info.ModelName)), SN $($dev.Serial), прошивка $($dev.Info.FirmwareVersion)"
            "Белый:  $br %, ~$k K (каналы 6500K=$($s.Cold) 2700K=$($s.Warm))"
            "RGB:    $($s.Effect) $($s.R),$($s.G),$($s.B)"
            "Перегрузка по питанию: $(if ($dev.IsOverPower()) { 'да' } else { 'нет' })"
        }
    }
    'white' { foreach ($d in $devs) { $d.SetWhite($Brightness, $Kelvin) }; "Белый: $Brightness %, $Kelvin K" + $(if ($many) { " (ламп: $($devs.Count))" }) }
    'raw'   { foreach ($d in $devs) { $d.SetWhiteChannels([byte]$Cold, [byte]$Warm) }; "Белый: каналы 6500K=$Cold 2700K=$Warm" + $(if ($many) { " (ламп: $($devs.Count))" }) }
    'rgb'   { foreach ($d in $devs) { $d.SetRgb([LightBar.RgbEffect]$fxMap[$Effect], [byte]$R, [byte]$G, [byte]$B) }; "RGB: $Effect $R,$G,$B" + $(if ($many) { " (ламп: $($devs.Count))" }) }
    'off'   { Fade-All (New-Object LightBar.LightState -Property @{ Effect = [LightBar.RgbEffect]::Off }); $(if ($many) { "Лампы выключены ($($devs.Count))." } else { 'Лампа выключена.' }) }
    'preset' {
        $list = @(Get-Presets)
        if (-not $Preset) { 'Пресеты: ' + (($list | ForEach-Object Name) -join ', '); break }
        $p = $list | Where-Object { $_.Name -eq $Preset } | Select-Object -First 1
        if (-not $p) { throw "Нет пресета '$Preset'." }
        $st = New-Object LightBar.LightState
        $c = [byte]0; $w = [byte]0; [LightBar.LightBarDevice]::WhiteToChannels($p.Brightness, $p.Kelvin, [ref]$c, [ref]$w)
        $st.Cold = $c; $st.Warm = $w; $st.Effect = [LightBar.RgbEffect]$p.Effect; $st.R = $p.R; $st.G = $p.G; $st.B = $p.B
        Fade-All $st
        "Пресет «$($p.Name)»: $($p.Brightness) %, $($p.Kelvin) K, RGB $($p.Effect)" + $(if ($many) { " (ламп: $($devs.Count))" })
    }
}
} finally { foreach ($d in $devs) { $d.Dispose() } }
