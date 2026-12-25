<#
.SYNOPSIS
  Проверки LightBar без лампы. Их запускают workflow «Checks» и releases\build.ps1 перед упаковкой.

.DESCRIPTION
  1. Сборка LightBar.exe во временную папку; версия exe должна совпасть с файлом VERSION.
  2. Все *.ps1 проекта: синтаксис и UTF-8 BOM у файлов с не-ASCII символами
     (без BOM Windows PowerShell 5.1 читает их в кодировке ANSI и ломает кириллицу).
  3. Формула белого света: таблица из docs/device.md, ограничение входных значений, предел мощности.
  4. Загрузка settings.json: нет файла, старый формат, недостающее поле, полный файл, повреждённый,
     пустой, от более новой версии, значения вне диапазона.
  5. Ключи API: формат, префикс, хэш, сравнение.
  6. Модуль хаба: Describe, Start при лампах, занятых другой копией (лампы не трогаются), экспорт, stop.
  7. Документация: навигация в docs/ актуальна, вики собирается без ссылок на .md.

  Лампа и сеть не нужны. Если хоть одна проверка не прошла, скрипт завершается ошибкой.

.EXAMPLE
  .\tools\test.ps1
#>
[CmdletBinding()]
param([switch]$KeepTemp)
$ErrorActionPreference = 'Stop'
$Root = Split-Path $PSScriptRoot -Parent
$Work = Join-Path ([IO.Path]::GetTempPath()) ('LightBar-test-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $Work | Out-Null
$Utf8 = New-Object Text.UTF8Encoding $false
$script:Passed = 0
$script:Failed = 0

function Test-Case([string]$Name, [scriptblock]$Body) {
    try { & $Body | Out-Null; $script:Passed++; Write-Host "  ok    $Name" }
    catch { $script:Failed++; Write-Host "  FAIL  $Name`n        $($_.Exception.Message)" -ForegroundColor Red }
}
function Assert([bool]$Condition, [string]$Message) { if (-not $Condition) { throw $Message } }
function Assert-Equal($Expected, $Actual, [string]$What) {
    if ("$Expected" -cne "$Actual") { throw "$What`: ожидалось '$Expected', получено '$Actual'" }
}

# ---------------------------------------------------------------- сборка
Write-Host 'Сборка'
$exe = Join-Path $Work 'LightBar.exe'
& (Join-Path $Root 'build.ps1') -Out $exe | ForEach-Object { Write-Host "  $_" }
$version = ([IO.File]::ReadAllText((Join-Path $Root 'VERSION'))).Trim()
# Загружаем из байтов, чтобы exe не оставался заблокированным и временную папку можно было удалить.
$asm = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($exe))
Test-Case "версия exe совпадает с VERSION ($version)" { Assert-Equal "$version.0" $asm.GetName().Version 'AssemblyVersion' }

# ---------------------------------------------------------------- скрипты
Write-Host 'Скрипты PowerShell'
$scripts = @(& git -C $Root ls-files --cached --others --exclude-standard -- '*.ps1')
Assert ($LASTEXITCODE -eq 0 -and $scripts.Count -gt 0) 'git ls-files не вернул ни одного .ps1'
foreach ($rel in $scripts) {
    Test-Case "синтаксис и кодировка: $rel" {
        $path = Join-Path $Root $rel
        $tokens = $null; $errors = $null
        [Management.Automation.Language.Parser]::ParseFile($path, [ref]$tokens, [ref]$errors) | Out-Null
        Assert ($errors.Count -eq 0) (($errors | ForEach-Object { "строка $($_.Extent.StartLineNumber): $($_.Message)" }) -join '; ')
        $bytes = [IO.File]::ReadAllBytes($path)
        $bom = $bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF
        $ascii = @($bytes | Where-Object { $_ -gt 127 }).Count -eq 0
        Assert ($bom -or $ascii) 'есть не-ASCII символы, но нет UTF-8 BOM'
    }
}

