#requires -Version 5.1
<#
.SYNOPSIS
  Убирает лампу из «Безопасного извлечения устройств» Windows или возвращает её туда.

.DESCRIPTION
  У лампы (USB 0B05:1AC8) два интерфейса: MI_02 — HID, через него работает LightBar, и MI_00 —
  WinUSB из стандартного winusb.inf Microsoft. Windows считает, что устройство на WinUSB перед
  отключением надо безопасно извлечь, поэтому лампа появляется в меню «Безопасное извлечение»
  и в значке в трее. Лампа — не накопитель, её можно выдёргивать в любой момент.

  Скрипт ставит интерфейсу MI_00 свойство DEVPKEY_Device_SafeRemovalRequiredOverride:
    hide    — false: безопасное извлечение не требуется, лампы в списке нет;
    show    — свойство удаляется, Windows решает сама, как раньше;
    status  — показать текущее состояние (прав администратора не нужно).
  Свойство хранится в Windows для этого экземпляра устройства и переживает перезагрузку.
  hide и show требуют прав администратора: без них скрипт сам перезапустится через UAC.

.EXAMPLE
  .\tools\safe-removal.ps1 status
  .\tools\safe-removal.ps1 hide
  .\tools\safe-removal.ps1 show
#>
[CmdletBinding()]
param(
    [Parameter(Position = 0)] [ValidateSet('status', 'hide', 'show')] [string]$Command = 'status'
)
$ErrorActionPreference = 'Stop'
$Pattern = '^USB\\VID_0B05&PID_1AC8&MI_00\\'

Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class LightBarDevNode
{
    [StructLayout(LayoutKind.Sequential)]
    struct DEVPROPKEY { public Guid fmtid; public uint pid; }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    static extern int CM_Locate_DevNodeW(out uint devInst, string id, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    static extern int CM_Set_DevNode_PropertyW(uint devInst, ref DEVPROPKEY key, uint type, byte[] buf, uint size, uint flags);

    // DEVPKEY_Device_SafeRemovalRequiredOverride
    static DEVPROPKEY Key() { return new DEVPROPKEY { fmtid = new Guid("afd97640-86a3-4210-b67c-289c41aabe55"), pid = 3 }; }
    const uint DEVPROP_TYPE_EMPTY = 0, DEVPROP_TYPE_BOOLEAN = 0x11;

    /// <summary>value: false — не требовать безопасного извлечения; null — удалить свойство. 0 — успех, иначе код CONFIGRET.</summary>
    public static int SetOverride(string instanceId, bool? value)
    {
        uint dn;
        int cr = CM_Locate_DevNodeW(out dn, instanceId, 0);
        if (cr != 0) return cr;
        DEVPROPKEY k = Key();
        if (value == null) return CM_Set_DevNode_PropertyW(dn, ref k, DEVPROP_TYPE_EMPTY, null, 0, 0);
        byte[] b = { (byte)(value.Value ? 0xFF : 0x00) };
        return CM_Set_DevNode_PropertyW(dn, ref k, DEVPROP_TYPE_BOOLEAN, b, 1, 0);
    }
}
'@

function Get-Interfaces {
    @(Get-PnpDevice -PresentOnly -ErrorAction SilentlyContinue | Where-Object { $_.InstanceId -match $Pattern })
}

function Show-Status {
    $list = Get-Interfaces
    if ($list.Count -eq 0) { 'Лампа не подключена (интерфейс MI_00 не найден).'; return }
    foreach ($d in $list) {
        $req = (Get-PnpDeviceProperty -InstanceId $d.InstanceId -KeyName DEVPKEY_Device_SafeRemovalRequired -ErrorAction SilentlyContinue).Data
        $ovr = (Get-PnpDeviceProperty -InstanceId $d.InstanceId -KeyName DEVPKEY_Device_SafeRemovalRequiredOverride -ErrorAction SilentlyContinue).Data
        $state = if ($req) { 'лампа в списке «Безопасное извлечение»' } else { 'лампы нет в списке «Безопасное извлечение»' }
        $how = if ($ovr -eq $false) { 'скрыта этим скриптом' } elseif ($ovr -eq $true) { 'принудительно показана' } else { 'решает Windows' }
        "{0}: {1} ({2})" -f $d.InstanceId, $state, $how
    }
}

if ($Command -eq 'status') { Show-Status; return }

$admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $admin) {
    # перезапуск через UAC; вывод — во временный файл, потому что окно с правами отдельное
    $log = Join-Path $env:TEMP ('LightBar-safe-removal-' + [guid]::NewGuid().ToString('N').Substring(0, 8) + '.txt')
    $argLine = "-NoProfile -ExecutionPolicy Bypass -Command `"& '$PSCommandPath' $Command *> '$log'`""
    try { $p = Start-Process powershell -Verb RunAs -WindowStyle Hidden -Wait -PassThru -ArgumentList $argLine }
    catch { throw 'Нужны права администратора: запрос UAC отклонён.' }
    if (Test-Path $log) { Get-Content $log; Remove-Item $log }
    if ($p.ExitCode -ne 0) { exit $p.ExitCode }
    return
}

$list = Get-Interfaces
if ($list.Count -eq 0) { throw 'Лампа не подключена (интерфейс MI_00 не найден).' }
$value = if ($Command -eq 'hide') { [Nullable[bool]]$false } else { [Nullable[bool]]$null }
foreach ($d in $list) {
    $cr = [LightBarDevNode]::SetOverride($d.InstanceId, $value)
    if ($cr -ne 0) { throw ("{0}: не удалось изменить свойство, CONFIGRET {1}" -f $d.InstanceId, $cr) }
}
Show-Status
