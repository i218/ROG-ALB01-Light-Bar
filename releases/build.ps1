#requires -Version 5.1
<#
.SYNOPSIS
    Проверяет проект и упаковывает закоммиченный исходник в LightBar-<версия>-win.zip и файл .sha256.
.DESCRIPTION
    Сначала tools\test.ps1. Затем исходник HEAD выгружается через `git archive` во временную папку и
    собирается там, поэтому в архив попадает только закоммиченное. В архиве: LightBar.exe,
    lightbar.ps1 с нужными ему src\LightBarCore.cs и src\LightBarHid.cs, README.md, LICENSE, docs\,
    RELEASE-NOTES.md (если есть releases\notes\v<версия>.md) и release.json с происхождением сборки.
    Готовые файлы не перезаписываются.
.EXAMPLE
    powershell -ExecutionPolicy Bypass -File releases\build.ps1
    powershell -ExecutionPolicy Bypass -File releases\build.ps1 -Tag v0.1.0
#>
[CmdletBinding()]
param(
    [string] $Tag,
    [string] $OutputRoot
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
# В Windows PowerShell 5.1 $PSScriptRoot пуст в значениях параметров по умолчанию, поэтому здесь.
if (!$OutputRoot) { $OutputRoot = $PSScriptRoot }
$releaseRoot = Split-Path -Parent $PSScriptRoot
$releaseVersion = ([IO.File]::ReadAllText((Join-Path $releaseRoot 'VERSION'))).Trim()
if ($releaseVersion -notmatch '^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$') { throw 'VERSION: ожидается стабильная версия X.Y.Z.' }
if ($Tag -and $Tag -cne "v$releaseVersion") { throw "Тег должен совпадать с VERSION: v$releaseVersion" }

$releaseOutput = [IO.Path]::GetFullPath($OutputRoot)
$releaseName = "LightBar-$releaseVersion-win"
$releaseZip = Join-Path $releaseOutput "$releaseName.zip"
$releaseChecksum = Join-Path $releaseOutput "$releaseName.zip.sha256"
foreach ($releaseTarget in @($releaseZip, $releaseChecksum)) {
    if (Test-Path -LiteralPath $releaseTarget) { throw "Файл уже есть, укажите другой -OutputRoot: $releaseTarget" }
}

function Invoke-ReleaseGit([string[]] $Arguments) {
    $result = & git -c core.quotepath=false -C $releaseRoot @Arguments
    if ($LASTEXITCODE -ne 0) { throw "git $($Arguments[0]) завершился с кодом $LASTEXITCODE" }
    $result
}

# Проверки: сборка, скрипты, формула, настройки, ключи, документация.
& (Join-Path $releaseRoot 'tools\test.ps1')

$releaseCommit = Invoke-ReleaseGit @('rev-parse', 'HEAD')
$releaseDirty = @(Invoke-ReleaseGit @('status', '--porcelain', '--untracked-files=normal')).Count -gt 0
if ($releaseDirty) { Write-Warning 'В рабочей папке есть незакоммиченные изменения; в архив попадёт только HEAD.' }

Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
New-Item -ItemType Directory -Path $releaseOutput -Force | Out-Null
$releaseStaging = Join-Path $releaseOutput ('.staging-' + [Guid]::NewGuid().ToString('N'))
$releaseSource = Join-Path $releaseStaging 'source'
$releasePackage = Join-Path $releaseStaging $releaseName
New-Item -ItemType Directory -Path $releaseSource, $releasePackage | Out-Null

# Исходник HEAD как есть (байты из git, без перекодирования) и сборка из него.
$releaseSourceZip = Join-Path $releaseStaging 'source.zip'
Invoke-ReleaseGit @('archive', '--format=zip', '-o', $releaseSourceZip, 'HEAD') | Out-Null
[IO.Compression.ZipFile]::ExtractToDirectory($releaseSourceZip, $releaseSource)
& (Join-Path $releaseSource 'build.ps1') -Out (Join-Path $releasePackage 'LightBar.exe') | Write-Host

foreach ($releaseCopy in @('lightbar.ps1', 'src\LightBarCore.cs', 'src\LightBarHid.cs', 'README.md', 'LICENSE', 'docs')) {
    $releaseTarget = Join-Path $releasePackage $releaseCopy
    New-Item -ItemType Directory -Path (Split-Path $releaseTarget) -Force | Out-Null
    Copy-Item -LiteralPath (Join-Path $releaseSource $releaseCopy) -Destination $releaseTarget -Recurse
}
$releaseNotes = Join-Path $releaseSource "releases\notes\v$releaseVersion.md"
if (Test-Path -LiteralPath $releaseNotes) { Copy-Item -LiteralPath $releaseNotes -Destination (Join-Path $releasePackage 'RELEASE-NOTES.md') }
$releaseInfo = [ordered]@{ version = $releaseVersion; tag = $Tag; commit = $releaseCommit; dirty = $releaseDirty
    builtAtUtc = [DateTimeOffset]::UtcNow.ToString('O') }
[IO.File]::WriteAllText((Join-Path $releasePackage 'release.json'), ($releaseInfo | ConvertTo-Json) + "`n", (New-Object Text.UTF8Encoding $false))

# Архив собирается вручную: имена записей с «/» и в одном порядке при любой версии .NET.
$releaseStagedZip = Join-Path $releaseStaging "$releaseName.zip"
$releaseArchive = [IO.Compression.ZipFile]::Open($releaseStagedZip, [IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($releaseFile in @(Get-ChildItem -LiteralPath $releasePackage -Recurse -File | Sort-Object FullName)) {
        $releaseEntry = "$releaseName/" + $releaseFile.FullName.Substring($releasePackage.Length + 1).Replace('\', '/')
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($releaseArchive, $releaseFile.FullName, $releaseEntry,
            [IO.Compression.CompressionLevel]::Optimal) | Out-Null
    }
} finally { $releaseArchive.Dispose() }

$releaseArchive = [IO.Compression.ZipFile]::OpenRead($releaseStagedZip)
try {
    $releaseEntries = @($releaseArchive.Entries | ForEach-Object FullName)
    foreach ($releaseRequired in @('LightBar.exe', 'lightbar.ps1', 'src/LightBarCore.cs', 'src/LightBarHid.cs', 'README.md', 'LICENSE',
            'docs/README.md', 'release.json')) {
        if ($releaseEntries -cnotcontains "$releaseName/$releaseRequired") { throw "В архиве нет: $releaseRequired" }
    }
    foreach ($releaseEntry in $releaseEntries) {
        if (!$releaseEntry.StartsWith("$releaseName/", [StringComparison]::Ordinal) -or $releaseEntry.Contains('\')) {
            throw "Неожиданный путь в архиве: $releaseEntry"
        }
    }
} finally { $releaseArchive.Dispose() }

$releaseHash = (Get-FileHash -LiteralPath $releaseStagedZip -Algorithm SHA256).Hash.ToLowerInvariant()
$releaseStagedChecksum = Join-Path $releaseStaging "$releaseName.zip.sha256"
[IO.File]::WriteAllText($releaseStagedChecksum, "$releaseHash  $releaseName.zip`n", [Text.Encoding]::ASCII)
Move-Item -LiteralPath $releaseStagedZip -Destination $releaseZip
Move-Item -LiteralPath $releaseStagedChecksum -Destination $releaseChecksum
# Удаляется только своя временная папка, созданная этим скриптом.
Remove-Item -LiteralPath $releaseStaging -Recurse -Force
Write-Host "Архив: $releaseZip"
Write-Host "SHA-256: $releaseHash"