# ---------------------------------------------------------------- белый свет
Write-Host 'Формула белого света'
function Get-Channels([int]$Brightness, [int]$Kelvin) {
    $c = [byte]0; $w = [byte]0
    [LightBar.LightBarDevice]::WhiteToChannels($Brightness, $Kelvin, [ref]$c, [ref]$w)
    "$c/$w"
}
# Таблица из docs/device.md: яркость, температура → холодный/тёплый канал.
foreach ($row in @(@(100, 6500, '178/0'), @(100, 5050, '110/68'), @(100, 2700, '0/178'), @(40, 3500, '15/56'),
        @(30, 4000, '18/35'), @(20, 5000, '21/14'), @(10, 2700, '0/17'))) {
    Test-Case "$($row[0]) % и $($row[1]) K → $($row[2])" { Assert-Equal $row[2] (Get-Channels $row[0] $row[1]) 'холодный/тёплый' }
}
Test-Case 'значения вне диапазона ограничиваются' {
    Assert-Equal '178/0' (Get-Channels 150 9000) '150 % и 9000 K'
    Assert-Equal '0/178' (Get-Channels 100 1000) '100 % и 1000 K'
    Assert-Equal '0/0' (Get-Channels -5 5000) '-5 %'
}
Test-Case 'сумма каналов не больше 178 на всём диапазоне' {
    $limit = [LightBar.LightBarDevice]::MaxWhiteSum
    for ($br = 0; $br -le 100; $br++) {
        for ($k = 2700; $k -le 6500; $k += 50) {
            $c = [byte]0; $w = [byte]0
            [LightBar.LightBarDevice]::WhiteToChannels($br, $k, [ref]$c, [ref]$w)
            if ($c + $w -gt $limit) { throw "$br % и $k K → $c + $w > $limit" }
        }
    }
}
Test-Case 'обратный пересчёт каналов в яркость и температуру' {
    $b = 0; $k = 0
    [LightBar.LightBarDevice]::ChannelsToWhite(178, 0, [ref]$b, [ref]$k); Assert-Equal '100/6500' "$b/$k" '178/0'
    [LightBar.LightBarDevice]::ChannelsToWhite(0, 178, [ref]$b, [ref]$k); Assert-Equal '100/2700' "$b/$k" '0/178'
    [LightBar.LightBarDevice]::ChannelsToWhite(0, 0, [ref]$b, [ref]$k);   Assert-Equal '0' "$b" '0/0'
}

# ---------------------------------------------------------------- настройки
Write-Host 'Файл настроек'
$cases = Join-Path $Work 'settings'
$current = [LightBar.AppSettings]::CurrentVersion
function New-SettingsFile([string]$Name, $Content) {
    $dir = Join-Path $cases $Name
    New-Item -ItemType Directory $dir -Force | Out-Null
    $path = Join-Path $dir 'settings.json'
    if ($null -ne $Content) { [IO.File]::WriteAllText($path, $Content, $Utf8) }
    $path
}
function Read-Settings([string]$Path) {
    $warning = $null
    $s = [LightBar.AppSettings]::Load($Path, [ref]$warning)
    $json = if (Test-Path $Path) { [IO.File]::ReadAllText($Path) } else { $null }
    New-Object psobject -Property @{ Settings = $s; Warning = $warning; Json = $json
        Files = @(Get-ChildItem (Split-Path $Path) | ForEach-Object Name | Sort-Object) }
}
function Get-FileVersion([string]$Json) { [regex]::Match($Json, '"SettingsVersion":\s*(\d+)').Groups[1].Value }

