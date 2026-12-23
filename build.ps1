# Сборка LightBar.exe (AnyCPU) компилятором C# из .NET Framework 4 — ничего ставить не нужно.
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$csc = Join-Path $env:windir 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { throw "Не найден $csc" }
$out = Join-Path $root 'LightBar.exe'
& $csc /nologo /target:winexe /platform:anycpu /optimize+ /codepage:65001 `
    /out:"$out" `
    /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Web.Extensions.dll `
    (Get-ChildItem "$root\src\*.cs" | ForEach-Object FullName)
if ($LASTEXITCODE -ne 0) { throw "Сборка не удалась (код $LASTEXITCODE)" }
"Собрано: $out"
