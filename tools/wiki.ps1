<#
.SYNOPSIS
  Документация docs/ ↔ вики GitHub.

.DESCRIPTION
  Источник правды — docs/*.md. Скрипт:
    nav      обновляет строку навигации «назад · оглавление · далее» внизу каждой страницы docs/;
    build    собирает страницы вики в папку (-Out): переименовывает файлы, переписывает ссылки,
             добавляет _Sidebar.md и _Footer.md;
    publish  делает build, клонирует <репозиторий>.wiki.git, заменяет в нём все страницы и отправляет.

  Порядок и названия страниц задаёт список $Pages ниже. Новую страницу docs/ добавьте туда.

  Вики должна существовать: у приватного репозитория она есть только на платных тарифах GitHub,
  и первую страницу GitHub требует создать вручную (Wiki → Create the first page). Скрипт её
  потом перезапишет.

.EXAMPLE
  .\tools\wiki.ps1 nav
  .\tools\wiki.ps1 build -Out $env:TEMP\LightBar-wiki
  .\tools\wiki.ps1 publish
#>
[CmdletBinding()]
param(
    [Parameter(Position = 0)] [ValidateSet('nav', 'build', 'publish')] [string]$Command = 'build',
    [string]$Out = (Join-Path $env:TEMP 'LightBar-wiki'),
    [string]$Branch = 'main'
)
$ErrorActionPreference = 'Stop'
$Root = Split-Path $PSScriptRoot -Parent
$Docs = Join-Path $Root 'docs'
$Utf8 = New-Object Text.UTF8Encoding $false

# Файл в docs/ → страница вики. Порядок = порядок навигации и бокового меню.
$Pages = @(
    @{ File = 'README.md';       Wiki = 'Home';                      Title = 'Оглавление' }
    @{ File = 'user-guide.md';   Wiki = 'Руководство-пользователя';  Title = 'Руководство пользователя' }
    @{ File = 'api.md';          Wiki = 'HTTP-API';                  Title = 'HTTP API' }
    @{ File = 'cli.md';          Wiki = 'Командная-строка';          Title = 'Командная строка' }
    @{ File = 'device.md';       Wiki = 'Лампа-и-протокол';          Title = 'Лампа и протокол' }
    @{ File = 'architecture.md'; Wiki = 'Устройство-кода-и-сборка';  Title = 'Устройство кода и сборка' }
)
# Блок навигации: метки только на отдельных строках. Упоминание меток в тексте (например, в `коде`)
# блоком не считается и не трогается.
$NavPattern = '(?ms)^<!-- nav -->[ \t]*\n.*?\n<!-- /nav -->[ \t]*$'

function Read-Text([string]$path) { [IO.File]::ReadAllText($path, [Text.Encoding]::UTF8) }
function Write-Text([string]$path, [string]$text) { [IO.File]::WriteAllText($path, $text, $Utf8) }

function Get-RepoUrl {
    $u = (& git -C $Root remote get-url origin) 2>$null
    if (-not $u) { throw 'У репозитория нет remote origin.' }
    $u = $u.Trim() -replace '\.git$', ''
    if ($u -match '^git@([^:]+):(.+)$') { $u = "https://$($Matches[1])/$($Matches[2])" }
    return $u
}

# ---------------------------------------------------------------- nav
function Update-Nav {
    for ($i = 0; $i -lt $Pages.Count; $i++) {
        $path = Join-Path $Docs $Pages[$i].File
        if (-not (Test-Path $path)) { throw "Нет файла docs/$($Pages[$i].File) из списка страниц." }
        $parts = @()
        if ($i -gt 0) { $p = $Pages[$i - 1]; $parts += "← [$($p.Title)]($($p.File))" }
        if ($i -gt 0) { $parts += "[Оглавление](README.md)" }
        if ($i -lt $Pages.Count - 1) { $n = $Pages[$i + 1]; $parts += "[$($n.Title)]($($n.File)) →" }
        $block = "<!-- nav -->`n---`n`n" + ($parts -join ' · ') + "`n<!-- /nav -->"

        $text = (Read-Text $path) -replace "`r`n", "`n"
        $found = [regex]::Matches($text, $NavPattern)
        if ($found.Count -gt 1) { Write-Warning "docs/$($Pages[$i].File): блоков навигации $($found.Count), обновляется последний." }
        if ($found.Count -gt 0) {
            $m = $found[$found.Count - 1]
            $new = $text.Substring(0, $m.Index) + $block + $text.Substring($m.Index + $m.Length)
        }
        else { $new = $text.TrimEnd() + "`n`n" + $block + "`n" }
        if ($new -ne $text) { Write-Text $path $new; "обновлено: docs/$($Pages[$i].File)" }
    }
}

# ---------------------------------------------------------------- build
function Convert-Links([string]$text, [string]$repoUrl) {
    $map = @{}
    foreach ($p in $Pages) { $map[$p.File.ToLowerInvariant()] = $p.Wiki }
    return [regex]::Replace($text, '\]\((?!https?:|mailto:|#)([^)\s#]+)(#[^)\s]*)?\)', {
        param($m)
        $target = $m.Groups[1].Value; $anchor = $m.Groups[2].Value
        $key = $target.ToLowerInvariant()
        if ($map.ContainsKey($key)) { return "](" + $map[$key] + $anchor + ")" }
        # остальное — файл репозитория: ссылка на него в основной ветке
        $full = [IO.Path]::GetFullPath((Join-Path $Docs $target))
        if (-not $full.StartsWith($Root, [StringComparison]::OrdinalIgnoreCase)) { throw "Ссылка за пределы репозитория: $target" }
        $rel = $full.Substring($Root.Length).TrimStart('\', '/') -replace '\\', '/'
        $kind = if (Test-Path $full -PathType Container) { 'tree' } else { 'blob' }
        return "](" + "$repoUrl/$kind/$Branch/$rel" + $anchor + ")"
    })
}

function Build-Wiki([string]$outDir) {
    $repoUrl = Get-RepoUrl
    if (Test-Path $outDir) { Get-ChildItem $outDir -Filter *.md | Remove-Item } else { New-Item -ItemType Directory $outDir | Out-Null }

    # проверка: каждая страница docs/ есть в списке
    $listed = $Pages | ForEach-Object { $_.File }
    foreach ($f in Get-ChildItem $Docs -Filter *.md) {
        if ($listed -notcontains $f.Name) { Write-Warning "docs/$($f.Name) нет в списке страниц: в вики она не попадёт." }
    }

    foreach ($p in $Pages) {
        $text = (Read-Text (Join-Path $Docs $p.File)) -replace "`r`n", "`n"
        $text = [regex]::Replace($text, "\n*$NavPattern\n*", "`n")          # в вики навигацию даёт боковое меню
        if ($p.Wiki -ne 'Home') { $text = $text -replace '^# [^\n]*\n+', '' } # заголовок вики берёт из имени страницы
        $text = Convert-Links $text $repoUrl
        Write-Text (Join-Path $outDir ($p.Wiki + '.md')) ($text.TrimEnd() + "`n")
    }

    $side = @('**[Оглавление](Home)**', '')
    foreach ($p in $Pages) { if ($p.Wiki -ne 'Home') { $side += "- [$($p.Title)]($($p.Wiki))" } }
    $side += @('', "[Репозиторий]($repoUrl)")
    Write-Text (Join-Path $outDir '_Sidebar.md') (($side -join "`n") + "`n")

    $sha = (& git -C $Root rev-parse --short HEAD).Trim()
    $footer = "Собрано из [docs/]($repoUrl/tree/$Branch/docs) (коммит $sha) скриптом ``tools/wiki.ps1``. Правьте docs/ в репозитории: правки в вики затрёт следующая публикация."
    Write-Text (Join-Path $outDir '_Footer.md') ($footer + "`n")

    Get-ChildItem $outDir -Filter *.md | ForEach-Object { "  $($_.Name)" }
}

# ---------------------------------------------------------------- publish
function Publish-Wiki {
    $repoUrl = Get-RepoUrl
    $wikiUrl = "$repoUrl.wiki.git"
    $status = (& git -C $Root status --porcelain -- docs) 2>$null
    if ($status) { Write-Warning 'В docs/ есть незакоммиченные изменения: в вики уйдёт рабочая копия, а в подписи — последний коммит.' }

    $work = Join-Path $env:TEMP ('LightBar-wiki-publish-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
    try {
        $prev = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
        & git clone --quiet $wikiUrl $work 2>&1 | Out-Null
        $ok = $LASTEXITCODE -eq 0
        $ErrorActionPreference = $prev
        if (-not $ok) {
            throw ("Вики недоступна: $wikiUrl`n" +
                "1) Settings → Features → Wikis должна быть включена (для приватного репозитория нужен платный тариф GitHub);`n" +
                "2) на вкладке Wiki создайте первую страницу (любой текст — скрипт её заменит);`n" +
                "3) запустите .\tools\wiki.ps1 publish ещё раз.")
        }
        Get-ChildItem $work -Filter *.md | Remove-Item
        Build-Wiki $work | Out-Null
        # core.safecrlf=false: предупреждение git о переводах строк (stderr) PowerShell считает ошибкой
        & git -C $work -c core.safecrlf=false add -A
        if (-not (& git -C $work status --porcelain)) { 'Вики уже совпадает с docs/.'; return }
        $sha = (& git -C $Root rev-parse --short HEAD).Trim()
        # автор — как в основном репозитории (там адрес noreply), а не глобальный git: GitHub отклоняет
        # push с личной почтой, если в настройках включена её защита
        $name = (& git -C $Root config user.name) 2>$null
        $email = (& git -C $Root config user.email) 2>$null
        if (-not $email) { throw 'В репозитории не задан git user.email: задайте адрес noreply, например git config user.email <id>+<login>@users.noreply.github.com' }
        & git -C $work config user.name "$name"
        & git -C $work config user.email "$email"
        & git -C $work commit --quiet -m "Синхронизация с docs/ ($sha)"
        & git -C $work push --quiet origin HEAD
        if ($LASTEXITCODE -ne 0) { throw 'git push в вики не удался.' }
        "Опубликовано: $repoUrl/wiki"
    }
    finally {
        if (Test-Path $work) { Remove-Item $work -Recurse -Force }
    }
}

switch ($Command) {
    'nav'     { Update-Nav }
    'build'   { Build-Wiki $Out; "Собрано в $Out" }
    'publish' { Publish-Wiki }
}