$fresh = $null
Test-Case 'нет файла → создаётся с текущей версией и пресетами' {
    $r = Read-Settings (New-SettingsFile 'new' $null)
    Assert ($null -eq $r.Warning) "предупреждение: $($r.Warning)"
    Assert-Equal $current (Get-FileVersion $r.Json) 'SettingsVersion в файле'
    Assert ($r.Settings.Presets.Count -gt 0) 'нет пресетов по умолчанию'
    Assert-Equal 'settings.json' ($r.Files -join ',') 'файлы'
    $script:fresh = $r.Json
}
Test-Case 'старый формат без версии → поля дописаны, копия .v0.bak, пресеты сохранены' {
    $old = '{"TrayEnabled": false, "Presets": [{"Name": "Тест", "Brightness": 40, "Kelvin": 3500, "Effect": "Static", "R": 0, "G": 0, "B": 0}]}'
    $path = New-SettingsFile 'old' $old
    $r = Read-Settings $path
    Assert ($null -eq $r.Warning) "предупреждение: $($r.Warning)"
    Assert-Equal $current (Get-FileVersion $r.Json) 'SettingsVersion в файле'
    Assert ($r.Json -match '"FadeMs"' -and $r.Json -match '"ApiPort"') 'новые поля не дописаны в файл'
    Assert-Equal $false $r.Settings.TrayEnabled 'TrayEnabled'
    Assert-Equal 'Тест' (($r.Settings.Presets | ForEach-Object Name) -join ',') 'пресеты'
    Assert-Equal 'settings.json,settings.json.v0.bak' ($r.Files -join ',') 'файлы'
    Assert-Equal $old ([IO.File]::ReadAllText("$path.v0.bak")) 'содержимое .v0.bak'
}
Test-Case 'формат 1 → 2: Serial заменён на Lamp, команды всем лампам, копия .v1.bak' {
    $path = New-SettingsFile 'v1' '{"SettingsVersion": 1, "Serial": "W3LAHK000000", "FadeMs": 500}'
    $r = Read-Settings $path
    Assert ($null -eq $r.Warning) "предупреждение: $($r.Warning)"
    Assert-Equal $current (Get-FileVersion $r.Json) 'SettingsVersion в файле'
    Assert-Equal '' $r.Settings.Lamp 'Lamp'
    Assert ($r.Json -match '"Lamp"' -and $r.Json -notmatch '"Serial"') 'в файле должно быть Lamp и не быть Serial'
    Assert-Equal 500 $r.Settings.FadeMs 'FadeMs'
    Assert-Equal 'settings.json,settings.json.v1.bak' ($r.Files -join ',') 'файлы'
}
Test-Case 'текущая версия без одного поля → поле дописано, без копии' {
    $r = Read-Settings (New-SettingsFile 'missing' ($script:fresh -replace '(?m)^\s*"ApiPort":[^\r\n]*\r?\n', ''))
    Assert ($r.Json -match '"ApiPort":\s*47370') 'ApiPort не дописан'
    Assert-Equal 'settings.json' ($r.Files -join ',') 'файлы'
}
Test-Case 'полный файл текущей версии не перезаписывается' {
    $path = New-SettingsFile 'full' $script:fresh
    $stamp = (Get-Date).AddHours(-1)
    (Get-Item $path).LastWriteTime = $stamp
    $r = Read-Settings $path
    Assert-Equal $stamp (Get-Item $path).LastWriteTime 'время изменения'
    Assert-Equal $script:fresh $r.Json 'содержимое'
}
foreach ($bad in @(@('broken', '{"Serial": "SECRET-SERIAL-123", "TrayEnabled": tru'), @('empty', ''), @('array', '[1, 2]'))) {
    Test-Case "нечитаемый файл ($($bad[0])) → отложен как .broken, запуск с настройками по умолчанию" {
        $path = New-SettingsFile $bad[0] $bad[1]
        $r = Read-Settings $path
        Assert ($null -ne $r.Warning) 'нет предупреждения'
        Assert ($r.Warning -notmatch 'SECRET') 'в предупреждение попал кусок файла'
        $broken = @($r.Files | Where-Object { $_ -like 'settings.json.broken-*' })
        Assert-Equal 1 $broken.Count 'копий .broken'
        Assert-Equal $bad[1] ([IO.File]::ReadAllText((Join-Path (Split-Path $path) $broken[0]))) 'содержимое .broken'
        Assert-Equal $current (Get-FileVersion $r.Json) 'SettingsVersion нового файла'
    }
}
Test-Case 'файл от более новой версии → предупреждение и копия .v99.bak' {
    $r = Read-Settings (New-SettingsFile 'newer' '{"SettingsVersion": 99, "FutureThing": true, "FadeMs": 500}')
    Assert ($r.Warning -match '99') "предупреждение: $($r.Warning)"
    Assert ($r.Files -contains 'settings.json.v99.bak') "файлы: $($r.Files -join ', ')"
    Assert-Equal 500 $r.Settings.FadeMs 'FadeMs'
    Assert-Equal $current (Get-FileVersion $r.Json) 'SettingsVersion в файле'
}
Test-Case 'значения вне диапазона исправляются' {
    $r = Read-Settings (New-SettingsFile 'range' ('{"SettingsVersion": ' + $current + ', "ApiPort": 80, "FadeMs": 99999, "Presets": []}'))
    Assert-Equal 47370 $r.Settings.ApiPort 'ApiPort'
    Assert-Equal 3000 $r.Settings.FadeMs 'FadeMs'
    Assert ($r.Settings.Presets.Count -gt 0) 'пустой список пресетов не заменён на пресеты по умолчанию'
}
Test-Case 'по умолчанию: автозапуск и гашение при выключении ПК включены' {
    $r = Read-Settings (New-SettingsFile 'defaults' ('{"SettingsVersion": ' + $current + '}'))
    Assert-Equal $true $r.Settings.StartWithWindows 'StartWithWindows'
    Assert-Equal $true $r.Settings.OffOnShutdown 'OffOnShutdown'
    Assert ($r.Json -match '"OffOnShutdown":\s*true' -and $r.Json -match '"ShutdownSaved":\s*\[') 'новые поля не дописаны в файл'
}
Test-Case 'свет до выключения ПК: сохраняется и читается, значения из файла ограничиваются' {
    $json = '{"SettingsVersion": ' + $current + ', "ShutdownSaved": [' +
        '{"Serial": "A1", "Cold": 110, "Warm": 68, "Effect": "Static", "R": 255, "G": 0, "B": 0}, ' +
        '{"Serial": "B2", "Cold": 300, "Warm": 300, "Effect": "nonsense", "R": -5, "G": 999, "B": 7}, ' +
        '{"Serial": "", "Cold": 1}, null]}'
    $r = Read-Settings (New-SettingsFile 'shutdown' $json)
    Assert-Equal 'A1,B2' (($r.Settings.ShutdownSaved | ForEach-Object Serial) -join ',') 'записи без серийного номера не убраны'
    Assert-Equal 'white=110/68 rgb=Static 255,0,0' $r.Settings.ShutdownSaved[0].ToState().ToString() 'обычная запись'
    $s = $r.Settings.ShutdownSaved[1].ToState()
    Assert ($s.Cold + $s.Warm -le [LightBar.LightBarDevice]::MaxWhiteSum) "сумма белых $($s.Cold)+$($s.Warm) больше предела"
    Assert-Equal 'white=89/89 rgb=Off 0,255,7' $s.ToString() 'запись со значениями вне диапазона'
    $state = New-Object LightBar.LightState
    $state.Cold = 15; $state.Warm = 56; $state.Effect = [LightBar.RgbEffect]::Breath; $state.G = 128
    Assert-Equal $state.ToString() (New-Object LightBar.SavedLight 'C3', $state).ToState().ToString() 'туда и обратно'
}

