# Сборка LightBar.exe (AnyCPU) компилятором C# из .NET Framework 4 — ничего ставить не нужно.
#   .\build.ps1                  → LightBar.exe рядом со скриптом
#   .\build.ps1 -Out D:\x\a.exe  → в другое место (так собирают tools\test.ps1 и releases\build.ps1)
# Версия сборки берётся из файла VERSION (X.Y.Z) и видна в свойствах exe.
param([string]$Out)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
if (-not $Out) { $Out = Join-Path $root 'LightBar.exe' }
$csc = Join-Path $env:windir 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { throw "Не найден $csc" }

$version = ([IO.File]::ReadAllText((Join-Path $root 'VERSION'))).Trim()
if ($version -notmatch '^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$') { throw "VERSION: ожидается X.Y.Z, а не '$version'" }
$info = Join-Path ([IO.Path]::GetTempPath()) ('LightBar-version-' + [Guid]::NewGuid().ToString('N') + '.cs')
[IO.File]::WriteAllText($info, @"
using System.Reflection;
[assembly: AssemblyTitle("LightBar")]
[assembly: AssemblyProduct("LightBar")]
[assembly: AssemblyVersion("$version.0")]
[assembly: AssemblyFileVersion("$version.0")]
[assembly: AssemblyInformationalVersion("$version")]
"@, (New-Object Text.UTF8Encoding $false))

try {
    & $csc /nologo /target:winexe /platform:anycpu /optimize+ /codepage:65001 `
        /out:"$Out" `
        /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Web.Extensions.dll `
        (Get-ChildItem "$root\src\*.cs" | ForEach-Object FullName) $info
    if ($LASTEXITCODE -ne 0) { throw "Сборка не удалась (код $LASTEXITCODE)" }
} finally { Remove-Item -LiteralPath $info -ErrorAction SilentlyContinue }
"Собрано: $Out ($version)"