# ---------------------------------------------------------------- ключи API
Write-Host 'Ключи API'
Test-Case 'ключ: lb_ и 32 символа base64url, префикс 9 символов, хэш SHA-256' {
    $hash = $null; $prefix = $null
    $key = [LightBar.ApiKeys]::Generate([ref]$hash, [ref]$prefix)
    Assert ($key -cmatch '^lb_[A-Za-z0-9_-]{32}$') "ключ не того формата (длина $($key.Length))"
    Assert-Equal $key.Substring(0, 9) $prefix 'префикс'
    Assert ($hash -cmatch '^[0-9a-f]{64}$') 'хэш не hex SHA-256'
    Assert-Equal $hash ([LightBar.ApiKeys]::Hash($key)) 'хэш ключа'
    $h2 = $null; $p2 = $null
    Assert ($key -cne [LightBar.ApiKeys]::Generate([ref]$h2, [ref]$p2)) 'два ключа совпали'
}
Test-Case 'сравнение ключей' {
    Assert ([LightBar.ApiKeys]::FixedEquals('abc', 'abc')) 'равные строки'
    Assert (-not [LightBar.ApiKeys]::FixedEquals('abc', 'abd')) 'разные строки'
    Assert (-not [LightBar.ApiKeys]::FixedEquals('abc', 'abcd')) 'разная длина'
    Assert (-not [LightBar.ApiKeys]::FixedEquals($null, 'abc')) 'null'
}

# ---------------------------------------------------------------- документация
Write-Host 'Модуль хаба'
$hub = $asm.GetType('LightBar.HubModule')
Test-Case 'HubModule.Describe: id, версия, контракт 1, без прав администратора' {
    Assert ($null -ne $hub) 'нет типа LightBar.HubModule'
    $d = $hub.GetMethod('Describe').Invoke($null, @())
    Assert-Equal 'lightbar' $d['id'] 'id'
    Assert-Equal $version $d['version'] 'version'
    Assert-Equal 1 $d['contract'] 'contract'
    Assert-Equal $false $d['needsAdmin'] 'needsAdmin'
}
Test-Case 'HubModule.Start: лампы заняты другой копией → лампы не трогаются, вкладка «Забрать в хаб», API 503' {
    # «другая копия» — поток, который держит mutex ламп, пока идёт проверка (или запущенный LightBar, если mutex уже у него)
    if (-not ('LightBarTest.MutexHolder' -as [type])) {
        Add-Type -TypeDefinition @"
namespace LightBarTest {
    public sealed class MutexHolder : System.IDisposable {
        readonly System.Threading.ManualResetEvent ready = new System.Threading.ManualResetEvent(false), done = new System.Threading.ManualResetEvent(false);
        public MutexHolder(string name) {
            System.Threading.Thread th = new System.Threading.Thread(delegate() {
                using (System.Threading.Mutex m = new System.Threading.Mutex(false, name)) { bool own = false; try { own = m.WaitOne(0); } catch (System.Threading.AbandonedMutexException) { own = true; } ready.Set(); done.WaitOne(); if (own) m.ReleaseMutex(); }
            });
            th.IsBackground = true; th.Start(); ready.WaitOne();
        }
        public void Dispose() { done.Set(); }
    }
}
"@
    }
    $holder = New-Object LightBarTest.MutexHolder 'Local\LightBar.Device'
    $stop = $null
    try {
        $host_ = New-Object 'Collections.Generic.Dictionary[string,object]'
        $host_['settingsPath'] = Join-Path $Work 'hub-lightbar.json'
        $host_['language'] = 'en'
        $e = $hub.GetMethod('Start').Invoke($null, @([Collections.Generic.IDictionary[string,object]]$host_))
        foreach ($k in 'panel', 'tray', 'api', 'status', 'icon', 'setLanguage', 'stop') { Assert $e.ContainsKey($k) "нет экспорта $k" }
        $stop = $e['stop']
        $panel = $e['panel'].Invoke()
        Assert ($panel -is [Windows.Forms.Control]) 'panel не Control'
        Assert (@($panel.Controls | Where-Object { $_ -is [Windows.Forms.Button] }).Count -eq 1) 'нет кнопки «Забрать в хаб»'
        Assert-Equal 2 @($e['tray'].Invoke()).Count 'пунктов трея'
        $body = New-Object 'Collections.Generic.Dictionary[string,object]'
        $r = $e['api'].Invoke('GET', '/api/status', $body)
        Assert-Equal 503 $r['code'] 'код API'
        Assert ($e['status'].Invoke() -match 'on its own') "статус: $($e['status'].Invoke())"
        Assert (-not (Test-Path $host_['settingsPath'])) 'настройки созданы, хотя лампы не заняты'
    }
    finally {
        if ($stop) { $stop.Invoke() }
        $holder.Dispose()
        [LightBar.L]::Set('auto') 2>$null
    }
}

Write-Host 'Документация'
Test-Case 'навигация в docs/ актуальна (tools\wiki.ps1 nav ничего не меняет)' {
    $copy = Join-Path $Work 'nav'
    New-Item -ItemType Directory (Join-Path $copy 'tools') -Force | Out-Null
    Copy-Item (Join-Path $Root 'tools\wiki.ps1') (Join-Path $copy 'tools')
    Copy-Item (Join-Path $Root 'docs') $copy -Recurse
    & (Join-Path $copy 'tools\wiki.ps1') nav | Out-Null
    $changed = @(Get-ChildItem (Join-Path $copy 'docs') -Filter *.md | Where-Object {
        ([IO.File]::ReadAllText($_.FullName) -replace "`r", '') -cne ([IO.File]::ReadAllText((Join-Path $Root "docs\$($_.Name)")) -replace "`r", '')
    } | ForEach-Object Name)
    Assert ($changed.Count -eq 0) ('устарела навигация в ' + ($changed -join ', ') + '; запустите .\tools\wiki.ps1 nav')
}
Test-Case 'вики собирается: все страницы, без ссылок на .md и блоков навигации' {
    $out = Join-Path $Work 'wiki'
    & (Join-Path $Root 'tools\wiki.ps1') build -Out $out 3>$null | Out-Null
    $pages = @(Get-ChildItem $out -Filter *.md)
    $docs = @(Get-ChildItem (Join-Path $Root 'docs') -Filter *.md)
    Assert-Equal ($docs.Count + 2) $pages.Count 'страниц (docs/ + _Sidebar + _Footer)'
    foreach ($page in $pages) {
        $text = [IO.File]::ReadAllText($page.FullName)
        Assert ($text -notmatch '\]\((?!https?:)[^)\s]*\.md(#[^)]*)?\)') "$($page.Name): осталась ссылка на .md"
        # блок — только метка на отдельной строке, как в wiki.ps1; в тексте страниц она может упоминаться
        Assert ($text -notmatch '(?m)^<!-- /?nav -->[ \t]*\r?$') "$($page.Name): остался блок навигации"
    }
}

# ---------------------------------------------------------------- итог
if (-not $KeepTemp) { Remove-Item -LiteralPath $Work -Recurse -Force -ErrorAction SilentlyContinue }
Write-Host ''
Write-Host "Пройдено: $script:Passed, не пройдено: $script:Failed"
if ($script:Failed) { throw "Не пройдено проверок: $script:Failed" }
